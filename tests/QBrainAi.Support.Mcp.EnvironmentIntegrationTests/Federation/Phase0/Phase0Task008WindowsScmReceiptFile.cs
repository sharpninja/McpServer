using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using QBrainAi.Tests.Shared;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Reads published native observations and byte-pinned historical evidence with standard account file access.</summary>
/// <remarks>2026-11-27: TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-Task008ValidatesNativeReceiptWithoutElevation; TR-MCP-FEDERATION-013 and TEST-MCP-234. No machine or SCM operation is invoked.</remarks>
[SupportedOSPlatform("windows")]
internal static class Phase0Task008WindowsScmReceiptFile
{
    /// <summary>Contains the original operator receipts outside the protected service fixture.</summary>
    internal const string HistoricalRoot = "E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527";

    /// <summary>Identifies the protected historical fixture without accessing it.</summary>
    internal const string HistoricalResults = HistoricalRoot + "/TestResults";
    private const string NativeResults = "F:/CodexArtifacts/McpServer/task008-windows-native/TestResults";
    private const string PreviewSha = "36E643180FE6571918F28BABFB9FEC0317687A63B3021B6D4F6597EF662C9BC8";
    private const string RetirementRevision = "1301b87111f91cd466ac5774c8e041385fbbb1d7";
    private const string RetirementSha = "707097B443390E70C6E5AC870F52406E2FC1E45D764F187069E1785AFE040C6E";
    private const string ReadbackSha = "64C25E51AF34D49EAAC0B1C47971596FC1B8EA08E58FF02DDDEA32B5D3949760";
    private const string Retired = "398e1e62ff55";
    private const string RetiredRun = "task008-scm-retire-" + Retired + "-r13";

    /// <summary>Verifies the current finite clean-exit evidence without launching a child process.</summary>
    internal static void VerifyClean()
    {
        var (receipt, expected) = LoadNative();
        Phase0Task008WindowsScmReceiptContract.AssertHeaderAndCleanExit(receipt, expected);
    }

    /// <summary>Reads the completed current acquisition and exact historical retirement as independent sources.</summary>
    internal static (Task008NativeReceipt Receipt, Task008ReceiptExpectation Expected) LoadNative()
    {
        var path = RequiredSetting("QBRAIN_PHASE0_TASK008_RECEIPT_PATH");
        Assert.True(Path.IsPathFullyQualified(path), "QBRAIN_PHASE0_TASK008_RECEIPT_PATH must be an absolute file path.");
        var clean = RequiredSetting("QBRAIN_PHASE0_TASK008_CLEAN_RUN_ID");
        var sql = RequiredSetting("QBRAIN_PHASE0_TASK008_SQL_RUN_ID");
        var cutoff = RequiredSetting("QBRAIN_PHASE0_TASK008_CAPTURE_NOT_BEFORE");
        Assert.True(DateTimeOffset.TryParseExact(cutoff, "O", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var earliest), "QBRAIN_PHASE0_TASK008_CAPTURE_NOT_BEFORE must be a round-trip timestamp.");
        Assert.Equal("PAYTON-LEGION2", Environment.MachineName, ignoreCase: true);
        var expected = new Task008ReceiptExpectation(clean, sql, ReadRevision(TestRepositoryRoot.Resolve()),
            Environment.MachineName, $"{NativeResults}/{sql}", earliest, $"{HistoricalResults}/{Retired}",
            RetirementRevision, RetirementSha);
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        Assert.Equal("completed", document.RootElement.GetProperty("acquisitionStage").GetString());
        var receipt = document.RootElement.Deserialize<Task008NativeReceipt>(JsonSerializerOptions.Web);
        Assert.NotNull(receipt);
        return (receipt with { Retirement = ReadRetirement() }, expected);
    }

    /// <summary>Checks the exact retained retirement bytes and supplemental terminal readback without rerunning retirement.</summary>
    internal static void VerifyRetirement()
    {
        var expected = new Task008ReceiptExpectation("", "", "", "", "", default,
            $"{HistoricalResults}/{Retired}", RetirementRevision, RetirementSha);
        Phase0Task008WindowsScmReceiptContract.AssertRetirement(ReadRetirement(), expected);
    }

