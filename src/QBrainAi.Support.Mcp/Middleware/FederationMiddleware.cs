using QBrainAi.Support.Mcp;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using Microsoft.Extensions.Options;

namespace QBrainAi.Support.Mcp.Middleware;

/// <summary>
/// FR-MCP-077: Intercepts incoming requests and proxies them to a configured remote MCP server
/// when server federation is enabled. Runs after <see cref="WorkspaceResolutionMiddleware"/>
/// (so the workspace is already resolved) and before <see cref="WorkspaceAuthMiddleware"/>
/// (federated requests skip local auth and let the remote server handle it).
/// <para>
/// Management endpoints at <c>/qbrainai/federation/*</c> are always served locally regardless
/// of federation state.
/// </para>
/// </summary>
public sealed class FederationMiddleware
{
    /// <summary>
    /// Path prefixes that are always handled locally — never proxied via federation.
    /// These are server-infrastructure endpoints (auth proxy, OIDC discovery, health, Swagger)
    /// that must not be forwarded to a remote server.
    /// </summary>
    private static readonly string[] LocalOnlyPrefixes =
    [
        "/auth",                 // OIDC proxy (/auth/config, /auth/device, /auth/token, /auth/ui/*)
        "/connect",              // Embedded IdentityServer endpoints
        "/.well-known",          // OIDC discovery documents
        "/health",               // Health checks
        "/ready",                // Readiness probe
        "/swagger",              // Swagger UI
        "/api-key",              // Local workspace token issuance
        "/server-startup-utc",   // Local server metadata
        "/marker-file-timestamp", // Local marker file state
    ];

    private readonly RequestDelegate _next;
    private readonly FederationRegistry _registry;
    private readonly FederationProxyService _proxyService;
    private readonly int _maxHops;

    /// <summary>
    /// Initializes a new instance of the <see cref="FederationMiddleware"/> class.
    /// </summary>
    /// <param name="next">Next middleware delegate.</param>
    /// <param name="registry">Federation target registry.</param>
    /// <param name="proxyService">HTTP proxy service.</param>
    /// <param name="options">Federation configuration.</param>
    public FederationMiddleware(
        RequestDelegate next,
        FederationRegistry registry,
        FederationProxyService proxyService,
        IOptions<FederationOptions> options)
    {
        _next = next;
        _registry = registry;
        _proxyService = proxyService;
        _maxHops = options.Value.MaxHops;
    }

    /// <summary>Processes the request, proxying it when federation is active and a target is resolved.</summary>
    /// <param name="context">Current HTTP context.</param>
    /// <param name="workspaceContext">Resolved workspace identity from the preceding middleware.</param>
    /// <param name="projects">Configured local project enrollments.</param>
    /// <remarks>2026-12-06: FR-MCP-174 ac-NodeWorksWithHubUnavailable, ac-HubUsesSameLocalExecution;
    /// TR-MCP-FEDERATION-001. An enrolled request continues to local authentication and domain routing.
    /// </remarks>
    public async Task InvokeAsync(
        HttpContext context,
        WorkspaceContext workspaceContext,
        FederationProjectCatalog? projects = null)
    {
        // 2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied, TR-MCP-FEDERATION-012, TEST-MCP-233.
        // Node endpoints authenticate at their local handler and must not be forwarded by legacy federation.
        if (context.GetEndpoint()?.Metadata.GetMetadata<Identity.FederationNodeEndpoint>() is not null ||
            projects?.Find(workspaceContext.WorkspacePath) is not null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Management API and infrastructure endpoints are always served locally
        if (ProductApiPaths.StartsWithProductSuffix(context.Request.Path.Value ?? string.Empty, "federation") ||
            IsLocalOnlyPath(context.Request.Path, _registry.EffectiveRole))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Fast path: federation globally disabled
        if (!_registry.IsEnabled)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Anti-loop check
        if (TryDetectLoop(context, out var hopCount))
        {
            context.Response.StatusCode = 508; // Loop Detected
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                "{\"error\":\"Federation loop detected — too many forwarding hops.\"}",
                context.RequestAborted)
                .ConfigureAwait(false);
            return;
        }

        // Resolve federation target (workspace-specific → global default)
        var target = _registry.ResolveTarget(workspaceContext.WorkspacePath);
        if (target is null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Proxy to target
        await _proxyService.ProxyAsync(
                context,
                target,
                hopCount + 1,
                context.RequestAborted,
                _registry.EffectiveRole == FederationRole.LocalProxy ? _registry.ProxyId : null,
                workspaceContext.WorkspacePath,
                queueOnFailure: _registry.EffectiveRole == FederationRole.LocalProxy)
            .ConfigureAwait(false);
    }

    private static bool IsLocalOnlyPath(PathString path, FederationRole role)
    {
        if (path.StartsWithSegments("/mcp-transport", StringComparison.OrdinalIgnoreCase))
            return role != FederationRole.LocalProxy;

        if (ProductApiPaths.StartsWithProductSuffix(path.Value ?? string.Empty, "workspace"))
            return true;

        foreach (var prefix in LocalOnlyPrefixes)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private bool TryDetectLoop(HttpContext context, out int hopCount)
    {
        hopCount = 0;
        var headerValue = context.Request.Headers[FederationProxyService.HopCountHeader].FirstOrDefault();

        if (headerValue is null)
            return false;

        if (!int.TryParse(headerValue, out hopCount))
            return true; // Malformed → treat as loop

        return hopCount >= _maxHops;
    }
}
