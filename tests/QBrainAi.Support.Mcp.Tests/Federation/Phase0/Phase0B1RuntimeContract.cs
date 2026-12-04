namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Facts observed by opening one disposable Phase 0 database through its managed driver.</summary>
/// <param name="Provider">Canonical fixture identity.</param>
/// <param name="EngineVersion">Exact version returned by the SQL engine.</param>
/// <param name="ConnectionType">Runtime name of the actual connection type.</param>
/// <param name="SelectOne">Value returned by an independent SQL query.</param>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed record Phase0B1RuntimeObservation(string Provider, string EngineVersion, string ConnectionType, int SelectOne);

/// <summary>Checks the exact fixture versions and managed connections required for the Phase 0 handoff.</summary>
/// <remarks>
/// 2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// These assertions cover fixture resolution and SQL connectivity against the recorded B1 fixture policy.
/// 2026-11-24: The operator accepted any SQL Server 2025 (17.0) build for native Windows B1 evidence.
/// Record the measured build. The Linux fixture still uses the exact version from the pinned image.
/// Phase 1 owns application factory selection and migration-history separation.
/// </remarks>
internal static class Phase0B1RuntimeContract
{
    private static readonly Phase0B1RuntimeObservation[] Pins =
    [
        new("dolt", "2.7.4", "MySqlConnector.MySqlConnection", 1),
        new("postgresql", "180001", "Npgsql.NpgsqlConnection", 1),
        new("sqlite", "3.53.3", "Microsoft.Data.Sqlite.SqliteConnection", 1),
        new("sqlserver", "17.0.5065.9", "Microsoft.Data.SqlClient.SqlConnection", 1),
    ];

    /// <summary>Requires one observation per fixture and rejects ambiguous or substituted rows.</summary>
    /// <param name="observed">Independent observations from the current host.</param>
    /// <param name="windowsSqlServer2025">Use the approved native Windows SQL Server version family.</param>
    internal static void AssertInventory(
        IReadOnlyList<Phase0B1RuntimeObservation> observed, bool windowsSqlServer2025 = false)
    {
        Assert.Equal(Pins.Select(pin => pin.Provider), observed.Select(row => row.Provider).Order(StringComparer.Ordinal));
        foreach (var row in observed)
            AssertFixture(row.Provider, row, windowsSqlServer2025);
    }

    /// <summary>Checks one fixture against the frozen policy for the requested provider.</summary>
    /// <param name="provider">Fixture requested before opening the connection.</param>
    /// <param name="observed">Measured connection type, SQL engine version and result.</param>
    /// <param name="windowsSqlServer2025">Use the approved native Windows SQL Server version family.</param>
    internal static void AssertFixture(
        string provider, Phase0B1RuntimeObservation observed, bool windowsSqlServer2025 = false)
    {
        var pin = Assert.Single(Pins, pin => pin.Provider == provider);
        Assert.Equal(pin.Provider, observed.Provider);
        Assert.Equal(pin.ConnectionType, observed.ConnectionType);
        if (windowsSqlServer2025 && provider == "sqlserver")
        {
            Assert.True(
                Version.TryParse(observed.EngineVersion, out var version) &&
                version is { Major: 17, Minor: 0, Revision: >= 0 },
                $"Expected a complete SQL Server 17.0 build, observed '{observed.EngineVersion}'.");
        }
        else
        {
            Assert.Equal(pin.EngineVersion, observed.EngineVersion);
        }

        Assert.Equal(pin.SelectOne, observed.SelectOne);
    }
}
