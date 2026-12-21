using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Checks the same candidate across both owned hosts with both SQL listeners active simultaneously.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-006, FR-MCP-185, TR-MCP-FEDERATION-012, TEST-MCP-233 ac-Phase8ReciprocalSqlLinkIsolation.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8SqlLinkIsolationTests(ITestOutputHelper output)
{
    /// <summary>Checks that each locally healthy exact SQL listener refused the other lab host.</summary>
    [Fact]
    public void OwnedSqlIsHealthyLocallyAndUnreachableAcrossTheLabLink()
    {
        var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE8_SQL_EXCHANGE");
        var candidate = Environment.GetEnvironmentVariable("QBRAIN_PHASE8_SQL_EXPECTED_HEAD");
        Assert.False(string.IsNullOrWhiteSpace(root));
        Assert.Matches("^[a-f0-9]{40}$", candidate ?? "");
        Phase0Task007SqlLinkReceiptTests.AssertExchange(root, output, candidate);
    }
}
