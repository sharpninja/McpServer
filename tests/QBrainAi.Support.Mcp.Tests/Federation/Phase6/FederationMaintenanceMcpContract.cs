using System.Text.Json;
using System.Text.Json.Nodes;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks the maintenance MCP envelopes against independently scripted exact operator evidence.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade, TR-MCP-FEDERATION-010/012/013, TEST-MCP-231/233/234.</remarks>
internal static class FederationMaintenanceMcpContract
{
    /// <summary>Requires every observed field to match the expected transport-independent maintenance result.</summary>
    /// <param name="expected">The independent scripted fixture or response from the canonical REST operation.</param>
    /// <param name="actual">The MCP outcome with the same shape.</param>
    internal static void AssertExact(JsonNode expected, JsonElement actual) =>
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(actual.GetRawText())), actual.GetRawText());
}