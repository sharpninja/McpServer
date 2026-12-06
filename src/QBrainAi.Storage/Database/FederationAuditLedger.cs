using System.Globalization;
using System.Text.Json;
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
public sealed class FederationAuditLedger(IServiceScopeFactory scopes)
{
    private const string PendingSource = "FederationAuditIntent";
    private const string RecordSource = "FederationAuditLedger";
    private const string ReceiptSource = "FederationAuditReceipt";
    private const string AbortSource = "FederationAuditAbort";
    private const string KeyPrefix = "fa:";
    private readonly SemaphoreSlim _allocation = new(1, 1);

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
            var prefix = KeyPrefix + "p:" + record.OriginNodeId + ":";
            var last = await context.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
                .Where(row => row.AuditId.StartsWith(prefix))
                .OrderByDescending(row => row.AuditId).Select(row => row.AuditId)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var sequence = last is null ? 1L : checked(long.Parse(last.AsSpan(prefix.Length), CultureInfo.InvariantCulture) + 1);
            var intent = new FederationAuditIntent(record with { OriginSequence = sequence }, branch, before, after);
            var row = MakeRow(intent.Record, prefix + sequence.ToString("D19", CultureInfo.InvariantCulture), PendingSource);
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

    /// <summary>Reads durable origin events awaiting an independently persisted receiver acknowledgement.</summary>
    internal async Task<IReadOnlyList<FederationAuditRecord>> ReadOutboxAsync(
        Guid projectId, string originNodeId, CancellationToken cancellationToken)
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
        var delivered = await rows
            .Where(row => row.SourceType == ReceiptSource && row.WorkspaceId == workspaceId && row.AuditId.StartsWith(prefix))
            .Select(row => row.AuditId).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var receipts = delivered.ToHashSet(StringComparer.Ordinal);
        return records.Where(record => localIds.Contains(record.RecordId.ToString("N")) &&
            !receipts.Contains(Key("a", record))).ToArray();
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
        if (record.RecordId == Guid.Empty || record.ProjectId == Guid.Empty ||
            record.OriginNodeId.Length is < 1 or > 16 ||
            record.OriginNodeId.Any(character => !char.IsAsciiLetterOrDigit(character)))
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
