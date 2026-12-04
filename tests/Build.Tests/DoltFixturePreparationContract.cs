using Xunit;

namespace NukeBuild.Tests;

/// <summary>Shared assertions for synthetic observations and measurements of the disposable staging path.</summary>
/// <remarks>
/// 2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234 lifecycle criteria, TR-MCP-NUKE-020 AC-1/5.
/// 2026-11-26, FR-MCP-BUILD-001 and TR-MCP-NUKE-019 AC-7. Share assertions across the mock and binding projects.
/// </remarks>
internal static class DoltFixturePreparationContract
{
    /// <summary>Identifies one fixture input and its SHA-256 digest.</summary>
    internal sealed record StagedFile(string Name, string Sha256);

    /// <summary>Verifies the exact per-test directory and that staging has created no registry.</summary>
    internal static void AssertScope(string evidence, string fixtureName, string fixture, string registry,
        bool linked, bool registryExists)
    {
        Assert.True(Path.Combine(evidence, fixtureName).Equals(fixture, StringComparison.Ordinal),
            "unexpected fixture root");
        Assert.True(Path.Combine(fixture, "TestResults", "dolt-test-instances").Equals(registry, StringComparison.Ordinal),
            "unexpected registry path");
        Assert.False(linked, "linked fixture root");
        Assert.False(registryExists, "fixture registry already exists");
    }

    /// <summary>Verifies every required source file occurs once with its exact bytes.</summary>
    internal static void AssertFiles(IReadOnlyList<StagedFile> expected, IReadOnlyList<StagedFile> staged)
    {
        foreach (var file in expected)
        {
            var observations = staged.Where(candidate => candidate.Name == file.Name).ToArray();
            Assert.True(observations.Length > 0, $"missing: {file.Name}");
            Assert.True(observations.Length == 1, $"duplicate: {file.Name}");
            Assert.True(file.Sha256.Equals(observations[0].Sha256, StringComparison.Ordinal),
                $"changed bytes: {file.Name}");
        }

        Assert.Equal(expected.Count, staged.Count);
    }
}