using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Exercises the maintained private projection and owner gate against real, independently read native cells.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and
    /// ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008, TEST-MCP-229. The transport receipt is tested at the hosted service boundary.</remarks>
    [Theory]
    [InlineData("older-to-newer")]
    [InlineData("newer-to-older")]
    [InlineData("required-extra")]
    [InlineData("changed-default")]
    [InlineData("precision-loss")]
    [InlineData("stale-target")]
    [InlineData("untrusted-ledger-release")]
    [InlineData("changed-ledger-since-release")]
    public async Task MixedSchemaCandidatePreservesExactNativeEffect(string scenario)
    {
        var token = TestContext.Current.CancellationToken;
        using var localDatabase = new DoltNativeMigrationProbe();
        using var incomingDatabase = new DoltNativeMigrationProbe();
        var directory = Directory.CreateTempSubdirectory("qbrain-fed-mixed-schema-");
        try
        {
            var path = Path.Combine(directory.FullName, "control.db");
            await using var services = new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={path};Pooling=False"))
                .BuildServiceProvider();
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
            var gate = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, directory.CreateSubdirectory("gates").FullName);
            var apply = new FederationIncomingOwnerApply(gate, TimeProvider.System);
            var project = Guid.NewGuid();
            var route = new FederationProjectRoute(project, "BB", "owner-b", directory.FullName,
                "phase3", "main", localDatabase.ConnectionString);
            await using var local = new MySqlConnection(localDatabase.ConnectionString);
            await using var incoming = new MySqlConnection(incomingDatabase.ConnectionString);
            await local.OpenAsync(token);
            await incoming.OpenAsync(token);
            await using (var schema = route.CreateUntrackedContext())
                await schema.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(token);
            // 2026-12-15: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and TEST-MCP-229.
            await ScalarAsync(local, """
                CREATE TABLE __EFMigrationsHistory (MigrationId VARCHAR(150) PRIMARY KEY, ProductVersion VARCHAR(32) NOT NULL)
                """, token);
            await ScalarAsync(local, "INSERT INTO __EFMigrationsHistory VALUES ('S0', '10.0.0')", token);
            await ScalarAsync(local, "ALTER TABLE TodoItems ADD COLUMN BaseNote VARCHAR(24) NOT NULL DEFAULT 'existing-note'", token);
            await ScalarAsync(local, "ALTER TABLE TodoItems ADD COLUMN BaseAmount DECIMAL(8,2) NOT NULL DEFAULT 10.25", token);
            await ScalarAsync(local, """
                INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                VALUES ('atlas', 'T1', 'old', 'Tasks', 'medium', 0, 'standard', 0, 0),
                       ('atlas', 'T9', 'independent', 'Tasks', 'medium', 0, 'standard', 0, 1)
                """, token);
            await ScalarAsync(local, """
                INSERT INTO TodoItemListItems (Id, WorkspaceId, TodoId, ListType, Ordinal, Value)
                VALUES (1, 'atlas', 'T1', 'DependsOn', 0, 'T9')
                """, token);
            var baseline = await CommitWriterAsync(local, "schema-v1 baseline", token);
            var seed = directory.CreateSubdirectory("seed");
            await using (var transfer = new FederationDetachedRefTransfer(local, seed, ownsSnapshot: false))
                await transfer.PushAsync(local, "main", token);
            await RestoreBaselineAsync(incoming, seed, "main", baseline, token);

            var destinationHasExtra = scenario == "older-to-newer";
            if (destinationHasExtra)
            {
                await ScalarAsync(local, "ALTER TABLE TodoItems ADD COLUMN ExtraValue VARCHAR(24) NULL", token);
                await ScalarAsync(local, "UPDATE TodoItems SET ExtraValue='destination-only' WHERE Id='T1'", token);
                await ScalarAsync(local, "INSERT INTO __EFMigrationsHistory VALUES ('S1', '10.0.0')", token);
            }
            await ScalarAsync(local, "UPDATE TodoItems SET SectionOrder=1 WHERE Id='T9'", token);
            var destination = await CommitWriterAsync(local, "D0 private destination", token);

            string? releaseHead = null;
            if (scenario is "newer-to-older" or "required-extra" or "stale-target" or
                "untrusted-ledger-release" or "changed-ledger-since-release")
            {
                await ScalarAsync(incoming, "ALTER TABLE TodoItems ADD COLUMN ExtraValue VARCHAR(24) NULL", token);
                await ScalarAsync(incoming, "INSERT INTO __EFMigrationsHistory VALUES ('S1', '10.0.0')", token);
                releaseHead = await CommitWriterAsync(incoming, "S1 source schema", token);
            }
            if (scenario == "changed-ledger-since-release")
                await ScalarAsync(incoming, "UPDATE __EFMigrationsHistory SET ProductVersion='10.0.1' WHERE MigrationId='S1'", token);
            if (scenario == "required-extra")
                await ScalarAsync(incoming, "UPDATE TodoItems SET ExtraValue='required source value' WHERE Id='T1'", token);
            if (scenario == "changed-default")
            {
                await ScalarAsync(incoming, "ALTER TABLE TodoItems ALTER BaseNote SET DEFAULT 'changed-note'", token);
                await ScalarAsync(incoming, """
                    INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                    VALUES ('atlas','T2','default observed','Tasks','low',0,'standard',0,2)
                    """, token);
            }
            if (scenario == "precision-loss")
            {
                await ScalarAsync(incoming, "ALTER TABLE TodoItems MODIFY BaseAmount DECIMAL(8,3) NOT NULL DEFAULT 10.250", token);
                await ScalarAsync(incoming, "UPDATE TodoItems SET BaseAmount=10.257 WHERE Id='T1'", token);
            }
            await ScalarAsync(incoming, "UPDATE TodoItems SET Title='imported', Done=1, Priority='high' WHERE Id='T1'", token);
            var source = await CommitWriterAsync(incoming, "A1 source change", token);
            var epoch = Guid.NewGuid();
            var releaseEpoch = scenario == "untrusted-ledger-release" ? Guid.NewGuid() : epoch;
            var release = releaseHead is null ? null :
                new FederationSchemaRelease(project, "main", releaseEpoch, source, "2", releaseHead, "S1");

            var before = await ReadInventoryPinsAsync(localDatabase.ConnectionString, token);
            var localDdl = await ReadTodoDdlAsync(localDatabase.ConnectionString, token);
            var installedMigrations = await ReadInstalledMigrationsAsync(localDatabase.ConnectionString, token);
            string[] expectedMigrations = destinationHasExtra ? ["S0|10.0.0", "S1|10.0.0"] : ["S0|10.0.0"];
            Assert.Equal(expectedMigrations, installedMigrations);
            var extra = destinationHasExtra ? "destination-only" : null;
            var original = new Contract.MixedSchemaValues("old", false, "medium", extra, "independent", "T9", "existing-note", 10.25m);
            Assert.Equal(original, await ReadMixedTodoAsync(localDatabase.ConnectionString, destinationHasExtra, token));

            var work = directory.CreateSubdirectory("candidate");
            if (scenario == "stale-target")
            {
                var candidate = await StagePeerAsync(route, local, incoming, work, token, epoch, release);
                Assert.Equal(before, await ReadInventoryPinsAsync(localDatabase.ConnectionString, token));
                await ScalarAsync(local, "ALTER TABLE TodoItems ALTER BaseNote SET DEFAULT 'new-target-note'", token);
                await CommitWriterAsync(local, "destination changed after private verification", token);
                var changed = await ReadInventoryPinsAsync(localDatabase.ConnectionString, token);
                var changedDdl = await ReadTodoDdlAsync(localDatabase.ConnectionString, token);
                Assert.NotEqual(before.Head, changed.Head);
                Assert.NotEqual(localDdl, changedDdl);

                Assert.Null(await apply.TryAdvanceAsync(route, candidate.Captured, candidate.Archive,
                    candidate.Branch, candidate.Head, token));
                var fresh = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                    ApplyPeerAsync(apply, route, local, incoming, directory.CreateSubdirectory("retry"), token));
                Assert.Equal("incompatible_schema", fresh.Code);
                Assert.Equal(changed, await ReadInventoryPinsAsync(localDatabase.ConnectionString, token));
                Assert.Equal(changedDdl, await ReadTodoDdlAsync(localDatabase.ConnectionString, token));
                Assert.Equal(original, await ReadMixedTodoAsync(localDatabase.ConnectionString, destinationHasExtra, token));
                Assert.Equal(installedMigrations, await ReadInstalledMigrationsAsync(localDatabase.ConnectionString, token));
                return;
            }

            if (scenario is "older-to-newer" or "newer-to-older")
            {
                var head = await ApplyPeerAsync(apply, route, local, incoming, work, token, epoch, release);
                var ancestry = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [destination] = "D0",
                    [source] = "A1",
                };
                Assert.Equal(new[] { "A1", "D0" }, (await ReadParentsAsync(local, head, ancestry, token)).Order(StringComparer.Ordinal));
                Assert.Equal(original with { Title = "imported", Priority = "high", Done = true },
                    await ReadMixedTodoAsync(localDatabase.ConnectionString, destinationHasExtra, token));
                var after = await ReadInventoryPinsAsync(localDatabase.ConnectionString, token);
                Assert.Equal(head, after.Head);
                Assert.Equal(after.Committed, after.Staged);
                Assert.Equal(after.Committed, after.Working);
                Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(local, "SELECT SectionOrder FROM TodoItems WHERE Id='T9'", token),
                    System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                var rejection = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                    ApplyPeerAsync(apply, route, local, incoming, work, token, epoch, release));
                Assert.Equal("incompatible_schema", rejection.Code);
                Assert.Equal(before, await ReadInventoryPinsAsync(localDatabase.ConnectionString, token));
                Assert.Equal(original, await ReadMixedTodoAsync(localDatabase.ConnectionString, destinationHasExtra, token));
            }
            Assert.Equal(localDdl, await ReadTodoDdlAsync(localDatabase.ConnectionString, token));
            Assert.Equal(installedMigrations, await ReadInstalledMigrationsAsync(localDatabase.ConnectionString, token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Reads the selected branch's exact installed migration records through a separate physical connection.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and TEST-MCP-229.</remarks>
    private static async Task<IReadOnlyList<string>> ReadInstalledMigrationsAsync(string connectionString,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MigrationId, ProductVersion FROM __EFMigrationsHistory ORDER BY MigrationId";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var migrations = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
            migrations.Add($"{reader.GetString(0)}|{reader.GetString(1)}");
        return migrations;
    }

    /// <summary>Reads the actual domain cells and retained dependency through a separate physical connection.</summary>
    private static async Task<Contract.MixedSchemaValues> ReadMixedTodoAsync(string connectionString,
        bool hasExtra, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var query = connection.CreateCommand();
        var extraColumn = hasExtra ? "ExtraValue" : "NULL";
        query.CommandText = $"""
            SELECT Title, Done, Priority, {extraColumn},
                (SELECT Title FROM TodoItems WHERE Id='T9'),
                (SELECT Value FROM TodoItemListItems WHERE TodoId='T1' AND ListType='DependsOn'),
                BaseNote, BaseAmount
            FROM TodoItems WHERE Id='T1'
            """;
        await using var reader = await query.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        return new(reader.GetString(0), reader.GetBoolean(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetDecimal(7));
    }

    /// <summary>Reads Dolt's exact table definition independently of the schema proof.</summary>
    private static async Task<string> ReadTodoDdlAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var query = connection.CreateCommand();
        query.CommandText = "SHOW CREATE TABLE TodoItems";
        await using var reader = await query.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        return reader.GetString(1);
    }
}