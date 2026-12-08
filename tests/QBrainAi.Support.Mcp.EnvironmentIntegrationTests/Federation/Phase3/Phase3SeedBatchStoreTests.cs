using System.Collections.Immutable;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase3;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Binds the scripted resume assertions to physical Dolt rows and the target-local SQL journal.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
[Trait("Category", "Integration")]
// 2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, ac-FailedVerifyCannotCutover; TEST-MCP-235.
// Shared fixture catalog creation and deletion must not interrupt another case's metadata reads.
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class Phase3SeedBatchStoreTests
{
    private const string ChildConnectionVariable = "QBRAIN_PHASE3_BATCH_CRASH_CONNECTION";

    /// <summary>Checks replay after process death, changed-source refusal and rollback on a failed row.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected; TEST-MCP-235.</remarks>
    [Fact]
    public async Task NativeTransactionCouplesRowsAndJournalAcrossConnectionLoss()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var plan = new FederationMigrationManifest(
            Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"), Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb"),
            "Atlas", McpDatabaseProviderKind.Sqlite, "fixture-v1", "fixture-v1", "S0", "fixture-v1", new string('A', 64),
            [], ImmutableSortedDictionary<string, FederationMigrationPolicy>.Empty, [], []);
        var projection = new FederationMigrationProjection("phase3-batch-fixture-v1",
            [new("Id", FederationMigrationValueKind.Text), new("Title", FederationMigrationValueKind.Text)], null);
        var firstKey = FederationMigrationRowDigest.HashRow("fixture-key", ["T1"]);
        var secondKey = FederationMigrationRowDigest.HashRow("fixture-key", ["T2"]);
        var first = new FederationSeedBatch("SeedFixtureRows", projection, firstKey, firstKey, [["T1", "first"]]);
        var second = new FederationSeedBatch("SeedFixtureRows", projection, secondKey, secondKey, [["T2", "second"]]);
        var crashTarget = Environment.GetEnvironmentVariable(ChildConnectionVariable);
        if (crashTarget is not null)
        {
            var selected = new MySqlConnectionStringBuilder(crashTarget);
            Assert.Equal("127.0.0.1", selected.Server);
            Assert.StartsWith("migration_binding_", selected.Database, StringComparison.Ordinal);
            await using var child = new MySqlConnection(selected.ConnectionString);
            await child.OpenAsync(cancellationToken);
            var store = new FederationSeedBatchStore(child, plan);
            Assert.True(await store.ApplyAsync(first, cancellationToken));
            await Phase3NativeChild.AwaitTerminationAsync(cancellationToken);
            return;
        }

        using var fixture = new DoltNativeMigrationProbe();
        await using (var original = new MySqlConnection(fixture.ConnectionString))
        {
            await original.OpenAsync(cancellationToken);
            await RunAsync(original, """
                CREATE TABLE SeedFixtureRows (Id VARCHAR(16) PRIMARY KEY, Title VARCHAR(100) NOT NULL)
                """, cancellationToken);
            await new FederationSeedBatchStore(original, plan).ReserveAsync(cancellationToken);
        }

        var crashDirectory = Directory.CreateTempSubdirectory("qbrain-phase3-batch-crash-");
        try
        {
            await Phase3NativeChild.KillAtCheckpointAsync(GetType(), nameof(NativeTransactionCouplesRowsAndJournalAcrossConnectionLoss),
                crashDirectory.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [ChildConnectionVariable] = fixture.ConnectionString,
                }, cancellationToken);
        }
        finally
        {
            crashDirectory.Delete(recursive: true);
        }

        await using var reopened = new MySqlConnection(fixture.ConnectionString);
        await reopened.OpenAsync(cancellationToken);
        var changed = new FederationSeedBatchStore(reopened, plan with { SourceFingerprint = "S1" });
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => changed.ApplyAsync(second, cancellationToken));
        MigrationResumeContract.AssertChangedSource(new(409, refused.Message, "S0", "S1", "S0", "sqlite",
            await ReadColumnAsync(reopened, "SELECT Id FROM SeedFixtureRows", cancellationToken),
            await ReadJournalAsync(reopened, firstKey, secondKey, cancellationToken), 0, 0));

        var resumed = new FederationSeedBatchStore(reopened, plan);
        var alreadyApplied = !await resumed.ApplyAsync(first, cancellationToken) ? 1 : 0;
        var newlyApplied = await resumed.ApplyAsync(second, cancellationToken) ? 1 : 0;
        MigrationResumeContract.AssertResumed(new(200, null, "S0", "S0", "S0", "sqlite",
            await ReadColumnAsync(reopened, "SELECT Id FROM SeedFixtureRows", cancellationToken),
            await ReadJournalAsync(reopened, firstKey, secondKey, cancellationToken), alreadyApplied, newlyApplied));

        var status = await resumed.ReadStatusAsync(cancellationToken);
        Assert.True(status.HasValue);
        Assert.Equal(("running", 2L, 2L), (status.Value.Attempt.State, status.Value.Batches, status.Value.Rows));

        var thirdKey = FederationMigrationRowDigest.HashRow("fixture-key", ["T3"]);
        var fourthKey = FederationMigrationRowDigest.HashRow("fixture-key", ["T4"]);
        var failed = new FederationSeedBatch("SeedFixtureRows", projection, thirdKey, fourthKey,
            [["T3", "will roll back"], ["T2", "existing"]]);
        await Assert.ThrowsAsync<MySqlException>(() => resumed.ApplyAsync(failed, cancellationToken));
        Assert.Equal(new[] { "T1", "T2" }, await ReadColumnAsync(reopened,
            "SELECT Id FROM SeedFixtureRows ORDER BY Id", cancellationToken));
        Assert.Equal(new[] { "batch1", "batch2" }, (await ReadJournalAsync(reopened, firstKey, secondKey, cancellationToken)).Order());

        await RunAsync(reopened, "CALL DOLT_ADD('-A')", cancellationToken);
        var staged = await ReadColumnAsync(reopened, "SELECT table_name FROM dolt_status WHERE staged = 1", cancellationToken);
        Assert.Contains("SeedFixtureRows", staged);
        Assert.DoesNotContain("qbrain_seed_attempt", staged);
        Assert.DoesNotContain("qbrain_seed_batch", staged);
    }

    /// <summary>Maps independently read physical key ranges to the fixed contract's page labels.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TEST-MCP-235.</remarks>
    private static async Task<string[]> ReadJournalAsync(MySqlConnection connection, string firstKey, string secondKey,
        CancellationToken cancellationToken)
    {
        var keys = await ReadColumnAsync(connection, "SELECT first_key FROM qbrain_seed_batch", cancellationToken);
        return [.. keys.Select(key => key == firstKey ? "batch1" : key == secondKey ? "batch2" : key)];
    }

    /// <summary>Reads native target values directly, independently of the journal implementation.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TEST-MCP-235.</remarks>
    private static async Task<string[]> ReadColumnAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
            values.Add(reader.GetString(0));

        return [.. values];
    }

    /// <summary>Runs fixture setup and staged-state verification on the owned target.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TEST-MCP-235.</remarks>
    private static async Task RunAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
