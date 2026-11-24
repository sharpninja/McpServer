namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Proves that the shared B1 fixture assertions reject substitutions and incomplete observations.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public sealed class Phase0B1RuntimeMockGateTests
{
    /// <summary>Accepts the independently specified fixture observations in arbitrary order.</summary>
    [Fact]
    public void ExactFixtureInventoryPasses()
    {
        var observations = Observations();
        Phase0B1RuntimeContract.AssertInventory(observations.Reverse().ToArray());
        foreach (var row in observations)
            Phase0B1RuntimeContract.AssertFixture(row.Provider, row);
    }

    /// <summary>Rejects every field substitution through the same assertion used by the native adapter.</summary>
    /// <param name="provider">Fixture requested before probing.</param>
    [Theory]
    [InlineData("dolt")]
    [InlineData("postgresql")]
    [InlineData("sqlite")]
    [InlineData("sqlserver")]
    public void WrongFixtureFactsAreRejected(string provider)
    {
        var rows = Observations();
        var expected = Assert.Single(rows, row => row.Provider == provider);
        var wrongVersion = provider switch
        {
            "postgresql" => "170010",
            "sqlserver" => "17.0.4025.3",
            _ => "0.0.0",
        };
        var negatives = new[]
        {
            expected with { Provider = "foreign" },
            expected with { EngineVersion = wrongVersion },
            expected with { ConnectionType = rows.First(row => row.Provider != provider).ConnectionType },
            expected with { SelectOne = 0 },
        };
        foreach (var wrong in negatives)
        {
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0B1RuntimeContract.AssertFixture(provider, wrong));
            var inventory = rows.Select(row => row.Provider == provider ? wrong : row).ToArray();
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0B1RuntimeContract.AssertInventory(inventory));
        }
    }

    /// <summary>Rejects a missing provider, duplicate row, or unapproved provider request.</summary>
    [Fact]
    public void IncompleteOrAmbiguousFixtureInventoryIsRejected()
    {
        var rows = Observations();
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0B1RuntimeContract.AssertInventory(rows[..3]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0B1RuntimeContract.AssertInventory([rows[0], rows[1], rows[2], rows[2]]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0B1RuntimeContract.AssertFixture("foreign", rows[0]));
    }

    /// <summary>Independently authored SQL observations used for the mock-first gate.</summary>
    private static Phase0B1RuntimeObservation[] Observations() =>
    [
        new("sqlite", "3.53.3", "Microsoft.Data.Sqlite.SqliteConnection", 1),
        new("dolt", "2.7.4", "MySqlConnector.MySqlConnection", 1),
        new("sqlserver", "17.0.5065.9", "Microsoft.Data.SqlClient.SqlConnection", 1),
        new("postgresql", "180001", "Npgsql.NpgsqlConnection", 1),
    ];
}
