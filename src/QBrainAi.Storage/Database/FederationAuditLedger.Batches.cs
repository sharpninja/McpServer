using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Receives authenticated Federation audit records in one append-only control-store write.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent,
/// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-011, TEST-MCP-232.</remarks>
public sealed partial class FederationAuditLedger
{
    private const string HubBatchSource = "FederationAuditBatch";
    private const string HubReceiptSource = "FederationAuditHubReceipt";

    /// <summary>Validates an entire batch, preserves existing records, and durably acknowledges each exact payload.</summary>
    /// <remarks>2026-12-11: FR-MCP-184 ac-AuditRetryIdempotent, TR-MCP-AUDIT-004, TEST-MCP-232.
    /// Uses a UTC receipt timestamp at the precision shared by all control stores so an acknowledgement matches durable replay.</remarks>
    public async Task<IReadOnlyList<FederationAuditDeliveryReceipt>> ReceiveBatchAsync(
        Guid projectId, string nodeId, Guid requestId, IReadOnlyList<FederationAuditRecord> records,
        DateTimeOffset receivedUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (requestId == Guid.Empty || records.Count == 0)
            throw new InvalidDataException("invalid_request");

        var serialized = new List<string>(records.Count);
        foreach (var record in records)
        {
            if (record is null)
                throw new InvalidDataException("invalid_request");
            if (record.ProjectId != projectId || !string.Equals(record.OriginNodeId, nodeId, StringComparison.Ordinal))
                throw new InvalidDataException("unauthorized_project");

            ValidateDelivery(record);
            serialized.Add(JsonSerializer.Serialize(record, StorageAuditJsonContext.Default.FederationAuditRecord));
        }

        var batchDigest = FederationAuditRecord.HashPayload(string.Join('\n', serialized));
        var requestKey = $"{KeyPrefix}b:{nodeId}:{requestId:N}";
        var workspace = projectId.ToString("D");
        var receivedTicks = receivedUtc.UtcTicks;
        var durableReceivedUtc = new DateTimeOffset(
            receivedTicks - receivedTicks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
        await _allocation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = Control(scope);
                var batch = await FindAsync(db, requestKey, cancellationToken).ConfigureAwait(false);
                if (batch is not null && (batch.SourceType != HubBatchSource ||
                    !string.Equals(batch.WorkspaceId, workspace, StringComparison.Ordinal) ||
                    !string.Equals(batch.MetadataJson, batchDigest, StringComparison.Ordinal)))
                    throw new InvalidDataException("request_id_conflict");

                var replies = await StageAuditBatchAsync(db, records, serialized, durableReceivedUtc, cancellationToken)
                    .ConfigureAwait(false);
                if (batch is null)
                {
                    db.DataAuditLogs.Add(new DataAuditLogEntity
                    {
                        AuditId = requestKey,
                        WorkspaceId = workspace,
                        EntityKind = "FederationAuditBatch",
                        EntityKey = requestId.ToString("N"),
                        Action = "receive",
                        Actor = nodeId,
                        SourceType = HubBatchSource,
                        RequestId = requestId.ToString("D"),
                        MetadataJson = batchDigest,
                        OccurredAtUtc = durableReceivedUtc,
                    });
                }

                try
                {
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    return replies;
                }
                catch (DbUpdateException) when (attempt == 0)
                {
                    // Another receiver may have inserted an immutable key. Read once again in a fresh context.
                }
            }
        }
        finally
        {
            _allocation.Release();
        }
    }

    /// <summary>Checks every record and stages its append-only rows before any batch write.</summary>
    private static async Task<IReadOnlyList<FederationAuditDeliveryReceipt>> StageAuditBatchAsync(McpDbContext db,
        IReadOnlyList<FederationAuditRecord> records, IReadOnlyList<string> serialized, DateTimeOffset receivedUtc,
        CancellationToken cancellationToken)
    {
        var observed = new Dictionary<Guid, (FederationAuditRecord Record, DateTimeOffset ReceivedUtc)>();
        var replies = new List<FederationAuditDeliveryReceipt>(records.Count);
        for (var index = 0; index < records.Count; index++)
        {
            var record = records[index];
            if (observed.TryGetValue(record.RecordId, out var duplicate))
            {
                if (duplicate.Record != record)
                    throw new InvalidDataException("audit_id_conflict");

                replies.Add(new(record.OriginNodeId, record.RecordId, record.PayloadHash, "already_received", duplicate.ReceivedUtc));
                continue;
            }

            var row = MakeRow(record, Key("r", record), RecordSource);
            row.MetadataJson = serialized[index];
            var existing = await FindAsync(db, row.AuditId, cancellationToken).ConfigureAwait(false);
            if (existing is null)
                db.DataAuditLogs.Add(row);
            else
                VerifyExisting(row, existing);

            var receiptKey = Key("i", record);
            var receipt = await FindAsync(db, receiptKey, cancellationToken).ConfigureAwait(false);
            if (receipt is null)
            {
                receipt = MakeRow(record, receiptKey, HubReceiptSource);
                receipt.OccurredAtUtc = receivedUtc;
                receipt.MetadataJson = record.PayloadHash;
                db.DataAuditLogs.Add(receipt);
            }
            else if (receipt.SourceType != HubReceiptSource ||
                !string.Equals(receipt.WorkspaceId, row.WorkspaceId, StringComparison.Ordinal) ||
                !string.Equals(receipt.MetadataJson, record.PayloadHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException("audit_id_conflict");
            }

            var outcome = existing is null ? "received" : "already_received";
            observed.Add(record.RecordId, (record, receipt.OccurredAtUtc));
            replies.Add(new(record.OriginNodeId, record.RecordId, record.PayloadHash, outcome, receipt.OccurredAtUtc));
        }

        return replies;
    }

    /// <summary>Checks the receiver's canonical fields and exact payload hash before staging the record.</summary>
    private static void ValidateDelivery(FederationAuditRecord record)
    {
        ValidateIdentity(record);
        if (record.OriginSequence <= 0 || record.PayloadVersion != 1 || record.OccurredUtc == default ||
            string.IsNullOrWhiteSpace(record.EntityKind) || record.EntityKind.Length > 256 ||
            string.IsNullOrWhiteSpace(record.EntityId) || record.EntityId.Length > 1024 ||
            string.IsNullOrWhiteSpace(record.Actor) || record.Actor.Length > 256 ||
            string.IsNullOrWhiteSpace(record.Action) || record.Action.Length > 64 ||
            record.Payload is null ||
            !string.Equals(record.PayloadHash, FederationAuditRecord.HashPayload(record.Payload), StringComparison.Ordinal))
            throw new InvalidDataException("invalid_request");
    }
}

/// <summary>Identifies the original durable hub audit receipt and the outcome of this delivery attempt.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditRetryIdempotent, TR-MCP-AUDIT-004, TEST-MCP-232.</remarks>
public sealed record FederationAuditDeliveryReceipt(
    string OriginNodeId, Guid RecordId, string PayloadHash, string Outcome, DateTimeOffset ReceivedUtc);
