using Xunit;
using Xunit.Sdk;

namespace NukeBuild.IntegrationTests;

/// <summary>Proves that disposable Dolt fixture staging assertions discriminate invalid preparation.</summary>
/// <remarks>
/// 2026-11-26, TASK-FEDPH0-001, TR-MCP-FEDERATION-013 and TEST-MCP-234
/// ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance, ac-DoltTestInstanceStartupCleansUp.
/// TR-MCP-NUKE-020 AC-1 and AC-5. No subprocess or filesystem changes occur in this mock gate.
/// </remarks>
public sealed class DoltFixturePreparationMockTests
{
    private static readonly string Evidence = Path.Combine(Path.GetTempPath(), "dolt-preparation-mock");
    private static readonly string Fixture = Path.Combine(Evidence, "fixture");
    private static readonly string Registry = Path.Combine(Fixture, "TestResults", "dolt-test-instances");
    private static readonly DoltFixturePreparationContract.StagedFile[] RunnerFiles =
    [
        new("Invoke-DoltTestInstance.ps1", new string('A', 64)),
        new("Invoke-DoltTestInstanceWorker.ps1", new string('B', 64)),
        new("DoltTestInstanceProcess.ps1", new string('C', 64)),
        new("DoltTestInstanceStore.ps1", new string('D', 64)),
        new("DoltTestNativeContainment.cs", new string('E', 64)),
    ];

    /// <summary>Both journal scope and complete copied runner source are independently assertable.</summary>
    [Fact]
    public void AcceptsCompleteSourceInAnUnusedOwnedScope()
    {
        DoltFixturePreparationContract.AssertScope(Evidence, "fixture", Fixture, Registry, linked: false, registryExists: false);
        DoltFixturePreparationContract.AssertFiles(RunnerFiles, RunnerFiles);
    }

    /// <summary>Every control holds the other preparations constant and proves its exact rejection.</summary>
    [Theory]
    [InlineData("missing-store", "missing: DoltTestInstanceStore.ps1")]
    [InlineData("wrong-store", "changed bytes: DoltTestInstanceStore.ps1")]
    [InlineData("duplicate-store", "duplicate: DoltTestInstanceStore.ps1")]
    [InlineData("outside-evidence", "unexpected fixture root")]
    [InlineData("parent-registry", "unexpected registry path")]
    [InlineData("occupied-registry", "fixture registry already exists")]
    [InlineData("linked-root", "linked fixture root")]
    public void RejectsEachIndependentPreparationDefect(string defect, string expected)
    {
        var staged = RunnerFiles.ToArray();
        var fixture = Fixture;
        var registry = Registry;
        switch (defect)
        {
            case "missing-store":
                staged = staged.Where(file => file.Name != "DoltTestInstanceStore.ps1").ToArray();
                break;
            case "wrong-store":
                staged[3] = staged[3] with { Sha256 = new string('F', 64) };
                break;
            case "duplicate-store":
                staged = [.. staged, staged[3]];
                break;
            case "outside-evidence":
                fixture = Path.Combine(Path.GetTempPath(), "not-this-dolt-fixture");
                registry = Path.Combine(fixture, "TestResults", "dolt-test-instances");
                break;
            case "parent-registry":
                registry = Path.Combine(Evidence, "TestResults", "dolt-test-instances");
                break;
        }

        var error = Assert.ThrowsAny<XunitException>(() =>
        {
            DoltFixturePreparationContract.AssertScope(Evidence, "fixture", fixture, registry,
                linked: defect == "linked-root", registryExists: defect == "occupied-registry");
            DoltFixturePreparationContract.AssertFiles(RunnerFiles, staged);
        });
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }
}

/// <summary>Shared assertions for synthetic observations and measurements of the disposable staging path.</summary>
/// <remarks>2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234 lifecycle criteria, TR-MCP-NUKE-020 AC-1/5.</remarks>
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
