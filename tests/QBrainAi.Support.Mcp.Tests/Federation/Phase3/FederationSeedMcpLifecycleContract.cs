using System.Text.Json;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Checks the exact seed attempt and transition returned by each authorized MCP execution operation.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// FR-MCP-187 ac-ResumeAfterBatchCommit, TR-MCP-FEDERATION-010/012/014, TEST-MCP-231/233/235.</remarks>
internal static class FederationSeedMcpLifecycleContract
{
    /// <summary>Requires the same frozen manifest evidence across planning transports.</summary>
    internal static void AssertSamePlan(JsonElement expected, JsonElement actual) =>
        Assert.True(JsonElement.DeepEquals(expected, actual), "The transports returned different frozen manifest evidence.");

    /// <summary>Requires the exact seed identity and state with zero newly applied batches.</summary>
    internal static void AssertTransition(JsonElement receipt, Guid project, Guid attempt, string manifest, string state)
    {
        Assert.Equal(project, receipt.GetProperty("projectId").GetGuid());
        Assert.Equal(attempt, receipt.GetProperty("migrationId").GetGuid());
        Assert.Equal(manifest, receipt.GetProperty("manifestHash").GetString());
        Assert.Equal(state, receipt.GetProperty("state").GetString());
        Assert.Equal(0L, receipt.GetProperty("appliedBatches").GetInt64());
    }
}