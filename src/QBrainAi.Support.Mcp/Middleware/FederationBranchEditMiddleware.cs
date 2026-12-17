using System.Security.Claims;
using QBrainAi.Support.Mcp;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Middleware;

/// <summary>Binds an authenticated local request's editing context and translates durable branch refusals.</summary>
/// <remarks>2026-12-06: FR-MCP-189 ac-ExpiredLeaseFenced; TR-MCP-FEDERATION-016; TEST-MCP-237.</remarks>
internal sealed class FederationBranchEditMiddleware(RequestDelegate next)
{
    /// <summary>Passes the verified route and issued fence to enrolled domain services.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite and
    /// FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies. Preserve the request's control context.</remarks>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 and TR-MCP-FEDERATION-004. Resolve the authorized session's route before domain dispatch.</remarks>
    public async Task InvokeAsync(HttpContext context, WorkspaceContext workspace, FederationProjectCatalog projects,
        FederationBranchSelection selections)
    {
        var route = projects.Find(workspace.WorkspacePath);
        if (route is null || !ProductApiPaths.IsProductApi(context.Request.Path))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!FederationProjectAuthorization.CanAccessLocal(route, context.User, workspace.HasFullWorkspaceKey))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "unauthorized_project" }, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        var session = context.Request.Headers[FederationBranchEditToken.SessionHeader];
        var fence = context.Request.Headers[FederationBranchEditToken.FenceHeader];
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.User.FindFirstValue("sub");
        var token = session.Count == 1 && fence.Count == 1
            ? FederationProjectRequest.ParseToken(session[0], fence[0], actor)
            : null;
        workspace.ProjectEditToken = token;
        var selected = selections.Resolve(route, actor, session.Count == 1 ? session[0] : null);
        using var binding = new FederationProjectRequest(selected, token, actor).Enter();

        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (FederationBranchEditException exception) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            await context.Response.WriteAsJsonAsync(new { error = exception.Code }, context.RequestAborted).ConfigureAwait(false);
        }
    }
}
