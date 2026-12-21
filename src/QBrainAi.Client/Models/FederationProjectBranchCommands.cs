using System;
using System.Text.Json.Serialization;

namespace QBrainAi.Client.Models;

/// <summary>Retains one visible project and branch selection and its last explicitly issued fence.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-ReconnectRevalidatesContext,
/// TR-MCP-FEDERATION-010 and TEST-MCP-231. Keeping this value does not grant write authority.</remarks>
/// <param name="ProjectId">Immutable project identifier.</param>
/// <param name="Branch">Exact branch name.</param>
/// <param name="SessionId">Authenticated editing session identifier.</param>
/// <param name="LeaseFence">Fence returned by the server's edit lease service.</param>
public sealed record FederationBranchSession(Guid ProjectId, string Branch, string SessionId, long LeaseFence);

/// <summary>Returns the server's current lease for the authenticated editing session.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership and FR-MCP-183 ac-ReconnectRevalidatesContext,
/// TR-MCP-FEDERATION-010/016 and TEST-MCP-231/237.</remarks>
/// <param name="ContractVersion">Federation contract version.</param>
/// <param name="ProjectId">Immutable project identifier.</param>
/// <param name="Branch">Exact branch for this lease.</param>
/// <param name="RequestId">The correlated request identifier.</param>
/// <param name="SessionId">The authenticated editor's requested session.</param>
/// <param name="LeaseFence">The exact fence issued by the owning server.</param>
/// <param name="ExpiresUtc">The server's expiry for the lease.</param>
/// <param name="WorkingSetFingerprint">The branch fingerprint captured at issuance.</param>
public sealed record FederationBranchLeaseReceipt(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId,
    string SessionId, long LeaseFence, DateTimeOffset ExpiresUtc, string WorkingSetFingerprint)
{
    /// <summary>Retains the exact context for a subsequent selection or commit request.</summary>
    /// <returns>The session and fence that the server will revalidate on use.</returns>
    public FederationBranchSession ToBranchSession() => new(ProjectId, Branch, SessionId, LeaseFence);
}

/// <summary>Requests ordinary branch editing without asking for takeover.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
/// <param name="RequestId">The caller's correlation identifier for the request.</param>
/// <param name="SessionId">The editing session associated with the authenticated subject.</param>
public sealed record FederationBranchLeaseBody(
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("sessionId")] string SessionId);

/// <summary>Correlates release of the edit token supplied in the same authenticated request.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
/// <param name="RequestId">Stable identifier for retries of this release.</param>
public sealed record FederationBranchLeaseReleaseBody([property: JsonPropertyName("requestId")] Guid RequestId);

/// <summary>Confirms which fence the server released and when the durable release occurred.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
public sealed record FederationBranchLeaseReleaseReceipt(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId,
    string SessionId, long ReleasedFence, DateTimeOffset ReleasedUtc);

/// <summary>Captures the precise branch state an authorized editor can review for takeover.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
/// <param name="ContractVersion">Federation contract version.</param>
/// <param name="ProjectId">Immutable project identifier.</param>
/// <param name="Branch">Exact branch observed by the server.</param>
/// <param name="ExpectedFence">Incumbent fence when the preview was read.</param>
/// <param name="ExpectedHead">Native branch head observed for review.</param>
/// <param name="ExpectedWorkingSet">Native working root observed for review.</param>
/// <param name="ExpectedStagedRoot">Native staged root observed for review.</param>
public sealed record FederationBranchTakeoverPreview(int ContractVersion, Guid ProjectId, string Branch, long ExpectedFence,
    string ExpectedHead, string ExpectedWorkingSet, string ExpectedStagedRoot);

/// <summary>Submits an explicit takeover using the same fence and roots as the approved preview.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
public sealed record FederationBranchTakeoverBody(
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("expectedFence")] long ExpectedFence,
    [property: JsonPropertyName("expectedHead")] string ExpectedHead,
    [property: JsonPropertyName("expectedWorkingSet")] string ExpectedWorkingSet,
    [property: JsonPropertyName("expectedStagedRoot")] string ExpectedStagedRoot);

/// <summary>Returns the exact branch and head selected by a validated session.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-ReconnectRevalidatesContext,
/// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="ContractVersion">Federation contract version.</param>
/// <param name="ProjectId">Immutable project identifier.</param>
/// <param name="Branch">Validated branch name.</param>
/// <param name="SessionId">Validated editing session.</param>
/// <param name="Head">Observed branch head.</param>
public sealed record FederationBranchSelectionResult(int ContractVersion, Guid ProjectId, string Branch, string SessionId, string Head);

/// <summary>Represents the input reviewed for an explicit local history commit.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-OldServerReportsUnsupportedCapability and
/// ac-ReconnectRevalidatesContext, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="RequestId">Stable idempotency identifier of the commit.</param>
/// <param name="ExpectedHead">Reviewed native head.</param>
/// <param name="ExpectedWorkingSet">Reviewed working-set fingerprint.</param>
/// <param name="Author">Author shown on the commit.</param>
/// <param name="Message">Explicit commit message.</param>
public sealed record FederationBranchCommit(Guid RequestId, string ExpectedHead, string ExpectedWorkingSet, string Author, string Message);

