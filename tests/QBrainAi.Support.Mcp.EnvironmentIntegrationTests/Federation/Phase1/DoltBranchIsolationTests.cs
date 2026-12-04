using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Exercises the exact alternating branch assertions over one native SQL connection pool.</summary>
/// <remarks>2026-11-26: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch, TR-MCP-FEDERATION-004, TEST-MCP-225. 2026-12-04: Enroll the same disposable-fixture assertions on Windows and Linux under the existing criteria.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationProviders")]
public sealed class DoltBranchIsolationTests(ITestOutputHelper output)
{
    /// <summary>Verifies the branch and its T1 value on each of 100 reads with actual pooled reuse.</summary>
    [Fact]
    public void PooledConnectionNeverLeaksThePreviouslySelectedBranch()
    {
        using var probe = new Phase0Task002BranchProbe(output);
        Phase0StorageBoundaryContract.AssertPooledBranchIsolation(probe);
        Assert.Equal(50, probe.ConnectionIds["main"].Count);
        Assert.Equal(50, probe.ConnectionIds["feature/search"].Count);
        var main = Assert.Single(probe.ConnectionIds["main"].Distinct());
        var feature = Assert.Single(probe.ConnectionIds["feature/search"].Distinct());
        Assert.NotEqual(main, feature);
    }
}

/// <summary>Uses a reset-enabled physical pool per branch and verifies every selected branch before a read.</summary>
/// <remarks>2026-11-26: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch, TR-MCP-FEDERATION-004, TEST-MCP-225.
/// A branch-qualified connection string keeps the project and branch fixed for a connection's lifetime.</remarks>
internal sealed class Phase0Task002BranchProbe : IPhase0PooledReadProbe, IDisposable
{
    private readonly FederationDoltContractStore store = new();
    private readonly string database;
    private readonly Dictionary<string, string> pooledConnectionStrings = new(StringComparer.Ordinal);
    private readonly ITestOutputHelper output;

    /// <summary>Creates main and feature/search with the same key and different committed values.</summary>
    internal Phase0Task002BranchProbe(ITestOutputHelper output)
    {
        this.output = output;
        var suffix = store.Create();
        using (var setup = store.OpenContext(suffix))
        {
            setup.Database.EnsureCreated();
            setup.Rows.Add(Phase0Task002NativeRow.FromFixture(new("T1", "main", 12.3400m,
                new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero), null)));
            setup.SaveChanges();
        }

        using var seed = store.OpenDolt(suffix);
        database = seed.Database;
        Commit(seed, "Seed main");
        FederationDoltContractStore.Execute(seed, "CALL DOLT_BRANCH('feature/search')");
        SelectBranch(seed, "feature/search");
        FederationDoltContractStore.Execute(seed, "UPDATE compat_rows SET Title='feature' WHERE Id='T1'");
        Commit(seed, "Seed feature/search");
        foreach (var branch in new[] { "main", "feature/search" })
        {
            pooledConnectionStrings.Add(branch, new MySqlConnectionStringBuilder(store.ConnectionString(suffix))
            {
                Database = $"{database}/{branch}",
                Pooling = true,
                ConnectionReset = true,
                MaximumPoolSize = 1
            }.ConnectionString);
        }
    }

    /// <summary>Gets the physical server connection IDs for each checkout from a branch-specific pool.</summary>
    internal Dictionary<string, List<long>> ConnectionIds { get; } = new(StringComparer.Ordinal)
    {
        ["main"] = [],
        ["feature/search"] = []
    };

    /// <inheritdoc/>
    public Phase0BranchRead Read(string projectId, string branch, string rowId)
    {
        if (projectId != "Atlas" || branch is not ("main" or "feature/search"))
            throw new ArgumentException("The pooled read must name the fixture project and a fixture branch.");

        using var connection = new MySqlConnection(pooledConnectionStrings[branch]);
        connection.Open();
        var actualBranch = (string?)FederationDoltContractStore.Scalar(connection, "SELECT ACTIVE_BRANCH()");
        var actualDatabase = (string?)FederationDoltContractStore.Scalar(connection, "SELECT DATABASE()");
        Assert.Equal(branch, actualBranch);
        Assert.True(actualDatabase == database || actualDatabase == $"{database}/{branch}", $"Unexpected database {actualDatabase}");
        var connectionId = Convert.ToInt64(FederationDoltContractStore.Scalar(connection, "SELECT CONNECTION_ID()"), CultureInfo.InvariantCulture);
        ConnectionIds[branch].Add(connectionId);

        using var command = FederationDoltContractStore.Command(connection, "SELECT Id, Title FROM compat_rows WHERE Id = @p0", rowId);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        var observation = new Phase0BranchRead("Atlas", actualBranch!, reader.GetString(0), reader.GetString(1));
        Assert.False(reader.Read());
        output.WriteLine($"{connectionId}: {System.Text.Json.JsonSerializer.Serialize(observation)}");
        return observation;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var connectionString in pooledConnectionStrings.Values)
        {
            using var connection = new MySqlConnection(connectionString);
            MySqlConnection.ClearPool(connection);
        }
    }

    /// <summary>Sets the explicitly qualified database and branch on the leased connection.</summary>
    private void SelectBranch(MySqlConnection connection, string branch)
        => connection.ChangeDatabase($"{database}/{branch}");

    /// <summary>Creates a test-only history starting point for the specified branch.</summary>
    internal static void Commit(MySqlConnection connection, string message)
        => FederationDoltContractStore.Execute(connection, "CALL DOLT_COMMIT('-A', '-m', @p0, '--author', 'Task002 <task002@example.invalid>')", message);
}