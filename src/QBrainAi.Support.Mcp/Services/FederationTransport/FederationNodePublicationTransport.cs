using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Delivers one committed node intent through the pinned native upload and guarded hub acceptance.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote/ac-ConcurrentPublishPreservesBothHistories,
/// FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TR-MCP-FEDERATION-005/008, TEST-MCP-226/229.</remarks>
internal sealed class FederationNodePublicationTransport(FederationProjectRoute route, FederationNodeControlClient control)
    : IFederationPublicationTransport
{
    /// <inheritdoc />
    public bool IsAvailable => control.HasPublicationTransport(route.ProjectId);

    /// <summary>Verifies the exact hub response and keeps an unacknowledged intent eligible for replay.</summary>
    public async Task<FederationPublicationReceipt> PublishAsync(FederationPublicationIntent intent, CancellationToken cancellationToken)
    {
        if (intent.Scope != route.Scope || intent.RequestId == Guid.Empty || !FederationHistorySql.IsHash(intent.Head))
            throw new FederationHistoryException("invalid_request");

        var recovery = intent.RecoveryEpoch is { } recoveryEpoch && intent.RecoveryExpectedHead is { } recoveryHead
            ? new FederationRestoredPublicationTarget(recoveryEpoch, recoveryHead)
            : null;
        var firstShare = intent.FirstShareFence is { } fence
            ? new FederationFirstShareAuthorization(intent.Actor, fence)
            : null;
        var proposal = new FederationPublicationProposal(route.ProjectId, route.Branch, intent.RequestId, intent.Head, recovery, firstShare);
        var grant = await control.IssuePublishGrantAsync(route, cancellationToken, requireControl: firstShare is not null)
            .ConfigureAwait(false);
        var prepared = await control.PreparePublicationAsync(proposal, grant, cancellationToken).ConfigureAwait(false);
        var command = prepared.Command;
        if (prepared.ContractVersion != 1 || command is null || command.ProjectId != proposal.ProjectId ||
            command.Branch != proposal.Branch || command.RequestId != proposal.RequestId ||
            command.CandidateHead != proposal.CandidateHead || !FederationHistorySql.IsHash(command.ExpectedPublishedHead) ||
            command.HubEpoch == Guid.Empty)
            throw new FederationHistoryException("remote_unavailable");

        // 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
        // Restore publication is valid only against the epoch and head proved at selection.
        if (intent.RecoveryEpoch is { } epoch && command.HubEpoch != epoch)
            throw new FederationHistoryException("hub_epoch_changed");
        if (intent.RecoveryExpectedHead is { } expected && command.ExpectedPublishedHead != expected)
            throw new FederationHistoryException("head_changed");

        var receipt = prepared.Receipt;
        if (receipt is null)
        {
            if (prepared.WirePath is not { } selector)
                throw new FederationHistoryException("remote_unavailable");
            var remote = control.ResolveUpload(route.ProjectId, selector);
            var archive = Directory.CreateTempSubdirectory("qbrain-node-commit-");
            try
            {
                await ExportBranchAsync(archive.FullName, cancellationToken).ConfigureAwait(false);
                // 2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
                var uploadGrant = await control.IssuePublishGrantAsync(route, cancellationToken, command.RequestId,
                    requireControl: firstShare is not null).ConfigureAwait(false);
                await FederationInitialCloneService.PushArchivedCandidateAsync(archive.FullName, route.Branch, command.CandidateHead,
                    remote, _ => ValueTask.FromResult<string?>(uploadGrant), cancellationToken).ConfigureAwait(false);
                receipt = await control.AcceptPublicationAsync(command, grant, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                archive.Delete(recursive: true);
            }
        }

        if (receipt.RequestId != command.RequestId || receipt.HubEpoch != command.HubEpoch ||
            receipt.PublishedHead != command.CandidateHead || receipt.PublishedGeneration <= 0 || receipt.ReceiptId == Guid.Empty)
            throw new FederationHistoryException("remote_unavailable");
        return new(intent.Scope, intent.Head, intent.RequestId, receipt.ReceiptId.ToString("D"));
    }

    /// <summary>Copies only committed native history to a private archive without changing the node's refs or working set.</summary>
    private async Task ExportBranchAsync(string archive, CancellationToken cancellationToken)
    {
        await using var context = route.CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)context.Database.GetDbConnection();
        var alias = "fed-node-export-" + Guid.NewGuid().ToString("N");
        await using var command = connection.CreateCommand();
        command.CommandText = "CALL DOLT_REMOTE('add', @alias, @archive)";
        command.Parameters.AddWithValue("@alias", alias);
        command.Parameters.AddWithValue("@archive", new Uri(archive).AbsoluteUri);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            command.CommandText = "CALL DOLT_PUSH(@alias, @branch)";
            command.Parameters.AddWithValue("@branch", route.Branch);
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (result is null || Convert.ToInt64(result, CultureInfo.InvariantCulture) != 0)
                throw new FederationHistoryException("remote_unavailable");
        }
        finally
        {
            command.CommandText = "CALL DOLT_REMOTE('remove', @alias)";
            await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
