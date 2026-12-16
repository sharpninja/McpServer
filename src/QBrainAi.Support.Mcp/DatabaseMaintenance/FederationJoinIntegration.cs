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
            requestId = CreateMergeId(isolated, imported.ManifestHash, main.Head, imported.ImportedHead);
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

    /// <summary>Recovers the current isolated reviewed merge using its native identity and existing durable intent.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit and FR-MCP-187 ac-JoinCutoverRequiresReviewedMain;
    /// TR-MCP-FEDERATION-008/014; TEST-MCP-229/235. The normal poll cycle recovers an interrupted migration without a new operator action.</remarks>
    internal async Task<FederationPublicationReceipt?> RecoverPendingAsync(FederationProjectRoute isolated,
        IFederationPublicationTransport transport, CancellationToken cancellationToken)
    {
        if (!transport.IsAvailable || isolated.Branch != "main" || isolated.CreatorTag is not { } tag)
            return null;

        await using var context = isolated.CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)context.Database.GetDbConnection();
        var state = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        if (state.Dirty)
            return null;

        var message = await FederationSeedExecutor.ScalarAsync(connection,
            "SELECT message FROM dolt_log WHERE commit_hash = @head", cancellationToken, ("@head", state.Head))
            .ConfigureAwait(false) as string;
        const string mergePrefix = "Merge reviewed migration ";
        var firstLine = message?.Split('\n', 2)[0];
        if (firstLine is null || !firstLine.StartsWith(mergePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(firstLine.AsSpan(mergePrefix.Length), "D", out var migration))
            return null;

        var branch = $"migration/{tag}/{migration:D}";
        var head = await FederationSeedExecutor.ScalarAsync(connection,
            "SELECT hash FROM dolt_branches WHERE name = @branch", cancellationToken, ("@branch", branch))
            .ConfigureAwait(false) as string;
        if (!FederationHistorySql.IsHash(head) ||
            !await FederationJoinReviewedMain.ReadMergeAsync(connection, isolated.Scope, state.Head, head!, cancellationToken)
                .ConfigureAwait(false))
            return null;

        var sourceMessage = await FederationSeedExecutor.ScalarAsync(connection,
            "SELECT message FROM dolt_log WHERE commit_hash = @head", cancellationToken, ("@head", head!))
            .ConfigureAwait(false) as string;
        var sourcePrefix = $"Join migration {migration:D} using manifest ";
        if (sourceMessage is null || !sourceMessage.StartsWith(sourcePrefix, StringComparison.Ordinal))
            return null;

        var manifest = sourceMessage[sourcePrefix.Length..];
        if (manifest.Length != 64 || !manifest.All(char.IsAsciiHexDigit))
            return null;

        var parent = await FederationSeedExecutor.ScalarAsync(connection,
            "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash = @head AND parent_index = 0",
            cancellationToken, ("@head", state.Head)).ConfigureAwait(false) as string;
        if (!FederationHistorySql.IsHash(parent))
            return null;

        var authored = await FederationHistorySql.ReadAuthoredIntentsAsync(connection, isolated.Scope, cancellationToken)
            .ConfigureAwait(false);
        var expectedId = CreateMergeId(isolated, manifest, parent!, head!);
        var intent = authored.SingleOrDefault(item => item.Head == state.Head && item.RequestId == expectedId);
        if (intent is null || await intents.IsAcknowledgedAsync(intent, cancellationToken).ConfigureAwait(false))
            return null;

        await using (var gate = await leases.EnterAsync(isolated.Scope, cancellationToken).ConfigureAwait(false))
            await intents.RecordAsync(intent.Scope, intent.Head, intent.RequestId, intent.Actor, cancellationToken).ConfigureAwait(false);

        return await publication.DeliverAsync(intent, transport, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Derives a stable native merge request over the reviewed manifest and its exact two parents.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static Guid CreateMergeId(FederationProjectRoute route, string manifest, string main, string imported)
    {
        var digest = FederationMigrationRowDigest.HashRow("join-normal-merge-v1",
            [route.ProjectId.ToString("D"), route.NodeId, manifest, main, imported]);
        return new Guid(Convert.FromHexString(digest[..32]));
    }
}
