using Xunit;
using Xunit.Sdk;

namespace NukeBuild.Tests;

/// <summary>Proves that disposable Dolt fixture staging assertions discriminate invalid preparation.</summary>
/// <remarks>
/// 2026-11-26, TASK-FEDPH0-001, TR-MCP-FEDERATION-013 and TEST-MCP-234
/// ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance, ac-DoltTestInstanceStartupCleansUp.
/// TR-MCP-NUKE-020 AC-1 and AC-5. No subprocess or filesystem changes occur in this mock gate.
/// 2026-11-26, FR-MCP-BUILD-001 and TR-MCP-NUKE-019 AC-7. Build.Tests owns these synthetic cases.
/// 2026-11-27, TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-IntegrationRunsWithoutElevation.
/// The disposable public Nuke fixture must stage the shared SQL connection source at its compile path.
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

    private const string SqlConnectionSource = "tests/QBrainAi.Support.Mcp.Tests/Storage/SqlServerTestConnection.cs";

    /// <summary>Accepts the byte-exact SQL source in the relative path required by the nested Nuke build.</summary>
    [Fact]
    public void AcceptsSharedSqlConnectionSourceAtItsCompilePath()
    {
        DoltFixturePreparationContract.StagedFile expected = new(SqlConnectionSource, new string('A', 64));
        DoltFixturePreparationContract.StagedFile observed = new(SqlConnectionSource, new string('A', 64));

        DoltFixturePreparationContract.AssertFiles([expected], [observed]);
    }

    /// <summary>Requires the linked source at its expected path with its original bytes.</summary>
    [Theory]
    [InlineData("missing", "missing")]
    [InlineData("wrong-path", "missing")]
    [InlineData("changed-bytes", "changed bytes")]
    public void RejectsBrokenSharedSqlConnectionSource(string defect, string expectedDiagnostic)
    {
        DoltFixturePreparationContract.StagedFile expected = new(SqlConnectionSource, new string('A', 64));
        DoltFixturePreparationContract.StagedFile[] staged = defect switch
        {
            "missing" => [],
            "wrong-path" => [expected with { Name = "SqlServerTestConnection.cs" }],
            "changed-bytes" => [expected with { Sha256 = new string('B', 64) }],
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };

        var error = Assert.ThrowsAny<XunitException>(() => DoltFixturePreparationContract.AssertFiles([expected], staged));
        Assert.Contains($"{expectedDiagnostic}: {SqlConnectionSource}", error.Message, StringComparison.Ordinal);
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