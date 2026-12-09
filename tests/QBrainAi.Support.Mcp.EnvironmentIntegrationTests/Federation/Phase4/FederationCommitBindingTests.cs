using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.Tests.Federation.Phase4;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase4;

/// <summary>Runs the Phase 4 commit assertions through the real workspace and native Dolt.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001. FR-MCP-175 ac-SaveDoesNotPublish, ac-VersionCommitTriggersSync,
/// ac-HubRequestDoesNotCommitDraft, FR-MCP-189 ac-CommitRetryReturnsSameHash and
/// ac-PreviewChangeRequiresReview, FR-MCP-184 ac-CommitPreviewBlocksSecret, TEST-MCP-223/232/237.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationCommitBindingTests
{
    /// <summary>Binds every previously mock-proven commit scenario to the product boundary.</summary>
    [Theory]
    [InlineData("draft save")]
    [InlineData("explicit commit")]
    [InlineData("incoming poll")]
    [InlineData("preview invalidation")]
    [InlineData("lost reply")]
    [InlineData("secret preview")]
    public async Task CommitContractUsesRealStores(string scenario)
    {
        var assertion = scenario switch
        {
            "draft save" => (Func<IFederationCommitProbe, Task>)FederationCommitContract.AssertSaveAsync,
            "explicit commit" => FederationCommitContract.AssertCommitAsync,
            "incoming poll" => FederationCommitContract.AssertPollAsync,
            "preview invalidation" => FederationCommitContract.AssertChangedPreviewAsync,
            "lost reply" => FederationCommitContract.AssertLostReplyAsync,
            "secret preview" => FederationCommitContract.AssertSecretPreviewAsync,
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        await FederationLocalExecutionBindingTests.ExecuteCommitContractAsync(assertion);
    }
}