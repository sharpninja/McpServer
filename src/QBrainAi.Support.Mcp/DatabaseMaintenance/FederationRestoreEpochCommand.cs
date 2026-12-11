using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Installs the hub's new epoch after the operator restores its isolated stores and before listeners restart.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-HubRestoreFromOlderBackup,
/// TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
internal static class FederationRestoreEpochCommand
{
    internal const string Usage = "database federation-restore-epoch [--instance <name>]";

    /// <summary>Recognizes the command while leaving validation of optional instance selection to its entry point.</summary>
    internal static bool Selects(string[] arguments) => arguments is ["database", "federation-restore-epoch", ..];

    /// <summary>Checks the administrative invocation before resolving any storage.</summary>
    internal static bool IsValid(string[] arguments) => arguments.Length == 2 ||
        arguments is [_, _, "--instance", var name] && !string.IsNullOrWhiteSpace(name);

    /// <summary>Verifies the restored native repositories and rotates the epoch under the hub's exclusive offline gate.</summary>
    internal static async Task<int> RunAsync(IConfiguration configuration, string? instance, CancellationToken cancellationToken)
    {
        try
        {
            var options = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>() ?? new();
            if (options is not { Enabled: true, Role: FederationRole.Hub, HubPublicRepositories.Count: > 0 })
                throw new FederationHistoryException("maintenance_not_ready");

            var runtime = McpDatabaseConfigurationResolver.ResolveRuntimeOptions(configuration, instance);
            await using var services = new ServiceCollection().BuildServiceProvider();
            var directory = McpInstanceResolver.ResolveDataPath(configuration, instance, "federation-branch-gates");
            var gates = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, directory);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            await using var offline = await gates.EnterAsync(FederationHubRecovery.LifetimeScope, deadline.Token).ConfigureAwait(false);
            var store = new FederationHubEnrollmentStore(runtime.ProviderOptions, TimeProvider.System);
            var repos = new FederationHubPublicRepositories(options, configuration, runtime);
            var epoch = await new FederationHubRecovery(store, repos, gates).FinishOfflineRestoreAsync(cancellationToken)
                .ConfigureAwait(false);
            Console.WriteLine($"hubEpoch={epoch:D}");
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("maintenance_not_ready");
            return 1;
        }
        catch (FederationHistoryException error)
        {
            Console.Error.WriteLine(error.Code);
            return 1;
        }
        catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine("remote_unavailable");
            return 1;
        }
    }
}
