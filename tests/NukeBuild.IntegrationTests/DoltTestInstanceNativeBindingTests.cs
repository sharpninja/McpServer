using System.Diagnostics;
using System.Text.Json;
using NukeBuild.Tests;
using static NukeBuild.Tests.DoltTestInstanceContract;

namespace NukeBuild.IntegrationTests;

/// <summary>Binds the scripted Dolt lifecycle test assertions to actual public Nuke and OS observations.</summary>
/// <remarks>
/// 2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234.
/// ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
/// F01/F03-F05 remediation: the native adapter keeps the raw commands and observations for independent review.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class DoltTestInstanceNativeBindingTests
{
    /// <summary>Checks concurrent isolated starts, exact stops, a real port occupant and unwritable result cleanup.</summary>
    [Fact]
    public async Task PublicTargetsAndFailedHandoffUseSharedAssertions()
    {
        var root = FindRepositoryRoot();
        var evidence = Path.Combine(root, "TestResults", "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var invocation = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence })
            invocation.ArgumentList.Add(argument);

        var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromMinutes(8),
            TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0,
            $"Native Dolt observations failed. Evidence {evidence}. {execution.Stdout}{execution.Stderr}");

        var receiptPath = Path.Combine(evidence, "native-observations.json");
        var observations = JsonSerializer.Deserialize<NativeObservations>(File.ReadAllText(receiptPath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(observations);
        Assert.Equal(2, observations.Starts.Length);
        AssertStarts(observations.Starts[0], observations.Starts[1]);
        Assert.Collection(observations.Stops, AssertStop, AssertStop);
        Assert.Collection(observations.Rejects, x => AssertRejected(x, "foreign-worktree"),
            x => AssertRejected(x, "port-recycled"));
        AssertFailedStart(observations.Failed, "result-write");
    }

    /// <summary>Finds the actual checkout, including tests run from redirected SDK artifacts.</summary>
    private static string FindRepositoryRoot()
    {
        var explicitRoot = Environment.GetEnvironmentVariable("MCP_TASK001_NATIVE_REPOSITORY");
        foreach (var directory in new[] { explicitRoot, Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            for (var candidate = new DirectoryInfo(directory); candidate is not null; candidate = candidate.Parent)
            {
                if (File.Exists(Path.Combine(candidate.FullName, "QBrainAi.sln")) &&
                    File.Exists(Path.Combine(candidate.FullName, "build.ps1")))
                    return candidate.FullName;
            }
        }
        throw new DirectoryNotFoundException("The native Dolt binding requires its repository checkout.");
    }

    /// <summary>Groups measured values read by the assertions already exercised against scripted inputs.</summary>
    private sealed record NativeObservations(StartObservation[] Starts, StopObservation[] Stops,
        RejectedStopObservation[] Rejects, FailedStartObservation Failed);
}
