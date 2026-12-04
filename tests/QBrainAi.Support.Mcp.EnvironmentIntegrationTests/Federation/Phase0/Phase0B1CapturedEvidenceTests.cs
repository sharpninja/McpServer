using System.Security.Cryptography;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Validates independent native B1 captures against an independently supplied release fixture policy.</summary>
/// <remarks>
/// 2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// The same original assertions also verify the complete Task 008 policy when the final service evidence is available.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class Phase0B1CapturedEvidenceTests(ITestOutputHelper output)
{
    /// <summary>Checks real observations for both required hosts through the original B1 evidence contract.</summary>
    [Fact]
    public void NativeReadinessCapturesMatchFrozenPolicy()
    {
        var policy = ReadEvidencePath("MCP_PHASE0_B1_EVIDENCE_POLICY");
        var captures = ReadEvidencePath("MCP_PHASE0_B1_EVIDENCE_CAPTURE");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        Assert.False(string.Equals(policy, captures, comparison), "Policy and observation captures must come from distinct files.");

        var expected = new Phase0B1CapturedEvidenceProbe(() => File.ReadAllText(policy)).Read();
        Assert.NotNull(expected);
        Phase0B1EvidenceContract.AssertEvidence(expected, new Phase0B1CapturedEvidenceProbe(() => File.ReadAllText(captures)));

        using var policyStream = File.OpenRead(policy);
        using var captureStream = File.OpenRead(captures);
        output.WriteLine("Independent policy SHA256: " + Convert.ToHexString(SHA256.HashData(policyStream)));
        output.WriteLine("Native observations SHA256: " + Convert.ToHexString(SHA256.HashData(captureStream)));
    }

    /// <summary>Resolves one explicitly supplied input and rejects implicit fallback evidence.</summary>
    /// <param name="variable">Name of the run-scoped setting used by the collector.</param>
    /// <returns>Canonical absolute path to the named evidence.</returns>
    private static string ReadEvidencePath(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        Assert.False(string.IsNullOrWhiteSpace(path), $"Missing independent evidence input {variable}.");
        Assert.True(Path.IsPathFullyQualified(path), $"The evidence input {variable} must be an absolute path.");
        return Path.GetFullPath(path);
    }
}
