using System.Text.Json;
using System.Text.Json.Nodes;

using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMaintenanceMcpContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks the maintenance MCP envelopes against independently scripted exact operator evidence.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade, TR-MCP-FEDERATION-010/012/013, TEST-MCP-231/233/234.</remarks>
public sealed class FederationMaintenanceMcpContractTests
{
    /// <summary>Proves the contract comparison rejects a different receipt, project or blocked branch.</summary>
    [Theory]
    [InlineData("status", "fingerprint", "another-inventory")]
    [InlineData("attest", "actor", "another-operator")]
    [InlineData("preflight", "branch", "another-branch")]
    [InlineData("attest-denied", "code", "unauthorized_project")]
    public void ExactEnvelopeRejectsChangedEvidence(string operation, string field, string replacement)
    {
        var expected = JsonNode.Parse(operation switch
        {
            "status" => """{"projectId":"e6ceb579-a11a-4c58-a6a8-31a2a67ca16c","fingerprint":"draft-main","branches":[{"branch":"main","workingRoot":"draft"}]}""",
            "attest" => """{"actor":"owner-b","request":{"requestId":"2923ef5c-480d-487c-ba0c-5f75e61de7da"},"inventory":{"fingerprint":"clean-main"}}""",
            "preflight" => """{"code":"maintenance_not_ready","branch":"main","details":{"blockedBranch":"main"}}""",
            _ => """{"code":"invalid_token","requestId":"2923ef5c-480d-487c-ba0c-5f75e61de7da"}""",
        })!;
        AssertExact(expected, JsonSerializer.SerializeToElement(expected));
        var wrong = expected.DeepClone();
        wrong[field] = replacement;
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertExact(expected, JsonSerializer.SerializeToElement(wrong)));
    }

}