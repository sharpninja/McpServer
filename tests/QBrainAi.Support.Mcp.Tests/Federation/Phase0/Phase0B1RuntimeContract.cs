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
/// Pins come from the approved B1 receipt. These assertions cover fixture resolution and SQL connectivity.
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
    internal static void AssertInventory(IReadOnlyList<Phase0B1RuntimeObservation> observed)
    {
        Assert.Equal(Pins.Select(pin => pin.Provider), observed.Select(row => row.Provider).Order(StringComparer.Ordinal));
        foreach (var row in observed)
            AssertFixture(row.Provider, row);
    }

    /// <summary>Checks one fixture against the frozen policy for the requested provider.</summary>
    /// <param name="provider">Fixture requested before opening the connection.</param>
    /// <param name="observed">Measured connection type, SQL engine version and result.</param>
    internal static void AssertFixture(string provider, Phase0B1RuntimeObservation observed)
    {
        var pin = Assert.Single(Pins, pin => pin.Provider == provider);
        Assert.Equal(pin.Provider, observed.Provider);
        Assert.Equal(pin.ConnectionType, observed.ConnectionType);
        Assert.Equal(pin.EngineVersion, observed.EngineVersion);
        Assert.Equal(pin.SelectOne, observed.SelectOne);
    }
}
