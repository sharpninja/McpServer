using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;
using QBrainAi.Support.Mcp.Tests.Federation.Phase8;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Observes native history transport refusing an incorrect server pin or SAN.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-006, FR-MCP-185, TR-MCP-FEDERATION-012, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8NativeHistoryTlsTests(ITestOutputHelper output)
{
    /// <summary>Checks that certificate refusal occurs before any request carries a bearer.</summary>
    [Theory]
    [InlineData("spki")]
    [InlineData("san")]
    public async Task NativeHistoryRemoteRejectsWrongPinAndSanBeforeSendingBearer(string fault)
    {
        var fixture = new Phase0Task007WindowsTlsTrustTests(output);
        var readback = await fixture.ObserveTlsRefusal("remote", fault, phase8: true);
        NativeHistoryTlsContract.AssertRefusal(fault, readback);
    }
}
