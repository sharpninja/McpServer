namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Verifies historical effect isolation through the provisioned native transport.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188, TR-MCP-FEDERATION-015 and TEST-MCP-236.</remarks>
[Trait("Category", "FederationPinnedNative")]
public sealed class FederationPinnedEffectBindingTests
{
    /// <summary>Receives an already-delivered result on B and proves that ten sync generations leave one stable effect.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportDoesNotSendExternalAction and ac-RetryDoesNotRepeatEffect,
    /// TR-MCP-FEDERATION-015 and TEST-MCP-236.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OrdinaryNodeImportsAndRetriesHistoricalEffectWithoutDispatch() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("EffectIsolation", nativeUpload: true);
}