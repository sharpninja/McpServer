namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Proves the Task 001 mount-replacement contract distinguishes exact native evidence from reduced observations.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1; FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
public sealed class Phase0DoltMountReplacementMockTests
{
    private const string Mount = "/fixture/isolated-data";
    private const string Head = "0123456789abcdefghijklmnopqrstuv";
    private const int Marker = 4242;
    private static readonly string Image = $"sha256:{new string('e', 64)}";

    /// <summary>Accepts a committed row and immutable head retained through actual instance replacement.</summary>
    [Fact]
    public void IndependentMatchingReadbacksProveRetention()
    {
        Phase0DoltMountReplacementContract.AssertRetainedCommit(
            Image, Mount, Marker, Head, Observe('a'), Observe('b'), true, 0);
    }

    /// <summary>Rejects independent defects without weakening the shared contract.</summary>
    /// <param name="fault">One observed fact deliberately corrupted by the test.</param>
    [Theory]
    [InlineData("same-container")]
    [InlineData("partial-container-id")]
    [InlineData("wrong-digest")]
    [InlineData("wrong-source")]
    [InlineData("wrong-target")]
    [InlineData("read-only")]
    [InlineData("non-loopback")]
    [InlineData("missing-port")]
    [InlineData("wrong-head")]
    [InlineData("wrong-marker")]
    [InlineData("unproven-commit")]
    [InlineData("original-still-present")]
    [InlineData("leftover-container")]
    public void ReplacesNoEvidenceWithAContainerRestartOrMetadataGuess(string fault)
    {
        var original = Observe('a');
        var replacement = Observe('b');
        replacement = fault switch
        {
            "same-container" => replacement with { ContainerId = original.ContainerId },
            "partial-container-id" => replacement with { ContainerId = "b" },
            "wrong-digest" => replacement with { ImageDigest = $"sha256:{new string('f', 64)}" },
            "wrong-source" => replacement with { MountSource = "/fixture/other" },
            "wrong-target" => replacement with { MountTarget = "/wrong" },
            "read-only" => replacement with { ReadWrite = false },
            "non-loopback" => replacement with { ListenerIp = "0.0.0.0" },
            "missing-port" => replacement with { ListenerPort = 0 },
            "wrong-head" => replacement with { Head = new string('v', 32) },
            "wrong-marker" => replacement with { Marker = -1 },
            _ => replacement,
        };

        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(Record.Exception(() =>
            Phase0DoltMountReplacementContract.AssertRetainedCommit(
                Image, Mount, Marker, fault == "unproven-commit" ? "" : Head,
                original, replacement, fault != "original-still-present", fault == "leftover-container" ? 1 : 0)));
    }

    /// <summary>Returns scripted observer values independent of the expected-policy variables.</summary>
    private static Phase0DoltMountWitness Observe(char id) => new(
        new string(id, 64), "sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee",
        "/fixture/isolated-data", "/var/lib/dolt", true, "127.0.0.1", 4001,
        "0123456789abcdefghijklmnopqrstuv", 4242);
}
