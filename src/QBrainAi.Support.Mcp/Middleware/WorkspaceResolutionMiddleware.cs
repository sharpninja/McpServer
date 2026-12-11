using QBrainAi.Support.Mcp;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using Microsoft.Extensions.Logging;

namespace QBrainAi.Support.Mcp.Middleware;

/// <summary>
/// TR-MCP-MT-002: Resolves workspace identity per-request using a two-tier chain:
/// <list type="number">
///   <item><description><c>X-Workspace-Path</c> header — explicit workspace path (highest priority).</description></item>
///   <item><description><c>X-Api-Key</c> reverse lookup via <see cref="WorkspaceTokenService"/>.</description></item>
/// </list>
/// If neither tier resolves a workspace, API-key and unauthenticated callers may continue on
/// explicitly workspace-independent routes, but Bearer-authenticated callers must still supply
/// <c>X-Workspace-Path</c> for tenant-scoped routes. Workspace-required routes receive a <c>404</c>.
/// FR-MCP-MEMORY-001: only <c>POST /qbrainai/memory</c> and <c>POST /qbrainai/memory/remember</c>
/// proceed without a resolved workspace, so Global creates work from the default or empty context.
/// List, get, update, remove, and every other memory route stay workspace-required.
/// Populates the scoped <see cref="WorkspaceContext"/> for downstream services.
/// Non-<c>/qbrainai/</c> and non-<c>/mcp-transport</c> routes skip resolution.
/// </summary>
public sealed class WorkspaceResolutionMiddleware
{
    /// <summary>HTTP header for explicit workspace path targeting.</summary>
    public const string WorkspacePathHeader = "X-Workspace-Path";

    /// <summary>
    /// Route prefixes (under <c>/mcp</c>) that do NOT require a resolved workspace.
    /// Requests to these routes pass through with an empty <see cref="WorkspaceContext"/>
    /// when no header or API key identifies a workspace.
    /// </summary>
    private static readonly HashSet<string> WorkspaceIndependentPrefixes = ProductApiPaths.ExpandSuffixes(
        "/workspace",
        "/todo",
        "/sessionlog",
        "/requirements",
        "/repo",
        "/tools",
        "/tunnel",
        "/federation",
        "/diagnostic",
        "/events",
        "/gh",
        "/context",
        "/configuration",
        "/voice");

    private static readonly HashSet<string> BearerWorkspaceIndependentPrefixes = ProductApiPaths.ExpandSuffixes(
        "/workspace",
        "/tools",
        "/configuration");

    private readonly RequestDelegate _next;
    private readonly ILogger<WorkspaceResolutionMiddleware> _logger;

