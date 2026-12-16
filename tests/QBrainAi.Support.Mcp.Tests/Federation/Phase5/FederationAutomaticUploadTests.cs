using Xunit.Sdk;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationPublicationContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Verifies the exact ordinary migration publication through an automatically allocated slot.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed class FederationAutomaticUploadTests
{
    /// <summary>Confirms the correct observation and proves that each required invariant discriminates.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AutomaticUploadContractRejectsEachIncorrectObservation(int fault)
    {
        var request = FederationPublicationContract.RequestA;
        var expectedSelector = $"atlas/recovery-{request:N}";
        var observation = new Observation(false, "C0", expectedSelector, expectedSelector, "C0", "M1");
        switch (fault)
        {
            case 0: observation = observation with { HasStaticSlot = true }; break;
            case 1: observation = observation with { BeforePreparation = "M1" }; break;
            case 2: observation = observation with { Selector = "atlas/another-request" }; break;
            case 3: observation = observation with { RetrySelector = "atlas/another-request" }; break;
            case 4: observation = observation with { BeforeAcceptance = "M1" }; break;
            case 5: observation = observation with { Published = "C0" }; break;
        }

        if (fault < 0)
            AssertPublication(request, "C0", "M1", observation);
        else
            Assert.ThrowsAny<XunitException>(() => AssertPublication(request, "C0", "M1", observation));
    }
}
