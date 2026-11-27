using System.Diagnostics;
using System.Security.Cryptography;
using NukeBuild.Tests;

namespace NukeBuild.IntegrationTests;

/// <summary>Observes both real Dolt runner staging paths without starting any process other than the test adapter.</summary>
/// <remarks>2026-11-26, TASK-FEDPH0-001, TR-MCP-FEDERATION-013 and TEST-MCP-234,
/// ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp, TR-MCP-NUKE-020 AC-1 and AC-5.
/// Verify exact source content, scope, and absence of fixture registries through the mock-proven assertions.
/// 2026-11-27, TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-IntegrationRunsWithoutElevation.
/// The public fixtures must stage the source referenced by their nested Nuke projects.</remarks>
[Trait("Category", "Integration")]
public sealed class DoltFixturePreparationBindingTests
{
    private static readonly string[] ExpectedRunnerFiles =
    [
        "Invoke-DoltTestInstance.ps1",
        "Invoke-DoltTestInstanceWorker.ps1",
        "DoltTestInstanceProcess.ps1",
        "DoltTestInstanceStore.ps1",
        "DoltTestNativeContainment.cs",
    ];

    /// <summary>Compares both fixture staging manifests with independent expected worktree source hashes.</summary>
    [Fact]
    public async Task StagesBothRunnerManifestsWithOriginalBytesAndNoRegistry()
    {
        var repository = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var evidence = Path.Combine(repository, "TestResults", "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        var federation = Path.Combine("tools", "powershell", "federation");
        var source = Path.Combine(repository, federation);
        var expected = ExpectedRunnerFiles.Select(name => ReadDigest(Path.Combine(source, name))).ToArray();
        const string connectionSource = "tests/QBrainAi.Support.Mcp.Tests/Storage/SqlServerTestConnection.cs";
        var expectedConnectionSource = ReadDigest(Path.Combine(repository, connectionSource)) with { Name = connectionSource };

        await Stage(preview: true);
        Assert.False(Path.Exists(evidence));
        await Stage(preview: false);
        var privateFixture = DoltPrivateResultDeleteNativeBindingTests.PrepareFixture(repository, evidence, "private");
        foreach (var (name, fixture) in new[] { ("a", Path.Combine(evidence, "a")), ("b", Path.Combine(evidence, "b")),
                     ("private", privateFixture) })
        {
            var registry = Path.Combine(fixture, "TestResults", "dolt-test-instances");
            DoltFixturePreparationContract.AssertScope(evidence, name, fixture, registry,
                linked: (File.GetAttributes(fixture) & FileAttributes.ReparsePoint) != 0,
                registryExists: Path.Exists(registry));
            var staged = Directory.EnumerateFiles(Path.Combine(fixture, federation)).Select(ReadDigest).ToArray();
            DoltFixturePreparationContract.AssertFiles(expected, staged);
            if (name != "private")
            {
                var stagedConnectionSource = Path.Combine(fixture, connectionSource);
                DoltFixturePreparationContract.AssertFiles(
                    [expectedConnectionSource],
                    File.Exists(stagedConnectionSource)
                        ? [ReadDigest(stagedConnectionSource) with { Name = connectionSource }]
                        : []);
            }
        }

        async Task Stage(bool preview)
        {
            var script = Path.Combine(repository, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
            var invocation = new ProcessStartInfo("pwsh") { WorkingDirectory = repository };
            foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                         "-RepositoryRoot", repository, "-EvidenceRoot", evidence, "-PrepareOnly" })
                invocation.ArgumentList.Add(argument);
            if (preview)
                invocation.ArgumentList.Add("-WhatIf");

            invocation.Environment.Remove("MCP_TASK001_NATIVE_FIXTURE_A");
            invocation.Environment.Remove("MCP_TASK001_NATIVE_FIXTURE_B");
            var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromSeconds(45),
                TestContext.Current.CancellationToken);
            Assert.True(execution.ExitCode == 0,
                $"Fixture staging failed. Evidence {evidence}. {execution.Stdout}{execution.Stderr}");
        }
    }

    /// <summary>Measures the file name and digest directly from the staged or original source bytes.</summary>
    private static DoltFixturePreparationContract.StagedFile ReadDigest(string path)
    {
        using var stream = File.OpenRead(path);
        return new(Path.GetFileName(path), Convert.ToHexString(SHA256.HashData(stream)));
    }
}
