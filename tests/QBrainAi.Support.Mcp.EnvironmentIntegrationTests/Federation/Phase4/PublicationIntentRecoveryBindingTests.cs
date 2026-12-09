using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase4;

/// <summary>Runs real recovery against native history and reopened host-local intent storage.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-003, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart,
/// TR-MCP-FEDERATION-002 and TEST-MCP-223.</remarks>
[Trait("Category", "Integration")]
public sealed class PublicationIntentRecoveryBindingTests
{
    /// <summary>Reconstructs one lost intent and delivers its exact commit while excluding imported history.</summary>
    [Fact]
    public Task OfflineCommitDiscoveredAfterRestart() =>
        FederationLocalExecutionBindingTests.ExecutePublicationRecoveryContractAsync();
}