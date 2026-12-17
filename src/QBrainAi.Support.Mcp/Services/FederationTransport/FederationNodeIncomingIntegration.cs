using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Prepares incoming history privately and asks the branch owner to advance to the verified candidate.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
/// FR-MCP-180 ac-CleanMergeCanFailDomainValidation, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
/// TR-MCP-FEDERATION-005/007/016 and TEST-MCP-226/228/237.</remarks>
internal sealed class FederationNodeIncomingIntegration(FederationNodeControlClient control, FederationIncomingOwnerApply ownerApply,
    FederationReviewControlStore reviews, FederationPublishedObservationStore observations, string reviewRoot)
{
    /// <summary>Applies clean history or acknowledges a conflict after both private archives and the exact receipt exist.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// 2026-12-17: FR-MCP-188 ac-PluginEffectBoundary and TEST-MCP-236. Retains provenance for a verified incoming head.</remarks>
    /// <returns>The committed state, an open review, or neither if the captured owner snapshot was no longer current.</returns>
    internal async Task<(FederationHistoryState? State, Guid? Review)> IntegrateAsync(FederationProjectRoute route,
        FederationHistoryState captured, string incomingHead, CancellationToken cancellationToken,
        Guid epoch = default, FederationSchemaRelease? schemaRelease = null, long? desiredGeneration = null)
    {
        if (captured.Dirty)
            throw new FederationHistoryException("waiting_local_work");

        var existing = await reviews.FindAsync(route.Scope, captured.Head, incomingHead, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
            return (null, existing.Id);

        var pending = await reviews.FindPendingAsync(route.Scope, captured.Head, incomingHead, cancellationToken).ConfigureAwait(false);
        if (pending is not null)
            return (null, await DeliverReviewAsync(route, pending, cancellationToken).ConfigureAwait(false));

        var operation = Directory.CreateTempSubdirectory("qbrain-fed-incoming-");
        try
        {
            var capturedArchive = operation.CreateSubdirectory("captured");
            await using (var database = route.CreateUntrackedContext())
            {
                await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                var connection = (MySqlConnection)database.Database.GetDbConnection();
                var current = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
                if (current.Dirty)
                    throw new FederationHistoryException("waiting_local_work");
                if (current != captured)
                    return default;

                await using var transfer = new FederationDetachedRefTransfer(connection, capturedArchive, ownsSnapshot: false);
                await transfer.PushAsync(connection, route.Branch, cancellationToken).ConfigureAwait(false);
            }

            var handoff = operation.CreateSubdirectory("handoff");
            var storage = operation.CreateSubdirectory("stage");
            await using var stage = await control.OpenIncomingAsync(route, storage, cancellationToken).ConfigureAwait(false);
            (string Branch, string Head) candidate;
            try
            {
                candidate = await FederationIncomingCandidateBuilder.BuildAsync(route, stage.ConnectionString,
                    capturedArchive, captured.Head, incomingHead, handoff, cancellationToken, epoch, schemaRelease)
                    .ConfigureAwait(false);
            }
            catch (FederationHistoryException error) when (error.Code == "incompatible_schema" && epoch != Guid.Empty)
            {
                // 2026-12-13: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TEST-MCP-229.
                FederationSchemaRelease? verified = null;
                if (schemaRelease is not null)
                {
                    await using var isolated = new MySqlConnection(stage.BranchConnectionString);
                    await isolated.OpenAsync(cancellationToken).ConfigureAwait(false);
                    verified = await FederationSchemaReleaseProof.ResolveRequiredAsync(isolated, route.Scope, incomingHead,
                        epoch, captured.Head, schemaRelease, cancellationToken).ConfigureAwait(false);
                }

                await reviews.RecordIncompatibleSchemaAsync(route.Scope, captured.Head, incomingHead, epoch,
                    verified, cancellationToken, desiredGeneration).ConfigureAwait(false);
                throw;
            }
            catch (FederationHistoryException error) when (error.Code is "dependency_cycle" or "needs_review")
            {
                var archive = Directory.CreateDirectory(Path.Combine(reviewRoot, route.ProjectId.ToString("N"),
                    Guid.NewGuid().ToString("N")));
                var review = await FederationIncomingCandidateBuilder.ArchiveConflictAsync(route, stage.ConnectionString,
                    capturedArchive, captured.Head, incomingHead, archive, cancellationToken).ConfigureAwait(false);
                pending = await reviews.RecordPendingAsync(route.Scope, review, archive, cancellationToken).ConfigureAwait(false);
                return (null, await DeliverReviewAsync(route, pending, cancellationToken).ConfigureAwait(false));
            }

            Func<CancellationToken, Task>? prepareObservation = epoch != Guid.Empty && candidate.Head == incomingHead
                ? token => observations.RecordIncomingAdvanceAsync(route.Scope, epoch, incomingHead, token)
                : null;
            var state = await ownerApply.TryAdvanceAsync(route, captured, handoff, candidate.Branch, candidate.Head,
                cancellationToken, prepareObservation).ConfigureAwait(false);
            return (state, null);
        }
        finally
        {
            operation.Delete(recursive: true);
        }
    }

    /// <summary>Uses the existing detached archive and normal owner gate for an operator-authorized schema merge.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. The source is the shared clone; the owner destination can stay private.</remarks>
    internal async Task AdoptSchemaAsync(FederationProjectRoute route, string sourceBranch, string sourceConnection,
        FederationSchemaRelease release, FederationHistoryState captured, CancellationToken cancellationToken)
    {
        var root = Directory.CreateTempSubdirectory("qbrain-fed-schema-owner-");
        try
        {
            var ownerArchive = root.CreateSubdirectory("owner");
            await using (var database = route.CreateUntrackedContext())
            {
                await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                var connection = (MySqlConnection)database.Database.GetDbConnection();
                var current = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
                if (current.Dirty)
                    throw new FederationHistoryException("waiting_local_work");
                if (current != captured)
                    throw new FederationHistoryException("head_changed");

                await using var transfer = new FederationDetachedRefTransfer(connection, ownerArchive, ownsSnapshot: false);
                await transfer.PushAsync(connection, route.Branch, cancellationToken).ConfigureAwait(false);
            }

            var handoff = root.CreateSubdirectory("handoff");
            var candidate = await FederationIncomingCandidateBuilder.BuildSchemaCatchUpAsync(route, sourceBranch,
                sourceConnection, ownerArchive, captured.Head, release, handoff, cancellationToken).ConfigureAwait(false);
            var applied = await ownerApply.TryAdvanceAsync(route, captured, handoff, candidate.Branch, candidate.Head,
                cancellationToken).ConfigureAwait(false);
            if (applied is not null && await reviews.HasWaitingTargetAsync(route.Scope, release.Commit, cancellationToken)
                    .ConfigureAwait(false))
                await reviews.ClearWaitingAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Fetches the exact incoming target without opening the owning project's catalog or moving a live ref.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-DirtyBranchDefersApply,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal async Task VerifyWaitingTargetAsync(FederationProjectRoute route, string incomingHead,
        CancellationToken cancellationToken)
    {
        var operation = Directory.CreateTempSubdirectory("qbrain-fed-waiting-");
        try
        {
            await using var stage = await control.OpenIncomingAsync(route, operation, cancellationToken).ConfigureAwait(false);
            await using var connection = new MySqlConnection(stage.BranchConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var fetched = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
            if (fetched.Head != incomingHead || fetched.Dirty)
                throw new FederationHistoryException("head_changed");
        }
        finally
        {
            operation.Delete(recursive: true);
        }
    }

    /// <summary>Records the actionable local review after the hub returns the bound receipt.</summary>
    /// <remarks>The pending archive and identity are retained across interrupted delivery or a lost receipt.</remarks>
    private async Task<Guid> DeliverReviewAsync(FederationProjectRoute route, FederationPendingReview pending,
        CancellationToken cancellationToken)
    {
        var receipt = await control.RetainReviewAsync(route, pending.Review, pending.ArchivePath, cancellationToken)
            .ConfigureAwait(false);
        var review = await reviews.RecordAsync(route.Scope, pending.Review with { HubReceiptId = receipt.ReceiptId }, cancellationToken)
            .ConfigureAwait(false);
        return review.Id;
    }
}