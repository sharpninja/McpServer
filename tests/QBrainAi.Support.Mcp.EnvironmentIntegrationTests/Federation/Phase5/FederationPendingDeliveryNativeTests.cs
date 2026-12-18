namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Verifies durable cancellation while the original native acceptance reply is in flight.</summary>
/// <remarks>2026-12-18: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
public sealed class FederationPendingDeliveryNativeTests
{
    /// <summary>Releases the original hub reply after cancellation, then checks publication and cancellation evidence.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task CancelsPendingDeliveryBeforeTheOriginalReplyArrives()
    {
        var script = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PHASE7_PROJECT_PUBLICATION_PROBE");
        if (string.IsNullOrWhiteSpace(script))
        {
            await FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true,
                ordinaryUpload: true, holdOrdinaryReply: true);
            return;
        }

        string[] layouts = ["claude-code", "claude-cowork", "cline", "cline-v2", "codex", "copilot", "grok-bot", "grok", "opencode"];
        var selected = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PHASE7_PROJECT_PUBLICATION_LAYOUT");
        Assert.True(selected is null || layouts.Contains(selected, StringComparer.Ordinal));
        foreach (var layout in layouts.Where(candidate => selected is null || candidate == selected))
        {
            await FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true,
                ordinaryUpload: true, holdOrdinaryReply: true, wrapper: (script, layout));
            await FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true,
                ordinaryUpload: true, loseOrdinaryReply: true, wrapper: (script, layout));
        }
    }
}
