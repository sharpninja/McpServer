using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Retains deduplicated, unversioned publication intents for explicit local commits.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001/003, FR-MCP-175 ac-VersionCommitTriggersSync and
/// ac-OfflineCommitDiscoveredAfterRestart. TR-MCP-FEDERATION-002 and TEST-MCP-223.
/// Uses the append-only control store and keeps queue state out of project history.</remarks>
public sealed class FederationCommitIntentStore(IServiceScopeFactory scopes, TimeProvider clock)
{
    private const string IntentSource = "FederationCommitIntent";
    private const string ReceiptSource = "FederationPublicationReceipt";
    private const string CancellationSource = "FederationPublicationCancellation";

    /// <summary>Persists one intent by exact project, node, branch and commit hash while the caller holds the branch gate.</summary>
    /// <remarks>2026-12-11: FR-MCP-175 ac-VersionCommitTriggersSync, TR-MCP-FEDERATION-006, TEST-MCP-223/227.
    /// Wake the configured node worker only after a new publication intent is durable.</remarks>
    internal async Task RecordAsync(FederationBranchScope scope, string commitHash, Guid requestId,
        string actor, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var db = OpenControl(services);

        var key = Key(scope, commitHash);
        var existing = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(row => row.AuditId == key, cancellationToken).ConfigureAwait(false);
        var request = requestId.ToString("D");
        if (existing is not null)
        {
            if (existing.SourceType != IntentSource || existing.FederationOperationId != commitHash ||
                existing.RequestId != request || existing.Actor != actor)
                throw new FederationHistoryException("request_id_conflict");

            return;
        }

        db.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = key,
            WorkspaceId = scope.ProjectId.ToString("D"),
            EntityKind = "FederationCommit",
            EntityKey = scope.Branch,
            Action = "publication_pending",
            Actor = actor,
            SourceType = IntentSource,
            RequestId = request,
            FederationOperationId = commitHash,
            CorrelationId = scope.NodeId,
            OccurredAtUtc = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        services.ServiceProvider.GetService<FederationNodePollCadence>()?.Wake();
    }

    /// <summary>Persists the signed-in decision to share one authored commit while the branch gate is held.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
    /// Retains the exact scope, author and request without retaining the signed-in credential.</remarks>
    internal async Task RecordFirstShareAsync(FederationPublicationIntent intent, long fence, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var db = OpenControl(services);
        if (await ReadFirstShareFenceAsync(db, intent, cancellationToken).ConfigureAwait(false) is not null)
            return;

        db.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = FirstShareKey(intent),
            WorkspaceId = intent.Scope.ProjectId.ToString("D"),
            EntityKind = "FederationCommit",
            EntityKey = intent.Scope.Branch,
            Action = "first_share_authorized",
            Actor = intent.Actor,
            SourceType = "FederationFirstShare",
            RequestId = intent.RequestId.ToString("D"),
            FederationOperationId = intent.Head,
            CorrelationId = intent.Scope.NodeId,
            MetadataJson = JsonSerializer.Serialize(fence),
            OccurredAtUtc = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        services.ServiceProvider.GetService<FederationNodePollCadence>()?.Wake();
    }

    /// <summary>Reads the persisted admission for this exact authored intent.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal async Task<long?> ReadFirstShareFenceAsync(FederationPublicationIntent intent, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        return await ReadFirstShareFenceAsync(OpenControl(services), intent, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rejects a mismatched row instead of treating it as a share authorization.</summary>
    private static async Task<long?> ReadFirstShareFenceAsync(McpDbContext db, FederationPublicationIntent intent,
        CancellationToken cancellationToken)
    {
        var key = FirstShareKey(intent);
        var admission = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(row => row.AuditId == key, cancellationToken).ConfigureAwait(false);
        if (admission is null)
            return null;
        if (admission.SourceType != "FederationFirstShare" || admission.FederationOperationId != intent.Head ||
            admission.RequestId != intent.RequestId.ToString("D") || admission.Actor != intent.Actor ||
            admission.WorkspaceId != intent.Scope.ProjectId.ToString("D") || admission.CorrelationId != intent.Scope.NodeId ||
            admission.EntityKey != intent.Scope.Branch ||
            !long.TryParse(admission.MetadataJson, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var fence) || fence <= 0)
            throw new FederationHistoryException("request_id_conflict");

        return fence;
    }

