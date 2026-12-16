using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace QBrainAi.Support.Mcp.Storage.Database;

public sealed partial class FederationAuditLedger
{
    private const string HistoricalDeliverySource = "FederationHistoricalAuditDelivery";

    /// <summary>Atomically queues the exact historical payloads of a verified migration for audit-only delivery.</summary>
    /// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.
    /// Prepared records remain dormant unless named by an explicit delivery row. Neither staging nor delivery replays legacy commands.</remarks>
    internal async Task QueueHistoricalDeliveryAsync(Guid projectId, string originNodeId, Guid migrationId,
        IReadOnlyList<FederationAuditRecordKey> expected, CancellationToken cancellationToken)
    {
        if (expected.Count == 0)
            return;

        var keys = expected.ToHashSet();
        if (keys.Count != expected.Count || keys.Select(key => key.RecordId).Distinct().Count() != keys.Count)
            throw new InvalidOperationException("migration_verification_failed");

        await _allocation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var prepared = await ReadHistoricalAsync(projectId, originNodeId, cancellationToken).ConfigureAwait(false);
            var matching = prepared.Where(record => keys.Contains(FederationAuditRecordKey.FromRecord(record))).ToArray();
            if (matching.Length != keys.Count || matching.Any(record => record.ProjectId != projectId ||
                !string.Equals(record.OriginNodeId, originNodeId, StringComparison.Ordinal)))
                throw new InvalidOperationException("migration_verification_failed");

            await using var scope = scopes.CreateAsyncScope();
            var db = Control(scope);
            var workspace = projectId.ToString("D");
            var queued = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
                .Where(row => row.SourceType == HistoricalDeliverySource && row.WorkspaceId == workspace &&
                    row.RequestId == originNodeId).ToDictionaryAsync(row => row.AuditId, cancellationToken).ConfigureAwait(false);
            foreach (var record in matching)
            {
                var marker = MakeRow(record, Key("hd", record), HistoricalDeliverySource);
                marker.MetadataJson = record.PayloadHash;
                marker.CorrelationId = migrationId.ToString("D");
                if (queued.TryGetValue(marker.AuditId, out var existing))
                    VerifyExisting(marker, existing);
                else
                    db.DataAuditLogs.Add(marker);
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _allocation.Release();
        }
    }
}