/// <summary>Identifies the explicit commit and its publication state.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="ContractVersion">Federation contract version.</param>
/// <param name="ProjectId">Immutable project identifier.</param>
/// <param name="Branch">Exact committed branch.</param>
/// <param name="CommitHash">Native local history commit.</param>
/// <param name="PublicationState">Server-reported publication state.</param>
public sealed record FederationBranchCommitResult(int ContractVersion, Guid ProjectId, string Branch, string CommitHash, string PublicationState);

/// <summary>Sends the exact committed head for first-share admission.</summary>
/// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
/// <param name="ExpectedHead">The immutable authored commit to admit.</param>
public sealed record FederationFirstShareBody([property: JsonPropertyName("expectedHead")] string ExpectedHead);

/// <summary>Identifies the exact authored request that the local server admitted for worker delivery.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
public sealed record FederationFirstShareAdmission(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId, string ExpectedHead);

/// <summary>Sends the last known fence to the existing server branch-selection route for validation.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-ReconnectRevalidatesContext, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="RequestId">Identifier of the selection request.</param>
/// <param name="SessionId">Authenticated editing session identifier.</param>
/// <param name="Branch">Exact selected branch.</param>
/// <param name="LeaseFence">Previously issued edit lease fence.</param>
public sealed record FederationBranchSelectBody(
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("branch")] string Branch,
    [property: JsonPropertyName("leaseFence")] long LeaseFence);

/// <summary>Copies the reviewed commit inputs and the validated lease fence to the wire contract.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-ReconnectRevalidatesContext, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="RequestId">Stable idempotency identifier of the commit.</param>
/// <param name="ExpectedHead">Reviewed native head.</param>
/// <param name="ExpectedWorkingSet">Reviewed working-set fingerprint.</param>
/// <param name="LeaseFence">Validated edit lease fence.</param>
/// <param name="Author">Author shown on the commit.</param>
/// <param name="Message">Explicit commit message.</param>
public sealed record FederationBranchCommitBody(
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("expectedHead")] string ExpectedHead,
    [property: JsonPropertyName("expectedWorkingSet")] string ExpectedWorkingSet,
    [property: JsonPropertyName("leaseFence")] long LeaseFence,
    [property: JsonPropertyName("author")] string Author,
    [property: JsonPropertyName("message")] string Message);

/// <summary>Lists the local and published observations for an authorized project.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-StaleBranchReportedNotDeleted, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
public sealed record FederationBranchList(int ContractVersion, Guid ProjectId, IReadOnlyList<FederationBranchListItem> Items);

/// <summary>Retains a branch and its published observation even when that observation has become stale.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-StaleBranchReportedNotDeleted, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
public sealed record FederationBranchListItem(string Name, string Head, bool Dirty, string? PublishedHead,
    DateTimeOffset? ObservedUtc, bool Stale);

/// <summary>Creates a local branch from an explicitly reviewed source revision.</summary>
/// <remarks>2026-12-16: FR-MCP-177 and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-225 and TEST-MCP-231.</remarks>
public sealed record FederationBranchCreate(
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("sourceBranch")] string SourceBranch,
    [property: JsonPropertyName("expectedHead")] string ExpectedHead,
    [property: JsonPropertyName("branch")] string Branch);

/// <summary>Reports the local revision of a newly created branch.</summary>
/// <remarks>2026-12-16: FR-MCP-177 and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-225 and TEST-MCP-231.</remarks>
public sealed record FederationBranchCreationResult(int ContractVersion, Guid ProjectId, string Branch, string Head);

/// <summary>Carries both reviewed heads for an explicit merge into the selected target session.</summary>
/// <remarks>2026-12-16: FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-004/010 and TEST-MCP-225/231.</remarks>
public sealed record FederationBranchMerge(Guid RequestId, string SourceBranch, string ExpectedSourceHead,
    string ExpectedTargetHead, string Message);

/// <summary>Sends the reviewed branch identities and target fence to the merge endpoint.</summary>
/// <remarks>2026-12-16: FR-MCP-177 ac-BranchMergeRequiresExpectedHeads, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
public sealed record FederationBranchMergeBody(
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("sourceBranch")] string SourceBranch,
    [property: JsonPropertyName("targetBranch")] string TargetBranch,
    [property: JsonPropertyName("expectedSourceHead")] string ExpectedSourceHead,
    [property: JsonPropertyName("expectedTargetHead")] string ExpectedTargetHead,
    [property: JsonPropertyName("leaseFence")] long LeaseFence,
    [property: JsonPropertyName("message")] string Message);

/// <summary>Identifies one request to schedule branch synchronization across retries.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest and TEST-MCP-227.</remarks>
public sealed record FederationBranchSyncBody([property: JsonPropertyName("requestId")] Guid RequestId);

/// <summary>Identifies the hub demand receipt and requested generation for a branch.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest and FR-MCP-183 ac-EveryPluginUsesSameContract.
/// This receipt acknowledges scheduling. Applied state is observed separately.</remarks>
public sealed record FederationBranchSyncReceipt(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId,
    Guid ReceiptId, Guid HubEpoch, long? DesiredGeneration);

/// <summary>Identifies an authored candidate and the receipt proving its current-epoch publication, when available.</summary>
/// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-229/231.
/// The published head is the historical result of this operation. The branch may have advanced.</remarks>
public sealed record FederationAuthoredPublicationStatus(int ContractVersion, Guid ProjectId, string NodeId, string Branch,
    Guid RequestId, string CandidateHead, Guid HubEpoch, string Outcome, string? PublishedHead, long? PublishedGeneration,
    Guid? ReceiptId, string? CancellationOutcome = null, Guid? CancellationReceiptId = null);
