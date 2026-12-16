using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Records a hub review receipt after all native review refs are present in a server-only archive.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TR-MCP-FEDERATION-007 and TEST-MCP-228.
/// This ledger is local operational state and is not included in the outbound audit envelopes.</remarks>
internal sealed class FederationHubReviewReceiptStore(IServiceScopeFactory scopes, TimeProvider clock, string retentionRoot)
{
    private const string Source = "FederationRetainedReview";

    /// <summary>Verifies and retains the pinned objects before returning an idempotent scoped receipt.</summary>
    /// <remarks>The caller holds the configured ingress gate also used by native transfer writers.</remarks>
    internal async Task<FederationRetainedReviewReceipt> RetainAsync(FederationBranchScope scope,
        FederationArchivedConflict review, string actor, string inspectionConnection, string uploadedArchive,
        CancellationToken cancellationToken)
    {
        _ = review.ReadPins();
        var binding = new FederationReviewReceiptBinding(scope.ProjectId, scope.NodeId, scope.Branch, review.Id,
            review.BaseHead, review.LocalHead, review.IncomingHead, review.CandidateHead);
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            source = Source, scope.ProjectId, scope.NodeId, ReviewId = review.Id,
        })));

        await using var services = scopes.CreateAsyncScope();
        var database = services.ServiceProvider.GetRequiredService<McpDbContext>();
        if (database.ProjectRoute is not null || !database.Database.IsRelational())
            throw new FederationHistoryException("remote_unavailable");

        var receiptRow = await database.DataAuditLogs.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.SourceType == Source && item.AuditId == key, cancellationToken).ConfigureAwait(false);
        await using var inspection = new MySqlConnection(
            new MySqlConnectionStringBuilder(inspectionConnection) { Pooling = false }.ConnectionString);
        if (receiptRow is not null)
        {
            if (receiptRow.MetadataJson is null ||
                JsonSerializer.Deserialize<FederationRetainedReviewArchive>(receiptRow.MetadataJson)
                    is not { Receipt: { } previous, ArchivePath: { Length: > 0 } archive })
                throw new FederationHistoryException("remote_unavailable");
            if (previous.Binding != binding)
                throw new FederationHistoryException("request_id_conflict");

            await inspection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await FederationReviewArchiveRetention.VerifyRetainedAsync(inspection, new(archive), review, cancellationToken)
                .ConfigureAwait(false);
            return previous;
        }

        var work = Directory.CreateDirectory(Path.Combine(retentionRoot, scope.ProjectId.ToString("N"),
            key, Guid.NewGuid().ToString("N")));
        await inspection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await FederationReviewArchiveRetention.CopyVerifiedAsync(inspection, new(uploadedArchive), work, review, cancellationToken)
            .ConfigureAwait(false);
        await FederationReviewArchiveRetention.VerifyRetainedAsync(inspection, work, review, cancellationToken)
            .ConfigureAwait(false);

        // Only the server persists the archive location. The wire receipt carries immutable scope and heads.
        var receipt = new FederationRetainedReviewReceipt(Guid.NewGuid(), binding);
        database.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = key, WorkspaceId = scope.ProjectId.ToString("D"), EntityKind = Source,
            EntityKey = scope.Branch, SourceType = Source, CorrelationId = scope.NodeId,
            RequestId = review.Id.ToString("D"), Action = "review_retained", Actor = actor,
            OccurredAtUtc = clock.GetUtcNow(),
            MetadataJson = JsonSerializer.Serialize(new FederationRetainedReviewArchive(receipt, work.FullName)),
        });
        await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return receipt;
    }

    /// <summary>Pairs the externally readable receipt with the operation-owned private archive location.</summary>
    private sealed record FederationRetainedReviewArchive(FederationRetainedReviewReceipt Receipt, string ArchivePath);
}

/// <summary>Exact authenticated origin, review identity and native commit hashes verified by the hub.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed record FederationReviewReceiptBinding(Guid ProjectId, string NodeId, string Branch, Guid ReviewId,
    string BaseHead, string LocalHead, string IncomingHead, string CandidateHead);

/// <summary>Durable proof of one private review archive, scoped to one project, node, branch and exact native roots.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed record FederationRetainedReviewReceipt(Guid ReceiptId, FederationReviewReceiptBinding Binding);