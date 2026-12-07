using System.Globalization;
using QBrainAi.Support.Mcp.Services;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Shares an already authorized project route with domain scopes opened during an ordinary request.</summary>
/// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite,
/// FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies and FR-MCP-189 ac-ExpiredLeaseFenced.
/// Keep host control scopes independent and apply the existing fence only to explicitly bound project contexts.</remarks>
public sealed record FederationProjectRequest(FederationProjectRoute Route, FederationBranchEditToken? Token, string? Actor)
{
    /// <summary>Tracks the authenticated route across asynchronous domain calls in the current invocation.</summary>
    private static readonly AsyncLocal<Invocation?> s_invocation = new();

    /// <summary>Gets the active verified binding, if the transport authorized an enrolled request.</summary>
    public static FederationProjectRequest? Current => s_invocation.Value?.Request;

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
