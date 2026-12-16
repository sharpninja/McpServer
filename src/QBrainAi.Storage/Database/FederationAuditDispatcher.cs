using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Transport boundary for independent, durable delivery to the hub audit ledger.</summary>
/// <remarks>2026-12-06: FR-MCP-184 ac-AuditReachesHub; TR-MCP-AUDIT-004; TEST-MCP-232.
/// Phase 2 binds a controlled link to real ledger writes. Phase 5 supplies the authenticated endpoint.</remarks>
public interface IFederationAuditTransport
{
    /// <summary>Whether delivery is currently possible on the configured link.</summary>
    bool IsAvailable { get; }

    /// <summary>Delivers an immutable event and returns the receiving ledger's durable acknowledgement.</summary>
    Task<FederationAuditReceipt> DeliverAsync(FederationAuditRecord record, CancellationToken cancellationToken);
}

/// <summary>Identifies a permanent audit record by its immutable id and payload hash.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.</remarks>
internal sealed record FederationAuditRecordKey(Guid RecordId, string PayloadHash)
{
    /// <summary>Limits the number of identities exchanged per recovery request.</summary>
    internal const int MaxBatchSize = 128;

    /// <summary>Creates the inventory key from an immutable ledger record.</summary>
    internal static FederationAuditRecordKey FromRecord(FederationAuditRecord record) =>
        new(record.RecordId, record.PayloadHash);
}

/// <summary>Dispatches permanent origin events independently of Dolt commits.</summary>
/// <remarks>2026-12-06: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004,
/// TR-MCP-FEDERATION-011, TEST-MCP-232. A missing receipt leaves the same record available for retry.</remarks>
public sealed class FederationAuditDispatcher(
    FederationAuditLedger ledger, IServiceScopeFactory scopes, FederationProjectWriteJournal journal)
{
    /// <summary>Reconciles all locally authored records against the verified hub inventory and resends only missing records.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.
    /// Retain old acknowledgements, require exact requested identities, and reuse the ordinary receiver and receipt validation.</remarks>
    internal async Task ReconcileRestoredLedgerAsync(FederationProjectRoute route, IFederationAuditTransport transport,
        Func<IReadOnlyList<FederationAuditRecordKey>, CancellationToken, Task<IReadOnlyList<FederationAuditRecordKey>>> requestMissing,
        CancellationToken cancellationToken)
    {
        if (!transport.IsAvailable)
            throw new FederationHistoryException("remote_unavailable");

        var records = await ledger.ReadOutboxAsync(route.ProjectId, route.NodeId, cancellationToken, includeAcknowledged: true)
            .ConfigureAwait(false);
        foreach (var batch in records.Chunk(FederationAuditRecordKey.MaxBatchSize))
        {
            var offered = batch.ToDictionary(FederationAuditRecordKey.FromRecord);
            var missing = await requestMissing(offered.Keys.ToArray(), cancellationToken).ConfigureAwait(false);
            var selected = missing.ToHashSet();
            if (selected.Count != missing.Count || selected.Any(key => !offered.ContainsKey(key)))
                throw new FederationHistoryException("remote_unavailable");

            // 2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.
            // The authenticated inventory proves a matching durable receipt for every offered key it did not request.
            foreach (var record in batch)
            {
                var receipt = selected.Contains(FederationAuditRecordKey.FromRecord(record))
                    ? await transport.DeliverAsync(record, cancellationToken).ConfigureAwait(false)
                    : new FederationAuditReceipt(record.OriginNodeId, record.RecordId, record.PayloadHash);
                await ledger.AcknowledgeAsync(record, receipt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Delivers pending events in origin sequence and records each exact hub receipt.</summary>
    public async Task<int> DispatchAsync(
        FederationProjectRoute route, IFederationAuditTransport transport, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(transport);
        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<WorkspaceContext>().BindProject(route);
            var project = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await journal.RecoverAsync(project, cancellationToken).ConfigureAwait(false);
        }
        if (!transport.IsAvailable)
            return 0;

        var records = await ledger.ReadOutboxAsync(route.ProjectId, route.NodeId, cancellationToken).ConfigureAwait(false);
        var delivered = 0;
        foreach (var record in records)
        {
            if (!transport.IsAvailable)
                break;

            var receipt = await transport.DeliverAsync(record, cancellationToken).ConfigureAwait(false);
            await ledger.AcknowledgeAsync(record, receipt, cancellationToken).ConfigureAwait(false);
            delivered++;
        }

        return delivered;
    }
}
