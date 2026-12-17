using System;
using System.Collections.Generic;

namespace QBrainAi.Client.Models;

/// <summary>Reports a versioned project branch's working state, published observation and pending review activity.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-OldServerReportsUnsupportedCapability and
/// ac-ReconnectRevalidatesContext, TR-MCP-FEDERATION-010 and TEST-MCP-231.
/// This response identifies the branch. Write authority comes from the corresponding edit lease.</remarks>
public sealed class FederationProjectBranchStatus
{
    /// <summary>Gets the federation workflow contract version advertised by the server.</summary>
    public int ContractVersion { get; init; }

    /// <summary>Gets the immutable project identifier.</summary>
    public Guid ProjectId { get; init; }

    /// <summary>Gets the exact branch name.</summary>
    public string Branch { get; init; } = string.Empty;

    /// <summary>Gets the current local history head.</summary>
    public string LocalHead { get; init; } = string.Empty;

    /// <summary>Gets the working-set fingerprint.</summary>
    public string WorkingSet { get; init; } = string.Empty;

    /// <summary>Gets whether the working set has uncommitted changes.</summary>
    public bool Dirty { get; init; }

    /// <summary>Gets whether a live editing lease occupies this branch, when advertised by the server.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    public bool? EditingLeaseActive { get; init; }

    /// <summary>Gets the authenticated editing subject when the active lease has a recorded subject.</summary>
    public string? EditingOwnerSubjectId { get; init; }

    /// <summary>Gets the active editing lease's expiry as observed by the owning server.</summary>
    public DateTimeOffset? EditingLeaseExpiresUtc { get; init; }

    /// <summary>Gets the last observed published head, when available.</summary>
    public string? PublishedHead { get; init; }

    /// <summary>Gets the number of commits reachable only from the local head, when both histories can be compared.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    public int? Ahead { get; init; }

    /// <summary>Gets the number of commits reachable only from the retained public head, when both histories can be compared.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    public int? Behind { get; init; }

    /// <summary>Gets whether retained evidence shows the head as published or committed locally.</summary>
    /// <remarks>2026-12-17: FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-223/231.</remarks>
    public string? PublicationState { get; init; }

    /// <summary>Gets the incoming data outcome when supported and proven by the server.</summary>
    /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.</remarks>
    public string? SyncOutcome { get; init; }

    /// <summary>Gets the exact native head for the data received outcome.</summary>
    public string? DataReceivedHead { get; init; }

    /// <summary>Gets the external operations executed by the incoming data application, when reported.</summary>
    public int? ExternalOperationsExecuted { get; init; }

    /// <summary>Gets the hub epoch associated with the published observation.</summary>
    public Guid? HubEpoch { get; init; }

    /// <summary>Gets the last authenticated hub control poll outcome, when a node worker has attempted a poll.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    public string? Connectivity { get; init; }

    /// <summary>Gets this worker's validated branch claim epoch when it matches the observed hub epoch.</summary>
    /// <remarks>2026-12-17: FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess, TR-MCP-FEDERATION-008/010 and TEST-MCP-229/231.</remarks>
    public long? WorkerEpoch { get; init; }

    /// <summary>Gets when the published head was observed.</summary>
    public DateTimeOffset? ObservedUtc { get; init; }

    /// <summary>Gets whether the published observation is stale.</summary>
    public bool Stale { get; init; }

    /// <summary>Gets the server-reported age of work waiting on a local draft.</summary>
    public int? WaitingLocalWorkAgeSeconds { get; init; }

    /// <summary>Gets the server-reported severity of a stable wait.</summary>
    public string? WaitingLocalWorkSeverity { get; init; }

    /// <summary>Gets the pending incoming head, when available.</summary>
    public string? IncomingTarget { get; init; }

    /// <summary>Gets the required schema release when the incoming head is blocked on an upgrade.</summary>
    public string? RequiredSchemaVersion { get; init; }

    /// <summary>Gets the pinned schema commit for that release.</summary>
    public string? RequiredSchemaCommit { get; init; }

    /// <summary>Gets how many unresolved reviews are open for this branch.</summary>
    public int ReviewCount { get; init; }

    /// <summary>Gets the pending audit deliveries for the local project origin, when reported by the server.</summary>
    /// <remarks>2026-12-17: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004, TR-MCP-FEDERATION-010 and TEST-MCP-231/232.</remarks>
    public int? AuditPendingCount { get; init; }

    /// <summary>Gets the server-reported age of the oldest open review.</summary>
    public int? OldestReviewAgeSeconds { get; init; }

    /// <summary>Gets the live review references and their server-reported ages.</summary>
    public IReadOnlyList<FederationBranchReviewStatus> Reviews { get; init; } = [];
}

/// <summary>Identifies one unresolved branch review and its server-reported age and severity.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="ReviewId">Stable review identifier.</param>
/// <param name="Severity">Server-reported review severity, when elevated.</param>
/// <param name="AgeSeconds">Age in seconds at the server observation.</param>
public sealed record FederationBranchReviewStatus(Guid ReviewId, string? Severity, int AgeSeconds);
