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

    /// <summary>Accepts distinct exact 17.0 builds for the native Windows fixture only.</summary>
    /// <param name="build">Complete engine build reported by the fixture.</param>
    /// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234. Covers the operator-approved Windows version family.</remarks>
    [Theory]
    [InlineData("17.0.1155.3")]
    [InlineData("17.0.4025.3")]
    [InlineData("17.0.5065.9")]
    public void NativeWindowsSqlServerAcceptsComplete17Dot0Build(string build)
    {
        var rows = Observations();
        var observation = rows[2] with { EngineVersion = build };
        rows[2] = observation;
        Phase0B1RuntimeContract.AssertFixture("sqlserver", observation, windowsSqlServer2025: true);
        Phase0B1RuntimeContract.AssertInventory(rows, windowsSqlServer2025: true);
    }

    /// <summary>Rejects other version families, incomplete versions, wrong driver and missing SQL proof.</summary>
    /// <param name="build">Exact candidate version text to evaluate.</param>
    /// <param name="wrongDriver">Whether to substitute an unrelated driver identity.</param>
    /// <param name="selectOne">Result of the independent SQL scalar query.</param>
    /// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234. Retains discriminating runtime evidence checks.</remarks>
    [Theory]
    [InlineData("16.0.1000.6", false, 1)]
    [InlineData("17.1.1000.6", false, 1)]
    [InlineData("18.0.1000.6", false, 1)]
    [InlineData("17.0", false, 1)]
    [InlineData("17.0.invalid.9", false, 1)]
    [InlineData("17.0.4025.3", true, 1)]
    [InlineData("17.0.4025.3", false, 0)]
    public void NativeWindowsSqlServerRejectsWrongFixtureFacts(string build, bool wrongDriver, int selectOne)
    {
        var rows = Observations();
        var observation = rows[2] with
        {
            EngineVersion = build,
            ConnectionType = wrongDriver ? rows[0].ConnectionType : rows[2].ConnectionType,
            SelectOne = selectOne,
        };
        rows[2] = observation;
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            Phase0B1RuntimeContract.AssertFixture("sqlserver", observation, windowsSqlServer2025: true));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            Phase0B1RuntimeContract.AssertInventory(rows, windowsSqlServer2025: true));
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
