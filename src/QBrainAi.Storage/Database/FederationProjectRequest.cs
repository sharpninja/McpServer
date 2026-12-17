using System.Globalization;
using QBrainAi.Support.Mcp.Services;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Shares an already authorized project route with domain scopes opened during an ordinary request.</summary>
/// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite,
/// FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies and FR-MCP-189 ac-ExpiredLeaseFenced.
/// Keep host control scopes independent and apply the existing fence only to explicitly bound project contexts.</remarks>
public sealed record FederationProjectRequest(FederationProjectRoute Route, FederationBranchEditToken? Token, string? Actor)
{
    /// <summary>Gets the takeover permission verified by the request transport.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal bool CanReviewEditTakeover { get; init; }

    /// <summary>Gets whether the authenticated principal holds the publish grant for this project.</summary>
    /// <remarks>2026-12-16: FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-225/231.</remarks>
    internal bool CanPublish { get; init; }

    /// <summary>Tracks the authenticated route across asynchronous domain calls in the current invocation.</summary>
    private static readonly AsyncLocal<Invocation?> s_invocation = new();

    /// <summary>Gets the active verified binding, if the transport authorized an enrolled request.</summary>
    public static FederationProjectRequest? Current => s_invocation.Value?.Request;

    /// <summary>Resolves the active request branch only within the exact host-local enrollment.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch and TEST-MCP-225.</remarks>
    public static FederationProjectRoute? SelectFor(FederationProjectRoute? enrolled)
    {
        var request = Current;
        return enrolled is not null && request is not null &&
            request.Route.ProjectId == enrolled.ProjectId &&
            string.Equals(request.Route.NodeId, enrolled.NodeId, StringComparison.Ordinal) &&
            string.Equals(request.Route.LocalPath, enrolled.LocalPath, StringComparison.Ordinal)
            ? request.Route : enrolled;
    }

    /// <summary>Verifies that a cached domain service belongs to the same exact request branch.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch and TEST-MCP-225.</remarks>
    public bool MatchesBranch(FederationProjectRoute route) =>
        Route.Scope == route.Scope && string.Equals(Route.LocalPath, route.LocalPath, StringComparison.Ordinal);

    /// <summary>Applies the verified route and writer information before resolving a project context.</summary>
    public void Bind(WorkspaceContext workspace)
    {
        workspace.BindProject(Route);
        workspace.ProjectEditToken = Token;
        workspace.ProjectActor = Actor ?? Token?.SessionId;
    }

    /// <summary>Limits the binding to the lifetime of this invocation and restores the previous scope on disposal.</summary>
    public IDisposable Enter()
    {
        var invocation = new Invocation(this, s_invocation.Value);
        s_invocation.Value = invocation;
        return invocation;
    }

    /// <summary>Parses the same session and positive fence for each supported request transport.</summary>
    public static FederationBranchEditToken? ParseToken(string? session, string? fence) =>
        !string.IsNullOrWhiteSpace(session) &&
        long.TryParse(fence, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? new FederationBranchEditToken(session, number)
            : null;

    /// <summary>Bindings for ordinary transports take the subject from authentication independently of headers.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal static FederationBranchEditToken? ParseToken(string? session, string? fence, string? subjectId) =>
        ParseToken(session, fence) is { } token ? token with { SubjectId = subjectId } : null;

    /// <summary>Clears inherited copies when the calling transport finishes.</summary>
    private sealed class Invocation(FederationProjectRequest request, Invocation? previous) : IDisposable
    {
        /// <summary>Gets the authenticated request while this invocation is active.</summary>
        internal FederationProjectRequest? Request { get; private set; } = request;

        /// <inheritdoc />
        public void Dispose()
        {
            Request = null;
            s_invocation.Value = previous;
        }
    }
}
