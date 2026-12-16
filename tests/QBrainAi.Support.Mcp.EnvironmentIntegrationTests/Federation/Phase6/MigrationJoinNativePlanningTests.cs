using System.Collections.Immutable;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase6;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

/// <summary>Binds the mock-validated divergence planning assertions to frozen SQLite and native Dolt history.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
[Trait("Category", "Integration")]
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class MigrationJoinNativePlanningTests
{
    private const string Workspace = "/phase6-native-join-legacy";
    private const string LegacyKey = "TODO-7";
    private const string CanonicalKey = "EXEC-TODO-LG-007";

    /// <summary>Proves mapped A and B are independently observed, require review and leave the seed head untouched.</summary>
    [Fact]
    public async Task FrozenDivergenceRequiresReviewBeforeWritingAnImport()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var fixture = new DoltNativeMigrationProbe();
        var directory = Directory.CreateTempSubdirectory("qbrain-phase6-join-");
        try
        {
            var route = new FederationProjectRoute(Guid.NewGuid(), "LG", "owner", Workspace, "phase2", "main", fixture.ConnectionString);
            var seed = await CreateFrozenAsync(directory, route, "seed", "A", cancellation);
            var legacy = await CreateFrozenAsync(directory, route, "join", "B", cancellation);
            var seedPlan = await FederationSeedPlanningService.PlanAsync(seed.Provider, route, seed.Input, [], cancellation);
            await FederationSeedPlanningService.WithVerifiedProjectAsync(seed.Provider, route, seed.Input, [], seedPlan.ManifestHash,
                (manifest, reader, token) => FederationSeedExecutor.CopyAsync(route, manifest, reader, false, token), cancellation);
            var seedReceipt = await FederationSeedPlanningService.WithVerifiedProjectAsync(seed.Provider, route, seed.Input, [],
                seedPlan.ManifestHash, (manifest, reader, token) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, token), cancellation);
            var seedHead = Assert.IsType<string>(seedReceipt.TargetHead);

            await using (var native = new MySqlConnection(fixture.ConnectionString))
            {
                await native.OpenAsync(cancellation);
                await using var create = native.CreateCommand();
                create.CommandText = "CALL DOLT_BRANCH('planning-fixture', @seed)";
                create.Parameters.AddWithValue("@seed", seedHead);
                await create.ExecuteNonQueryAsync(cancellation);
            }

            var settings = new MySqlConnectionStringBuilder(fixture.ConnectionString);
            settings.Database += "/planning-fixture";
            await using var target = new MySqlConnection(settings.ConnectionString);
            await target.OpenAsync(cancellation);
            var before = await FederationHistorySql.ReadStateAsync(target, cancellation);
            var sourcePlan = await FederationSeedPlanningService.PlanAsync(legacy.Provider, route, legacy.Input, [], cancellation);
            var inventory = await FederationSeedPlanningService.WithVerifiedProjectAsync(legacy.Provider, route, legacy.Input, [],
                sourcePlan.ManifestHash, (_, reader, token) =>
                    FederationJoinInventory.ReadAsync(target, before.Head, seedHead, reader, token), cancellation);
            var todo = Assert.Single(inventory, row => row.Table == "TodoItems");
            Assert.NotEqual(todo.SourceHash, todo.SeedHash);

            await using var read = target.CreateCommand();
            read.CommandText = "SELECT Title FROM TodoItems AS OF @seed WHERE Id = @id";
            read.Parameters.AddWithValue("@seed", seedHead);
            read.Parameters.AddWithValue("@id", CanonicalKey);
            var seedTitle = Assert.IsType<string>(await read.ExecuteScalarAsync(cancellation));
            read.CommandText = "SELECT DOLT_MERGE_BASE(@seed, 'HEAD')";
            var common = Assert.IsType<string>(await read.ExecuteScalarAsync(cancellation));
            read.CommandText = "SELECT hash FROM dolt_branches WHERE name LIKE 'migration/%'";
            var imported = await read.ExecuteScalarAsync(cancellation);
            string legacyTitle;
            var readOnly = new SqliteConnectionStringBuilder(legacy.Provider.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
            await using (var original = new SqliteConnection(readOnly.ConnectionString))
            {
                await original.OpenAsync(cancellation);
                await using var legacyTitleCommand = original.CreateCommand();
                legacyTitleCommand.CommandText = "SELECT Title FROM TodoItems WHERE Id = @id";
                legacyTitleCommand.Parameters.AddWithValue("@id", LegacyKey);
                legacyTitle = Assert.IsType<string>(await legacyTitleCommand.ExecuteScalarAsync(cancellation));
            }

            var expected = new MigrationJoinContract.DivergentRow(CanonicalKey, "A", "B");
            var observed = new MigrationJoinContract.DivergentRow(CanonicalKey, seedTitle, legacyTitle);
            MigrationJoinContract.VerifyPendingDivergence(expected,
                new(observed, todo.RequiresReview, common == seedHead, imported as string));
            Assert.Equal(seedHead, before.Head);
            Assert.Equal(before, await FederationHistorySql.ReadStateAsync(target, cancellation));
            Assert.Equal(legacy.Input.SourceFingerprint, await ReadFingerprintAsync(legacy.Path, cancellation));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Creates a distinct frozen source with the same explicit canonical identity mapping.</summary>
    private static async Task<FrozenFixture> CreateFrozenAsync(DirectoryInfo directory, FederationProjectRoute route,
        string name, string title, CancellationToken cancellation)
    {
        var path = Path.Combine(directory.FullName, name + ".sqlite");
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
        var provider = McpDatabaseProviderFactory.CreateOptions("sqlite", connection);
        var options = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(options, provider);
        await Phase3SeedPlanningServiceTests.CreateSourceAsync(options.Options, Workspace, LegacyKey, title, cancellation);
        var hash = await ReadFingerprintAsync(path, cancellation);
        var input = new FederationMigrationPlanInput(Guid.NewGuid(), route.ProjectId, WorkspaceIdentity.GetStorageKey(Workspace),
            provider.ProviderKind, "", route.SchemaVersion, hash, "phase6-native-review", [], [],
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
            [new("LG", "EXEC-TODO", LegacyKey, CanonicalKey, "phase6-native-review")], [])
        {
            SourceOriginNodeId = "LG",
            IsPortableMemoryValue = static (_, _) => true,
        };
        return new(path, provider, input);
    }

    /// <summary>Reads the original source fingerprint without mutating the persisted database.</summary>
    private static async Task<string> ReadFingerprintAsync(string path, CancellationToken cancellation)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellation));
    }

    /// <summary>Separates the test-owned source path from its provider and policy input.</summary>
    private sealed record FrozenFixture(string Path, McpDatabaseProviderOptions Provider, FederationMigrationPlanInput Input);
}
