using System.Diagnostics;
using NukeBuild.Tests;

namespace NukeBuild.IntegrationTests;

/// <summary>Checks startup diagnostic assertions against independently scripted outcomes before binding.</summary>
/// <remarks>
/// 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
/// 2026-12-05, same criterion. Prove startup re-observation of a Linux socket whose owner is temporarily unavailable.
/// 2026-12-07, same criterion. Reject a Windows launch deadline that discards a delayed child receipt.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class DoltStartupDiagnosticsMockTests
{
    /// <summary>Accepts all correct diagnostics and rejects a collapsed diagnostic.</summary>
    [Fact]
    public async Task DistinguishesStartupChecks()
    {
        await DoltStartupDiagnosticsFixture.VerifyAsync("-MockOnly");

        var execution = await DoltStartupDiagnosticsFixture.RunAsync("-MockOnly", "-CollapseDiagnostic");
        Assert.NotEqual(0, execution.ExitCode);
        Assert.Contains("Diagnostic assertion failed for missing-listener.", execution.Stderr);
        Assert.Contains("Ownership verification failed.", execution.Stderr);

        execution = await DoltStartupDiagnosticsFixture.RunAsync("-MockOnly", "-SkipListenerWait");
        Assert.NotEqual(0, execution.ExitCode);
        Assert.Contains("Listener wait assertion failed for delayed-listener.", execution.Stderr);

        if (OperatingSystem.IsWindows())
        {
            execution = await DoltStartupDiagnosticsFixture.RunAsync("-MockOnly", "-ShortChildLaunchWait");
            Assert.NotEqual(0, execution.ExitCode);
            Assert.Contains("Child launch assertion failed for delayed-child.", execution.Stderr);
            Assert.Contains("Dolt child did not report its launch.", execution.Stderr);
        }

        if (OperatingSystem.IsLinux())
        {
            execution = await DoltStartupDiagnosticsFixture.RunAsync("-MockOnly", "-MisclassifyUnattributedListener");
            Assert.NotEqual(0, execution.ExitCode);
            Assert.Contains("Linux listener assertion failed for unattributed then owned.", execution.Stderr);
        }
    }
}

/// <summary>Binds the same startup diagnostic assertions to the actual controller functions.</summary>
/// <remarks>
/// 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
/// 2026-12-05, same criterion. Prove startup re-observation of a Linux socket whose owner is temporarily unavailable.
/// 2026-12-07, same criterion. Verify the real bounded launch wait against delayed and missing journal observations.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class DoltStartupDiagnosticsBindingTests
{
    /// <summary>Checks exact startup diagnostics with the real reporting code and controlled observations.</summary>
    [Fact]
    public Task DistinguishesStartupChecks() => DoltStartupDiagnosticsFixture.VerifyAsync();
}

/// <summary>Runs the shared PowerShell diagnostic cases for the scripted and controller providers.</summary>
internal static class DoltStartupDiagnosticsFixture
{
    /// <summary>Requires all diagnostic cases for the active host to pass.</summary>
    /// <param name="arguments">Optional scripted provider selectors.</param>
    internal static async Task VerifyAsync(params string[] arguments)
    {
        var execution = await RunAsync(arguments);
        Assert.True(execution.ExitCode == 0, $"{execution.Stdout}{execution.Stderr}");
        var expectedCases = OperatingSystem.IsWindows() ? 13 : OperatingSystem.IsLinux() ? 16 : 10;
        Assert.Equal(expectedCases, execution.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    /// <summary>Captures the exit status and output of the diagnostic fixture.</summary>
    /// <param name="arguments">Optional scripted provider selectors.</param>
    internal static Task<BoundedProcessResult> RunAsync(params string[] arguments)
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Test-DoltStartupDiagnostics.ps1");
        var invocation = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script, "-RepositoryRoot", root })
            invocation.ArgumentList.Add(argument);
        foreach (var argument in arguments)
            invocation.ArgumentList.Add(argument);

        return BoundedProcess.RunAsync(invocation, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
