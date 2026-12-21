using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Executes the three native capture lanes required to inspect every protected output channel.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-002, FR-MCP-184, TR-MCP-FEDERATION-011 and TEST-MCP-232 ac-ReceiptsAndLogsContainNoCredentials.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8NativeCredentialCaptureTests(ITestOutputHelper output)
{
    /// <summary>Inspects the process and Dolt outputs, Git and preview artifacts, and application stores with distinct canaries.</summary>
    [Fact]
    public async Task NativeCredentialCanariesAreAbsentFromAllThirteenChannels()
    {
        await FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true,
            ordinaryUpload: true, restartOrdinaryPublisher: true, observeCredentialRefusal: true);
        new Phase0Task007WindowsProtectedCaptureTests(output)
            .ProtectedPublicationCommandRetryAndFailureKeepSixObservedChannelsClean();
        await new Phase0Task007WindowsGitPreviewTests(output)
            .CapturesEachGitOperationAndSeparateRejectedPreview();
    }
}
