using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Writes federation audit, outbox and receipt rows to the permanent host control ledger.</summary>
/// <remarks>
/// 2026-12-06: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004, TR-MCP-FEDERATION-011,
/// TEST-MCP-232. Reuses the existing append-only data audit schema in every supported control
/// provider. A new DI scope always resolves the host model. Status changes append immutable rows.
/// </remarks>
public sealed partial class FederationAuditLedger(IServiceScopeFactory scopes)
{
    private const string PendingSource = "FederationAuditIntent";
    private const string RecordSource = "FederationAuditLedger";
    private const string ReceiptSource = "FederationAuditReceipt";
    private const string HistoricalSource = "FederationHistoricalAudit";
    private const string HistoricalSequenceSource = "FederationHistoricalAuditSequence";
    private const string AbortSource = "FederationAuditAbort";
    private const string KeyPrefix = "fa:";
    private readonly SemaphoreSlim _allocation = new(1, 1);

    /// <summary>Refuses to prepare audit in a nonpersistent store, frozen catalog or retained copy.</summary>
    /// <param name="source">Registered frozen legacy provider.</param>
    /// <param name="backupPath">Path of the retained recovery artifact.</param>
    /// <param name="backupFingerprint">Verified bytes of the retained artifact.</param>
    /// <param name="cancellationToken">Cancels the read-only store check.</param>
    /// <exception cref="InvalidOperationException">The control store is unavailable or overlaps the source.</exception>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; FR-MCP-FED-BACKFILL-001
    /// review20261110-2; TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.</remarks>
    internal async Task VerifyPreparationStoreAsync(McpDatabaseProviderOptions source, string backupPath,
        string backupFingerprint, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        if (context.ProjectRoute is not null || !context.Database.IsRelational())
            throw new InvalidOperationException("migration_audit_store_unavailable");

        var connection = context.Database.GetDbConnection();
        switch (connection)
        {
            case SqliteConnection sqlite:
                var control = new SqliteConnectionStringBuilder(sqlite.ConnectionString);
                if (control.Mode is SqliteOpenMode.Memory or SqliteOpenMode.ReadOnly ||
                    string.IsNullOrWhiteSpace(control.DataSource) ||
                    control.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(control.DataSource))
                    throw new InvalidOperationException("migration_audit_store_unavailable");

                var path = Path.GetFullPath(control.DataSource);
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                var sourcePath = source.ProviderKind == McpDatabaseProviderKind.Sqlite
                    ? new SqliteConnectionStringBuilder(source.ConnectionString).DataSource : null;
                if (string.Equals(path, Path.GetFullPath(backupPath), comparison) ||
                    (sourcePath is not null && string.Equals(path, Path.GetFullPath(sourcePath), comparison)))
                    throw new InvalidOperationException("migration_audit_store_overlaps_source");

                // Check retained bytes as well so a link or a different spelling of the same file is refused.
                await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length == new FileInfo(backupPath).Length &&
                        string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)),
                            backupFingerprint, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("migration_audit_store_overlaps_source");
                }
                break;
            case NpgsqlConnection postgres:
                EnsureDistinctCatalog(postgres.Database, source.ProviderKind == McpDatabaseProviderKind.PostgreSql
                    ? new NpgsqlConnectionStringBuilder(source.ConnectionString).Database : null);
                break;
            case SqlConnection sqlServer:
                EnsureDistinctCatalog(sqlServer.Database, source.ProviderKind == McpDatabaseProviderKind.SqlServer
                    ? new SqlConnectionStringBuilder(source.ConnectionString).InitialCatalog : null);
                break;
            default:
                throw new InvalidOperationException("migration_audit_store_unavailable");
        }
    }

    /// <summary>Refuses ambiguous or potentially shared server catalog identity independently of host aliases.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SourceRetainedAfterCutover; TEST-MCP-235.</remarks>
    private static void EnsureDistinctCatalog(string control, string? source)
    {
        if (string.IsNullOrWhiteSpace(control))
            throw new InvalidOperationException("migration_audit_store_unavailable");
        if (string.Equals(control, source, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("migration_audit_store_overlaps_source");
    }

    /// <summary>Reserves the next sequence and persists the recoverable write before the project commits.</summary>
    internal async Task<FederationAuditIntent> PrepareAsync(
        FederationAuditRecord record, string branch, string before, string after, CancellationToken cancellationToken)
    {
        ValidateIdentity(record);
        await _allocation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = Control(scope);
            var (sequence, sequenceKey) = await AllocateSequenceAsync(context, record.OriginNodeId, cancellationToken).ConfigureAwait(false);
            var intent = new FederationAuditIntent(record with { OriginSequence = sequence }, branch, before, after);
            var row = MakeRow(intent.Record, sequenceKey, PendingSource);
            row.CorrelationId = branch;
            row.MetadataJson = JsonSerializer.Serialize(intent, StorageAuditJsonContext.Default.FederationAuditIntent);
            context.DataAuditLogs.Add(row);

            // A simultaneous host using the same origin cannot reserve the same sequence. The
            // primary key rejects one reservation before its project transaction may commit.
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return intent;
        }
        finally
        {
            _allocation.Release();
        }
    }

    /// <summary>Returns unresolved intents for an exact branch in allocation order.</summary>
    internal async Task<IReadOnlyList<FederationAuditIntent>> ReadPendingAsync(
        FederationBranchScope branch, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = Control(scope);
        var workspace = branch.ProjectId.ToString("D");
        var prefix = KeyPrefix + "p:" + branch.NodeId + ":";
        var rows = context.DataAuditLogs.AsNoTracking().IgnoreQueryFilters();
        var pending = await rows
            .Where(row => row.SourceType == PendingSource && row.WorkspaceId == workspace &&
                row.AuditId.StartsWith(prefix) && row.CorrelationId == branch.Branch)
            .Where(row => !rows.Any(outcome => outcome.WorkspaceId == workspace &&
                outcome.FederationOperationId == row.FederationOperationId && outcome.RequestId == branch.NodeId &&
                (outcome.SourceType == RecordSource || outcome.SourceType == AbortSource)))
            .OrderBy(row => row.AuditId).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return pending.Select(row => JsonSerializer.Deserialize(
            row.MetadataJson!, StorageAuditJsonContext.Default.FederationAuditIntent)
            ?? throw new InvalidDataException("Federation audit preparation is unreadable.")).ToArray();
    }

    /// <summary>Appends the exact confirmed event. The durable origin row is also its outbox item.</summary>
    internal Task<FederationAuditReceipt> ConfirmAsync(FederationAuditIntent intent, CancellationToken cancellationToken) =>
        ReceiveAsync(intent.Record, cancellationToken);

    /// <summary>Records that a prepared working-set mutation did not commit.</summary>
    internal Task AbortAsync(FederationAuditIntent intent, CancellationToken cancellationToken) =>
        AppendOnceAsync(MakeRow(intent.Record, Key("x", intent.Record), AbortSource), cancellationToken);

    /// <summary>Inserts or verifies one record and returns its durable receipt without replaying the action.</summary>
    /// <exception cref="InvalidDataException">The input is invalid or the existing identity has different data.</exception>
    public async Task<FederationAuditReceipt> ReceiveAsync(FederationAuditRecord record, CancellationToken cancellationToken = default)
    {
        ValidateIdentity(record);
        if (record.OriginSequence <= 0 || record.PayloadVersion != 1 ||
            !string.Equals(record.PayloadHash, FederationAuditRecord.HashPayload(record.Payload), StringComparison.Ordinal))
            throw new InvalidDataException("Invalid federation audit payload or sequence.");

        var row = MakeRow(record, Key("r", record), RecordSource);
        row.MetadataJson = JsonSerializer.Serialize(record, StorageAuditJsonContext.Default.FederationAuditRecord);
        await AppendOnceAsync(row, cancellationToken).ConfigureAwait(false);
        return new FederationAuditReceipt(record.OriginNodeId, record.RecordId, record.PayloadHash);
    }

    /// <summary>Prepares undelivered history in the local ledger and recognizes an exact reapplication.</summary>
    /// <remarks>2026-12-08: FR-MCP-AUDIT-001; FR-MCP-FED-BACKFILL-001 review20261110-2;
    /// TR-MCP-AUDIT-004 and TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.
    /// Historical records reserve the origin sequence without creating a live write intent or a receiver acknowledgement.</remarks>
    internal async Task<(FederationAuditReceipt Receipt, bool AlreadyPrepared)> PrepareHistoricalAsync(
        FederationAuditRecord record, CancellationToken cancellationToken)
    {
        ValidateIdentity(record);
        if (record.OriginSequence != 0 || record.PayloadVersion != 1 ||
            !string.Equals(record.PayloadHash, FederationAuditRecord.HashPayload(record.Payload), StringComparison.Ordinal))
            throw new InvalidDataException("Invalid historical federation audit payload.");

        var key = Key("h", record);
        var receipt = new FederationAuditReceipt(record.OriginNodeId, record.RecordId, record.PayloadHash);
        await _allocation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = Control(scope);
            var existing = await FindAsync(context, key, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                VerifyHistorical(record, existing);
                return (receipt, true);
            }

            var (sequence, sequenceKey) = await AllocateSequenceAsync(context, record.OriginNodeId, cancellationToken).ConfigureAwait(false);
            var prepared = record with { OriginSequence = sequence };
            var envelope = MakeRow(prepared, key, HistoricalSource);
            envelope.MetadataJson = JsonSerializer.Serialize(prepared, StorageAuditJsonContext.Default.FederationAuditRecord);
            context.DataAuditLogs.AddRange(MakeRow(prepared, sequenceKey, HistoricalSequenceSource), envelope);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return (receipt, false);
            }
            catch (DbUpdateException)
            {
                await using var observer = scopes.CreateAsyncScope();
                existing = await FindAsync(Control(observer), key, cancellationToken).ConfigureAwait(false);
                if (existing is null)
                    throw;
                VerifyHistorical(record, existing);
                return (receipt, true);
            }
        }
        finally
        {
            _allocation.Release();
        }
    }

    /// <summary>Reads prepared source history without invoking the receiver or the live outbox.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
    internal async Task<IReadOnlyList<FederationAuditRecord>> ReadHistoricalAsync(
        Guid projectId, string originNodeId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var workspace = projectId.ToString("D");
        var rows = await Control(scope).DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == HistoricalSource && row.WorkspaceId == workspace && row.RequestId == originNodeId)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ReadRecord).OrderBy(record => record.OriginSequence).ToArray();
    }

    /// <summary>Shares the positive origin sequence namespace across live audit and prepared history.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
    private static async Task<(long Sequence, string Key)> AllocateSequenceAsync(
        McpDbContext context, string origin, CancellationToken cancellationToken)
    {
        var prefix = KeyPrefix + "p:" + origin + ":";
        var last = await context.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.AuditId.StartsWith(prefix))
            .OrderByDescending(row => row.AuditId).Select(row => row.AuditId)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var sequence = last is null ? 1L : checked(long.Parse(last.AsSpan(prefix.Length), CultureInfo.InvariantCulture) + 1);
        return (sequence, prefix + sequence.ToString("D19", CultureInfo.InvariantCulture));
    }

    /// <summary>Rejects changed history before accepting the existing local receipt.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
    private static void VerifyHistorical(FederationAuditRecord expected, DataAuditLogEntity existing)
    {
        var stored = ReadRecord(existing);
        if (existing.SourceType != HistoricalSource || stored.OriginSequence <= 0 ||
            stored != expected with { OriginSequence = stored.OriginSequence })
            throw new InvalidDataException("audit_id_conflict");
    }

    /// <summary>Reads the immutable records retained in this local or receiving ledger.</summary>
    public async Task<IReadOnlyList<FederationAuditRecord>> ReadAsync(
        Guid projectId, string originNodeId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var prefix = KeyPrefix + "r:" + originNodeId + ":";
        var workspaceId = projectId.ToString("D");
        var rows = await Control(scope).DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == RecordSource && row.WorkspaceId == workspaceId && row.AuditId.StartsWith(prefix))
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => ReadRecord(row)).OrderBy(record => record.OriginSequence).ToArray();
    }

    /// <summary>Reads durable origin events, optionally including receipts issued before a hub restore.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008, TEST-MCP-227.
    /// Keep the local authorship requirement for both normal dispatch and recovery.</remarks>
    internal async Task<IReadOnlyList<FederationAuditRecord>> ReadOutboxAsync(
        Guid projectId, string originNodeId, CancellationToken cancellationToken, bool includeAcknowledged = false)
    {
        var (records, receipts) = await ReadOutboxSnapshotAsync(projectId, originNodeId, !includeAcknowledged,
            cancellationToken).ConfigureAwait(false);
        return receipts is null ? records : records.Where(record => !receipts.Contains(Key("a", record))).ToArray();
    }

    /// <summary>Counts local delivery candidates and retained acknowledgements without contacting the hub.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-184 ac-AuditReachesHub and ac-AuditRetryIdempotent,
    /// TR-MCP-AUDIT-004 and TEST-MCP-232. A local receipt records past acknowledgement, including across hub restore.</remarks>
    /// <param name="projectId">The exact authorized project.</param>
    /// <param name="originNodeId">The authorized local project origin.</param>
    /// <param name="cancellationToken">Cancels the ledger reads.</param>
    /// <returns>Local delivery evidence for the requested origin.</returns>
    public async Task<FederationAuditDeliveryStatus> ReadDeliveryStatusAsync(
        Guid projectId, string originNodeId, CancellationToken cancellationToken)
    {
        var (records, receipts) = await ReadOutboxSnapshotAsync(projectId, originNodeId, readReceipts: true,
            cancellationToken).ConfigureAwait(false);
        var acknowledged = records.Count(record => receipts!.Contains(Key("a", record)));
        return new(1, projectId, originNodeId, records.Length - acknowledged, acknowledged);
    }

    /// <summary>Reads one local author inventory and its retained receipt keys for dispatch and status.</summary>
    /// <remarks>2026-12-17: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004 and TEST-MCP-232.</remarks>
    private async Task<(FederationAuditRecord[] Records, HashSet<string>? Receipts)> ReadOutboxSnapshotAsync(
        Guid projectId, string originNodeId, bool readReceipts, CancellationToken cancellationToken)
    {
        var records = await ReadAsync(projectId, originNodeId, cancellationToken).ConfigureAwait(false);
        await using var scope = scopes.CreateAsyncScope();
        var prefix = KeyPrefix + "a:" + originNodeId + ":";
        var workspaceId = projectId.ToString("D");
        // 2026-12-06: FR-MCP-188 ac-ImportedOperationalRowsRemainInert; TR-MCP-FEDERATION-015.
        // Only records with local write-ahead evidence can be outbound. Received history remains evidence.
        var rows = Control(scope).DataAuditLogs.AsNoTracking().IgnoreQueryFilters();
        var authored = await rows.Where(row => row.SourceType == PendingSource && row.WorkspaceId == workspaceId &&
                row.RequestId == originNodeId)
            .Select(row => row.FederationOperationId).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var localIds = authored.ToHashSet(StringComparer.Ordinal);
        // 2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.
        // Only explicitly queued historical records join the audit transport, including when it restores an older hub.
        var historical = await (from prepared in rows
                                join marker in rows on prepared.FederationOperationId equals marker.FederationOperationId
                                where prepared.SourceType == HistoricalSource && prepared.WorkspaceId == workspaceId &&
                                    prepared.RequestId == originNodeId && marker.SourceType == HistoricalDeliverySource &&
                                    marker.WorkspaceId == workspaceId && marker.RequestId == originNodeId
                                select new { Record = prepared, MarkerKey = marker.AuditId, Hash = marker.MetadataJson })
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var historicalRecords = new List<FederationAuditRecord>(historical.Length);
        foreach (var entry in historical)
        {
            var record = ReadRecord(entry.Record);
            if (record.ProjectId != projectId || record.OriginNodeId != originNodeId ||
                entry.MarkerKey != Key("hd", record) || entry.Hash != record.PayloadHash)
                throw new FederationHistoryException("audit_id_conflict");

            historicalRecords.Add(record);
        }

        var localRecords = records.Where(record => localIds.Contains(record.RecordId.ToString("N")))
            .Concat(historicalRecords).OrderBy(record => record.OriginSequence).ToArray();
        if (!readReceipts)
            return (localRecords, null);

        var delivered = await rows
            .Where(row => row.SourceType == ReceiptSource && row.WorkspaceId == workspaceId && row.AuditId.StartsWith(prefix))
            .Select(row => row.AuditId).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return (localRecords, delivered.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Identifies absent audit records and rejects reuse of a retained identity with a different hash.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.
    /// Compare durable record identities and hashes without changing either ledger or generating receipts.</remarks>
    internal async Task<IReadOnlyList<FederationAuditRecordKey>> FindMissingRecordsAsync(Guid projectId, string originNodeId,
        IReadOnlyList<FederationAuditRecordKey> offered, CancellationToken cancellationToken)
    {
        var workspaceId = projectId.ToString("D");
        // 2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.
        // A restored record without its receiving receipt is eligible for an exact, idempotent resend.
        var recordKeys = offered.ToDictionary(key => $"{KeyPrefix}r:{originNodeId}:{key.RecordId:N}", StringComparer.Ordinal);
        var receiptKeys = offered.ToDictionary(key => $"{KeyPrefix}i:{originNodeId}:{key.RecordId:N}", StringComparer.Ordinal);
        var keys = recordKeys.Keys.Concat(receiptKeys.Keys).ToArray();
        await using var scope = scopes.CreateAsyncScope();
        var rows = await Control(scope).DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => keys.Contains(row.AuditId)).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var known = new HashSet<Guid>();
        var acknowledged = new HashSet<Guid>();
        foreach (var row in rows)
        {
            if (row.WorkspaceId != workspaceId || row.RequestId != originNodeId)
                throw new FederationHistoryException("audit_id_conflict");

            if (receiptKeys.TryGetValue(row.AuditId, out var receipt))
            {
                if (row.SourceType != HubReceiptSource || row.MetadataJson != receipt.PayloadHash ||
                    row.FederationOperationId != receipt.RecordId.ToString("N") || row.OccurredAtUtc == default)
                    throw new FederationHistoryException("audit_id_conflict");

                acknowledged.Add(receipt.RecordId);
                continue;
            }

            if (row.SourceType != RecordSource || !recordKeys.TryGetValue(row.AuditId, out var identity))
                throw new FederationHistoryException("audit_id_conflict");

            var record = ReadRecord(row);
            if (record.ProjectId != projectId || record.OriginNodeId != originNodeId ||
                record.RecordId != identity.RecordId || record.PayloadHash != identity.PayloadHash ||
                FederationAuditRecord.HashPayload(record.Payload) != identity.PayloadHash)
                throw new FederationHistoryException("audit_id_conflict");

            known.Add(record.RecordId);
        }

        return offered.Where(key => !known.Contains(key.RecordId) || !acknowledged.Contains(key.RecordId)).ToArray();
    }

    /// <summary>Persists a verified receipt without altering or pruning the origin record.</summary>
    internal Task AcknowledgeAsync(FederationAuditRecord record, FederationAuditReceipt receipt, CancellationToken cancellationToken)
    {
        if (receipt != new FederationAuditReceipt(record.OriginNodeId, record.RecordId, record.PayloadHash))
            throw new InvalidDataException("The audit receipt did not identify the sent payload.");
        var row = MakeRow(record, Key("a", record), ReceiptSource);
        row.MetadataJson = record.PayloadHash;
        return AppendOnceAsync(row, cancellationToken);
    }

    /// <summary>Identifies or appends one immutable row, including a concurrent same-key retry.</summary>
    private async Task AppendOnceAsync(DataAuditLogEntity row, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = Control(scope);
        var existing = await FindAsync(context, row.AuditId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            VerifyExisting(row, existing);
            return;
        }

        context.DataAuditLogs.Add(row);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var observer = scopes.CreateAsyncScope();
            existing = await FindAsync(Control(observer), row.AuditId, cancellationToken).ConfigureAwait(false);
            if (existing is null)
                throw;
            VerifyExisting(row, existing);
        }
    }

    /// <summary>Reads a specific immutable key from independent database state.</summary>
    private static Task<DataAuditLogEntity?> FindAsync(McpDbContext db, string key, CancellationToken cancellationToken) =>
        db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters().SingleOrDefaultAsync(row => row.AuditId == key, cancellationToken);

    /// <summary>Fails closed when one audit identity is reused for different immutable content.</summary>
    private static void VerifyExisting(DataAuditLogEntity requested, DataAuditLogEntity stored)
    {
        var equivalent = requested.SourceType == RecordSource
            ? ReadRecord(stored) == ReadRecord(requested)
            : string.Equals(stored.MetadataJson, requested.MetadataJson, StringComparison.Ordinal);
        if (!equivalent || !string.Equals(stored.WorkspaceId, requested.WorkspaceId, StringComparison.Ordinal))
            throw new InvalidDataException("audit_id_conflict");
    }

    /// <summary>Uses a fresh control scope rather than the ambient request project scope.</summary>
    private static McpDbContext Control(AsyncServiceScope scope)
    {
        var context = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        if (context.ProjectRoute is not null || !context.Database.IsRelational())
            throw new InvalidOperationException("Federation audit requires a durable unversioned control store.");
        return context;
    }

    /// <summary>Formats one fully scoped, append-only audit key.</summary>
    private static string Key(string kind, FederationAuditRecord record) =>
        $"{KeyPrefix}{kind}:{record.OriginNodeId}:{record.RecordId:N}";

    /// <summary>Verifies the fixed ledger-key representation before storing any payload.</summary>
    private static void ValidateIdentity(FederationAuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.RecordId == Guid.Empty || record.ProjectId == Guid.Empty || string.IsNullOrEmpty(record.OriginNodeId) ||
            record.OriginNodeId.Length is < 1 or > 16 ||
            record.OriginNodeId.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new InvalidDataException("Invalid federation audit identity.");
    }

    /// <summary>Builds the append-only row with an immutable working project discriminator.</summary>
    private static DataAuditLogEntity MakeRow(FederationAuditRecord record, string key, string source) => new()
    {
        AuditId = key,
        WorkspaceId = record.ProjectId.ToString("D"),
        EntityKind = record.EntityKind,
        EntityKey = record.EntityId,
        Action = record.Action,
        Actor = record.Actor,
        SourceType = source,
        RequestId = record.OriginNodeId,
        FederationOperationId = record.RecordId.ToString("N"),
        OccurredAtUtc = record.OccurredUtc,
    };

    /// <summary>Decodes the preserved record from its typed audit envelope.</summary>
    private static FederationAuditRecord ReadRecord(DataAuditLogEntity row) =>
        JsonSerializer.Deserialize(row.MetadataJson!, StorageAuditJsonContext.Default.FederationAuditRecord)
        ?? throw new InvalidDataException("Stored federation audit record is unreadable.");
}
