using Xunit;
using Xunit.Sdk;

namespace NukeBuild.Tests;

/// <summary>Proves that disposable Dolt fixture staging assertions discriminate invalid preparation.</summary>
/// <remarks>
/// 2026-11-26, TASK-FEDPH0-001, TR-MCP-FEDERATION-013 and TEST-MCP-234
/// ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance, ac-DoltTestInstanceStartupCleansUp.
/// TR-MCP-NUKE-020 AC-1 and AC-5. No subprocess or filesystem changes occur in this mock gate.
/// 2026-11-26, FR-MCP-BUILD-001 and TR-MCP-NUKE-019 AC-7. Build.Tests owns these synthetic cases.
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