using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Repairs publication intents from local history when the node starts.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-003, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart,
/// TR-MCP-FEDERATION-002 and TEST-MCP-223. Offline recovery is independent of publication transport.</remarks>
internal sealed partial class FederationPublicationRecoveryStartup(
    FederationProjectCatalog projects,
    FederationLocalHistoryService history,
    ILogger<FederationPublicationRecoveryStartup> logger) : BackgroundService
{
    /// <summary>Scans every ordinary local ref after the host's control-store initialization.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        foreach (var project in projects.LocalRoutes)
        {
            IReadOnlyList<string> branches;
            try
            {
                branches = await FederationBranchLifecycleService.ListBranchNamesAsync(project, stoppingToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (IsRecoveryFailure(exception))
            {
                RecoveryFailed(logger, project.ProjectId, project.Branch, exception.GetType().Name);
                continue;
            }

            foreach (var branch in branches)
            {
                try
                {
                    await history.RecoverPublicationIntentsAsync(project.ForBranch(branch), stoppingToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (IsRecoveryFailure(exception))
                {
                    RecoveryFailed(logger, project.ProjectId, branch, exception.GetType().Name);
                }
            }
        }
    }

    /// <summary>Isolates an unavailable native repository or control catalog without logging its connection details.</summary>
    private static bool IsRecoveryFailure(Exception exception) =>
        exception is DbException or DbUpdateException or IOException or InvalidOperationException;

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Federation publication recovery could not scan project {ProjectId} branch {Branch} ({FailureType})")]
    private static partial void RecoveryFailed(ILogger logger, Guid projectId, string branch, string failureType);
}