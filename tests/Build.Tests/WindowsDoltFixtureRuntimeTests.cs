using Xunit;
using Xunit.Sdk;
using static NukeBuild.Tests.WindowsDoltFixtureRuntimeContract;

namespace NukeBuild.Tests;

/// <summary>Proves the Windows nested runtime budget and lifecycle checks with independently authored observations.</summary>
/// <remarks>2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
public sealed class WindowsDoltFixtureRuntimeTests
{
    /// <summary>Accepts shared extents and a verified fallback whose temporary files retire after its peers.</summary>
    [Fact]
    public void NestedFixturesReuseThePinnedRuntimeAndRetireTheirOwnCopies() => AssertRuntime(Expected());

    /// <summary>Rejects one missing or incorrect observable at a time.</summary>
    [Theory]
    [InlineData("absent-exit")]
    [InlineData("absent-sibling-root")]
    [InlineData("substituted-layout")]
    [InlineData("wrong-source")]
    [InlineData("wrong-image")]
    [InlineData("wrong-archive")]
    [InlineData("duplicate-path")]
    [InlineData("linked-image")]
    [InlineData("re-extracted")]
    [InlineData("late-staging")]
    [InlineData("missed-clone")]
    [InlineData("false-fallback")]
    [InlineData("live-at-retirement")]
    [InlineData("retained-image")]
    [InlineData("retained-archive")]
    [InlineData("lost-data")]
    [InlineData("bad-pin-accepted")]
    [InlineData("linked-pin-accepted")]
    [InlineData("parent-mutated")]
    [InlineData("parent-archive-mutated")]
    public void NestedFixturesRejectUnboundedOrUnverifiedRuntime(string defect)
    {
        var expected = Expected();
        var first = expected.Fixtures[0];
        var bad = defect switch
        {
            "wrong-source" => first with { SourceExecutablePath = "other/dolt.exe" },
            "wrong-image" => first with { ExecutableHash = "wrong" },
            "wrong-archive" => first with { ArchiveHash = "wrong" },
            "duplicate-path" => first with { ExecutablePath = expected.Fixtures[1].ExecutablePath },
            "linked-image" => first with { IndependentExecutable = false },
            "re-extracted" => first with { ArchiveExtractions = 1 },
            "late-staging" => first with { RuntimeStagedBeforeStart = false },
            "missed-clone" => first with { SharedExecutableExtents = false },
            "false-fallback" => first with { CloneCapable = false },
            "live-at-retirement" => first with { AllStartedPeersExitedBeforeRetirement = false },
            "retained-image" => first with { FixtureExecutableRetired = false },
            "retained-archive" => first with { FixtureArchiveRetired = false },
            "lost-data" => first with { PeerDataAndReceiptsRetained = false },
            _ => first,
        };
        var observation = defect switch
        {
            "absent-exit" => expected with { Fixtures = [.. expected.Fixtures.Skip(1)] },
            "absent-sibling-root" => expected with { Fixtures = [.. expected.Fixtures.Where(fixture => fixture.Layout != "two-root-b")] },
            "substituted-layout" => expected with { Fixtures = [first with { Layout = "two-root-a" }, .. expected.Fixtures.Skip(1)] },
            "bad-pin-accepted" => expected with { BadPinRefused = false },
            "linked-pin-accepted" => expected with { LinkedImageRefused = false },
            "parent-mutated" => expected with { ParentExecutableHashAfter = "wrong" },
            "parent-archive-mutated" => expected with { ParentArchiveHashAfter = "wrong" },
            _ => expected with { Fixtures = [bad, .. expected.Fixtures.Skip(1)] },
        };
        Assert.ThrowsAny<XunitException>(() => AssertRuntime(observation));
    }

    /// <summary>Supplies an independent synthetic cache and distinct fixtures for normal, failed, and aborted exits.</summary>
    private static Observation Expected()
    {
        const string parent = "parent/runtime/dolt.exe";
        const string executable = "pinned-executable";
        const string archive = "pinned-archive";
        var fixtures = new[] { "atlas", "two-root-a", "two-root-b" }.SelectMany(layout => new Fixture[]
        {
            new(layout, "normal", parent, $"{layout}/normal/runtime/dolt.exe", executable, archive,
                true, 0, true, true, true, true, true, true, true),
            new(layout, "failed-start", parent, $"{layout}/failed-start/runtime/dolt.exe", executable, archive,
                true, 0, true, false, false, true, true, true, true),
            new(layout, "aborted-workload", parent, $"{layout}/aborted-workload/runtime/dolt.exe", executable, archive,
                true, 0, true, true, true, true, true, true, true),
        }).ToArray();
        return new(parent, executable, executable, archive, archive, true, true, fixtures);
    }
}