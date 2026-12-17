using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase4;

/// <summary>Exercises the branch lifecycle contract on real HTTP, Dolt and independent peer stores.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged,
/// ac-BranchMergeRequiresExpectedHeads and FR-MCP-183 ac-StaleBranchReportedNotDeleted.
/// TR-MCP-FEDERATION-004/010 and TEST-MCP-225/231.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationBranchBindingTests
{
    /// <summary>Runs the same scenarios verified by the green Phase 4 branch mock gate.</summary>
    [Theory]
    [InlineData("publish")]
    [InlineData("merge")]
    [InlineData("mcp-merge")]
    [InlineData("stale")]
    public Task BranchLifecycleUsesRealStores(string scenario) =>
        FederationLocalExecutionBindingTests.ExecuteBranchContractAsync(scenario);
}