namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Verifies operator-authorized schema catch-up through the pinned native worker.</summary>
/// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
[Trait("Category", "FederationPinnedNative")]
public sealed class FederationPinnedSchemaCatchUpTests
{
    /// <summary>Exercises the exact binary-completion receipt and both ordinary and unpublished owner schema merges.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. A disposable fixture represents the exact installed artifact.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OperatorBinaryCompletionAuthorizesExactLocalSchemaMerges() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("AuthorizedSchemaCatchUp", nativeUpload: true,
            ordinaryReceive: true);
}
