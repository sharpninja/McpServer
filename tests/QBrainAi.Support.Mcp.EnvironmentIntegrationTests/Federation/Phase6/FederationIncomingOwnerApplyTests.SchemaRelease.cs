using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Verifies native release provenance and reopens the persisted diagnosis without mutating protected roots.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// TR-MCP-FEDERATION-008, TEST-MCP-229. A private native fixture exercises the maintained verification and control store.</remarks>
    [Theory]
    [InlineData("bound-release")]
    [InlineData("foreign-project")]
    [InlineData("stale-epoch")]
    [InlineData("unbound-ref")]
    [InlineData("missing-history")]
    [InlineData("unrelated-ancestry")]
    public async Task RequiredSchemaDiagnosticUsesVerifiedNativeHistory(string scenario)
    {
        var token = TestContext.Current.CancellationToken;
        using var database = new DoltNativeMigrationProbe();
        var directory = Directory.CreateTempSubdirectory("qbrain-fed-required-schema-");
        try
        {
            await using var main = new MySqlConnection(database.ConnectionString);
            await main.OpenAsync(token);
            await ScalarAsync(main, "CREATE TABLE schema_payload (id INT PRIMARY KEY, title VARCHAR(32) NOT NULL)", token);
            await ScalarAsync(main, "INSERT INTO schema_payload VALUES (1, 'baseline')", token);
            var baseline = await CommitWriterAsync(main, "C0", token);
            await ScalarAsync(main, "CALL DOLT_BRANCH('node-before-upgrade', @baseline)", token, ("@baseline", baseline));
            var localConnection = new MySqlConnectionStringBuilder(database.ConnectionString);
            localConnection.Database += "/node-before-upgrade";
            await using var local = new MySqlConnection(localConnection.ConnectionString);
            await local.OpenAsync(token);
            await ScalarAsync(local, "UPDATE schema_payload SET title='local edit' WHERE id=1", token);
            var localHead = await CommitWriterAsync(local, "B1", token);
            var before = await FederationHistorySql.ReadStateAsync(local, token);

            const string migration = "20261213_add_schema_state";
            await ScalarAsync(main, "ALTER TABLE schema_payload ADD COLUMN schema_state VARCHAR(24) NOT NULL DEFAULT 'pending'", token);
            if (scenario != "missing-history")
            {
                await ScalarAsync(main,
                    "CREATE TABLE __EFMigrationsHistory (MigrationId VARCHAR(150) PRIMARY KEY, ProductVersion VARCHAR(32) NOT NULL)", token);
                await ScalarAsync(main, "INSERT INTO __EFMigrationsHistory VALUES (@migration, '10.0.0')", token, ("@migration", migration));
            }

            var schemaHead = await CommitWriterAsync(main, "S1", token);
            var protectedHead = scenario == "unbound-ref" ? baseline : schemaHead;
            await ScalarAsync(main, "CALL DOLT_BRANCH('maintenance/schema-2', @protected)", token, ("@protected", protectedHead));
            await ScalarAsync(main, "UPDATE schema_payload SET schema_state='owned' WHERE id=1", token);
            var target = await CommitWriterAsync(main, "A1", token);

            var project = Guid.NewGuid();
            var epoch = Guid.NewGuid();
            var scope = new FederationBranchScope(project, "BB", "main");
            var control = $"Data Source={Path.Combine(directory.FullName, "schema-local.db")};Pooling=False";
            var provider = McpDatabaseProviderFactory.CreateOptions("sqlite", control);
            var runtime = new McpDatabaseRuntimeOptions(provider, new(false, null, null, null, null, null, null));
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:HubSchema"] = database.ConnectionString,
            }).Build();
            var repositories = new FederationHubPublicRepositories(new()
            {
                HubPublicRepositories = [new()
                {
                    ProjectId = project, ConnectionName = "HubSchema",
                    SchemaRelease = new() { Version = "2", Head = schemaHead, MigrationId = migration },
                }],
            }, configuration, runtime);
            var selected = scenario == "unrelated-ancestry" ? localHead : target;
            var work = new FederationSyncWork(project, "main", selected, 1, 1, 0, 0, null, null, null, DateTimeOffset.UtcNow, null);
            var advertised = await repositories.ReadSchemaReleaseAsync(work, epoch, token);
            if (advertised is not null && scenario == "foreign-project")
                advertised = advertised with { ProjectId = Guid.NewGuid() };
            if (advertised is not null && scenario == "stale-epoch")
                advertised = advertised with { HubEpoch = Guid.NewGuid() };

            await Contract.VerifySchemaReleaseDiagnosticAsync(scenario, async () =>
            {
                var failed = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                    FederationMixedSchemaProof.CaptureAsync(main, baseline, localHead, target, token));
                var verified = await FederationSchemaReleaseProof.ResolveRequiredAsync(main, scope, selected, epoch,
                    localHead, advertised, token);
                Contract.RequiredSchema? Label(FederationSchemaRelease? release) => release is null ? null
                    : new(release.Version, release.Ref, release.Commit == schemaHead ? "S1" : release.Commit,
                        release.Target == target ? "A1" : release.Target);

                await using (var services = new ServiceCollection().AddDbContext<McpDbContext>(
                    options => options.UseSqlite(control)).BuildServiceProvider())
                {
                    await using (var initializing = services.CreateAsyncScope())
                        await initializing.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
                    var events = new FederationReviewControlStore(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
                    await events.RecordIncompatibleSchemaAsync(scope, localHead, selected, epoch, verified, token);
                    await events.RecordIncompatibleSchemaAsync(scope, localHead, selected, epoch, verified, token, desiredGeneration: 9);
                }

                await using var reopened = new ServiceCollection().AddDbContext<McpDbContext>(
                    options => options.UseSqlite(control)).BuildServiceProvider();
                var persisted = new FederationReviewControlStore(reopened.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
                var report = Assert.IsType<FederationReviewControlStore.IncompatibleSyncRefusal>(
                    await persisted.ReadIncompatibleSyncAsync(scope, epoch, 9, token));
                Assert.Equal(selected, report.Target);
                Assert.Equal(verified, report.Release);
                Assert.Null(await persisted.ReadIncompatibleSyncAsync(scope, epoch, 0, token));
                Assert.Null(await persisted.ReadIncompatibleSyncAsync(scope, epoch, 8, token));
                Assert.Null(await persisted.ReadIncompatibleSyncAsync(scope, Guid.NewGuid(), 9, token));
                var readback = await persisted.ReadRequiredSchemaAsync(scope, localHead, selected, epoch, token);
                Assert.Null(await persisted.ReadRequiredSchemaAsync(scope, baseline, selected, epoch, token));
                Assert.Null(await persisted.ReadRequiredSchemaAsync(scope, localHead, selected, null, token));
                var afterRestore = await persisted.ReadRequiredSchemaAsync(scope, localHead, selected, Guid.NewGuid(), token);
                var after = await FederationHistorySql.ReadStateAsync(local, token);
                Assert.Equal("local edit", await ScalarAsync(local, "SELECT title FROM schema_payload WHERE id=1", token));
                return new(failed.Code, Label(verified), Label(readback), new("main",
                    after.Head == localHead ? "B1" : after.Head,
                    after.WorkingSet == before.WorkingSet ? "owner-root" : after.WorkingSet,
                    after.StagedRoot == before.StagedRoot ? "owner-root" : after.StagedRoot,
                    after.CommittedRoot == before.CommittedRoot ? "owner-root" : after.CommittedRoot, after.Dirty))
                {
                    ReopenedAfterEpochChange = Label(afterRestore),
                };
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