    /// <summary>Reads exact pinned retirement rows and pairs their order with independently named terminal observations.</summary>
    private static Task008RetirementObservation ReadRetirement()
    {
        using var raw = new MemoryStream(ReadPinned($"{HistoricalRoot}/{RetiredRun}.trx", RetirementSha), writable: false);
        var trx = XDocument.Load(raw);
        var counters = Assert.Single(trx.Descendants(), element => element.Name.LocalName == "Counters");
        Assert.Equal("1", (string?)counters.Attribute("total"));
        Assert.Equal("1", (string?)counters.Attribute("executed"));
        Assert.Equal("1", (string?)counters.Attribute("passed"));
        Assert.Equal("0", (string?)counters.Attribute("failed"));
        var output = Assert.Single(trx.Descendants(), element => element.Name.LocalName == "StdOut" &&
            element.Parent?.Parent?.Name.LocalName == "UnitTestResult").Value;
        var rows = output.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith('{')).Select(ReadLine).ToArray();
        Assert.Equal(6, rows.Length);
        using var independent = JsonDocument.Parse(ReadPinned($"{HistoricalRoot}/{RetiredRun}.readback.json", ReadbackSha));
        Assert.Equal(RetiredRun, independent.RootElement.GetProperty("Run").GetString());
        Assert.Equal(RetirementSha, independent.RootElement.GetProperty("Sha256").GetString());
        var peerReadbacks = independent.RootElement.GetProperty("Peers").EnumerateArray().ToArray();
        Assert.Equal(3, peerReadbacks.Length);
        var terminal = peerReadbacks.Select((peer, index) =>
        {
            var item = rows[index + 3];
            Assert.False(item.GetProperty("registered").GetBoolean());
            Assert.Equal(0, peer.GetProperty("Scm").GetInt32());
            Assert.Equal(peer.GetProperty("WrapperProcesses").GetInt32(), item.GetProperty("wrapperCount").GetInt32());
            Assert.Equal(peer.GetProperty("DoltProcesses").GetInt32(), item.GetProperty("childCount").GetInt32());
            Assert.Equal(!peer.GetProperty("ApplicationSource").GetBoolean(), item.GetProperty("eventSourceAbsent").GetBoolean());
            // The old collector queried listeners only while running. The fresh receipt independently reads the assigned port.
            return new Task008RetirementTerminal(peer.GetProperty("Name").GetString()!, item.GetProperty("state").GetString()!,
                item.GetProperty("wrapperCount").GetInt32(), item.GetProperty("childCount").GetInt32(), null,
                item.GetProperty("eventSourceAbsent").GetBoolean());
        }).ToArray();
        using var preview = JsonDocument.Parse(ReadPinned($"{HistoricalRoot}/{RetiredRun}.whatif.json", PreviewSha));
        var revision = preview.RootElement.GetProperty("Revision").GetString();
        Assert.Equal(RetirementRevision, revision);
        Assert.True(preview.RootElement.GetProperty("WhatIf").GetBoolean());
        var previewPeers = preview.RootElement.GetProperty("Peers").EnumerateArray().ToArray();
        Assert.Equal(terminal.Length, previewPeers.Length);
        for (var index = 0; index < terminal.Length; index++)
        {
            Assert.Equal(terminal[index].Service, previewPeers[index].GetProperty("service").GetString());
        }

        return new Task008RetirementObservation(Retired, revision!, RetirementSha, rows[..3], terminal);
    }

    /// <summary>Returns the exact bytes that were hashed, avoiding a second open during parsing.</summary>
    private static byte[] ReadPinned(string path, string sha)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(bytes)));
        return bytes;
    }

    /// <summary>Preserves each original structured native output row as independent data.</summary>
    private static JsonElement ReadLine(string line)
    {
        using var document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }

    /// <summary>Reads an explicit input without printing its configured value.</summary>
    private static string RequiredSetting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.False(string.IsNullOrWhiteSpace(value), $"Missing required Task 008 input {name}.");
        return value!;
    }

    /// <summary>Reads the exact checkout HEAD without starting Git or writing repository state.</summary>
    private static string ReadRevision(string root)
    {
        var git = Path.Combine(root, ".git");
        if (File.Exists(git))
        {
            const string gitDirPrefix = "gitdir: ";
            var marker = File.ReadAllText(git).Trim();
            Assert.StartsWith(gitDirPrefix, marker, StringComparison.Ordinal);
            git = Path.GetFullPath(marker[gitDirPrefix.Length..], root);
        }

        var head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
        const string referencePrefix = "ref: ";
        if (!head.StartsWith(referencePrefix, StringComparison.Ordinal))
        {
            return head;
        }

        var reference = head[referencePrefix.Length..];
        Assert.StartsWith("refs/", reference, StringComparison.Ordinal);
        Assert.DoesNotContain("..", reference, StringComparison.Ordinal);
        var commonMarker = Path.Combine(git, "commondir");
        var common = File.Exists(commonMarker) ? Path.GetFullPath(File.ReadAllText(commonMarker).Trim(), git) : git;
        var looseRef = Path.Combine(common, reference);
        if (File.Exists(looseRef))
        {
            return File.ReadAllText(looseRef).Trim();
        }

        var packed = Assert.Single(File.ReadLines(Path.Combine(common, "packed-refs")),
            line => line.EndsWith(" " + reference, StringComparison.Ordinal));
        return packed.Split(' ', 2)[0];
    }
}