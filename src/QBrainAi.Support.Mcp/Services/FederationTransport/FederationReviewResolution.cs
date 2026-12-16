using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Creates one authorized resolution of the exact local and incoming histories.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed class FederationReviewResolution(FederationReviewControlStore reviews, FederationNodeControlClient control,
    FederationLocalHistoryService history, FederationIncomingOwnerApply owner, FederationNodePollCadence cadence)
{
    /// <summary>Records a resolution only after validating both current heads and observing the new committed owner state.</summary>
    internal async Task<FederationLocalCommitResult> ResolveAsync(FederationProjectRoute route, Guid reviewId,
        FederationBranchEditToken token, string actor, FederationReviewResolveRequest request, CancellationToken cancellationToken)
    {
        if (reviewId == Guid.Empty || request.RequestId == Guid.Empty ||
            !FederationHistorySql.IsHash(request.LocalHead) || !FederationHistorySql.IsHash(request.IncomingHead) ||
            request.Choice is not ("keep_local" or "take_incoming"))
            throw new FederationHistoryException("invalid_request");

        var review = await reviews.GetArchiveAsync(route.Scope, reviewId, cancellationToken).ConfigureAwait(false);
        if (review.LocalHead != request.LocalHead || review.IncomingHead != request.IncomingHead)
            throw new FederationHistoryException("stale_review");

        var payload = JsonSerializer.SerializeToUtf8Bytes(new { kind = "review", route.Scope, reviewId, actor, request });
        var trailer = new FederationCommitTrailer(route.ProjectId, route.NodeId, route.Branch, request.RequestId,
            review.LocalHead, Convert.ToHexString(SHA256.HashData(payload))) { IncomingIntegration = true };
        var replay = await owner.FindReviewReplayAsync(route, trailer, cancellationToken).ConfigureAwait(false);
        var result = replay ?? await ApplyAsync(route, token, actor, request.Choice, review, trailer, cancellationToken)
            .ConfigureAwait(false);

        await reviews.RecordResolutionAsync(route.Scope, reviewId, new(request.RequestId, request.LocalHead,
            request.IncomingHead, request.Choice, actor, result.CommitHash), CancellationToken.None).ConfigureAwait(false);
        await history.RecordMergeAsync(route.Scope, result.CommitHash, request.RequestId, actor).ConfigureAwait(false);
        cadence.Wake();
        return result;
    }

    /// <summary>Builds in isolation from the authorized immutable inputs and applies through the existing owning lease.</summary>
    private async Task<FederationLocalCommitResult> ApplyAsync(FederationProjectRoute route, FederationBranchEditToken token,
        string actor, string choice, FederationArchivedConflict review, FederationCommitTrailer trailer,
        CancellationToken cancellationToken)
    {
        var status = await history.StatusAsync(route, cancellationToken).ConfigureAwait(false);
        if (status.Local.Head != review.LocalHead)
            throw new FederationHistoryException("stale_review");
        if (status.Local.Dirty)
            throw new FederationHistoryException("waiting_local_work");
        await VerifyIncomingAsync(route, review.IncomingHead, cancellationToken).ConfigureAwait(false);

        var operation = Directory.CreateTempSubdirectory("qbrain-fed-resolve-");
        try
        {
            var snapshot = operation.CreateSubdirectory("local");
            await using (var database = route.CreateUntrackedContext())
            {
                await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                var connection = (MySqlConnection)database.Database.GetDbConnection();
                if (await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false) != status.Local)
                    throw new FederationHistoryException("stale_review");

                await using var transfer = new FederationDetachedRefTransfer(connection, snapshot, ownsSnapshot: false);
                await transfer.PushAsync(connection, route.Branch, cancellationToken).ConfigureAwait(false);
            }

            var handoff = operation.CreateSubdirectory("handoff");
            await using var stage = await control.OpenIncomingAsync(route, operation.CreateSubdirectory("stage"), cancellationToken)
                .ConfigureAwait(false);
            var (branch, head) = await FederationIncomingCandidateBuilder.BuildReviewedAsync(route, stage.ConnectionString,
                snapshot, review, handoff, trailer, choice, actor, history, cancellationToken).ConfigureAwait(false);
            return await owner.AdvanceReviewedAsync(route, token, status.Local, trailer, handoff, branch, head,
                ct => VerifyIncomingAsync(route, review.IncomingHead, ct), cancellationToken).ConfigureAwait(false);
        }
        catch (FederationHistoryException error) when (error.Code == "head_changed")
        {
            throw new FederationHistoryException("stale_review");
        }
        finally
        {
            operation.Delete(recursive: true);
        }
    }

    /// <summary>Compares the authoritative published subscription head while the owner gate is held at final admission.</summary>
    private async Task VerifyIncomingAsync(FederationProjectRoute route, string expected, CancellationToken cancellationToken)
    {
        if (await control.ReadReviewIncomingHeadAsync(route, cancellationToken).ConfigureAwait(false) != expected)
            throw new FederationHistoryException("stale_review");
    }
}

/// <summary>Binds the exact decision and immutable review heads to the operator request used for replay.</summary>
/// <param name="RequestId">Stable operation identity for an exact retry.</param>
/// <param name="LocalHead">Local head shown in the authorized preview.</param>
/// <param name="IncomingHead">Authoritative incoming head shown in the authorized preview.</param>
/// <param name="Choice">Either keep_local or take_incoming for native row conflicts.</param>
/// <remarks>2026-12-13: FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007/010 and TEST-MCP-228.</remarks>
public sealed record FederationReviewResolveRequest(Guid RequestId, string LocalHead, string IncomingHead, string Choice);