using Microsoft.Extensions.Options;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Reads one authorized branch's local, published, review and wait state for each transport.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007/010 and TEST-MCP-228/231.
/// FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237: surface the active editor's subject.</remarks>
internal sealed class FederationBranchStatusReader(
    FederationLocalHistoryService history, FederationReviewControlStore reviews, FederationBranchEditLeaseStore editLeases, TimeProvider clock,
    IOptions<FederationOptions> options, FederationBranchLifecycleService branches, FederationAuditLedger auditLedger,
    FederationNodePollingWorker? worker = null)
{
    /// <summary>Produces status from the exact authenticated route without changing the working set.</summary>
    internal async Task<FederationBranchStatusSnapshot> ReadAsync(
        FederationProjectRoute route, CancellationToken cancellationToken)
    {
        var state = await history.StatusWithPublicationAsync(route, cancellationToken).ConfigureAwait(false);
        var open = await reviews.ReadOpenAgesAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        var waiting = await reviews.ReadWaitingAgeAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        var requiredSchema = await reviews.ReadRequiredSchemaAsync(route.Scope, state.Local.Head,
            state.Published?.Head, state.Published?.HubEpoch, cancellationToken).ConfigureAwait(false);
        var lease = await editLeases.ReadAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        // 2026-12-17: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004 and TEST-MCP-232. Audit delivery is project-origin scoped.
        var audit = await auditLedger.ReadDeliveryStatusAsync(route.ProjectId, route.NodeId, cancellationToken)
            .ConfigureAwait(false);

        var published = state.Published;
        var control = worker?.ReadControlStatus(route.Scope, published?.HubEpoch);
        var observed = clock.GetUtcNow();
        var stale = IsStale(published?.ObservedUtc, observed);
        var activeLease = lease is not null && lease.ExpiresUtc > observed ? lease : null;

        return new FederationBranchStatusSnapshot(1, route.ProjectId, route.Branch,
            state.Local.Head, state.Local.WorkingSet, state.Local.Dirty,
            published?.Head, published?.HubEpoch, published?.ObservedUtc, stale,
            waiting?.AgeSeconds, waiting?.Severity,
            waiting is null ? requiredSchema?.Target : published?.Head, requiredSchema?.Version, requiredSchema?.Commit,
            open.Count, open.Count == 0 ? null : open[0].AgeSeconds,
            open.Select(review => new FederationStatusReview(review.Id, review.Severity, review.AgeSeconds)).ToArray(),
            activeLease is not null, activeLease?.OwnerSubjectId, activeLease?.ExpiresUtc, audit.Pending,
            state.Divergence?.Ahead, state.Divergence?.Behind, control?.Connectivity, control?.WorkerEpoch,
            state.PublicationState, state.ReceivedData ? "data_received" : null,
            state.ReceivedData ? state.Local.Head : null, state.ReceivedData ? 0 : null);
    }
    /// <summary>Lists retained branch observations with the same freshness calculation as branch status.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-StaleBranchReportedNotDeleted and ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    internal async Task<FederationBranchListSnapshot> ListAsync(FederationProjectRoute route, CancellationToken cancellationToken)
    {
        var listed = await branches.ListAsync(route, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var items = listed.Select(branch => new FederationListedBranchSnapshot(branch.Name, branch.Head, branch.Dirty,
            branch.PublishedHead, branch.ObservedUtc, IsStale(branch.ObservedUtc, now))).ToArray();
        return new FederationBranchListSnapshot(1, route.ProjectId, items);
    }

    /// <summary>Computes freshness from a retained observation without updating it.</summary>
    private bool IsStale(DateTimeOffset? observedUtc, DateTimeOffset now) =>
        observedUtc is { } timestamp && now - timestamp > TimeSpan.FromSeconds(options.Value.BranchStaleAfterSeconds);
}

/// <summary>Returns the same branch status fields through REST and MCP.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010 and TEST-MCP-231.
/// 2026-12-17: includes verified divergence and, for FR-MCP-188 ac-PluginEffectBoundary and TEST-MCP-236,
/// identifies application of the exact received head separately from external commands.</remarks>
internal sealed record FederationBranchStatusSnapshot(
    int ContractVersion, Guid ProjectId, string Branch, string LocalHead, string WorkingSet, bool Dirty,
    string? PublishedHead, Guid? HubEpoch, DateTimeOffset? ObservedUtc, bool Stale,
    int? WaitingLocalWorkAgeSeconds, string? WaitingLocalWorkSeverity, string? IncomingTarget,
    string? RequiredSchemaVersion, string? RequiredSchemaCommit, int ReviewCount, int? OldestReviewAgeSeconds,
    IReadOnlyList<FederationStatusReview> Reviews, bool EditingLeaseActive, string? EditingOwnerSubjectId,
    DateTimeOffset? EditingLeaseExpiresUtc, int AuditPendingCount, int? Ahead, int? Behind,
    string? Connectivity, long? WorkerEpoch, string? PublicationState,
    string? SyncOutcome, string? DataReceivedHead, int? ExternalOperationsExecuted);

/// <summary>Identifies a pending review and its server-reported waiting age.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed record FederationStatusReview(Guid ReviewId, string Severity, int AgeSeconds);

/// <summary>Returns retained branch observations for one authorized project through REST and MCP.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-StaleBranchReportedNotDeleted and ac-EveryPluginUsesSameContract, TEST-MCP-231.</remarks>
internal sealed record FederationBranchListSnapshot(int ContractVersion, Guid ProjectId, IReadOnlyList<FederationListedBranchSnapshot> Items);

/// <summary>Describes a local branch and the last observed published state.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-StaleBranchReportedNotDeleted and TEST-MCP-231.</remarks>
internal sealed record FederationListedBranchSnapshot(
    string Name, string Head, bool Dirty, string? PublishedHead, DateTimeOffset? ObservedUtc, bool Stale);
