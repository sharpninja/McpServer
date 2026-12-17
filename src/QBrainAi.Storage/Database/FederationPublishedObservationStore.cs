using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Stores the last verified public head observed on this host for an exact project branch.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, FR-MCP-175 ac-VersionCommitTriggersSync,
/// TR-MCP-FEDERATION-002/010 and TEST-MCP-223. Observations never acknowledge or change a remote ref.</remarks>
public sealed record FederationPublishedObservation(string Head, DateTimeOffset ObservedUtc)
{
    /// <summary>Gets the authenticated hub epoch when provided by the control observation.</summary>
    /// <remarks>2026-12-15: FR-MCP-179 ac-HubRestoreFromOlderBackup, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
    public Guid? HubEpoch { get; init; }
}

/// <summary>Keeps independent public head observations outside versioned project history.</summary>
/// <remarks>2026-12-08: TR-MCP-FEDERATION-010, TEST-MCP-231. A local receipt ordinal orders observations
/// even when the clock has moved. The original instant is retained for stale status.</remarks>
public sealed class FederationPublishedObservationStore(IServiceScopeFactory scopes, TimeProvider clock)
{
    private const string Source = "FederationPublishedObservation";

    /// <summary>Reads the most recent observed head without contacting the remote.</summary>
    internal async Task<FederationPublishedObservation?> ReadAsync(
        FederationBranchScope branch, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var prefix = KeyPrefix(branch);
        var receipt = await ReadLatestAsync(OpenControl(scope), prefix, cancellationToken).ConfigureAwait(false);
        return receipt?.FederationOperationId is { } head
            ? new(head, receipt.OccurredAtUtc)
            {
                HubEpoch = receipt.MetadataJson is { } json ? JsonSerializer.Deserialize<Guid?>(json) : null,
            }
            : null;
    }

    /// <summary>Reads the last authenticated public head preceding the current hub epoch.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.
    /// Use the retained authenticated observation after a node restart without rewinding or editing branch history.</remarks>
    internal async Task<string?> ReadPreviousEpochHeadAsync(FederationBranchScope branch, Guid currentEpoch,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var prefix = KeyPrefix(branch);
        var scopeRows = OpenControl(scope).DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == Source && row.AuditId.StartsWith(prefix) &&
                (row.MetadataPayload != null || row.MetadataJsonLegacy != null))
            .OrderByDescending(row => row.AuditId);
        // MetadataJson decodes the provider's stored payload and can only be read after materialization.
        await foreach (var row in scopeRows.AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (row.MetadataJson is { } json && JsonSerializer.Deserialize<Guid?>(json) is { } epoch &&
                epoch != Guid.Empty && epoch != currentEpoch)
                return row.FederationOperationId;
        }
        return null;
    }

    /// <summary>Appends the current trusted observation while the caller holds the branch gate.</summary>
    internal async Task RecordAsync(FederationBranchScope branch, string head, CancellationToken cancellationToken,
        Guid? hubEpoch = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = OpenControl(scope);
        var prefix = KeyPrefix(branch);
        var latest = await ReadLatestAsync(db, prefix, cancellationToken).ConfigureAwait(false);
        var ordinal = latest is null ? 1L :
            checked(long.Parse(latest.AuditId.AsSpan(prefix.Length), CultureInfo.InvariantCulture) + 1);

        db.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = prefix + ordinal.ToString("D19", CultureInfo.InvariantCulture),
            WorkspaceId = branch.ProjectId.ToString("D"),
            EntityKind = Source,
            EntityKey = branch.Branch,
            Action = "observe",
            SourceType = Source,
            CorrelationId = branch.NodeId,
            FederationOperationId = head,
            MetadataJson = hubEpoch is not null ? JsonSerializer.Serialize(hubEpoch) : null,
            OccurredAtUtc = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks for the exact incoming advance prepared for this branch, hub epoch and head.</summary>
    /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.
    /// The caller also verifies the native head, so a prepared advance alone is never success.</remarks>
    internal async Task<bool> HasIncomingAdvanceAsync(
        FederationBranchScope branch, Guid epoch, string head, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var key = IncomingAdvanceKey(branch, epoch, head);
        return await OpenControl(scope).DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .AnyAsync(row => row.AuditId == key && row.SourceType == Source && row.Action == "prepare_receive",
                cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Keeps the verified incoming target before attempting the native fast-forward.</summary>
    /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.
    /// The owner gate serializes retries. A worker interruption after the fast-forward can still be read back.</remarks>
    internal async Task RecordIncomingAdvanceAsync(
        FederationBranchScope branch, Guid epoch, string head, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = OpenControl(scope);
        var key = IncomingAdvanceKey(branch, epoch, head);
        if (await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .AnyAsync(row => row.AuditId == key, cancellationToken).ConfigureAwait(false))
            return;

        db.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = key,
            WorkspaceId = branch.ProjectId.ToString("D"),
            EntityKind = Source,
            EntityKey = branch.Branch,
            Action = "prepare_receive",
            SourceType = Source,
            CorrelationId = branch.NodeId,
            FederationOperationId = head,
            MetadataJson = JsonSerializer.Serialize(epoch),
            OccurredAtUtc = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Namespaces the exact branch, epoch and head separately from the public observation sequence.</summary>
    private static string IncomingAdvanceKey(FederationBranchScope branch, Guid epoch, string head) =>
        "FI:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { branch, epoch, head })).AsSpan(0, 30));

    /// <summary>Finds the latest local receipt for the exact derived scope key.</summary>
    private static Task<DataAuditLogEntity?> ReadLatestAsync(
        McpDbContext db, string prefix, CancellationToken cancellationToken) =>
        db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == Source && row.AuditId.StartsWith(prefix))
            .OrderByDescending(row => row.AuditId).FirstOrDefaultAsync(cancellationToken);

    /// <summary>Opens the configured unversioned host control catalog.</summary>
    private static McpDbContext OpenControl(AsyncServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        if (db.ProjectRoute is not null || !db.Database.IsRelational())
            throw new InvalidOperationException("Federation observations require the unversioned control store.");

        return db;
    }

    /// <summary>Allocates a receipt namespace that fits the control store key and avoids provider collation ambiguity.</summary>
    private static string KeyPrefix(FederationBranchScope branch) =>
        "FO:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(branch)).AsSpan(0, 20)) + ":";
}