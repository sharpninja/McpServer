using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Local accounting for both original audit families in the exact frozen seed.</summary>
/// <param name="TodoRows">Retained original TODO audit rows selected for the project.</param>
/// <param name="GenericRows">Retained original generic audit rows selected for the project.</param>
/// <param name="Prepared">Rows appended to the inert historical ledger by this call.</param>
/// <param name="AlreadyPrepared">Already present rows whose exact identities and payloads matched.</param>
/// <param name="ReceiptHash">Digest of the set of independently verified local receipts.</param>
/// <remarks>2026-12-08: FR-MCP-AUDIT-001, FR-MCP-FED-BACKFILL-001 review20261110-2;
/// TR-MCP-AUDIT-004, TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record FederationHistoricalAuditPreparation(
    long TodoRows, long GenericRows, long Prepared, long AlreadyPrepared, string ReceiptHash)
{
    /// <summary>Exact source-matched keys eligible for migration audit delivery or verification.</summary>
    /// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    internal ImmutableArray<FederationAuditRecordKey> RecordKeys { get; init; } = [];
}

/// <summary>Prepares the approved legacy audit records on the same read transaction as the seed.</summary>
/// <remarks>2026-12-08: FR-MCP-AUDIT-001, FR-MCP-FED-BACKFILL-001 review20261110-2;
/// TR-MCP-AUDIT-004, TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.
/// Historical text and binary evidence stays in the local control ledger, outside Dolt and the live dispatch queue.</remarks>
internal static class FederationSeedHistoricalAudit
{
    internal const string TodoTable = "TodoAuditHistory";
    internal const string GenericTable = "DataAuditLogs";

    /// <summary>Verifies source typed equality, then optionally prepares and rereads immutable historical records.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2 and review20261110-3; TEST-MCP-FED-BACKFILL-001.
    /// 2026-12-16: FR-MCP-184 ac-AuditBackfillVerified and TEST-MCP-232. Read-only verification requires every exact historical record.</remarks>
    internal static async Task<FederationHistoricalAuditPreparation> PrepareAsync(
        FederationFrozenMigrationSource source, FederationMigrationManifest manifest, FederationAuditLedger ledger,
        CancellationToken cancellationToken, bool verifyOnly = false)
    {
        var origin = manifest.SourceOriginNodeId ?? throw new InvalidOperationException("invalid_migration_scope");
        var plans = manifest.Tables.Where(table => table.Policy.Disposition == FederationMigrationDisposition.Audit)
            .ToDictionary(table => table.Table.Name, StringComparer.Ordinal);
        if (plans.Count != 2)
            throw new InvalidOperationException("migration_verification_failed");

        var tables = await source.ReadTablesAsync(cancellationToken).ConfigureAwait(false);
        var selected = tables.Where(table => plans.ContainsKey(table.QualifiedName)).ToArray();
        if (!selected.Select(table => table.Table).Order(StringComparer.Ordinal).SequenceEqual([GenericTable, TodoTable]))
            throw new InvalidOperationException("migration_verification_failed");

        var expected = new Dictionary<Guid, FederationAuditRecord>();
        long todoRows = 0;
        long genericRows = 0;
        foreach (var table in selected)
        {
            var approved = plans[table.QualifiedName].Table;
            var projection = approved.Projection ?? throw new InvalidOperationException("migration_verification_failed");
            var workspaceColumn = projection.ProjectColumn ?? throw new InvalidOperationException("migration_verification_failed");
            var scope = new FederationMigrationSourceScope(workspaceColumn, manifest.SourceWorkspaceId);
            var columnIndex = projection.Columns.Select((column, index) => (column.Name, Index: index))
                .ToDictionary(item => item.Name, item => item.Index, StringComparer.Ordinal);
            var hashes = new List<string>();
            await foreach (var row in source.ReadRowsAsync(table, projection.Columns, scope, cancellationToken).ConfigureAwait(false))
            {
                var record = ToRecord(origin, manifest.ProjectId, table.Table, projection.Columns, columnIndex, row);
                if (!expected.TryAdd(record.RecordId, record))
                    throw new InvalidOperationException("migration_verification_failed");

                hashes.Add(FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, row));
            }

            if (hashes.Count != approved.ProjectRows ||
                FederationMigrationRowDigest.HashTable(hashes) != approved.TypedHash)
                throw new InvalidOperationException("migration_verification_failed");

            if (table.Table == TodoTable)
                todoRows = hashes.Count;
            else
                genericRows = hashes.Count;
        }

