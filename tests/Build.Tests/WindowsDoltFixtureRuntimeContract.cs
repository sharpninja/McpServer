using Xunit;

namespace NukeBuild.Tests;

/// <summary>Checks that a nested Windows Dolt fixture reuses the pinned runtime and removes only its own copies.</summary>
/// <remarks>2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
internal static class WindowsDoltFixtureRuntimeContract
{
    /// <summary>Checks allocation, pin verification, and retirement against independently specified fixture evidence.</summary>
    internal static void AssertRuntime(Observation observation)
    {
        Assert.Equal(observation.ExpectedParentExecutableHash, observation.ParentExecutableHashAfter);
        Assert.Equal(observation.ExpectedParentArchiveHash, observation.ParentArchiveHashAfter);
        Assert.True(observation.BadPinRefused);
        Assert.True(observation.LinkedImageRefused);
        var layouts = observation.Fixtures.GroupBy(fixture => fixture.Layout).OrderBy(layout => layout.Key, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "atlas", "two-root-a", "two-root-b" }, layouts.Select(layout => layout.Key));
        Assert.All(layouts, layout => Assert.Equal(new[] { "aborted-workload", "failed-start", "normal" },
            layout.Select(fixture => fixture.Outcome).Order(StringComparer.Ordinal)));
        Assert.Equal(observation.Fixtures.Count,
            observation.Fixtures.Select(fixture => fixture.ExecutablePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var fixture in observation.Fixtures)
        {
            Assert.Equal(observation.ParentExecutablePath, fixture.SourceExecutablePath);
            Assert.NotEqual(observation.ParentExecutablePath, fixture.ExecutablePath);
            Assert.Equal(observation.ExpectedParentExecutableHash, fixture.ExecutableHash);
            Assert.Equal(observation.ExpectedParentArchiveHash, fixture.ArchiveHash);
            Assert.True(fixture.IndependentExecutable);
            Assert.Equal(0, fixture.ArchiveExtractions);
            Assert.True(fixture.RuntimeStagedBeforeStart);
            Assert.Equal(fixture.CloneCapable, fixture.SharedExecutableExtents);
            Assert.True(fixture.AllStartedPeersExitedBeforeRetirement);
            Assert.True(fixture.FixtureExecutableRetired);
            Assert.True(fixture.FixtureArchiveRetired);
            Assert.True(fixture.PeerDataAndReceiptsRetained);
        }
    }

    /// <summary>Records the shared source pin and lifecycle observations for the three supported fixture exits.</summary>
    internal sealed record Observation(string ParentExecutablePath, string ExpectedParentExecutableHash,
        string ParentExecutableHashAfter, string ExpectedParentArchiveHash, string ParentArchiveHashAfter,
        bool BadPinRefused, bool LinkedImageRefused, IReadOnlyList<Fixture> Fixtures);

    /// <summary>Records the owned image identity, clone behavior, and exact retirement boundary for one fixture.</summary>
    internal sealed record Fixture(string Layout, string Outcome, string SourceExecutablePath, string ExecutablePath,
        string ExecutableHash, string ArchiveHash, bool IndependentExecutable, int ArchiveExtractions,
        bool RuntimeStagedBeforeStart, bool CloneCapable, bool SharedExecutableExtents,
        bool AllStartedPeersExitedBeforeRetirement, bool FixtureExecutableRetired, bool FixtureArchiveRetired,
        bool PeerDataAndReceiptsRetained);
}