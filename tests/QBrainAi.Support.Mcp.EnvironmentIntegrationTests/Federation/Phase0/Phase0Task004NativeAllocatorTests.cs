using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the four existing Task004 allocator safety cases with disposable native Dolt and SQLite.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230. This class is the SQLite control lane.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeAllocatorTests(ITestOutputHelper output)
{
    /// <summary>Applies one exact shared safety case to a fresh independently owned native storage pair.</summary>
    /// <param name="scenario">One of the four pre-existing mock-proven scenarios.</param>
    /// <returns>A task that completes after an independent reopen and durable state read.</returns>
    [Theory]
    [InlineData("Concurrent")]
    [InlineData("LostContent")]
    [InlineData("Restore")]
    [InlineData("Exhausted")]
    public async Task NativeAllocatorSurvivesBoundaryFailures(string scenario)
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt test instance first.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        using var probe = new Phase0Task004NativeAllocatorProbe(stores);
        await (scenario switch
        {
            "Concurrent" => Phase0AllocatorSafetyContract.AssertConcurrentAsync(probe),
            "LostContent" => Phase0AllocatorSafetyContract.AssertLostContentAsync(probe),
            "Restore" => Phase0AllocatorSafetyContract.AssertRestoreAsync(probe),
            "Exhausted" => Phase0AllocatorSafetyContract.AssertExhaustedAsync(probe),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown Task004 allocator safety scenario.")
        });

        Assert.Equal(1, probe.Reopens);
        Assert.Equal(scenario == "LostContent", probe.ProjectConstraintRejected);
        Assert.Equal(scenario == "Restore", probe.RestoredFromBackup);
        output.WriteLine("Task004 allocator provider pair: SQLite control / Dolt project");
        output.WriteLine($"Task004 native project constraint rejection: {probe.ProjectConstraintRejected}");
        output.WriteLine($"Task004 native SQLite control restore: {probe.RestoredFromBackup}");
        output.WriteLine($"Task004 independent allocator reopen: {probe.Reopens}");
        output.WriteLine("Task004 retained allocator control root: " + stores.ControlRoot);
    }
}
