using System.Diagnostics;
using System.Text.Json;
using NukeBuild.Tests;
using static NukeBuild.Tests.DoltConfirmedCallerLossContract;

namespace NukeBuild.IntegrationTests;

/// <summary>Binds known-selector recovery to the actual Windows runner and public Nuke Stop target.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
/// Uses a registered private Start/Confirm caller, followed by ordinary public Stop.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class DoltConfirmedCallerLossNativeBindingTests
{
    /// <summary>Stops one still-ready fixture after its exact registered caller exits and preserves a sibling.</summary>
    [Fact]
    public async Task PrivateConfirmedCallerExitThenPublicKnownPortStopUsesSharedAssertions()
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var evidence = Path.Combine(root, "TestResults", "dolt-confirmed-caller-loss-" + Guid.NewGuid().ToString("N"));
        var invocationId = Guid.NewGuid().ToString("N");
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var command = new ProcessStartInfo("pwsh.exe") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence, "-ConfirmedCallerLoss", "-ConfirmedInvocation", invocationId })
            command.ArgumentList.Add(argument);

        var execution = await BoundedProcess.RunAsync(command, TimeSpan.FromMinutes(8), TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0,
            $"Confirmed registered-caller recovery evidence {evidence}. {execution.Stdout}{execution.Stderr}");
        var path = Path.Combine(evidence, "native-confirmed-caller.json");
        var measured = JsonSerializer.Deserialize<NativeReceipt>(File.ReadAllText(path),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(measured);
        AssertConfirmedCallerLoss(new Scope(Path.Combine(evidence, "a"), invocationId, measured.Caller, 73), measured.Observation);
    }

    /// <summary>Supplies the independently sampled launched caller and the exact subsequent lifecycle observations.</summary>
    private sealed record NativeReceipt(DoltTestInstanceContract.InterruptedCallerIdentity Caller, Observation Observation);
}