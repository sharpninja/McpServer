using System.Security.Cryptography;
using System.Text.Json;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Identifies one branch-owned commit eligible for guarded delivery.</summary>
/// <remarks>2026-12-08: FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart, TR-MCP-FEDERATION-002 and TEST-MCP-223.</remarks>
public sealed record FederationPublicationIntent(FederationBranchScope Scope, string Head, Guid RequestId, string Actor)
{
    /// <summary>Identifies the fence under which the signed-in owner explicitly admitted this exact first share.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. An ordinary commit does not set this.</remarks>
    internal long? FirstShareFence { get; init; }

    /// <summary>Indicates that this intent came from a validated, authored integration commit.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, TEST-MCP-226. Derived from native history at recovery time.</remarks>
    internal bool IncomingIntegration { get; init; }

    /// <summary>Identifies the current authenticated epoch for a previously accepted recovery candidate.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
    internal Guid? RecoveryEpoch { get; init; }

    /// <summary>Identifies the exact restored public head used for the native ancestry proof.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
    internal string? RecoveryExpectedHead { get; init; }

    /// <summary>Derives the immutable request for one node's recovered head and current restored target.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
    /// Both peers calculate the same identifier over the exact project, node, branch, epoch and native heads.</remarks>
    internal static Guid CreateRecoveryRequestId(FederationBranchScope scope, Guid hubEpoch, string restoredHead, string candidate)
    {
        var request = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope,
            hubEpoch,
            restoredHead,
            candidate,
        }));
        return new Guid(request.AsSpan(0, 16));
    }
}

/// <summary>Identifies a durable acknowledgement issued for the exact delivered commit.</summary>
/// <remarks>2026-12-08: FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart and TEST-MCP-223.</remarks>
public sealed record FederationPublicationReceipt(FederationBranchScope Scope, string Head, Guid RequestId, string ReceiptId);

/// <summary>Delivers one intent to a peer that retains replay-safe acknowledgements by request identifier.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-003, TEST-MCP-223. Phase 5 binds the authenticated publication transport.</remarks>
public interface IFederationPublicationTransport
{
    /// <summary>Gets whether publication can currently use this transport.</summary>
    bool IsAvailable { get; }

    /// <summary>Returns a durable receipt only after observing the intended history at the receiver.</summary>
    Task<FederationPublicationReceipt> PublishAsync(FederationPublicationIntent intent, CancellationToken cancellationToken);
}

/// <summary>Repairs local publication intents and reconciles durable delivery acknowledgements.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-003, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart,
/// TR-MCP-FEDERATION-002 and TEST-MCP-223. The network path never holds a local branch gate.</remarks>
public sealed class FederationPublicationRecovery(
    FederationLocalHistoryService history, FederationCommitIntentStore store, FederationBranchEditLeaseStore leases)
{
    /// <summary>Reconciles authored native history even while disconnected and delivers only pending work.</summary>
    public async Task DispatchAsync(
        FederationProjectRoute route, IFederationPublicationTransport transport, CancellationToken cancellationToken)
    {
        var pending = await history.RecoverPublicationIntentsAsync(route, cancellationToken).ConfigureAwait(false);
        foreach (var intent in pending)
        {
            if (!transport.IsAvailable)
                break;

            await DeliverAsync(intent, transport, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Delivers one exact durable intent and appends its independently verified response under the usual branch gate.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit;
    /// TR-MCP-FEDERATION-008/014; TEST-MCP-229/235. The migration path delivers its own reviewed main only.</remarks>
    internal async Task<FederationPublicationReceipt> DeliverAsync(FederationPublicationIntent intent,
        IFederationPublicationTransport transport, CancellationToken cancellationToken)
    {
        var receipt = await transport.PublishAsync(intent, cancellationToken).ConfigureAwait(false);
        await AcknowledgeAsync(intent, receipt, cancellationToken).ConfigureAwait(false);
        return receipt;
    }

    /// <summary>Records exact publication proof from the worker or an authenticated status lookup.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.
    /// The local gate serializes receipt repair with worker acknowledgment.</remarks>
    internal async Task AcknowledgeAsync(FederationPublicationIntent intent, FederationPublicationReceipt receipt,
        CancellationToken cancellationToken)
    {
        if (receipt.Scope != intent.Scope || receipt.Head != intent.Head || receipt.RequestId != intent.RequestId ||
            string.IsNullOrWhiteSpace(receipt.ReceiptId) || receipt.ReceiptId.Length > 256)
            throw new FederationHistoryException("request_id_conflict");

        await using var gate = await leases.EnterAsync(intent.Scope, cancellationToken).ConfigureAwait(false);
        await store.AcknowledgeAsync(intent, receipt, cancellationToken).ConfigureAwait(false);
    }
}