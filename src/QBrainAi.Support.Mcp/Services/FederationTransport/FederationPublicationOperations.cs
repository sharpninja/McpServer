using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Resolves operation state from native authored history and the hub's exact durable receipt.</summary>
/// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-008/010 and TEST-MCP-229/231.</remarks>
internal sealed class FederationPublicationOperations(FederationLocalHistoryService history, FederationNodeControlClient control,
    FederationPublicationRecovery recovery, FederationNodePollCadence cadence, FederationCommitIntentStore intents,
    FederationBranchEditLeaseStore gates)
{
    /// <summary>Reports whether publication of the exact commit is confirmed in the current hub epoch.</summary>
    internal async Task<FederationPublicationOperationStatus> ReadAsync(FederationProjectRoute route, Guid requestId,
        CancellationToken cancellationToken)
    {
        var (intent, status) = await LookupAsync(route, requestId, cancellationToken).ConfigureAwait(false);
        return await ProjectAsync(intent, status, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reconciles a lost receipt or wakes the normal node worker for unsettled authored history.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.
    /// Reconciliation uses the returned identity verbatim and introduces no new publication request.</remarks>
    internal async Task<FederationPublicationOperationStatus> ResumeAsync(FederationProjectRoute route, Guid requestId,
        CancellationToken cancellationToken)
    {
        var (intent, status) = await LookupAsync(route, requestId, cancellationToken).ConfigureAwait(false);
        if (status.Receipt is { } receipt)
        {
            await recovery.AcknowledgeAsync(intent, new(intent.Scope, intent.Head, intent.RequestId, receipt.ReceiptId.ToString("D")),
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            cadence.Wake();
        }

        return await ProjectAsync(intent, status, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cancels local delivery still pending for a publication independently confirmed by the hub.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.
    /// A missing receipt leaves the operation unconfirmed. Only acknowledged history is safe to retire from replay.</remarks>
    internal async Task<FederationPublicationOperationStatus> CancelRemainingAsync(FederationProjectRoute route,
        Guid requestId, string actor, CancellationToken cancellationToken)
    {
        var (intent, status) = await LookupAsync(route, requestId, cancellationToken).ConfigureAwait(false);
        if (status.Receipt is not { } receipt)
            throw new FederationHistoryException("publication_unconfirmed");

        await using var gate = await gates.EnterAsync(intent.Scope, cancellationToken).ConfigureAwait(false);
        var cancellation = await intents.CancelRemainingAsync(intent, receipt, actor, cancellationToken).ConfigureAwait(false);
        return Project(status, cancellation);
    }

    /// <summary>Resolves the exact local intent and its authenticated hub evidence.</summary>
    private async Task<(FederationPublicationIntent, FederationPublicationLookupResult)> LookupAsync(FederationProjectRoute route,
        Guid requestId, CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty)
            throw new FederationHistoryException("invalid_request");
        var intent = await history.ReadPublicationIntentAsync(route, requestId, cancellationToken).ConfigureAwait(false);
        var status = await control.LookupPublicationAsync(route, intent, cancellationToken).ConfigureAwait(false);
        return (intent, status);
    }

    /// <summary>Pairs confirmed publication evidence with its independently persisted cancellation.</summary>
    private async Task<FederationPublicationOperationStatus> ProjectAsync(FederationPublicationIntent intent,
        FederationPublicationLookupResult status, CancellationToken cancellationToken)
    {
        var cancellation = status.Receipt is { } receipt
            ? await intents.ReadCancellationAsync(intent, receipt, cancellationToken).ConfigureAwait(false)
            : null;
        return Project(status, cancellation);
    }

    /// <summary>Projects current-epoch publication evidence with its complete operation identity.</summary>
    private static FederationPublicationOperationStatus Project(FederationPublicationLookupResult status,
        FederationPublicationCancellation? cancellation)
    {
        var receipt = status.Receipt;
        return new(1, status.ProjectId, status.NodeId, status.Branch, status.RequestId, status.CandidateHead,
            status.HubEpoch, receipt is null ? "unconfirmed" : "published", receipt?.PublishedHead,
            receipt?.PublishedGeneration, receipt?.ReceiptId, cancellation?.Outcome, cancellation?.ReceiptId);
    }
}

/// <summary>Reports the requested commit and the result proved by the current hub epoch's receipt.</summary>
/// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.
/// PublishedHead is the result of this operation. The branch may have advanced since that result.</remarks>
internal sealed record FederationPublicationOperationStatus(int ContractVersion, Guid ProjectId, string NodeId, string Branch,
    Guid RequestId, string CandidateHead, Guid HubEpoch, string Outcome, string? PublishedHead, long? PublishedGeneration,
    Guid? ReceiptId, string? CancellationOutcome, Guid? CancellationReceiptId);