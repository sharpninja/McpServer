using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Verifies the separately acquired Windows service lifecycle and independent H/A/B SQL observations.</summary>
/// <remarks>2026-11-27: TASK-FEDPH0-008; TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-Task008ValidatesNativeReceiptWithoutElevation; TR-MCP-FEDERATION-013 and TEST-MCP-234. This test only reads evidence.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
[SupportedOSPlatform("windows")]
public sealed class Phase0Task008WindowsScmSqlTests
{
    /// <summary>Replays the matching and deliberately changed native observations through the same mock-proven oracle.</summary>
    [Theory]
    [MemberData(nameof(Phase0Task008WindowsScmReceiptMockGateTests.ReceiptCases), MemberType = typeof(Phase0Task008WindowsScmReceiptMockGateTests))]
    public void ThreeOwnedPeersKeepOriginalSqlAndRefsAcrossWindowsScmLifecycle(string fault, string? expectedFailure)
    {
        var (receipt, expected) = Phase0Task008WindowsScmReceiptFile.LoadNative();
        Phase0Task008WindowsScmReceiptMockGateTests.AssertReceiptCase(receipt, expected, fault, expectedFailure);
    }
}

/// <summary>Verifies the finite clean-exit observation and both independent terminal drains.</summary>
/// <remarks>2026-11-27: TASK-FEDPH0-008; TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-Task008ValidatesNativeReceiptWithoutElevation; TR-MCP-FEDERATION-013 and TEST-MCP-234. This test only reads evidence.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
[SupportedOSPlatform("windows")]
public sealed class Phase0Task008WindowsScmCleanExitTests
{
    /// <summary>Applies the original candidate clean-exit assertions to the exact acquired receipt.</summary>
    [Fact]
    public void RestrictedServiceReportsCleanChildExitToScm()
        => Phase0Task008WindowsScmReceiptFile.VerifyClean();
}

/// <summary>Checks exact historical R12 retirement without unregistering a service.</summary>
/// <remarks>2026-11-27: TASK-FEDPH0-008; TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-Task008ValidatesNativeReceiptWithoutElevation; TR-MCP-FEDERATION-013 and TEST-MCP-234. Original receipts are kept byte-for-byte.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
[SupportedOSPlatform("windows")]
public sealed class Phase0Task008WindowsScmRetirementTests
{
    /// <summary>Verifies all three stopped preflights and terminal absence from the pinned original and independent readback.</summary>
    [Fact]
    public void RetiresOnlyObservedStoppedR12Registration()
        => Phase0Task008WindowsScmReceiptFile.VerifyRetirement();
}

/// <summary>Binds the live regression receipt to the same registration oracle as the mock gate.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, TR-MCP-FEDERATION-013 and TEST-MCP-234. The ordinary
/// verification reads the byte-pinned native failed-run TRX and never starts an SCM operation.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
[SupportedOSPlatform("windows")]
public sealed class Phase0Task008WindowsScmRegistrationReceiptsTests
{
    /// <summary>Checks the exact retained native service fields against the corrected adapter mapping.</summary>
    [Fact]
    public void RetainedNativeServiceRowsBindWithoutRunningScm()
    {
        const string trx = "E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527/task008-scm-sql-398e1e62ff55.trx";
        using var evidence = File.OpenRead(trx);
        Assert.Equal("4828CA1605C136F800702E33126FABBB5B5C8A4268A57FB2BDB428A08B5FBA99",
            Convert.ToHexString(SHA256.HashData(evidence)));
        evidence.Position = 0;
        var xml = XDocument.Load(evidence);
        var stdout = Assert.Single(xml.Descendants(), item => item.Name.LocalName == "StdOut" &&
            item.Parent?.Parent?.Name.LocalName == "UnitTestResult").Value;
        var payload = Assert.Single(stdout.Split('\n', StringSplitOptions.TrimEntries),
            line => line.StartsWith("{\"root\":", StringComparison.Ordinal) && line.Contains("\"peers\":[", StringComparison.Ordinal));
        using var json = JsonDocument.Parse(payload);
        string[] expected = ["QBrainDoltPh0398e1e62ff55H", "QBrainDoltPh0398e1e62ff55A", "QBrainDoltPh0398e1e62ff55B"];
        var observed = Phase0Task008WindowsScmRegistrationContract.ReadRegistration(
            json.RootElement, $"{Phase0Task008WindowsScmReceiptFile.HistoricalResults}/398e1e62ff55", expected);
        Assert.Equal(expected, observed.Keys);
        Assert.All(observed.Values, value =>
        {
            Assert.Equal("NT AUTHORITY/LocalService", value.Account);
            Assert.Equal("Manual", value.StartMode);
            Assert.Equal(Phase0Task008WindowsScmCandidateContract.WinSwSha256, value.BinaryHash);
            Assert.Equal([10000, 20000, 60000], value.RecoveryDelaysMs);
            Assert.False(value.RebootsMachine);
        });
    }
}
