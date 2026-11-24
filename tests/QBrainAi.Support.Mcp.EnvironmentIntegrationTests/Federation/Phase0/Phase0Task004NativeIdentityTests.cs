using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Exercises the two shared Task004 FR-MCP-182 assertions against owned native stores.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009 and TEST-MCP-230. The two creators and the reconciliation destination each have their own
/// Dolt repository. Controls hold separate allocator state or exact historical payload bytes.
/// 2026-11-24: Retains the original SQLite facts and binds both assertions to the other three native control providers.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeIdentityTests(ITestOutputHelper output)
{
    /// <summary>Allocates from both independent sequence-one controls and rereads the two reconciled Dolt rows.</summary>
    [Fact]
    public void DistinctCreatorsPreserveBothRows() => AssertDistinctCreators(Phase0Task004AllocatorProvider.Sqlite);

    /// <summary>Exercises the same distinct-creator assertion with an alternate native control.</summary>
    /// <param name="controlProvider">The exact name of the native control provider.</param>
    [Theory]
    [InlineData("Dolt")]
    [InlineData("PostgreSQL")]
    [InlineData("SQL Server")]
    public void DistinctCreatorsPreserveBothRowsWithNativeControl(string controlProvider)
        => AssertDistinctCreators(ParseProvider(controlProvider));

    /// <summary>Runs the common assertions and confirms independently reopened allocator state.</summary>
    private void AssertDistinctCreators(Phase0Task004AllocatorProvider provider)
    {
        var stores = OpenStores();
        var control = CreateControl(stores, provider);
        var probe = new Phase0Task004NativeDistinctCreators(stores, control);

        Phase0IdentityIsolationContract.AssertDistinctCreators(probe);
        probe.AssertIndependentControls();

        var rows = probe.ReadTodos().OrderBy(row => row.Origin);
        output.WriteLine("Task004 independent sequence-one TODOs: " + string.Join(", ", rows.Select(row => row.Id)));
        output.WriteLine("Task004 source commits remain clean after both observed rows were ingested into a third native Dolt database.");
        output.WriteLine($"Task004 distinct-creator provider pair: {provider} {probe.ControlVersion} control / Dolt project");
        if (provider == Phase0Task004AllocatorProvider.Sqlite)
        {
            output.WriteLine("Task004 retained SQLite control files: " + stores.ControlRoot);
        }
    }

    /// <summary>Reopens exact typed aliases and six byte-preserved history rows across the native store boundary.</summary>
    [Fact]
    public void LegacyAliasesPreserveOriginalHistory() => AssertLegacyPreservation(Phase0Task004AllocatorProvider.Sqlite);

    /// <summary>Exercises the same history-preservation assertion with an alternate native control.</summary>
    /// <param name="controlProvider">The exact name of the native control provider.</param>
    [Theory]
    [InlineData("Dolt")]
    [InlineData("PostgreSQL")]
    [InlineData("SQL Server")]
    public void LegacyAliasesPreserveOriginalHistoryWithNativeControl(string controlProvider)
        => AssertLegacyPreservation(ParseProvider(controlProvider));

    /// <summary>Runs the common alias assertions and checks the four out-of-scope lookups.</summary>
    private void AssertLegacyPreservation(Phase0Task004AllocatorProvider provider)
    {
        var stores = OpenStores();
        var control = CreateControl(stores, provider);
        var probe = new Phase0Task004NativeLegacyAliases(stores, control, provider);

        Phase0IdentityIsolationContract.AssertLegacyPreservation(probe);
        Assert.Equal(12, probe.ValidatedHistoryLocators);
        Assert.Null(probe.Resolve("Other", "LA", "Todo", "IMPL-UNITGREEN-001"));
        Assert.Null(probe.Resolve("Atlas", "LG", "Todo", "IMPL-UNITGREEN-001"));
        Assert.Null(probe.Resolve("Atlas", "LA", "Document", "IMPL-UNITGREEN-001"));
        Assert.Null(probe.Resolve("Atlas", "LA", "Todo", "impl-unitgreen-001"));

        output.WriteLine($"Task004 legacy-preservation provider pair: {provider} {probe.ControlVersion} control / Dolt project");
        output.WriteLine("Task004 reopened 2 typed Dolt aliases and 6 original history records.");
        output.WriteLine("Task004 scoped history locators validated across stores: " + probe.ValidatedHistoryLocators);
        if (provider == Phase0Task004AllocatorProvider.Sqlite)
        {
            output.WriteLine("Task004 retained history bytes: " + stores.ControlRoot);
        }
    }

    /// <summary>Resolves the declared theory inputs to the native control choices.</summary>
    private static Phase0Task004AllocatorProvider ParseProvider(string name) => name switch
    {
        "Dolt" => Phase0Task004AllocatorProvider.Dolt,
        "PostgreSQL" => Phase0Task004AllocatorProvider.PostgreSql,
        "SQL Server" => Phase0Task004AllocatorProvider.SqlServer,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown Task004 identity control provider.")
    };

    /// <summary>Creates the control factory after verifying the identity matrix's exact external engine versions.</summary>
    private static Phase0Task004AllocatorControl CreateControl(
        Phase0Task004NativeStateStore stores, Phase0Task004AllocatorProvider provider)
    {
        var postgresConnection = provider == Phase0Task004AllocatorProvider.PostgreSql
            ? Environment.GetEnvironmentVariable("MCP_TEST_POSTGRES_CONNECTION")
            : null;
        var expectedVersion = provider switch
        {
            Phase0Task004AllocatorProvider.PostgreSql => "180001",
            Phase0Task004AllocatorProvider.SqlServer => OperatingSystem.IsWindows() ? "17.0.4025.3" : "17.0.5065.9",
            _ => null
        };
        return new Phase0Task004AllocatorControl(stores, provider, postgresConnection, expectedVersion);
    }

    /// <summary>Requires the fixture-supplied ownership record and creates isolated native databases per test.</summary>
    private static Phase0Task004NativeStateStore OpenStores()
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt fixture first.");
        return new Phase0Task004NativeStateStore(ownership);
    }
}
