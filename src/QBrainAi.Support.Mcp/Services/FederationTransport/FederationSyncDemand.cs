using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Submits one explicit branch synchronization demand and reports its exact durable receipt.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
/// and FR-MCP-183 ac-EveryPluginUsesSameContract. TEST-MCP-227/229/231.</remarks>
internal sealed class FederationSyncDemand(
    FederationNodeControlClient control, FederationNodePollCadence cadence, FederationReviewControlStore reviews)
{
    /// <summary>Reuses the authenticated node demand and surfaces an incompatibility only for its original generation.</summary>
    internal async Task<FederationSyncDemandReceipt> RequestAsync(FederationProjectRoute route, Guid requestId,
        CancellationToken cancellationToken)
    {
        var receipt = await control.RequestSyncAsync(route, requestId, cancellationToken).ConfigureAwait(false);
        if (receipt.ObservedGeneration is { } generation)
        {
            var refusal = await reviews.ReadIncompatibleSyncAsync(route.Scope, receipt.HubEpoch, generation, cancellationToken)
                .ConfigureAwait(false);
            if (refusal is not null)
                throw new FederationSyncSchemaRefusalException(new FederationSyncSchemaDetails(receipt.ReceiptId,
                    receipt.HubEpoch, generation, refusal.Target, refusal.Release?.Version, refusal.Release?.Commit));
        }

        cadence.Wake();
        return new FederationSyncDemandReceipt(1, route.ProjectId, route.Branch, receipt.RequestId, receipt.ReceiptId,
            receipt.HubEpoch, receipt.ObservedGeneration);
    }
}

/// <summary>Identifies the durable desired work without asserting it has been applied.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest and TEST-MCP-227.</remarks>
internal sealed record FederationSyncDemandReceipt(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId,
    Guid ReceiptId, Guid HubEpoch, long? DesiredGeneration);

/// <summary>Carries the durable demand identity and the exact schema refusal observed for its generation.</summary>
/// <remarks>2026-12-16: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
internal sealed record FederationSyncSchemaDetails(Guid ReceiptId, Guid HubEpoch, long DesiredGeneration,
    string IncomingTarget, string? RequiredSchemaVersion, string? RequiredSchemaCommit);

/// <summary>Identifies an incompatible schema for a replayed demand and preserves its structured diagnostic.</summary>
/// <remarks>2026-12-16: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
internal sealed class FederationSyncSchemaRefusalException(FederationSyncSchemaDetails details) : InvalidOperationException("incompatible_schema")
{
    /// <summary>Gets the exact receipt and requested target carried in the public refusal.</summary>
    internal FederationSyncSchemaDetails Details { get; } = details;
}