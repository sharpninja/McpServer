using System.Diagnostics;
using System.Text.Json;
using NukeBuild.Tests;
using static NukeBuild.Tests.DoltTestInstanceRecoveryContract;

namespace NukeBuild.IntegrationTests;

/// <summary>Verifies cleanup of real Dolt processes that outlive their dedicated Linux supervisors.</summary>
/// <remarks>2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
/// Only the copied supervisor contains a fault injection. The controller and Nuke cleanup are the real implementation.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Linux")]
public sealed class DoltLinuxSupervisorLossNativeTests
{
    /// <summary>Exercises the three supervisor-loss checkpoints with the same recovery assertions as the mock gate.</summary>
    [Fact]
    public async Task LinuxSupervisorLossDrainsExactAuthority()
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var evidenceParent = Environment.GetEnvironmentVariable("MCP_TASK001_NATIVE_EVIDENCE_BASE")
            ?? Path.Combine(root, "TestResults");
        Assert.True(Directory.Exists(evidenceParent), $"Missing native evidence parent {evidenceParent}.");

        var evidence = Path.Combine(evidenceParent, "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var invocation = new ProcessStartInfo("pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence, "-LinuxSupervisorLoss" })
            invocation.ArgumentList.Add(argument);

        var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromMinutes(8),
            TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0, $"Native Linux supervisor loss evidence {evidence}. {execution.Stdout}{execution.Stderr}");

        var receipt = File.ReadAllText(Path.Combine(evidence, "native-linux-supervisor-loss.json"));
        var observed = JsonSerializer.Deserialize<SupervisorLossReceipt>(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(observed);
        Assert.NotEqual(observed.BaselineWorkerSha256, observed.InstrumentedWorkerSha256);
        Assert.Collection(observed.Cases,
            beforeReport => AssertCase(beforeReport, "spawn-before-report", hadListener: false, retry: false),
            afterSql => AssertCase(afterSql, "sql-ready-before-confirm", hadListener: true, retry: false),
            retry => AssertCase(retry, "retry-after-controller-exit", hadListener: true, retry: true));
    }

    /// <summary>Checks the public result and independent evidence for every interrupted attempt.</summary>
    private static void AssertCase(SupervisorLossCase observed, string name, bool hadListener, bool retry)
    {
        Assert.Equal(name, observed.Name);
        if (retry)
            Assert.Equal(0, observed.Command.Exit);
        else
            Assert.NotEqual(0, observed.Command.Exit);

        Assert.Equal(retry ? 1 : 0, observed.Command.Count);
        Assert.Equal(retry ? 1 : 3, observed.Attempts.Length);
        Assert.All(observed.Attempts, attempt =>
        {
            Assert.Equal(name, attempt.Checkpoint.Name);
            Assert.Equal(hadListener ? attempt.Evidence.ChildPid : 0, attempt.Checkpoint.ReportedPid);
            AssertSupervisorLoss(attempt.Evidence, hadListener);
        });
    }

    /// <summary>The copied supervisor hashes and all three native cases.</summary>
    private sealed record SupervisorLossReceipt(string BaselineWorkerSha256, string InstrumentedWorkerSha256, SupervisorLossCase[] Cases);

    /// <summary>A public invocation and its retained attempt observations.</summary>
    private sealed record SupervisorLossCase(string Name, PublicResult Command, NativeAttempt[] Attempts);

    /// <summary>The public command's exit code and number of published selectors.</summary>
    private sealed record PublicResult(int Exit, int Count);

    /// <summary>The observation at the cut and the final state of the same run.</summary>
    private sealed record NativeAttempt(CutObservation Checkpoint, SupervisorEvidence Evidence);

    /// <summary>Records which checkpoint executed and whether the worker had reported the child.</summary>
    private sealed record CutObservation(string Name, int ReportedPid);
}
