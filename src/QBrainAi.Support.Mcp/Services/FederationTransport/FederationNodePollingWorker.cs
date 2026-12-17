using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Polls registered projects and acknowledges only an independently verified local commit.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 and FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess,
/// TR-MCP-FEDERATION-006/008, TEST-MCP-227/229. Incoming application owns its native branch integration.</remarks>
internal sealed partial class FederationNodePollingWorker(FederationProjectCatalog projects, FederationNodeControlClient control,
    FederationLocalHistoryService history, FederationNodePollCadence cadence, FederationAuditDispatcher audit,
    FederationPublicationRecovery publication, FederationNodeIncomingIntegration incoming,
    FederationReviewControlStore reviews, ILogger<FederationNodePollingWorker> logger,
    FederationMaintenanceReadiness? maintenance = null, FederationJoinIntegration? migrations = null, IConfiguration? configuration = null)
    : BackgroundService
{
    private readonly ConcurrentDictionary<FederationBranchScope, WorkerFence> _fences = new();
    private readonly ConcurrentDictionary<(Guid Project, string Node), Guid> _controlPollEpochs = new();
    private readonly Dictionary<Guid, Guid> _reconciledAuditEpochs = [];

    /// <summary>Returns the last authenticated control poll and matching local claim for one branch.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess,
    /// TR-MCP-FEDERATION-008/010 and TEST-MCP-229/231. Status never sends a probe or claims work.</remarks>
    internal (string? Connectivity, long? WorkerEpoch) ReadControlStatus(FederationBranchScope scope, Guid? observedHubEpoch)
    {
        if (!_controlPollEpochs.TryGetValue((scope.ProjectId, scope.NodeId), out var epoch))
            return (null, null);
        if (epoch == Guid.Empty)
            return ("unavailable", null);

        var workerEpoch = epoch == observedHubEpoch && _fences.TryGetValue(scope, out var fence) && fence.HubEpoch == epoch
            ? (long?)fence.Epoch
            : null;
        return ("connected", workerEpoch);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        do
        {
            var transient = false;
            foreach (var project in projects.LocalRoutes)
            {
                transient |= await ObserveReviewsAsync(project, stoppingToken).ConfigureAwait(false);
                transient |= await CatchUpProjectSchemaAsync(project, stoppingToken).ConfigureAwait(false);
                transient |= await PollProjectAsync(project, stoppingToken).ConfigureAwait(false);
                transient |= await ReportContractFenceAsync(project, stoppingToken).ConfigureAwait(false);
                transient |= await DispatchAuditAsync(project, stoppingToken).ConfigureAwait(false);
                if (control.HasPublicationTransport(project.ProjectId))
                {
                    transient |= await RecoverMigrationPublicationAsync(project, stoppingToken).ConfigureAwait(false);
                    transient |= await DispatchPublicationAsync(project, stoppingToken).ConfigureAwait(false);
                }
            }

            var delay = cadence.NextDelay(transient, Random.Shared.NextDouble());
            await cadence.WaitAsync(delay, stoppingToken).ConfigureAwait(false);
        } while (!stoppingToken.IsCancellationRequested);
    }

    /// <summary>Refreshes the hub's knowledge of an already operator-fenced project during normal polling.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    private async Task<bool> ReportContractFenceAsync(FederationProjectRoute project, CancellationToken cancellationToken)
    {
        if (maintenance is null)
            return false;
        try
        {
            await maintenance.ReportActiveContractAsync(project, (receipt, token) =>
                control.ReportContractEvidenceAsync(project, receipt, token), cancellationToken).ConfigureAwait(false);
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

    /// <summary>Observes local open reviews independently of pending hub subscriptions and connectivity.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
    private async Task<bool> ObserveReviewsAsync(FederationProjectRoute project, CancellationToken cancellationToken)
    {
        try
        {
            await reviews.ObserveProjectAsync(project, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
        {
            LogPollFailure(logger, project.ProjectId, "remote_unavailable");
            return true;
        }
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
        // 2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested, TEST-MCP-234.
        catch (FederationBranchEditException error) when (error.Code == "maintenance_not_ready")
        {
            LogAuditFailure(logger, project.ProjectId, error.Code);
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

    /// <summary>Retries the exact reviewed merge from a separately registered migration catalog.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit and FR-MCP-187 ac-JoinCutoverRequiresReviewedMain;
    /// TR-MCP-FEDERATION-008/014; TEST-MCP-229/235. Do not route migration data through the currently selected workspace provider.</remarks>
    private async Task<bool> RecoverMigrationPublicationAsync(FederationProjectRoute project, CancellationToken cancellationToken)
    {
        if (migrations is null || configuration is null)
            return false;

        try
        {
            var isolated = FederationMigrationAdministration.ReadIsolatedJoinTarget(project, configuration);
            if (isolated is not null)
                await migrations.RecoverPendingAsync(isolated, new FederationNodePublicationTransport(isolated, control),
                    cancellationToken).ConfigureAwait(false);

            return false;
        }
        catch (FederationHistoryException exception)
        {
            LogPublicationFailure(logger, project.ProjectId, "main", exception.Code);
            return exception.Code is "remote_unavailable" or "identity_unavailable";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            LogPublicationFailure(logger, project.ProjectId, "main", "migration_target_unavailable");
            return false;
        }
        catch (Exception exception) when (IsTransientTransportError(exception, cancellationToken))
        {
            LogPublicationFailure(logger, project.ProjectId, "main", "remote_unavailable");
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
            // 2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade, TEST-MCP-234.
            catch (FederationBranchEditException error) when (error.Code == "maintenance_not_ready")
            {
                LogPublicationFailure(logger, project.ProjectId, branch, error.Code);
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
            // Reject malformed work before processing any branch in the snapshot.
            if (poll.Subscriptions.Any(work => work.ProjectId != project.ProjectId ||
                !FederationBranchLifecycleService.IsOrdinaryBranch(work.Branch) || !FederationHistorySql.IsHash(work.PublishedHead)))
                throw new FederationHistoryException("remote_unavailable");

            foreach (var work in poll.Subscriptions)
            {
                var scope = project.ForBranch(work.Branch).Scope;
                if (_fences.TryGetValue(scope, out var fence) &&
                    (fence.HubEpoch != poll.HubEpoch || fence.Epoch != work.WorkerEpoch))
                    _fences.TryRemove(scope, out _);
            }
            _controlPollEpochs[(project.ProjectId, project.NodeId)] = poll.HubEpoch;
            var transient = false;
            foreach (var work in poll.Subscriptions)
            {
                var route = project.ForBranch(work.Branch);
                try
                {
                    await ProcessAsync(route, work, poll.HubEpoch, token, cancellationToken).ConfigureAwait(false);
                }
                // 2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested, TEST-MCP-234.
                catch (FederationBranchEditException error) when (error.Code == "maintenance_not_ready")
                {
                    LogPollFailure(logger, project.ProjectId, error.Code);
                }
                catch (FederationHistoryException error) when (error.Code != "hub_epoch_changed")
                {
                    _fences.TryRemove(route.Scope, out _);
                    var retryable = error.Code is "remote_unavailable" or "identity_unavailable";
                    transient |= retryable;
                    if (error.Code == "stale_worker_epoch")
                        cadence.Wake();
                    LogPollFailure(logger, project.ProjectId, retryable ? "remote_unavailable" : "poll_rejected");
                }
                catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
                {
                    _fences.TryRemove(route.Scope, out _);
                    transient = true;
                    LogPollFailure(logger, project.ProjectId, "remote_unavailable");
                }
            }
            transient |= await ReconcileAuditEpochAsync(project, poll.HubEpoch, cancellationToken).ConfigureAwait(false);
            return transient;
        }
        catch (FederationHistoryException exception)
        {
            _controlPollEpochs[(project.ProjectId, project.NodeId)] = Guid.Empty;
            Invalidate(project);
            var transient = exception.Code is "remote_unavailable" or "identity_unavailable";
            if (exception.Code is "hub_epoch_changed" or "stale_worker_epoch")
                cadence.Wake();
            LogPollFailure(logger, project.ProjectId, transient ? "remote_unavailable" : "poll_rejected");
            return transient;
        }
        catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
        {
            _controlPollEpochs[(project.ProjectId, project.NodeId)] = Guid.Empty;
            Invalidate(project);
            LogPollFailure(logger, project.ProjectId, "remote_unavailable");
            return true;
        }
    }

    /// <summary>Compares the permanent audit ledger once per connected epoch and resumes safely after restart.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.
    /// An incomplete recovery leaves the epoch eligible for retry. Ordinary audit dispatch runs independently.</remarks>
    private async Task<bool> ReconcileAuditEpochAsync(FederationProjectRoute project, Guid epoch, CancellationToken cancellationToken)
    {
        if (_reconciledAuditEpochs.TryGetValue(project.ProjectId, out var reconciled) && reconciled == epoch)
            return false;

        try
        {
            var transport = control.CreateAuditTransport(project, epoch);
            await audit.ReconcileRestoredLedgerAsync(project, transport,
                (offered, token) => transport.RequestMissingAsync(project.ProjectId, offered, token), cancellationToken)
                .ConfigureAwait(false);
            _reconciledAuditEpochs[project.ProjectId] = epoch;
            return false;
        }
        catch (FederationHistoryException error)
        {
            LogAuditFailure(logger, project.ProjectId, error.Code);
            return error.Code is "remote_unavailable" or "identity_unavailable" or "hub_epoch_changed";
        }
        catch (Exception error) when (IsTransientTransportError(error, cancellationToken))
        {
            LogAuditFailure(logger, project.ProjectId, "remote_unavailable");
            return true;
        }
    }

    /// <summary>Claims a worker fence and reports an independently observed outcome for the current subscription.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, TEST-MCP-226/228/237. Unpublished merge heads are eligible for the publication worker.</remarks>
    private async Task ProcessAsync(FederationProjectRoute route, FederationSyncWork work, Guid epoch, string token,
        CancellationToken cancellationToken)
    {
        var status = await history.StatusAsync(route, cancellationToken).ConfigureAwait(false);
        if (status.Published?.Head != work.PublishedHead || status.Published?.HubEpoch != epoch)
            await history.ObservePublishedHeadAsync(route, work.PublishedHead, epoch, cancellationToken).ConfigureAwait(false);
        // 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
        // Recover the previously advertised head before assessing an incoming move against the older backup.
        // Publication returns the durable hub receipt and never changes the retained node ref.
        if (status.Local.Head != work.PublishedHead && control.HasPublicationTransport(route.ProjectId) &&
            await history.FindRestoredPublicationAsync(route, work.PublishedHead, epoch, cancellationToken).ConfigureAwait(false)
                is { } recovery)
        {
            try
            {
                await new FederationNodePublicationTransport(route, control).PublishAsync(recovery, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (FederationHistoryException error) when (error.Code == "head_changed")
            {
                // Another writer advanced the restored target since this poll. Re-read before retrying.
            }
            cadence.Wake();
            return;
        }

        if (status.Local.Head != work.PublishedHead && !control.HasIncomingTransport(route.ProjectId))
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

        var (outcome, acceptedHead) = await AssessOrIntegrateAsync(route, work, epoch, cancellationToken)
            .ConfigureAwait(false);
        if (outcome is null)
            return;

        var report = new FederationSyncCommand(route.ProjectId, route.Branch, epoch, Guid.NewGuid(), fence.Epoch,
            work.DesiredGeneration, acceptedHead, outcome);
        var receipt = await control.SendCommandAsync("report", report, token, cancellationToken).ConfigureAwait(false);
        if (receipt is not { ContractVersion: 1 } || receipt.RequestId != report.RequestId ||
            receipt.ReceiptId == Guid.Empty || receipt.HubEpoch != epoch || receipt.WorkerEpoch != fence.Epoch ||
            receipt.ObservedGeneration != report.ObservedGeneration || receipt.AcceptedHead != report.AcceptedHead ||
            receipt.Outcome != report.Outcome)
            throw new FederationHistoryException("remote_unavailable");
    }

    /// <summary>Reports a clean known head or a blocked result without claiming an unpublished merge is synchronized.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
    /// FR-MCP-180 ac-CleanMergeCanFailDomainValidation, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit and TEST-MCP-226/228/237.</remarks>
    private async Task<(string? Outcome, string? AcceptedHead)> AssessOrIntegrateAsync(FederationProjectRoute route,
        FederationSyncWork work, Guid epoch, CancellationToken cancellationToken)
    {
        var desiredHead = work.PublishedHead;
        var (captured, blocked) = await history.CaptureIncomingAsync(route, cancellationToken).ConfigureAwait(false);
        try
        {
            if (blocked)
                return await DeferForLocalWorkAsync(route, desiredHead, cancellationToken).ConfigureAwait(false);
            if (captured.Head == desiredHead)
            {
                await reviews.ClearWaitingAsync(route.Scope, cancellationToken).ConfigureAwait(false);
                return ("accepted", captured.Head);
            }
            if (!control.HasIncomingTransport(route.ProjectId))
                return (null, null);

            var (applied, review) = await incoming.IntegrateAsync(route, captured, desiredHead, cancellationToken,
                epoch, work.SchemaRelease, work.DesiredGeneration).ConfigureAwait(false);
            if (applied is null && review is null)
            {
                var (_, stillBlocked) = await history.CaptureIncomingAsync(route, cancellationToken).ConfigureAwait(false);
                return stillBlocked
                    ? await DeferForLocalWorkAsync(route, desiredHead, cancellationToken).ConfigureAwait(false)
                    : (null, null);
            }

            await reviews.ClearWaitingAsync(route.Scope, cancellationToken).ConfigureAwait(false);
            if (review is not null)
                return ("needs_review", null);
            return applied?.Head == desiredHead ? ("accepted", applied.Head) : (null, null);
        }
        catch (FederationHistoryException exception) when (exception.Code == "incompatible_schema")
        {
            await reviews.ClearWaitingAsync(route.Scope, cancellationToken).ConfigureAwait(false);
            LogPollFailure(logger, route.ProjectId, exception.Code);
            return (exception.Code, null);
        }
        catch (FederationHistoryException error) when (error.Code == "waiting_local_work")
        {
            return await DeferForLocalWorkAsync(route, desiredHead, cancellationToken).ConfigureAwait(false);
        }
        catch (FederationHistoryException error) when (error.Code is "dependency_cycle" or "needs_review" or "head_changed")
        {
            // Pending local rejection evidence is private. Only hub-retained reviews qualify for a needs_review report.
            if (error.Code == "dependency_cycle")
                LogPollFailure(logger, route.ProjectId, error.Code);
            return (null, null);
        }
    }

    /// <summary>Preserves the owning branch and records the local inbox state after the exact distant target is verified.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-DirtyBranchDefersApply,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    private async Task<(string Outcome, string? AcceptedHead)> DeferForLocalWorkAsync(FederationProjectRoute route,
        string desiredHead, CancellationToken cancellationToken)
    {
        if (control.HasIncomingTransport(route.ProjectId) &&
            !await reviews.HasWaitingTargetAsync(route.Scope, desiredHead, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await incoming.VerifyWaitingTargetAsync(route, desiredHead, cancellationToken).ConfigureAwait(false);
            }
            catch (FederationHistoryException error) when (error.Code == "remote_unavailable")
            {
                // Report the observed local block. The absent verified target will be fetched on a later poll.
                LogPollFailure(logger, route.ProjectId, error.Code);
                return ("waiting_local_work", null);
            }

            await reviews.RecordWaitingAsync(route.Scope, desiredHead, cancellationToken).ConfigureAwait(false);
        }

        return ("waiting_local_work", null);
    }

    /// <summary>Discards locally held fences for a project so its next successful connection obtains a fresh claim.</summary>
    private void Invalidate(FederationProjectRoute project)
    {
        foreach (var scope in _fences.Keys.Where(scope => scope.ProjectId == project.ProjectId && scope.NodeId == project.NodeId).ToArray())
            _fences.TryRemove(scope, out _);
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
