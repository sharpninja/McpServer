using QBrainAi.Client.Models;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Shares the same pending-delivery checks with mock and native integration tests.</summary>
/// <remarks>2026-12-18: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
internal static class FederationPendingDeliveryContract
{
    /// <summary>Requires stable publication and cancellation evidence after the original delivery reply arrives.</summary>
    internal static void AssertCancellation(FederationAuthoredPublicationStatus publication, bool pending,
        FederationAuthoredPublicationStatus cancellation, FederationAuthoredPublicationStatus afterLateReply)
    {
        Assert.True(pending);
        Assert.Equal("cancelled_remaining_work", cancellation.CancellationOutcome);
        Assert.NotNull(cancellation.CancellationReceiptId);
        Assert.Equal(publication, cancellation with { CancellationOutcome = null, CancellationReceiptId = null });
        Assert.Equal(cancellation, afterLateReply);
    }
}