    /// <summary>Keys the explicit admission separately from the automatic authored commit intent.</summary>
    private static string FirstShareKey(FederationPublicationIntent intent) =>
        Key(intent.Scope, $"first-share:{intent.RequestId:D}:{intent.Head}");

    /// <summary>Checks whether the exact pending intent already has a durable receipt.</summary>
    /// <remarks>2026-12-08: FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart and TEST-MCP-223.</remarks>
    internal async Task<bool> IsAcknowledgedAsync(FederationPublicationIntent intent, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        return await ReadReceiptAsync(OpenControl(services), intent, cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>Appends a receipt while the caller holds the same branch gate used to recover intents.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-003, TR-MCP-FEDERATION-002 and TEST-MCP-223.</remarks>
    internal async Task AcknowledgeAsync(FederationPublicationIntent intent, FederationPublicationReceipt receipt,
        CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var db = OpenControl(services);
        var metadata = JsonSerializer.Serialize(receipt.ReceiptId);
        var existing = await ReadReceiptAsync(db, intent, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.MetadataJson != metadata)
                throw new FederationHistoryException("request_id_conflict");
            return;
        }

        AddReceipt(db, intent, metadata);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Retires remaining local delivery of an already published request in one control-store save.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.
    /// The caller proves publication and holds the branch gate. Acknowledgment and cancellation persist together.</remarks>
    internal async Task<FederationPublicationCancellation> CancelRemainingAsync(FederationPublicationIntent intent,
        FederationHubPublicationReceipt proof, string actor, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var db = OpenControl(services);
        var prior = await ReadCancellationAsync(db, intent, proof, cancellationToken).ConfigureAwait(false);
        if (prior is not null)
            return prior;

        var receiptMetadata = JsonSerializer.Serialize(proof.ReceiptId.ToString("D"));
        var acknowledged = await ReadReceiptAsync(db, intent, cancellationToken).ConfigureAwait(false);
        if (acknowledged is null)
            AddReceipt(db, intent, receiptMetadata);
        else if (acknowledged.MetadataJson != receiptMetadata)
            throw new FederationHistoryException("request_id_conflict");

        var cancellation = new FederationPublicationCancellation(Guid.NewGuid(),
            acknowledged is null ? "cancelled_remaining_work" : "no_remaining_work", proof.ReceiptId);
        db.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = CancellationKey(intent, proof.HubEpoch),
            WorkspaceId = intent.Scope.ProjectId.ToString("D"),
            EntityKind = "FederationCommit",
            EntityKey = intent.Scope.Branch,
            Action = cancellation.Outcome,
            Actor = actor,
            SourceType = CancellationSource,
            RequestId = intent.RequestId.ToString("D"),
            FederationOperationId = intent.Head,
            CorrelationId = intent.Scope.NodeId,
            MetadataJson = JsonSerializer.Serialize(cancellation),
            OccurredAtUtc = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return cancellation;
    }

    /// <summary>Reads the exact cancellation outcome for publication proof from the observed hub epoch.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and TEST-MCP-229.</remarks>
    internal async Task<FederationPublicationCancellation?> ReadCancellationAsync(FederationPublicationIntent intent,
        FederationHubPublicationReceipt proof, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        return await ReadCancellationAsync(OpenControl(services), intent, proof, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the stored cancellation against the exact authored operation and hub receipt.</summary>
    private static async Task<FederationPublicationCancellation?> ReadCancellationAsync(McpDbContext db,
        FederationPublicationIntent intent, FederationHubPublicationReceipt proof, CancellationToken cancellationToken)
    {
        var key = CancellationKey(intent, proof.HubEpoch);
        var row = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(item => item.AuditId == key, cancellationToken).ConfigureAwait(false);
        if (row is null)
            return null;

        if (row.SourceType != CancellationSource || row.FederationOperationId != intent.Head ||
            row.RequestId != intent.RequestId.ToString("D") || row.WorkspaceId != intent.Scope.ProjectId.ToString("D") ||
            row.CorrelationId != intent.Scope.NodeId || row.EntityKey != intent.Scope.Branch || row.MetadataJson is null)
            throw new FederationHistoryException("request_id_conflict");
        var result = JsonSerializer.Deserialize<FederationPublicationCancellation>(row.MetadataJson);
        if (result is null || result.ReceiptId == Guid.Empty || result.PublicationReceiptId != proof.ReceiptId ||
            result.Outcome != row.Action || result.Outcome is not ("cancelled_remaining_work" or "no_remaining_work"))
            throw new FederationHistoryException("request_id_conflict");
        return result;
    }

    /// <summary>Adds an acknowledgment to the caller's control-store save.</summary>
    private void AddReceipt(McpDbContext db, FederationPublicationIntent intent, string metadata)
    {
        db.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = ReceiptKey(intent),
            WorkspaceId = intent.Scope.ProjectId.ToString("D"),
            EntityKind = "FederationCommit",
            EntityKey = intent.Scope.Branch,
            Action = "publication_acknowledged",
            Actor = intent.Actor,
            SourceType = ReceiptSource,
            RequestId = intent.RequestId.ToString("D"),
            FederationOperationId = intent.Head,
            CorrelationId = intent.Scope.NodeId,
            MetadataJson = metadata,
            OccurredAtUtc = clock.GetUtcNow(),
        });
    }

    /// <summary>Reads only the receipt for the supplied scope, request and immutable native hash.</summary>
    private static async Task<DataAuditLogEntity?> ReadReceiptAsync(
        McpDbContext db, FederationPublicationIntent intent, CancellationToken cancellationToken)
    {
        var key = ReceiptKey(intent);
        var receipt = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(row => row.AuditId == key, cancellationToken).ConfigureAwait(false);
        if (receipt is not null && (receipt.SourceType != ReceiptSource || receipt.FederationOperationId != intent.Head ||
            receipt.RequestId != intent.RequestId.ToString("D") || receipt.Actor != intent.Actor ||
            receipt.WorkspaceId != intent.Scope.ProjectId.ToString("D") || receipt.CorrelationId != intent.Scope.NodeId ||
            receipt.EntityKey != intent.Scope.Branch || string.IsNullOrWhiteSpace(receipt.MetadataJson)))
            throw new FederationHistoryException("request_id_conflict");

        return receipt;
    }

    /// <summary>Opens host-local control storage outside the versioned project route.</summary>
    private static McpDbContext OpenControl(AsyncServiceScope services)
    {
        var db = services.ServiceProvider.GetRequiredService<McpDbContext>();
        if (db.ProjectRoute is not null || !db.Database.IsRelational())
            throw new InvalidOperationException("Federation commit intents require the unversioned control store.");

        return db;
    }

    /// <summary>Allocates a receipt key separate from the immutable intent at the same hash.</summary>
    private static string ReceiptKey(FederationPublicationIntent intent) => Key(intent.Scope, "publication:" + intent.Head);

    /// <summary>Keys exact-operation cancellation to the observed hub epoch.</summary>
    private static string CancellationKey(FederationPublicationIntent intent, Guid epoch) =>
        Key(intent.Scope, $"publication-cancel:{intent.RequestId:D}:{intent.Head}:{epoch:D}");

    /// <summary>Creates an immutable key that does not depend on control-provider collation.</summary>
    private static string Key(FederationBranchScope scope, string commitHash) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { scope, commitHash })));
}

/// <summary>Records the result of cancelling remaining work for a separately proven publication.</summary>
/// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
internal sealed record FederationPublicationCancellation(Guid ReceiptId, string Outcome, Guid PublicationReceiptId);
