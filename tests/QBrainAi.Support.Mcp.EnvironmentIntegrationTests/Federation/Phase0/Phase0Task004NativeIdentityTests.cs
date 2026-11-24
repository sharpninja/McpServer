using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Exercises the two shared Task004 FR-MCP-182 assertions against owned native stores.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009 and TEST-MCP-230. The two creators and the reconciliation destination each have their own
/// Dolt repository. The SQLite files hold separate local controls or exact historical payload bytes.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeIdentityTests(ITestOutputHelper output)
{
    /// <summary>Allocates from both independent sequence-one controls and rereads the two reconciled Dolt rows.</summary>
    [Fact]
    public void DistinctCreatorsPreserveBothRows()
    {
        var stores = OpenStores();
        var probe = new Phase0Task004NativeDistinctCreators(stores);

        Phase0IdentityIsolationContract.AssertDistinctCreators(probe);
        probe.AssertIndependentControls();

        var rows = probe.ReadTodos().OrderBy(row => row.Origin);
        output.WriteLine("Task004 independent sequence-one TODOs: " + string.Join(", ", rows.Select(row => row.Id)));
        output.WriteLine("Task004 source commits remain clean after both observed rows were ingested into a third native Dolt database.");
        output.WriteLine("Task004 retained SQLite control files: " + stores.ControlRoot);
    }

    /// <summary>Reopens exact typed aliases and six byte-preserved history rows across the native store boundary.</summary>
    [Fact]
    public void LegacyAliasesPreserveOriginalHistory()
    {
        var stores = OpenStores();
        var probe = new Phase0Task004NativeLegacyAliases(stores);

        Phase0IdentityIsolationContract.AssertLegacyPreservation(probe);
        Assert.Equal(12, probe.ValidatedHistoryLocators);
        Assert.Null(probe.Resolve("Other", "LA", "Todo", "IMPL-UNITGREEN-001"));
        Assert.Null(probe.Resolve("Atlas", "LG", "Todo", "IMPL-UNITGREEN-001"));
        Assert.Null(probe.Resolve("Atlas", "LA", "Document", "IMPL-UNITGREEN-001"));
        Assert.Null(probe.Resolve("Atlas", "LA", "Todo", "impl-unitgreen-001"));

        output.WriteLine("Task004 reopened 2 typed Dolt aliases and 6 original SQLite history records.");
        output.WriteLine("Task004 scoped history locators validated across stores: " + probe.ValidatedHistoryLocators);
        output.WriteLine("Task004 retained history bytes: " + stores.ControlRoot);
    }

    /// <summary>Requires the fixture-supplied ownership record and creates isolated native databases per test.</summary>
    private static Phase0Task004NativeStateStore OpenStores()
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt fixture first.");
        return new Phase0Task004NativeStateStore(ownership);
    }
}
