using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Reuses the normal branch merge and durable publication path for an isolated reviewed migration.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-JoinCutoverRequiresReviewedMain;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. A local merge alone never qualifies as reviewed and published main.</remarks>
internal sealed class FederationJoinIntegration(FederationBranchEditLeaseStore leases,
    FederationBranchLifecycleService branches, FederationCommitIntentStore intents, FederationPublicationRecovery publication)
{
    /// <summary>Integrates the verified J1, then delivers or reconciles the exact authored merge intent.</summary>
    internal async Task<FederationPublicationReceipt> CompleteAsync(FederationProjectRoute isolated,
        FederationJoinExecutionReceipt imported, FederationJoinBase baseline, string actor,
        IFederationPublicationTransport transport, CancellationToken cancellationToken)
    {
        await using var context = isolated.CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)context.Database.GetDbConnection();
        if (isolated.Branch != "main" || imported.ProjectId != isolated.ProjectId || baseline.ProjectId != isolated.ProjectId ||
            imported.SeedHead != baseline.SeedHead || !FederationHistorySql.IsHash(imported.ImportedHead) ||
            !FederationHistorySql.IsHash(baseline.PublishedHead))
            throw new InvalidOperationException("invalid_migration_scope");

        var main = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        if (main.Dirty)
            throw new FederationHistoryException("waiting_local_work");

        var review = await FederationJoinReviewedMain.ReadMergeAsync(connection, isolated.Scope, main.Head,
            imported.ImportedHead, cancellationToken).ConfigureAwait(false);
        string head;
        Guid requestId;
        if (review)
        {
            head = main.Head;
            requestId = Guid.Empty;
        }
        else
        {
            if (main.Head != baseline.PublishedHead || main.Head == imported.ImportedHead)
                throw new FederationHistoryException("head_changed");

            var session = "migration-" + imported.MigrationId.ToString("N");
            var lease = await leases.RequestAsync(context, session, TimeSpan.FromMinutes(2), cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var digest = FederationMigrationRowDigest.HashRow("join-normal-merge-v1",
                [isolated.ProjectId.ToString("D"), isolated.NodeId, imported.ManifestHash, main.Head, imported.ImportedHead]);
            requestId = new Guid(Convert.FromHexString(digest[..32]));
            var command = new FederationBranchMergeRequest(requestId, imported.Branch, isolated.Branch,
                imported.ImportedHead, main.Head, lease.Fence, $"Merge reviewed migration {imported.MigrationId:D}");
            var merged = await branches.MergeAsync(isolated, new(session, lease.Fence), actor, command, cancellationToken)
                .ConfigureAwait(false);
            head = merged.CommitHash;
        }

        var authored = await FederationHistorySql.ReadAuthoredIntentsAsync(connection, isolated.Scope, cancellationToken)
            .ConfigureAwait(false);
        var intent = authored.SingleOrDefault(item => item.Head == head);
        if (intent is null || (requestId != Guid.Empty && intent.RequestId != requestId))
            throw new InvalidOperationException("migration_verification_failed");

        await using (var gate = await leases.EnterAsync(isolated.Scope, cancellationToken).ConfigureAwait(false))
            await intents.RecordAsync(intent.Scope, intent.Head, intent.RequestId, intent.Actor, cancellationToken).ConfigureAwait(false);

        if (!transport.IsAvailable)
            throw new FederationHistoryException("remote_unavailable");
        return await publication.DeliverAsync(intent, transport, cancellationToken).ConfigureAwait(false);
    }
}
