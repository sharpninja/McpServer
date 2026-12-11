using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Polls registered projects and acknowledges only an independently verified local commit.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 and FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess,
/// TR-MCP-FEDERATION-006/008, TEST-MCP-227/229. Incoming application owns its native branch integration.</remarks>
internal sealed partial class FederationNodePollingWorker(FederationProjectCatalog projects, FederationNodeControlClient control,
    FederationLocalHistoryService history, FederationNodePollCadence cadence, FederationAuditDispatcher audit,
    FederationPublicationRecovery publication, ILogger<FederationNodePollingWorker> logger)
    : BackgroundService
{
    private readonly Dictionary<FederationBranchScope, WorkerFence> _fences = [];

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        do
        {
            var transient = false;
            foreach (var project in projects.LocalRoutes)
            {
                transient |= await PollProjectAsync(project, stoppingToken).ConfigureAwait(false);
                transient |= await DispatchAuditAsync(project, stoppingToken).ConfigureAwait(false);
                if (control.HasPublicationTransport(project.ProjectId))
                    transient |= await DispatchPublicationAsync(project, stoppingToken).ConfigureAwait(false);
            }

            var delay = cadence.NextDelay(transient, Random.Shared.NextDouble());
            await cadence.WaitAsync(delay, stoppingToken).ConfigureAwait(false);
        } while (!stoppingToken.IsCancellationRequested);
    }

    /// <summary>Delivers durable audit events independently of versioned synchronization or a local commit.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent, TEST-MCP-232.</remarks>
    private async Task<bool> DispatchAuditAsync(FederationProjectRoute project, CancellationToken cancellationToken)
    {
        try
        {
            await audit.DispatchAsync(project, control.CreateAuditTransport(project), cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (FederationHistoryException exception)
        {
            LogAuditFailure(logger, project.ProjectId, exception.Code);
            return exception.Code is "remote_unavailable" or "identity_unavailable";
        }
        catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
        {
            LogAuditFailure(logger, project.ProjectId, "remote_unavailable");
            return true;
        }
    }

    /// <summary>Delivers independently recovered committed intents even when the hub has no pending poll work.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
    /// TR-MCP-FEDERATION-005/008 and TEST-MCP-226/229. Rejections leave the local intent pending for reconciliation.</remarks>
    private async Task<bool> DispatchPublicationAsync(FederationProjectRoute project, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> branches;
        try
        {
            branches = await FederationBranchLifecycleService.ListBranchNamesAsync(project, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
        {
            LogPublicationFailure(logger, project.ProjectId, project.Branch, "remote_unavailable");
            return true;
        }

        var transient = false;
        foreach (var branch in branches)
        {
            var route = project.ForBranch(branch);
            try
            {
                await publication.DispatchAsync(route, new FederationNodePublicationTransport(route, control), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (FederationHistoryException exception)
            {
                transient |= exception.Code is "remote_unavailable" or "identity_unavailable";
                LogPublicationFailure(logger, project.ProjectId, branch, exception.Code);
            }
            catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
            {
                transient = true;
                LogPublicationFailure(logger, project.ProjectId, branch, "remote_unavailable");
            }
        }

        return transient;
    }

    /// <summary>Recognizes retryable I/O and per-request timeouts while letting host cancellation propagate.</summary>
    private static bool IsTransientTransportError(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or DbException or DbUpdateException or IOException or JsonException ||
        error is OperationCanceledException && !cancellationToken.IsCancellationRequested;

    /// <summary>Reads pending work for one registered project and isolates that project's transport or storage failure.</summary>
    private async Task<bool> PollProjectAsync(FederationProjectRoute project, CancellationToken cancellationToken)
    {
        try
        {
            var token = await control.IssueControlGrantAsync(project, cancellationToken).ConfigureAwait(false);
            var poll = await control.PollAsync(project.ProjectId, token, cancellationToken).ConfigureAwait(false);
            if (poll is not { ContractVersion: 1 } || poll.HubEpoch == Guid.Empty)
                throw new FederationHistoryException("remote_unavailable");
            foreach (var work in poll.Subscriptions)
            {
                if (work.ProjectId != project.ProjectId || !FederationBranchLifecycleService.IsOrdinaryBranch(work.Branch) ||
                    !FederationHistorySql.IsHash(work.PublishedHead))
                    throw new FederationHistoryException("remote_unavailable");
                await ProcessAsync(project.ForBranch(work.Branch), work, poll.HubEpoch, token, cancellationToken).ConfigureAwait(false);
            }
            return false;
        }
        catch (FederationHistoryException exception)
        {
            Invalidate(project);
            var transient = exception.Code is "remote_unavailable" or "identity_unavailable";
            if (exception.Code is "hub_epoch_changed" or "stale_worker_epoch")
                cadence.Wake();
            LogPollFailure(logger, project.ProjectId, transient ? "remote_unavailable" : "poll_rejected");
            return transient;
        }
        catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
        {
            Invalidate(project);
            LogPollFailure(logger, project.ProjectId, "remote_unavailable");
            return true;
        }
    }

    /// <summary>Claims a current worker fence before reporting the exact head already committed on this node.</summary>
    private async Task ProcessAsync(FederationProjectRoute route, FederationSyncWork work, Guid epoch, string token,
        CancellationToken cancellationToken)
    {
        var status = await history.StatusAsync(route, cancellationToken).ConfigureAwait(false);
        if (status.Published?.Head != work.PublishedHead)
            await history.ObservePublishedHeadAsync(route, work.PublishedHead, cancellationToken).ConfigureAwait(false);
        if (status.Local.Head != work.PublishedHead)
            return;

        if (!_fences.TryGetValue(route.Scope, out var fence) || fence.HubEpoch != epoch || fence.Epoch != work.WorkerEpoch)
        {
            var command = new FederationSyncCommand(route.ProjectId, route.Branch, epoch, Guid.NewGuid());
            var claim = await control.SendCommandAsync("claim", command, token, cancellationToken).ConfigureAwait(false);
            if (claim is not { ContractVersion: 1, WorkerEpoch: > 0 } ||
                claim.HubEpoch != epoch || claim.RequestId != command.RequestId || claim.ReceiptId == Guid.Empty)
                throw new FederationHistoryException("remote_unavailable");
            fence = new(epoch, claim.WorkerEpoch);
            _fences[route.Scope] = fence;
        }

        var report = new FederationSyncCommand(route.ProjectId, route.Branch, epoch, Guid.NewGuid(), fence.Epoch,
            work.DesiredGeneration, status.Local.Head, "accepted");
        var receipt = await control.SendCommandAsync("report", report, token, cancellationToken).ConfigureAwait(false);
        if (receipt is not { ContractVersion: 1 } || receipt.RequestId != report.RequestId ||
            receipt.ReceiptId == Guid.Empty || receipt.HubEpoch != epoch || receipt.WorkerEpoch != fence.Epoch ||
            receipt.ObservedGeneration != report.ObservedGeneration || receipt.AcceptedHead != report.AcceptedHead ||
            receipt.Outcome != report.Outcome)
            throw new FederationHistoryException("remote_unavailable");
    }

    /// <summary>Discards locally held fences for a project so its next successful connection obtains a fresh claim.</summary>
    private void Invalidate(FederationProjectRoute project)
    {
        foreach (var scope in _fences.Keys.Where(scope => scope.ProjectId == project.ProjectId && scope.NodeId == project.NodeId).ToArray())
            _fences.Remove(scope);
    }

    /// <summary>Identifies a worker's generation namespace and current fence for a branch.</summary>
    private sealed record WorkerFence(Guid HubEpoch, long Epoch);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Federation audit delivery for project {ProjectId} returned {Code}.")]
    private static partial void LogAuditFailure(ILogger logger, Guid projectId, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Federation publication for project {ProjectId} branch {Branch} returned {Code}.")]
    private static partial void LogPublicationFailure(ILogger logger, Guid projectId, string branch, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Federation node poll for project {ProjectId} returned {Code}.")]
    private static partial void LogPollFailure(ILogger logger, Guid projectId, string code);
}
