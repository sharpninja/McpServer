using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using QBrainAi.Support.Mcp.Ingestion;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.McpStdio;

/// <summary>Carries an authenticated local project binding from an existing MCP invocation to project services.</summary>
/// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite,
/// FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies and FR-MCP-189 ac-ExpiredLeaseFenced.
/// HTTP uses the existing workspace credential. The local child process is restricted to its configured project.
/// Both reuse the branch lease issued by the local control store.</remarks>
internal static class FederationMcpProjectBinding
{
    /// <summary>Installs binding before dispatch to registered MCP tools.</summary>
    internal static IMcpServerBuilder WithLocalProjectBinding(this IMcpServerBuilder builder, bool localProcess) =>
        builder.AddIncomingMessageFilter(next => (context, cancellationToken) =>
            DispatchAsync(context, cancellationToken, next, localProcess));

    /// <summary>Authorizes the exact enrolled workspace and supplies one request-scoped edit token.</summary>
    private static async Task DispatchAsync(
        MessageContext context, CancellationToken cancellationToken, McpMessageHandler next, bool localProcess)
    {
        var services = context.Services ?? context.Server.Services;
        if (services is null || context.JsonRpcMessage is not JsonRpcRequest { Method: RequestMethods.ToolsCall } request ||
            request.Params is not JsonObject parameters || parameters["arguments"] is not JsonObject arguments ||
            ReadString(arguments, "workspacePath") is not { } path)
        {
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        var catalog = services.GetRequiredService<FederationProjectCatalog>();
        var route = catalog.Find(path);
        if (route is null)
        {
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
        var user = http?.User ?? context.User ?? new ClaimsPrincipal();
        var hasFullAccess = localProcess
            ? catalog.Find(services.GetRequiredService<IOptions<IngestionOptions>>().Value.RepoRoot) == route
            : HasExactHttpCredential(services, http, route.LocalPath);
        if (!FederationProjectAuthorization.CanAccessLocal(route, user, hasFullAccess))
        {
            var denied = new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(new { code = "unauthorized_project", error = "unauthorized_project" }) }],
            };
            await context.Server.SendMessageAsync(new JsonRpcResponse
            {
                Id = request.Id,
                Result = JsonSerializer.SerializeToNode(denied, McpJsonUtilities.DefaultOptions),
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        var token = http is not null
            ? ReadHttpToken(http, actor)
            : FederationProjectRequest.ParseToken(
                ReadString(parameters["_meta"] as JsonObject, FederationBranchEditToken.SessionHeader),
                ReadString(parameters["_meta"] as JsonObject, FederationBranchEditToken.FenceHeader), actor);
        // 2026-12-08: TASK-FEDPH4-002, FR-MCP-177 and TR-MCP-FEDERATION-004. Keep session selection scoped before tool dispatch.
        var session = http is not null
            ? (http.Request.Headers[FederationBranchEditToken.SessionHeader] is { Count: 1 } values ? values[0] : null)
            : ReadString(parameters["_meta"] as JsonObject, FederationBranchEditToken.SessionHeader);
        route = services.GetRequiredService<FederationBranchSelection>().Resolve(route, actor, session);
        using var binding = new FederationProjectRequest(route, token, actor)
        {
            CanReviewEditTakeover = FederationProjectAuthorization.CanReviewEditTakeover(route, user),
            CanPublish = FederationProjectAuthorization.HasPublishScope(route.ProjectId, user),
        }.Enter();
        await next(context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Accepts only the workspace's full key and preserves bearer authentication precedence.</summary>
    private static bool HasExactHttpCredential(IServiceProvider services, HttpContext? http, string path) =>
        http is not null && !http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) &&
        http.Request.Headers["X-Api-Key"] is { Count: 1 } keys &&
        services.GetRequiredService<WorkspaceTokenService>().ValidateToken(path, keys[0]);

    /// <summary>Reads the one session and fence carried on the existing HTTP request headers.</summary>
    private static FederationBranchEditToken? ReadHttpToken(HttpContext context, string? actor)
    {
        var sessions = context.Request.Headers[FederationBranchEditToken.SessionHeader];
        var fences = context.Request.Headers[FederationBranchEditToken.FenceHeader];
        return sessions.Count == 1 && fences.Count == 1 ? FederationProjectRequest.ParseToken(sessions[0], fences[0], actor) : null;
    }

    /// <summary>Reads a string field without treating malformed metadata as admission.</summary>
    private static string? ReadString(JsonObject? source, string key) =>
        source?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
