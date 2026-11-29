using System.Diagnostics;
using System.Text.Json;
using NukeBuild.Tests;
using static NukeBuild.Tests.DoltTestInstanceRecoveryContract;

namespace NukeBuild.IntegrationTests;

/// <summary>Binds public Stop scope assertions to disposable, same-worktree Dolt processes.</summary>
/// <remarks>2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
/// The stale receipt is test-owned; the independent PID birth and listener belong to a live Dolt process.</remarks>
[Trait("Category", "Integration")]
public sealed class DoltStopScopeNativeTests
{
    /// <summary>Measures unrelated, stale, valid Ready and exactly selected interrupted Stop requests.</summary>
    [Fact]
    public async Task PublicStopDoesNotAffectUnselectedRuns()
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var evidence = Path.Combine(root, "TestResults", "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var invocation = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence, "-StopScope" })
            invocation.ArgumentList.Add(argument);

        var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromMinutes(8),
            TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0, $"Native Stop scope evidence {evidence}. {execution.Stdout}{execution.Stderr}");

        var receipt = File.ReadAllText(Path.Combine(evidence, "native-stop-scope.json"));
        var observed = JsonSerializer.Deserialize<ScopeReceipt>(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(observed);
        Assert.NotEqual(observed.ActualBirth, observed.StaleBirth);
        Assert.Collection(observed.Cases,
            refused =>
            {
                Assert.Equal("unowned", refused.Name);
                Assert.Contains(refused.Evidence.Before, run => run.RunId == observed.Interrupted);
                AssertStop(refused.Evidence, selected: null, success: false);
            },
            stale =>
            {
                Assert.Equal("reused-live-pid", stale.Name);
                Assert.Equal(observed.ActualBirth, Find(stale.Evidence.Before, observed.Selected).Birth);
                Assert.Contains(stale.Evidence.Before, run => run.RunId == observed.Interrupted);
                AssertStop(stale.Evidence, selected: null, success: false);
            },
            valid =>
            {
                Assert.Equal("valid-ready", valid.Name);
                Assert.Contains(valid.Evidence.Before, run => run.RunId == observed.Interrupted);
                AssertStop(valid.Evidence, Find(valid.Evidence.Before, observed.Selected), success: true);
            },
            interrupted =>
            {
                Assert.Equal("exact-interrupted", interrupted.Name);
                Assert.Contains(interrupted.Evidence.Before, run => run.RunId == observed.Sibling);
                AssertStop(interrupted.Evidence, Find(interrupted.Evidence.Before, observed.Interrupted), success: false);
            });
    }

    /// <summary>Finds exactly one matching live incarnation in the independent observations.</summary>
    private static Instance Find(Instance[] instances, string run) =>
        Assert.Single(instances, instance => instance.RunId == run);

    /// <summary>Names the independently identified runs and their before-and-after assertions.</summary>
    private sealed record ScopeReceipt(string Selected, string Interrupted, string Sibling, long ActualBirth,
        long StaleBirth, ScopeCase[] Cases);

    /// <summary>One public Nuke request and its measured selector effects.</summary>
    private sealed record ScopeCase(string Name, StopEvidence Evidence);
}
