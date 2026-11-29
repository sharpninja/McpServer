using System.Diagnostics;
using System.Text.Json;
using NukeBuild.Tests;
using static NukeBuild.Tests.DoltTestInstanceRecoveryContract;

namespace NukeBuild.IntegrationTests;

/// <summary>Exercises both public Start interruption windows on disposable native Nuke builds.</summary>
/// <remarks>2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
/// The disposable entry point wraps one console stream and calls the original public Build.Main.
/// 2026-11-29, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
/// Honor the same configured native evidence volume as the supervisor-loss test.</remarks>
[Trait("Category", "Integration")]
public sealed class DoltPublicHandoffLossNativeTests
{
    /// <summary>Recovers the exact confirmed instance without receiving the public selector or reading the private result.</summary>
    [Fact]
    public async Task PublicCallerExitUsesTheExposedInvocation()
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var evidenceParent = Environment.GetEnvironmentVariable("MCP_TASK001_NATIVE_EVIDENCE_BASE")
            ?? Path.Combine(root, "TestResults");
        var evidence = Path.Combine(evidenceParent, "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var invocation = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence, "-PublicHandoffLoss" })
            invocation.ArgumentList.Add(argument);

        var exit = await BoundedProcess.RunAsync(invocation, TimeSpan.FromMinutes(8),
            TestContext.Current.CancellationToken);
        Assert.True(exit.ExitCode == 0, $"Native public handoff evidence {evidence}. {exit.Stdout}{exit.Stderr}");

        var receipt = File.ReadAllText(Path.Combine(evidence, "native-public-handoff-loss.json"));
        var observed = JsonSerializer.Deserialize<HandoffReceipt>(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(observed);
        Assert.Collection(observed.Cases,
            confirmed => AssertCase(confirmed, "after-confirm-before-delete"),
            deleted => AssertCase(deleted, "after-delete-before-flush"));
    }

    /// <summary>Validates the selected fault boundary and shared exact recovery checks.</summary>
    private static void AssertCase(HandoffCase observed, string name)
    {
        Assert.Equal(name, observed.Name);
        AssertHandoff(observed.Evidence, observed.Sibling);
    }

    /// <summary>Groups the two public caller interruption records.</summary>
    private sealed record HandoffReceipt(HandoffCase[] Cases);

    /// <summary>Names the interruption and its measured recovery observations.</summary>
    private sealed record HandoffCase(string Name, Instance Sibling, HandoffEvidence Evidence);
}
