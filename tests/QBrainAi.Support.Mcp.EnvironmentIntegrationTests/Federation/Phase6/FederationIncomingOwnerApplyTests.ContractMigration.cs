using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Runs the compiled migration and native commit used by the hub operator route on an owned Dolt catalog.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.
    /// The installed schema2 migration is additive. The separate contract fence fixture covers a destructive schema effect.</remarks>
    [Fact]
    public async Task HubContractAuthorsAnInstalledMigrationOnlyOnTheProtectedRef()
    {
        var token = TestContext.Current.CancellationToken;
        using var native = new DoltNativeMigrationProbe();
        const string schema1 = "20261204220949_Schema1";
        const string schema2 = "20261204221312_Schema2";
        var co = McpDatabaseProviderFactory.CreateOptions("dolt", native.ConnectionString);
        var options = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(options, co);
        await using (var database = new McpDbContext(options.Options))
            await database.Database.MigrateAsync(schema1, token);

        await using var main = new MySqlConnection(native.ConnectionString);
        await main.OpenAsync(token);
        var expand = await CommitWriterAsync(main, "owned fixture expand", token);
        await ScalarAsync(main, "CALL DOLT_BRANCH('maintenance/schema-1', @head)", token, ("@head", expand));
        var baseline = await FederationHistorySql.ReadStateAsync(main, token);
        var project = Guid.NewGuid();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:HubSchema"] = native.ConnectionString,
        }).Build();
        var provider = McpDatabaseProviderFactory.CreateOptions("sqlite", "Data Source=:memory:");
        var runtime = new McpDatabaseRuntimeOptions(provider, new(false, null, null, null, null, null, null));
        var repositories = new FederationHubPublicRepositories(new()
        {
            HubPublicRepositories = [new()
            {
                ProjectId = project, ConnectionName = "HubSchema",
                SchemaRelease = new() { Version = "1", Head = expand, MigrationId = schema1 },
            }],
        }, configuration, runtime);
        var target = new FederationSchemaContractTarget(project, Guid.NewGuid(), Guid.NewGuid(), expand, "2.0.0", "2", schema2);
        var foreign = await Assert.ThrowsAsync<FederationHistoryException>(() => repositories.ApplySchemaContractAsync(
            target with { ExpandHead = new string('v', 32) }, token));
        Assert.Equal("maintenance_not_ready", foreign.Code);

        var released = await repositories.ApplySchemaContractAsync(target, token);
        Assert.NotEqual(expand, released);
        Assert.Equal(released, await repositories.ApplySchemaContractAsync(target, token));
        Assert.Equal(baseline, await FederationHistorySql.ReadStateAsync(main, token));
        var staged = new MySqlConnectionStringBuilder(native.ConnectionString);
        staged.Database += "/maintenance/schema-2";
        await using var contract = new MySqlConnection(staged.ConnectionString);
        await contract.OpenAsync(token);
        Assert.Equal(released, (await FederationHistorySql.ReadStateAsync(contract, token)).Head);
        Assert.Equal(schema2, await ScalarAsync(contract,
            "SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId = @migration", token, ("@migration", schema2)));
        Assert.Null(await ScalarAsync(main,
            "SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId = @migration", token, ("@migration", schema2)));
    }
}
