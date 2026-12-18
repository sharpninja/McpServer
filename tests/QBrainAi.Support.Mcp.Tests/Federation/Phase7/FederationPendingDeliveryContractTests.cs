using QBrainAi.Client.Models;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Tests the assertions for cancelling an accepted but still pending publication delivery.</summary>
/// <remarks>2026-12-18: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
public sealed class FederationPendingDeliveryContractTests
{
    /// <summary>Rejects an already acknowledged operation, altered history, or a changed cancellation receipt.</summary>
    [Fact]
    public void PendingCancellationAssertionsRejectInvalidEvidence()
    {
        var publication = new FederationAuthoredPublicationStatus(1,
            Guid.Parse("eb552ccb-b3bd-4e78-97d9-137256314f1a"), "LG", "main",
            Guid.Parse("1fcd7367-0f18-496d-8483-caa83b0e8c08"), "accepted-commit",
            Guid.Parse("b7e6fc39-854b-409f-8a8a-8e8f3733d2b7"), "published", "accepted-commit", 11,
            Guid.Parse("3ddfc9ed-492a-4ad2-9b07-4054250d744e"));
        var cancellation = publication with
        {
            CancellationOutcome = "cancelled_remaining_work",
            CancellationReceiptId = Guid.Parse("b84fe985-fcc3-4397-947c-21ed53fef8ff"),
        };
        FederationPendingDeliveryContract.AssertCancellation(publication, true, cancellation, cancellation);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationPendingDeliveryContract.AssertCancellation(publication, false, cancellation, cancellation));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationPendingDeliveryContract.AssertCancellation(publication, true,
            cancellation with { CancellationOutcome = "no_remaining_work" }, cancellation));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationPendingDeliveryContract.AssertCancellation(publication, true,
            cancellation with { CancellationReceiptId = null }, cancellation));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationPendingDeliveryContract.AssertCancellation(publication, true, cancellation,
            cancellation with { PublishedGeneration = 12 }));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationPendingDeliveryContract.AssertCancellation(publication, true, cancellation,
            cancellation with { PublishedHead = "other-commit" }));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationPendingDeliveryContract.AssertCancellation(publication, true, cancellation,
            cancellation with { CancellationReceiptId = publication.ReceiptId }));
    }
}
