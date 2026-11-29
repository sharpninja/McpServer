using System.Diagnostics;
using System.Text.Json;
using NukeBuild.Tests;
using static NukeBuild.Tests.DoltTestInstanceContract;

namespace NukeBuild.IntegrationTests;

/// <summary>Exercises the Linux readiness output deadline and ordinary startup recovery.</summary>
/// <remarks>2026-11-29, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
/// A disposable worker runs the original SQL query and measures an inherited stream after its probe exits.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Linux")]
public sealed class DoltLinuxReadinessOutputNativeTests
{
    /// <summary>Verifies that live inherited output leads to a distinct timeout and exact cleanup on every attempt.</summary>
    [Fact]
    public async Task ExitedProbeWithInheritedOutputDrainsExactAuthority()
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var evidenceParent = Environment.GetEnvironmentVariable("MCP_TASK001_NATIVE_EVIDENCE_BASE")
            ?? Path.Combine(root, "TestResults");
        var evidence = Path.Combine(evidenceParent, "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltLinuxReadinessOutput.ps1");
        var invocation = new ProcessStartInfo("pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence })
        {
            invocation.ArgumentList.Add(argument);
        }

        var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromMinutes(8), TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0, $"Native output evidence {evidence}. {execution.Stdout}{execution.Stderr}");
        var receipt = JsonSerializer.Deserialize<ReadinessOutputReceipt>(
            File.ReadAllText(Path.Combine(evidence, "native-readiness-output.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(receipt);
        AssertFailedStart(receipt.Observation, "sql-timeout");
        Assert.Equal(3, receipt.Attempts.Length);
        Assert.All(receipt.Attempts, attempt =>
        {
            Assert.Equal(0, attempt.Cut.ProbeExit);
            Assert.NotEqual(attempt.Cut.ProbePid, attempt.Cut.HolderPid);
            Assert.Equal(attempt.Cut.ProbeOutput, attempt.Cut.HolderOutput);
            Assert.Matches(@"^pipe:\[[0-9]+\]$", attempt.Cut.ProbeOutput);
            Assert.False(attempt.Cut.StdoutCompleted);
            Assert.Equal("output-deadline", attempt.ReplyStatus);
            Assert.Equal("sql-timeout", attempt.Failure);
            Assert.Contains("Dolt SQL output-deadline", attempt.Diagnostic, StringComparison.Ordinal);
            Assert.Empty(attempt.Remaining);
            Assert.Empty(attempt.Listeners);
        });
    }

    /// <summary>Summarizes the failed public launch and every raw per-attempt observation.</summary>
    private sealed record ReadinessOutputReceipt(FailedStartObservation Observation, OutputAttempt[] Attempts);

    /// <summary>Records the worker reply, final journal, and observed session and listener cleanup.</summary>
    private sealed record OutputAttempt(ProbeCut Cut, string ReplyStatus, string Failure, string Diagnostic,
        int[] Remaining, int[] Listeners);

    /// <summary>Identifies the exited probe, the descendant, and their shared stdout pipe.</summary>
    private sealed record ProbeCut(int ProbePid, int ProbeExit, int HolderPid, string ProbeOutput,
        string HolderOutput, bool StdoutCompleted);
}
