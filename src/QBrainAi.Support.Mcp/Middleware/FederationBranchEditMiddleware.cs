using System.Globalization;
using QBrainAi.Support.Mcp;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Middleware;

/// <summary>Binds an authenticated local request's editing context and translates durable branch refusals.</summary>
/// <remarks>2026-12-06: FR-MCP-189 ac-ExpiredLeaseFenced; TR-MCP-FEDERATION-016; TEST-MCP-237.</remarks>
internal sealed class FederationBranchEditMiddleware(RequestDelegate next)
{
    /// <summary>Passes the session and issued fence to the domain scope of an enrolled request.</summary>
    public async Task InvokeAsync(HttpContext context, WorkspaceContext workspace, FederationProjectCatalog projects)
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
        if (session.Count == 1 && !string.IsNullOrWhiteSpace(session[0]) &&
            fence.Count == 1 && long.TryParse(fence[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
        {
            workspace.ProjectEditToken = new FederationBranchEditToken(session[0]!, number);
        }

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
