using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Reads versioned branch history without changing the selected working set.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
internal sealed class FederationBranchHistoryReader(FederationLocalHistoryService history)
{
    /// <summary>Reads the safe diff between two allowed revisions in the authorized branch.</summary>
    internal async Task<FederationBranchDiffSnapshot> DiffAsync(
        FederationProjectRoute route, string from, string to, CancellationToken cancellationToken) =>
        new(1, route.ProjectId, route.Branch,
            await history.DiffAsync(route, from, to, cancellationToken).ConfigureAwait(false));

    /// <summary>Reads a limited page of sanitized history from the authorized branch.</summary>
    internal async Task<FederationBranchHistorySnapshot> HistoryAsync(
        FederationProjectRoute route, int count, CancellationToken cancellationToken) =>
        new(1, route.ProjectId, route.Branch,
            await history.HistoryAsync(route, count, cancellationToken).ConfigureAwait(false));

    /// <summary>Inspects and reports the precise working set required for explicit commit review.</summary>
    internal async Task<FederationBranchPreviewSnapshot> PreviewAsync(
        FederationProjectRoute route, CancellationToken cancellationToken)
    {
        var preview = await history.PreviewAsync(route, cancellationToken).ConfigureAwait(false);
        return new(1, route.ProjectId, route.Branch, preview.Head, preview.WorkingSet, preview.Changes);
    }
}

/// <summary>Versioned wire projection of the selected branch's diff.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-231.</remarks>
internal sealed record FederationBranchDiffSnapshot(
    int ContractVersion, Guid ProjectId, string Branch, IReadOnlyList<FederationHistoryChange> Changes);

/// <summary>Versioned wire projection of the selected branch's sanitized native history.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-231.</remarks>
internal sealed record FederationBranchHistorySnapshot(
    int ContractVersion, Guid ProjectId, string Branch, IReadOnlyList<FederationHistoryEntry> Commits);

/// <summary>Versioned wire projection of the exact branch head and working-set changes reviewed before a commit.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-231.</remarks>
internal sealed record FederationBranchPreviewSnapshot(
    int ContractVersion, Guid ProjectId, string Branch, string Head, string WorkingSet,
    IReadOnlyList<FederationHistoryChange> Changes);
