using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Storage.Database;
namespace QBrainAi.Support.Mcp.Services;

internal sealed partial class FederationNodePollingWorker
{
    /// <summary>Applies the exact operator-authorized hub release to local branches, including unpublished ones.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. Uses the existing pinned read grant; local feature names are not sent to the hub.</remarks>
    private async Task<bool> CatchUpProjectSchemaAsync(FederationProjectRoute project, CancellationToken cancellationToken)
    {
        if (maintenance is null || !control.HasIncomingTransport(project.ProjectId))
            return false;

        try
        {
            await maintenance.WithCompletedSchemaUpgradeAsync(project, (receipt, token) =>
                CatchUpLocalBranchesAsync(project, receipt, token), cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (FederationHistoryException error)
        {
            LogPollFailure(logger, project.ProjectId, error.Code);
            return error.Code is "remote_unavailable" or "identity_unavailable";
        }
        catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
        {
            LogPollFailure(logger, project.ProjectId, "remote_unavailable");
            return true;
        }
    }

    /// <summary>Verifies the named release in shared history, then integrates only that release on each eligible branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-FeatureBranchSchemaCatchUp and TEST-MCP-234. The normal per-branch
    /// owner gate revalidates roots, concurrent heads, and admitted edits before moving the selected ref.</remarks>
    private async Task CatchUpLocalBranchesAsync(FederationProjectRoute project, FederationMaintenanceAttestation receipt,
        CancellationToken cancellationToken)
    {
        var schemaHead = receipt.Request.ExpandHead!;
        var pending = new List<(FederationProjectRoute Route, FederationHistoryState State, bool Blocked)>();
        var names = await FederationBranchLifecycleService.ListBranchNamesAsync(project, cancellationToken).ConfigureAwait(false);
        foreach (var name in names)
        {
            var route = project.ForBranch(name);
            var (state, blocked) = await history.CaptureIncomingAsync(route, cancellationToken).ConfigureAwait(false);
            await using var database = route.CreateUntrackedContext();
            await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var connection = (MySqlConnection)database.Database.GetDbConnection();
            if (!await FederationIncomingCandidateBuilder.HasAdoptedSchemaAsync(connection, state.Head, schemaHead,
                    cancellationToken).ConfigureAwait(false))
                pending.Add((route, state, blocked));
        }

        if (pending.Count == 0)
            return;

        var operation = Directory.CreateTempSubdirectory("qbrain-fed-schema-catch-up-");
        try
        {
            await using var stage = await control.OpenIncomingAsync(project, operation.CreateSubdirectory("source"), cancellationToken)
                .ConfigureAwait(false);
            var release = await FederationIncomingCandidateBuilder.VerifySchemaSourceAsync(project, stage.BranchConnectionString,
                receipt.Request.TargetSchemaVersion, schemaHead, cancellationToken).ConfigureAwait(false);

            foreach (var (route, state, blocked) in pending)
            {
                if (blocked)
                {
                    await reviews.RecordWaitingAsync(route.Scope, schemaHead, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    await incoming.AdoptSchemaAsync(route, project.Branch, stage.ConnectionString, release, state,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (FederationHistoryException error) when (error.Code == "waiting_local_work")
                {
                    await reviews.RecordWaitingAsync(route.Scope, schemaHead, cancellationToken).ConfigureAwait(false);
                }
                catch (FederationHistoryException error) when (error.Code is "incompatible_schema" or "needs_review" or "head_changed")
                {
                    LogPollFailure(logger, project.ProjectId, error.Code);
                }
            }
        }
        finally
        {
            operation.Delete(recursive: true);
        }
    }
}