        long prepared = 0;
        long recognized = 0;
        var receipts = new List<string>(expected.Count);
        foreach (var record in expected.Values.OrderBy(record => record.OccurredUtc).ThenBy(record => record.RecordId))
        {
            if (!verifyOnly)
            {
                var (receipt, alreadyPrepared) = await ledger.PrepareHistoricalAsync(record, cancellationToken).ConfigureAwait(false);
                if (receipt != new FederationAuditReceipt(origin, record.RecordId, record.PayloadHash))
                    throw new InvalidOperationException("migration_verification_failed");

                if (alreadyPrepared)
                    recognized++;
                else
                    prepared++;
            }

            receipts.Add(FederationMigrationRowDigest.HashRow("seed-historical-audit-receipt-v1",
                [origin, record.RecordId.ToString("D"), record.PayloadHash]));
        }

        if (expected.Count > 0)
        {
            var stored = await ledger.ReadHistoricalAsync(manifest.ProjectId, origin, cancellationToken).ConfigureAwait(false);
            var actual = stored.Where(record => expected.ContainsKey(record.RecordId)).ToArray();
            if (actual.Length != expected.Count || actual.Select(record => record.OriginSequence).Distinct().Count() != actual.Length ||
                actual.Any(record => record.OriginSequence <= 0 || record != expected[record.RecordId] with { OriginSequence = record.OriginSequence }))
                throw new InvalidOperationException("migration_verification_failed");
        }

        return new(todoRows, genericRows, prepared, verifyOnly ? expected.Count : recognized,
            FederationMigrationRowDigest.HashTable(receipts))
        {
            RecordKeys = expected.Values.OrderBy(record => record.RecordId)
                .Select(FederationAuditRecordKey.FromRecord).ToImmutableArray(),
        };
    }

    /// <summary>Derives one immutable identity from the original origin, project, table and key.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.</remarks>
    private static FederationAuditRecord ToRecord(string origin, Guid project, string table,
        ImmutableArray<FederationMigrationColumn> columns, IReadOnlyDictionary<string, int> indexes, object?[] row)
    {
        var isTodo = table == TodoTable;
        var original = Read(row, indexes, "AuditId") switch
        {
            long id when id > 0 => id.ToString(CultureInfo.InvariantCulture),
            string id when !string.IsNullOrWhiteSpace(id) => id,
            _ => throw new InvalidOperationException("migration_verification_failed"),
        };
        var key = FederationMigrationRowDigest.HashRow("legacy-audit-id-v1", [origin, project.ToString("D"), table, original]);
        var recordId = new Guid(Convert.FromHexString(key[..32]));
        var entityKind = isTodo ? "todo" : ReadText(row, indexes, "EntityKind");
        var entityId = ReadText(row, indexes, isTodo ? "TodoId" : "EntityKey");
        var actor = isTodo ? Read(row, indexes, "Source") as string ?? "legacy-todo" : ReadText(row, indexes, "Actor");
        var action = ReadText(row, indexes, "Action");
        var instant = Read(row, indexes, isTodo ? "RecordedAtUtc" : "OccurredAtUtc") switch
        {
            DateTimeOffset date => date,
            string text when DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) => date,
            _ => throw new InvalidOperationException("migration_verification_failed"),
        };
        var payload = Serialize(table, original, columns, row);
        return new(origin, recordId, project, entityKind, entityId, 0, instant, actor, action, 1,
            FederationAuditRecord.HashPayload(payload), payload);
    }

    /// <summary>Serializes approved historical columns in their canonical order without editing legacy text.</summary>
    /// <remarks>2026-12-08: FR-MCP-AUDIT-001; TR-MCP-AUDIT-004; TEST-MCP-FED-BACKFILL-001.</remarks>
    private static string Serialize(string table, string original, ImmutableArray<FederationMigrationColumn> columns, object?[] row)
    {
        var bytes = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(bytes);
        writer.WriteStartObject();
        writer.WriteString("sourceTable", table);
        writer.WriteString("originalKey", original);
        writer.WriteStartObject("fields");
        for (var index = 0; index < row.Length; index++)
        {
            var name = columns[index].Name;
            switch (row[index])
            {
                case null: writer.WriteNull(name); break;
                case string text: writer.WriteString(name, text); break;
                case byte[] binary: writer.WriteBase64String(name, binary); break;
                case bool boolean: writer.WriteBoolean(name, boolean); break;
                case int number: writer.WriteNumber(name, number); break;
                case long number: writer.WriteNumber(name, number); break;
                case decimal number: writer.WriteNumber(name, number); break;
                case double number: writer.WriteNumber(name, number); break;
                case DateTimeOffset instant: writer.WriteString(name, instant); break;
                default: throw new InvalidOperationException("migration_verification_failed");
            }
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(bytes.WrittenSpan);
    }

    private static object? Read(object?[] row, IReadOnlyDictionary<string, int> indexes, string column) =>
        indexes.TryGetValue(column, out var index) ? row[index] : throw new InvalidOperationException("migration_verification_failed");

    private static string ReadText(object?[] row, IReadOnlyDictionary<string, int> indexes, string column) =>
        Read(row, indexes, column) as string ?? throw new InvalidOperationException("migration_verification_failed");
}
