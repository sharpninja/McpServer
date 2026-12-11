using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Reconciles the authoritative native public refs and durable hub subscriptions.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-MissedNotificationReconciles/ac-HubRestoreFromOlderBackup,
/// TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
internal sealed class FederationHubRecovery(FederationHubEnrollmentStore store, FederationHubPublicRepositories repositories,
    FederationBranchEditLeaseStore gates)
{
    /// <summary>Owns the lifetime gate shared by normal hub startup and offline restore.</summary>
    internal static FederationBranchScope LifetimeScope { get; } = new(Guid.Empty, "hub/lifecycle", "restore");

    /// <summary>Recovers a previously prepared publication after a crash without producing a commit.</summary>
    internal async Task ReconcileAsync(Guid project, string branch, CancellationToken cancellationToken)
    {
        await using var gate = await gates.EnterAsync(FederationHubPublicRepositories.Scope(project, branch), cancellationToken)
            .ConfigureAwait(false);
        var head = await repositories.ReadHeadAsync(project, branch, cancellationToken).ConfigureAwait(false);
        await store.ReadOrInitializeTargetAsync(project, branch, head, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Verifies the restored catalogs and installs the new epoch before the caller reopens ingress.</summary>
    internal async Task<Guid> FinishOfflineRestoreAsync(CancellationToken cancellationToken)
    {
        var branches = await store.ListKnownPublicBranchesAsync(cancellationToken).ConfigureAwait(false);
        var verified = new Dictionary<(Guid Project, string Branch), string>();
        foreach (var branch in branches)
        {
            await ReconcileAsync(branch.Project, branch.Branch, cancellationToken).ConfigureAwait(false);
            verified.Add(branch, await repositories.ReadHeadAsync(branch.Project, branch.Branch, cancellationToken)
                .ConfigureAwait(false));
        }
        return await store.InstallRestoredEpochAsync(verified, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Reconciles prepared publications on ordinary hub startup and periodically during operation.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-MissedNotificationReconciles, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
internal sealed partial class FederationHubReconciliationWorker(FederationHubEnrollmentStore store,
    FederationHubRecovery recovery, TimeProvider clock, ILogger<FederationHubReconciliationWorker> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        do
        {
            try
            {
                var branches = await store.ListKnownPublicBranchesAsync(stoppingToken).ConfigureAwait(false);
                foreach (var branch in branches)
                    await TryReconcileAsync(branch.Project, branch.Branch, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException)
            {
                LogControlUnavailable(logger);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Logs a branch failure without preventing reconciliation of unaffected branches.</summary>
    private async Task TryReconcileAsync(Guid project, string branch, CancellationToken cancellationToken)
    {
        try
        {
            await recovery.ReconcileAsync(project, branch, cancellationToken).ConfigureAwait(false);
        }
        catch (FederationHistoryException error)
        {
            LogBranchUnavailable(logger, project, branch, error.Code);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException)
        {
            LogBranchUnavailable(logger, project, branch, "remote_unavailable");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Federation hub control storage is unavailable for reconciliation.")]
    private static partial void LogControlUnavailable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Federation reconciliation for project {Project} branch {Branch} returned {Code}.")]
    private static partial void LogBranchUnavailable(ILogger logger, Guid project, string branch, string code);
}
