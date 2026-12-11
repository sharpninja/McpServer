using System.Net;
using System.Text.Json;
using QBrainAi.Support.Mcp;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace QBrainAi.Support.Mcp.Middleware;

/// <summary>
/// Pipeline middleware that enforces authentication on <c>/qbrainai/*</c> and 1.x <c>/mcpserver/*</c> routes.
/// Two authentication mechanisms are supported, evaluated in this order:
/// <list type="number">
///   <item><description><strong>JWT Bearer</strong> — a valid OIDC token grants full access.
///     When a <c>Authorization: Bearer</c> header is present, API keys are completely
///     ignored. If the JWT fails validation, the request is rejected immediately —
///     no fallthrough to API-key auth occurs.</description></item>
///   <item><description><strong>API key</strong> — for agents that cannot perform OIDC.
///     Full-access keys (from marker files) grant unrestricted access. Default keys
///     (from <c>GET /api-key</c>) grant read access and restricted loopback workspace registration.</description></item>
/// </list>
/// Routes outside the product API (health, swagger, MCP transport, <c>/api-key</c>) pass through unprotected.
/// </summary>
public sealed class WorkspaceAuthMiddleware
{
    /// <summary>The HTTP header used to supply the workspace auth token.</summary>
    public const string HeaderName = "X-Api-Key";

    /// <summary>The query-string parameter accepted as a fallback.</summary>
    public const string QueryParam = "api_key";

    /// <summary>
    /// Key set in <see cref="HttpContext.Items"/> when the request was authenticated with a
    /// default (anonymous) token. Downstream controllers/middleware can inspect this to
    /// enforce additional restrictions.
    /// </summary>
    public const string IsDefaultKeyItem = "IsDefaultKey";

