using System.Collections.Concurrent;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Retains independent branch choices for authorized editing sessions.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177, TR-MCP-FEDERATION-004 and TEST-MCP-225.
/// Session routing and lease admission use distinct checks. Domain writes revalidate the current fence.</remarks>
public sealed class FederationBranchSelection
{
    private readonly ConcurrentDictionary<SelectionScope, string> _selections = new();

    /// <summary>Adopts a verified branch after the caller authenticates the session subject and validates its fence.</summary>
    internal void Record(FederationProjectRoute route, string subject, string session) =>
        _selections[new(route.ProjectId, route.NodeId, subject, session)] = route.Branch;

    /// <summary>Resolves one session's selection while leaving the configured route independent of it.</summary>
    public FederationProjectRoute Resolve(FederationProjectRoute route, string? subject, string? session)
    {
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(session) ||
            !_selections.TryGetValue(new(route.ProjectId, route.NodeId, subject, session), out var selected))
            return route;

        return route.ForBranch(selected);
    }

    private readonly record struct SelectionScope(Guid ProjectId, string NodeId, string Subject, string Session);
}