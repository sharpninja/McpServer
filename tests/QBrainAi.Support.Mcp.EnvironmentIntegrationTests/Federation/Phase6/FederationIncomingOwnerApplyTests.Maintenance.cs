using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.Storage.Database;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Proves the production inventory includes an unpublished dirty branch and leaves its native roots intact.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    [Fact]
    public Task MaintenanceInventoryPreservesUnpublishedNativeDraft() =>
        Contract.VerifyMaintenanceInventoryAsync(ObserveMaintenanceInventoryAsync);

    /// <summary>Seeds exact native refs independently and normalizes only the captured fixture pins.</summary>
    /// <remarks>2026-12-13: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    private static async Task<Contract.MaintenanceInventoryObservation> ObserveMaintenanceInventoryAsync()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("qbrain-maintenance-inventory-");
        try
        {
            using var dolt = new LocalProjectDoltFixture(root.FullName);
            const string feature = "feature/unpublished";
            var project = Guid.NewGuid();
            await dolt.PrepareAsync(token, project, schema: FederationProjectRoute.SeedRecoverySchema);
            var route = new FederationProjectRoute(project, "node-b", "owner-b", root.FullName,
                FederationProjectRoute.SeedRecoverySchema, "main", dolt.ProjectConnection);
            var featureConnection = new MySqlConnectionStringBuilder(dolt.ProjectConnection) { Pooling = false };
            featureConnection.Database += "/" + feature;
            await RunInventorySqlAsync(dolt.ProjectConnection, "CALL DOLT_BRANCH('feature/unpublished')", token);
            await RunInventorySqlAsync(featureConnection.ConnectionString, "UPDATE TodoItems SET Title='unpublished commit' WHERE Id='T1'", token);
            await RunInventorySqlAsync(featureConnection.ConnectionString, "CALL DOLT_COMMIT('-Am', 'unpublished feature')", token);
            await RunInventorySqlAsync(featureConnection.ConnectionString, "UPDATE TodoItems SET Title='protected draft' WHERE Id='T1'", token);

            var expectedMain = await ReadInventoryPinsAsync(dolt.ProjectConnection, token);
            var expectedFeature = await ReadInventoryPinsAsync(featureConnection.ConnectionString, token);
            Assert.NotEqual(expectedMain.Head, expectedFeature.Head);
            Assert.NotEqual(expectedFeature.Working, expectedFeature.Committed);
            var labels = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [expectedMain.Head] = "C0",
                [expectedMain.Committed] = "main-root",
                [expectedFeature.Head] = "F1",
                [expectedFeature.Working] = "working-feature",
                [expectedFeature.Committed] = "committed-feature",
            };

            await using var services = new ServiceCollection().BuildServiceProvider();
            var gates = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, root.CreateSubdirectory("gates").FullName);
            var inventory = await FederationBranchLifecycleService.InspectMaintenanceInventoryAsync(route, gates, token);
            var observed = inventory.Select(branch => new Contract.MaintenanceBranchObservation(branch.Branch,
                labels[branch.Head], labels[branch.WorkingRoot], labels[branch.StagedRoot], labels[branch.CommittedRoot],
                branch.WorkingRoot != branch.CommittedRoot || branch.StagedRoot != branch.CommittedRoot)).ToArray();

            var mainAfter = await ReadInventoryPinsAsync(dolt.ProjectConnection, token);
            var featureAfter = await ReadInventoryPinsAsync(featureConnection.ConnectionString, token);
            Assert.Equal("protected draft", await RunInventorySqlAsync(featureConnection.ConnectionString,
                "SELECT Title FROM TodoItems WHERE Id='T1'", token));
            return new(observed,
            [
                new(feature, labels[featureAfter.Head], labels[featureAfter.Working], labels[featureAfter.Staged],
                    labels[featureAfter.Committed], featureAfter.Working != featureAfter.Committed || featureAfter.Staged != featureAfter.Committed),
                new("main", labels[mainAfter.Head], labels[mainAfter.Working], labels[mainAfter.Staged],
                    labels[mainAfter.Committed], mainAfter.Working != mainAfter.Committed || mainAfter.Staged != mainAfter.Committed),
            ]);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Reads native pins with a fresh direct connection independently of the maintenance service.</summary>
    private static async Task<(string Head, string Committed, string Working, string Staged)>
        ReadInventoryPinsAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DOLT_HASHOF('HEAD'), DOLT_HASHOF_DB('HEAD'), DOLT_HASHOF_DB('WORKING'), DOLT_HASHOF_DB('STAGED')";
        await using var result = await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await result.ReadAsync(cancellationToken));
        return (result.GetString(0), result.GetString(1), result.GetString(2), result.GetString(3));
    }

    /// <summary>Runs a fixture-owned SQL statement without going through the inventory implementation.</summary>
    private static async Task<object?> RunInventorySqlAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(cancellationToken);
    }
}