    /// <summary>Initializes a new instance of the <see cref="WorkspaceResolutionMiddleware"/> class.</summary>
    public WorkspaceResolutionMiddleware(RequestDelegate next, ILogger<WorkspaceResolutionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>Resolves workspace identity and populates <see cref="WorkspaceContext"/>.</summary>
    public async Task InvokeAsync(
        HttpContext context,
        WorkspaceContext workspaceContext,
        WorkspaceTokenService tokenService,
        IWorkspaceService workspaceService,
        McpDbContext? dbContext = null,
        QBrainAi.Client.IWorkspacePathNormalizer? pathNormalizer = null)
    {
        var path = context.Request.Path;

        // 2026-12-11: FR-MCP-176/185, TR-MCP-FEDERATION-003/012, TEST-MCP-224/233.
        // The node endpoint resolves no host-local workspace. It validates project and owner from its reference token.
        if (context.GetEndpoint()?.Metadata.GetMetadata<Identity.FederationNodeEndpoint>() is not null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // FR-MCP-QBOPENAI-001: the QuadBrain OpenAI-compatible endpoint (/v1) authenticates with the
        // workspace token presented as a Bearer credential (or X-Api-Key) and does not send X-Workspace-Path.
        // Resolve and scope the workspace from that token so workspace-scoped brain slots are visible to the
        // orchestration loop. Unresolved requests still proceed; the controller enforces token validity.
        if (path.StartsWithSegments("/v1", StringComparison.OrdinalIgnoreCase))
        {
            await ResolveQuadBrainOpenAiWorkspaceAsync(context, workspaceContext, tokenService, workspaceService, dbContext, pathNormalizer)
                .ConfigureAwait(false);
            return;
        }

        // Resolve /qbrainai/*, the 1.x /mcpserver/* aliases, and /mcp-transport.
        if (!ProductApiPaths.IsProductApi(path)
            && !path.StartsWithSegments("/mcp-transport", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var method = context.Request.Method;
        var hasBearerToken = context.Request.Headers.Authorization.ToString()
            .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

        // Tier 1: X-Workspace-Path header
        var headerValue = context.Request.Headers[WorkspacePathHeader].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(headerValue))
        {
            var ws = await workspaceService.GetAsync(headerValue, context.RequestAborted).ConfigureAwait(false);
            if (ws is null)
            {
                _logger.LogWarning("[WS-Resolve] {Method} {Path} | Tier1 FAILED: X-Workspace-Path='{HeaderValue}' not found in registered workspaces",
                    method, path, headerValue);
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(
                    $$"""{"error":"Unknown workspace path in {{WorkspacePathHeader}} header: '{{headerValue}}'."}""",
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }

            _logger.LogInformation("[WS-Resolve] {Method} {Path} | Tier1 OK: X-Workspace-Path='{HeaderValue}' → {WorkspaceName}",
                method, path, headerValue, ws.Name);
            PopulateContext(workspaceContext, ws, isDefault: false, context, dbContext, pathNormalizer);
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Tier 2: API key reverse lookup — only for agent callers (no Bearer token).
        if (!hasBearerToken)
        {
            var apiKey = context.Request.Headers[WorkspaceAuthMiddleware.HeaderName].FirstOrDefault()
                         ?? context.Request.Query[WorkspaceAuthMiddleware.QueryParam].FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                var resolvedPath = tokenService.ResolveWorkspaceByToken(apiKey, out var isDefault);
                if (resolvedPath is not null)
                {
                    var ws = await workspaceService.GetAsync(resolvedPath, context.RequestAborted).ConfigureAwait(false);
                    if (ws is not null)
                    {
                        _logger.LogInformation("[WS-Resolve] {Method} {Path} | Tier2 OK: ApiKey reverse lookup → {WorkspaceName} (isDefault={IsDefault})",
                            method, path, ws.Name, isDefault);
                        PopulateContext(workspaceContext, ws, isDefault, context, dbContext, pathNormalizer);
                        await _next(context).ConfigureAwait(false);
                        return;
                    }

                    _logger.LogWarning("[WS-Resolve] {Method} {Path} | Tier2 PARTIAL: ApiKey resolved path '{ResolvedPath}' but workspace not found in service",
                        method, path, resolvedPath);
                }
                else
                {
                    _logger.LogWarning("[WS-Resolve] {Method} {Path} | Tier2 FAILED: ApiKey not recognized by token service",
                        method, path);
                }
            }
        }
        else
        {
            _logger.LogDebug("[WS-Resolve] {Method} {Path} | Tier2 SKIPPED: Bearer token present, no X-Workspace-Path header",
                method, path);
        }

        // No workspace resolved — check whether this route requires one.
        // FR-MCP-MEMORY-001: Global create POSTs are the only memory exception.
        if (IsWorkspaceIndependent(path, hasBearerToken) || IsGlobalMemoryCreate(context.Request))
        {
            _logger.LogDebug("[WS-Resolve] {Method} {Path} | SKIP: workspace-independent route, proceeding without workspace",
                method, path);
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Workspace-required route with no workspace resolved — reject.
        _logger.LogWarning("[WS-Resolve] {Method} {Path} | REJECTED: workspace-required route but no workspace resolved (HasBearer={HasBearer})",
            method, path, hasBearerToken);
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(
            hasBearerToken
                ? """{"error":"Workspace required. Bearer-authenticated requests must send X-Workspace-Path for tenant-scoped routes."}"""
                : """{"error":"Workspace required. Send X-Workspace-Path header."}""",
            context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// FR-MCP-QBOPENAI-001: Resolves the workspace for a QuadBrain OpenAI (/v1) request from an explicit
    /// X-Workspace-Path header, otherwise from the bearer/API-key token, then populates the scoped
    /// <see cref="WorkspaceContext"/> (and overrides the DbContext workspace id) so brain-slot queries are
    /// scoped to the caller's workspace. The request always proceeds; the controller enforces token validity.
    /// </summary>
    private async Task ResolveQuadBrainOpenAiWorkspaceAsync(
        HttpContext context,
        WorkspaceContext workspaceContext,
        WorkspaceTokenService tokenService,
        IWorkspaceService workspaceService,
        McpDbContext? dbContext,
        QBrainAi.Client.IWorkspacePathNormalizer? pathNormalizer)
    {
        string? resolvedPath;
        var isDefault = false;

        var headerValue = context.Request.Headers[WorkspacePathHeader].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(headerValue))
        {
            resolvedPath = headerValue;
        }
        else
        {
            var token = OpenAiBearerAuth.ExtractToken(
                context.Request.Headers.Authorization,
                context.Request.Headers[WorkspaceAuthMiddleware.HeaderName]);
            resolvedPath = string.IsNullOrWhiteSpace(token)
                ? null
                : tokenService.ResolveWorkspaceByToken(token, out isDefault);
        }

        if (resolvedPath is not null)
        {
            var ws = await workspaceService.GetAsync(resolvedPath, context.RequestAborted).ConfigureAwait(false);
            if (ws is not null)
                PopulateContext(workspaceContext, ws, isDefault, context, dbContext, pathNormalizer);
        }

        await _next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// FR-MCP-MEMORY-001: Exact Global-create POSTs may run with an empty workspace context.
    /// Subpaths such as recall, list, get, update, and remove are not included.
    /// </summary>
    private static bool IsGlobalMemoryCreate(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method))
            return false;

        var path = request.Path.Value ?? string.Empty;
        return ProductApiPaths.EqualsProductPath(path, "memory")
            || ProductApiPaths.EqualsProductPath(path, "memory/remember");
    }

    private static bool IsWorkspaceIndependent(PathString path, bool hasBearerToken)
    {
        if (path.StartsWithSegments("/mcp-transport", StringComparison.OrdinalIgnoreCase) && !hasBearerToken)
            return true;

        var prefixes = hasBearerToken ? BearerWorkspaceIndependentPrefixes : WorkspaceIndependentPrefixes;
        foreach (var prefix in prefixes)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void PopulateContext(WorkspaceContext ctx, WorkspaceDto ws, bool isDefault, HttpContext httpContext, McpDbContext? dbContext, QBrainAi.Client.IWorkspacePathNormalizer? pathNormalizer)
    {
        ctx.WorkspacePath = ws.WorkspacePath;
        ctx.WorkspaceName = ws.Name;
        ctx.DataDirectory = ws.DataDirectory;
        ctx.TodoFilePath = ws.TodoPath;
        dbContext?.OverrideWorkspaceId(ws.WorkspacePath);

        // A JWT-authenticated user is never treated as a "default key" user, even when the
        // workspace was resolved via the anonymous API key.
        ctx.IsDefaultKey = isDefault && httpContext.User.Identity?.IsAuthenticated != true;

        // Derive session and external docs paths in the workspace's own path syntax.
        ctx.SetDerivedPaths(ws.WorkspacePath, pathNormalizer);
    }
}