    private static readonly JsonSerializerOptions s_json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly HashSet<string> s_readOnlyMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "HEAD", "OPTIONS"
    };

    private readonly RequestDelegate _next;
    private readonly ILogger<WorkspaceAuthMiddleware> _logger;

    /// <summary>Initializes a new instance of the <see cref="WorkspaceAuthMiddleware"/> class.</summary>
    public WorkspaceAuthMiddleware(RequestDelegate next,
        ILogger<WorkspaceAuthMiddleware> logger)
    {
        _logger = logger;
        _next = next;
    }

    /// <summary>Validates the auth token for <c>/qbrainai/*</c> requests.</summary>
    public async Task InvokeAsync(
        HttpContext context,
        WorkspaceTokenService tokenService,
        IConfiguration configuration,
        WorkspaceContext workspaceContext,
        IOptions<FederationOptions> federationOptions)
    {
        var path = context.Request.Path;

        // 2026-12-11: FR-MCP-185, TR-MCP-FEDERATION-012, TEST-MCP-233.
        // The Federation node endpoint requires its own scoped IdentityServer reference grant.
        if (context.GetEndpoint()?.Metadata.GetMetadata<Identity.FederationNodeEndpoint>() is not null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Protect /qbrainai/* and the 1.x /mcpserver/* aliases. /mcp-transport and other routes pass through.
        if (!ProductApiPaths.IsProductApi(path))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var method = context.Request.Method;

        // ── JWT path ──────────────────────────────────────────────────────────
        // When a Bearer header is present, API keys are IGNORED entirely.
        // JWT is the sole auth mechanism for that request.
        var hasBearerHeader = context.Request.Headers.Authorization.ToString()
            .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

        _logger.LogDebug("[WS-Auth] {Method} {Path} | HasBearer={HasBearer} | ResolvedWorkspace={Workspace}",
            method, path, hasBearerHeader, workspaceContext.WorkspaceName ?? "(none)");

        if (hasBearerHeader)
        {
            var (authenticated, failureReason) = await TryAuthenticateJwtAsync(context).ConfigureAwait(false);
            if (authenticated)
            {
                _logger.LogInformation("[WS-Auth] {Method} {Path} | JWT OK → workspace={Workspace}",
                    method, path, workspaceContext.WorkspaceName ?? "(none)");
                await _next(context).ConfigureAwait(false);
                return;
            }

            // JWT was present but invalid — reject immediately, do NOT fall through to API key.
            _logger.LogWarning("[WS-Auth] {Method} {Path} | JWT FAILED: {Reason} → 401",
                method, path, failureReason ?? "unknown");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/json";
            var jwtError = new
            {
                error = $"JWT Bearer token could not be validated ({failureReason ?? "unknown reason"}). " +
                        "Re-authenticate with OIDC to obtain a fresh token."
            };
            await context.Response.WriteAsync(
                JsonSerializer.Serialize(jwtError, s_json),
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        // Also check if the user was already authenticated by prior middleware (e.g. cookie).
        if (context.User.Identity?.IsAuthenticated == true
            || context.User.Identities.Any(i => i.IsAuthenticated))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // ── Agent mutation routes (OIDC-only) ─────────────────────────────────
        // When OIDC is enabled, agent mutation routes are JWT-protected via [Authorize(Policy="AgentManager")].
        // Skip API-key enforcement here so ASP.NET authorization can challenge/validate the bearer token.
        var oidcEnabled = !string.IsNullOrWhiteSpace(configuration["Mcp:Auth:Authority"]);
        if (oidcEnabled && IsAgentMutationRoute(path, context.Request.Method))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var provided = context.Request.Headers[HeaderName].FirstOrDefault()
                       ?? context.Request.Query[QueryParam].FirstOrDefault();

        if (IsValidHubAccessToken(provided, federationOptions.Value))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // ── API key path (agents only) ────────────────────────────────────────
        // FR-MCP-MEMORY-001: a cleared or unresolved workspace context is the server default workspace.
        // Null and empty paths both authenticate with the configured default (Mcp:RepoRoot) full key.
        // A default key has a narrower grant than the corresponding full key.
        var workspacePath = workspaceContext.WorkspacePath;
        if (string.IsNullOrWhiteSpace(workspacePath))
            workspacePath = configuration["Mcp:RepoRoot"];
        workspacePath ??= string.Empty;
        var expected = string.IsNullOrWhiteSpace(workspacePath) ? null : tokenService.GetToken(workspacePath);

        if (expected is not null)
        {
            // Full-access token — unrestricted.
            if (tokenService.ValidateToken(workspacePath, provided))
            {
                // 2026-12-06: FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies. Proven by this workspace's own key.
                workspaceContext.HasFullWorkspaceKey = true;
                await _next(context).ConfigureAwait(false);
                return;
            }

            // FR-MCP-009 / TR-MCP-WS-004 (2026-11-26): default keys retain reads and
            // may register an ordinary workspace only on the verified loopback header path.
            if (tokenService.ValidateDefaultToken(workspacePath, provided))
            {
                context.Items[IsDefaultKeyItem] = true;
                if (IsReadOnlyRequest(context) ||
                    (IsLocalDefaultKeyRegistration(context) &&
                        await HasRestrictedRegistrationBodyAsync(context).ConfigureAwait(false)))
                {
                    await _next(context).ConfigureAwait(false);
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json";
                var forbiddenBody = new
                {
                    error = "Default API key permits reads and local registration with workspacePath, name, and isEnabled. " +
                            "Use the full workspace API key from the AGENTS-README-FIRST.yaml marker file or a valid JWT Bearer token for write operations."
                };
                await context.Response.WriteAsync(
                    JsonSerializer.Serialize(forbiddenBody, s_json),
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }

            // Known workspace, wrong key → 401.
            await WriteUnauthorizedAsync(context).ConfigureAwait(false);
            return;
        }

        // `expected` is null: no full token for the effective workspace path.
        // TR-MCP-AUTH-010: 503 is reserved strictly for genuine startup readiness — no full token
        // has been seeded for any workspace yet, so we cannot authenticate anyone.
        if (!tokenService.IsInitialized)
        {
            _logger.LogWarning("[WS-Auth] {Method} {Path} | Auth-token subsystem not initialized → 503 (startup)",
                method, path);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "5";
            context.Response.ContentType = "application/json";
            var startupBody = new
            {
                error = "Workspace authentication is starting up: the per-workspace token subsystem has not been initialized yet. Retry shortly."
            };
            await context.Response.WriteAsync(
                JsonSerializer.Serialize(startupBody, s_json),
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        // Subsystem is initialized: a valid full/default token would have reverse-resolved a workspace
        // in WorkspaceResolutionMiddleware and produced a non-null expected token here.
        _logger.LogWarning("[WS-Auth] {Method} {Path} | Unresolved workspace / unknown API key (initialized) → 401",
            method, path);
        await WriteUnauthorizedAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Identifies the additional default-key grant on the registration endpoint.
    /// </summary>
    /// <remarks>2026-11-26: FR-MCP-009 / TR-MCP-WS-004. Require a single key header,
    /// an actual loopback peer, and the exact registration route under either prefix.</remarks>
    private static bool IsLocalDefaultKeyRegistration(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method) ||
            !ProductApiPaths.EqualsProductPath(context.Request.Path.Value ?? string.Empty, "workspace") ||
            !context.Request.Headers.TryGetValue(HeaderName, out var headers) ||
            headers.Count != 1 ||
            string.IsNullOrEmpty(headers[0]))
        {
            return false;
        }

        var peer = context.Connection.RemoteIpAddress;
        return peer is not null && IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer);
    }

    /// <summary>
    /// Verifies that only ordinary registration fields were supplied before MVC binds the request.
    /// </summary>
    /// <remarks>2026-11-26: FR-MCP-009 / TR-MCP-WS-004. Check field presence so false
    /// and null administrative options cannot bypass the grant. Replay the original body
    /// to the existing endpoint for model binding and workspace initialization.</remarks>
    private static async Task<bool> HasRestrictedRegistrationBodyAsync(HttpContext context)
    {
        var request = context.Request;
        if (!request.HasJsonContentType())
            return false;

        request.EnableBuffering();
        var body = request.Body;
        var position = body.Position;
        try
        {
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: context.RequestAborted)
                .ConfigureAwait(false);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name, "workspacePath", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(property.Name, "name", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(property.Name, "isEnabled", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        finally
        {
            body.Position = position;
        }
    }

    private static async Task WriteUnauthorizedAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "application/json";
        var body = new
        {
            error = "Invalid or missing API key. Re-read the AGENTS-README-FIRST.yaml marker file in the workspace root to get the current auth token and include it as the X-Api-Key header."
        };
        await context.Response.WriteAsync(
            JsonSerializer.Serialize(body, s_json),
            context.RequestAborted).ConfigureAwait(false);
    }

    private static bool IsValidHubAccessToken(string? provided, FederationOptions options)
    {
        if (!options.Enabled ||
            options.Role != FederationRole.Hub ||
            string.IsNullOrWhiteSpace(options.HubAccessToken) ||
            string.IsNullOrWhiteSpace(provided))
        {
            return false;
        }

        return string.Equals(options.HubAccessToken.Trim(), provided, StringComparison.Ordinal);
    }

    private static bool IsAgentMutationRoute(PathString path, string method)
    {
        if (!ProductApiPaths.StartsWithProductSuffix(path.Value ?? string.Empty, "agents"))
            return false;

        return !s_readOnlyMethods.Contains(method);
    }

    /// <summary>
    /// FR-MCP-MEMORY-011-26: Default keys may recall. POST /qbrainai/memory/recall is a read.
    /// </summary>
    private static bool IsReadOnlyRequest(HttpContext context)
    {
        if (s_readOnlyMethods.Contains(context.Request.Method))
            return true;

        var path = context.Request.Path.Value ?? string.Empty;
        return HttpMethods.IsPost(context.Request.Method)
            && ProductApiPaths.EqualsProductPath(path, "memory/recall");
    }

    /// <summary>
    /// Attempts JWT Bearer authentication. Returns a tuple of (success, failureReason).
    /// Only called when a Bearer header is known to be present.
    /// </summary>
    private async Task<(bool Authenticated, string? FailureReason)> TryAuthenticateJwtAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true)
            return (true, null);

        if (context.User.Identities.Any(i => i.IsAuthenticated))
            return (true, null);

        try
        {
            var result = await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme).ConfigureAwait(false);
            if (result.Succeeded && result.Principal?.Identity?.IsAuthenticated == true)
            {
                context.User = result.Principal;
                return (true, null);
            }

            return (false, result.Failure?.Message ?? "token validation failed");
        }
        catch (InvalidOperationException ex)
        {
            // JWT Bearer scheme not registered (OIDC disabled).
            return (false, $"JWT scheme not available: {ex.Message}");
        }
    }
}
