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
/// 2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234.
/// Bind native start provenance, physical data directories and ordinary bounded diagnostics to the shared assertions.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class DoltTestInstanceNativeBindingTests
{
    /// <summary>Exercises the actual controller's ownership wait with controlled journal observations.</summary>
    /// <remarks>
    /// 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    /// Bind the mock-validated cases to the production function without launching a Dolt child.
    /// </remarks>
    [Fact]
    public async Task SupervisorOwnershipGateUsesBoundedVerifiedObservations()
    {
        var root = FindRepositoryRoot();
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Test-DoltSupervisorOwnership.ps1");
        var invocation = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script, "-RepositoryRoot", root })
            invocation.ArgumentList.Add(argument);

        var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0, $"{execution.Stdout}{execution.Stderr}");
        Assert.Equal(7, execution.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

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
        AssertStarts(observations.Starts[0], observations.Starts[1], OperatingSystem.IsWindows());
        // Dolt 2.7.4 executable hashes from the Task001 B1 dependency handoff, pinned independently of the run journal.
        var expectedImagePin = OperatingSystem.IsWindows()
            ? "6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A"
            : "EFD76F2FC49872949BE32DC925D695E6A73BCD0402BEC874A8BBF90912A3A9D4";
        Assert.Collection(observations.Launches,
            first => AssertStartLaunchProvenance(observations.Starts[0], first.Provenance, expectedImagePin),
            second => AssertStartLaunchProvenance(observations.Starts[1], second.Provenance, expectedImagePin));
        AssertStartDataDirectories(observations.Starts[0], observations.Launches[0].DataDirectory,
            observations.Starts[1], observations.Launches[1].DataDirectory);
        Assert.Collection(observations.Stops, AssertStop, AssertStop);
        Assert.Collection(observations.Rejects, x => AssertRejected(x, "foreign-worktree"),
            x => AssertRejected(x, "port-recycled"));
        AssertFailedStart(observations.Failed, "result-write");
        AssertGeneratedWindowsRuntimeRetired(root, evidence);
    }


    /// <summary>Checks real host startup failures through the unmodified public target.</summary>
    /// <param name="reason">The controlled failure classification expected on this host.</param>
    /// <remarks>
    /// 2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    /// Bind the shared retained-journal assertion to the actual public result and fixture observations.
    /// 2026-12-04, same traceability. Apply the mock-validated exit diagnostic assertion to each native retry.
    /// </remarks>
    [Theory]

    [InlineData("port-lost")]
    [InlineData("process-exited")]
    [InlineData("sql-timeout")]
    public async Task PublicTargetCleansUpNativeFailedStartUsingSharedAssertion(string reason)
    {
        var root = FindRepositoryRoot();
        var evidence = Path.Combine(root, "TestResults", "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var invocation = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence, "-Failure", reason })
            invocation.ArgumentList.Add(argument);

        var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromMinutes(8),
            TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0,
            $"Native Dolt failure observations did not finish. Evidence {evidence}. {execution.Stdout}{execution.Stderr}");
        AssertGeneratedWindowsRuntimeRetired(root, evidence);
        var receipt = Path.Combine(evidence, "native-failure.json");
        var measured = JsonSerializer.Deserialize<NativeFailure>(File.ReadAllText(receipt),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(measured);
        var operation = reason switch
        {
            "port-lost" => "bind",
            "process-exited" => OperatingSystem.IsWindows() ? "terminate-owned-handle" : "SIGKILL",
            _ => OperatingSystem.IsWindows() ? "suspend-threads" : "SIGSTOP",
        };
        AssertNativeStartupFailure(measured.Observation, reason, operation, measured.PublicDiagnostic,
            measured.RetainedRegistryRoot, measured.ObservedOwner,
            measured.Attempts.Select(attempt => attempt.Run).ToArray(), measured.Actions);
        if (reason == "process-exited")
            Assert.All(measured.Attempts,
                attempt => AssertNativeChildExitDiagnostic(attempt.WorkerExit, OperatingSystem.IsWindows()));
        if (reason == "port-lost")
        {
            Assert.Equal(3, measured.ForeignListenersAfter.Length);
            Assert.All(measured.ForeignListenersAfter, listener => Assert.True(listener.StillOwnedByController));
        }
        else if (reason == "sql-timeout")
        {
            Assert.InRange(measured.Observation.Elapsed, TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(3));
        }
    }

    /// <summary>Verifies Windows alias refusal and a live fallback executable on a volume without cloning.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    [Fact]
    [Trait("Platform", "Windows")]
    public async Task WindowsRefusesAliasesAndRetiresAnIndependentFallback()
    {
        var root = FindRepositoryRoot();
        var evidence = Path.Combine(root, "TestResults", "dolt-windows-fallback-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltWindowsRuntimeFallback.ps1");
        var start = new ProcessStartInfo("pwsh.exe") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence })
            start.ArgumentList.Add(argument);

        var result = await BoundedProcess.RunAsync(start, TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, $"Windows Dolt fallback evidence {evidence}. {result.Stdout}{result.Stderr}");
        using var receipt = JsonDocument.Parse(result.Stdout);
        var proof = receipt.RootElement;
        Assert.True(proof.GetProperty("SymbolicLinkRefused").GetBoolean());
        Assert.True(proof.GetProperty("HardLinkRefused").GetBoolean());
        Assert.True(proof.GetProperty("ParentPinRetained").GetBoolean());
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var source = Assert.IsType<DoltRuntimeCacheContract.WindowsFileStorage>(
            proof.GetProperty("SourceStorage").Deserialize<DoltRuntimeCacheContract.WindowsFileStorage>(options));
        var target = Assert.IsType<DoltRuntimeCacheContract.WindowsFileStorage>(
            proof.GetProperty("TargetStorage").Deserialize<DoltRuntimeCacheContract.WindowsFileStorage>(options));
        DoltRuntimeCacheContract.AssertWindowsFileStorage(source, target);
        Assert.False(target.CanClone);
        var held = Assert.IsType<DoltRuntimeCacheContract.FallbackLifetime>(
            proof.GetProperty("Fallback").Deserialize<DoltRuntimeCacheContract.FallbackLifetime>());
        Assert.True(held.VerifiedPrivateCopy);
        Assert.True(held.Ready);
        Assert.True(held.ProcessExitedBeforeRetirement);
        Assert.True(held.ExecutableRetired);
        Assert.True(held.DataAndReceiptsPreserved);
        TestContext.Current.TestOutputHelper?.WriteLine($"Windows Dolt fallback evidence {evidence}.");
        TestContext.Current.TestOutputHelper?.WriteLine(result.Stdout);
    }

    /// <summary>Binds the runtime path contract to the public native resolver on Windows.</summary>
    /// <remarks>2026-12-23: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    [Fact]
    [Trait("Platform", "Windows")]
    public async Task WindowsResolveBinaryRefusesLinkedRuntimeDirectories()
    {
        var root = FindRepositoryRoot();
        var evidence = Path.Combine(root, "TestResults", "dolt-windows-runtime-path-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltWindowsRuntimeFallback.ps1");
        var start = new ProcessStartInfo("pwsh.exe") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence, "-VerifyRuntimePathOnly" })
            start.ArgumentList.Add(argument);

        var result = await BoundedProcess.RunAsync(start, TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, $"Windows Dolt directory chain evidence {evidence}. {result.Stdout}{result.Stderr}");
        using var receipt = JsonDocument.Parse(result.Stdout);
        foreach (var path in new[] { "Ordinary", "dolt-windows-amd64", "dolt-windows-amd64/bin" })
        {
            var observation = Assert.IsType<DoltRuntimeCacheContract.WindowsRuntimePathObservation>(
                receipt.RootElement.GetProperty(path).Deserialize<DoltRuntimeCacheContract.WindowsRuntimePathObservation>());
            DoltRuntimeCacheContract.AssertWindowsRuntimePath(path != "Ordinary", observation);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Windows Dolt directory chain evidence {evidence}.");
        TestContext.Current.TestOutputHelper?.WriteLine(result.Stdout);
    }

    /// <summary>Verifies both generated roots received and retired their own exact pinned runtime files.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    private static void AssertGeneratedWindowsRuntimeRetired(string repository, string evidence)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("MCP_TASK001_NATIVE_FIXTURE_A") is { Length: > 0 })
            return;

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "windows-dolt-fixture-runtime.json")));
        var receipt = document.RootElement;
        Assert.Empty(receipt.GetProperty("errors").EnumerateArray());
        var roots = receipt.GetProperty("roots");
        Assert.Equal(2, roots.EnumerateObject().Count());
        foreach (var name in new[] { "a", "b" })
        {
            var owned = Path.Combine(evidence, name);
            var runtime = roots.GetProperty(owned);
            Assert.True(runtime.GetProperty("retired").GetBoolean());
            var files = runtime.GetProperty("files");
            Assert.Equal(2, files.EnumerateObject().Count());
            foreach (var relative in new[] { "dolt-windows-amd64.zip", "dolt-windows-amd64/bin/dolt.exe" })
            {
                const string runtimePath = "TestResults/dolt-test-instances/runtime";
                var file = files.GetProperty(relative);
                var source = Path.GetFullPath(Path.Combine(repository, runtimePath, relative));
                var target = Path.GetFullPath(Path.Combine(owned, runtimePath, relative));
                Assert.Equal(source, file.GetProperty("source").GetString(), ignoreCase: true);
                Assert.Equal(target, file.GetProperty("target").GetString(), ignoreCase: true);
                Assert.False(File.Exists(target));
                if (relative.EndsWith(".exe", StringComparison.Ordinal))
                {
                    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
                    var sourceStorage = Assert.IsType<DoltRuntimeCacheContract.WindowsFileStorage>(
                        file.GetProperty("sourceStorage").Deserialize<DoltRuntimeCacheContract.WindowsFileStorage>(options));
                    var targetStorage = Assert.IsType<DoltRuntimeCacheContract.WindowsFileStorage>(
                        file.GetProperty("targetStorage").Deserialize<DoltRuntimeCacheContract.WindowsFileStorage>(options));
                    DoltRuntimeCacheContract.AssertWindowsFileStorage(sourceStorage, targetStorage);
                }
                using var stream = File.OpenRead(source);
                Assert.Equal(file.GetProperty("sha256").GetString(),
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)));
            }
        }
    }

    /// <summary>Retains the real signals or independent loopback binds paired to measured test observations.</summary>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    private sealed record NativeFailure(FailedStartObservation Observation, NativeStartupStimulus[] Actions,
        NativeForeignListener[] ForeignListenersAfter, NativeAttempt[] Attempts, string? PublicDiagnostic,
        string RetainedRegistryRoot, string ObservedOwner);

    /// <summary>Checks every terminal startup attempt and its independent early-exit diagnostic.</summary>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    private sealed record NativeAttempt(NativeStartupAttempt Run, string WorkerExit);

    /// <summary>Checks that failed startup never stops the unrelated listener claiming its port.</summary>
    private sealed record NativeForeignListener(bool StillOwnedByController);

    /// <summary>Finds the actual checkout, including tests run from redirected SDK artifacts.</summary>
    internal static string FindRepositoryRoot()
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
    private sealed record NativeObservations(StartObservation[] Starts, NativeLaunch[] Launches, StopObservation[] Stops,
        RejectedStopObservation[] Rejects, FailedStartObservation Failed);

    /// <summary>Pairs the exact running image and allocator observations with the physical data directory for one live PID.</summary>
    private sealed record NativeLaunch(StartLaunchProvenance Provenance, StartDataDirectoryObservation DataDirectory);
}


/// <summary>Binds the pre-confirm public Nuke caller interruption to the shared F03 assertions on LAB.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Linux")]
public sealed class DoltInterruptedStartNativeBindingTests
{
    /// <summary>Interrupts one independently witnessed public caller, reconciles its owned run, and preserves a sibling.</summary>
    [Fact]
    public async Task PublicStartCallerInterruptionBeforeConfirmationUsesSharedAssertions()
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var evidence = Path.Combine(root, "TestResults", "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var invocation = new ProcessStartInfo("pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence, "-InterruptedStart" })
            invocation.ArgumentList.Add(argument);

        var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromMinutes(8), TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0,
            $"Public Start interruption evidence {evidence}. {execution.Stdout}{execution.Stderr}");
        var receipt = Path.Combine(evidence, "native-interruption.json");
        var observation = JsonSerializer.Deserialize<InterruptedStartObservation>(File.ReadAllText(receipt),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(observation);
        AssertInterruptedStart(observation);
    }
}

/// <summary>Runs the shared ownership and worker assertions against the production PowerShell journal writer.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.</remarks>
[Trait("Category", "Integration")]
public sealed class DoltOwnershipJournalBindingTests
{
    /// <summary>Checks one unheld journal replacement on the current platform.</summary>
    [Fact]
    public Task ReplacesClosedJournalInOneAttempt() => Measure("first-attempt", [], committed: true);

    /// <summary>Uses actual Windows file sharing to recover or exhaust the same atomic replacement.</summary>
    [Theory]
    [Trait("Platform", "Windows")]
    [InlineData("release-reader", true)]
    [InlineData("exhaust-reader", false)]
    public Task RetainsOriginalJournalUntilWindowsReaderReleases(string scenario, bool committed)
    {
        Assert.True(OperatingSystem.IsWindows());
        return Measure(scenario, committed ? [20] : [20, 40, 80], committed);
    }

    /// <summary>Checks an unheld worker publication against the actual writer on the current platform.</summary>
    /// <remarks>2026-11-27, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Fact]
    public Task ReplacesClosedWorkerJournalInOneAttempt() => Measure("first-attempt", [], committed: true, worker: true);

    /// <summary>Holds the actual Windows worker journal open and verifies recovery or bounded exhaustion.</summary>
    [Theory]
    [Trait("Platform", "Windows")]
    [InlineData("release-reader", true)]
    [InlineData("exhaust-reader", false)]
    public Task RetainsOriginalWorkerJournalUntilWindowsReaderReleases(string scenario, bool committed)
    {
        Assert.True(OperatingSystem.IsWindows());
        return Measure(scenario, committed ? [20] : [20, 40, 80], committed, worker: true);
    }

    /// <summary>Invokes the disposable fixture and compares its raw observation with independent expectations.</summary>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234, ac-StartIsolatedDoltTestInstance and
    /// ac-DoltTestInstanceStartupCleansUp. Verify the writer was loaded from an isolated fixture with no created registry.</remarks>
    private static async Task Measure(string scenario, int[] delays, bool committed, bool worker = false)
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var evidence = Path.Combine(root, "TestResults", "dolt-journal-binding-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltOwnershipJournal.ps1");
        const string syntheticId = "0e17a8b2d38e40faa3a3eace312c4b2f";
        var invocation = new ProcessStartInfo("pwsh") { WorkingDirectory = root };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", root, "-EvidenceRoot", evidence, "-Scenario", scenario, "-SyntheticId", syntheticId })
            invocation.ArgumentList.Add(argument);
        if (worker)
            invocation.ArgumentList.Add("-Worker");

        var execution = await BoundedProcess.RunAsync(invocation, TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);
        Assert.True(execution.ExitCode == 0, $"Journal evidence {evidence}. {execution.Stdout}{execution.Stderr}");
        var fixture = Path.Combine(evidence, "fixture");
        var registry = Path.Combine(fixture, "TestResults", "dolt-test-instances");
        DoltFixturePreparationContract.AssertScope(evidence, "fixture", fixture, registry,
            linked: (File.GetAttributes(fixture) & FileAttributes.ReparsePoint) != 0,
            registryExists: Path.Exists(registry));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture));
        var receipt = Path.Combine(evidence, "journal-observation.json");
        var observation = JsonSerializer.Deserialize<DoltOwnershipJournalContract.Observation>(File.ReadAllText(receipt),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var authority = worker ? DoltOwnershipJournalContract.SyntheticWorker : null;
        var initial = authority is null
            ? "{\"state\":\"Starting\",\"runId\":\"" + syntheticId + "\"}"
            : JsonSerializer.Serialize(authority with { ProcessId = 0, ProcessBirth = 0 }, JsonSerializerOptions.Web);
        var oldBytes = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(initial));
        var expected = new DoltOwnershipJournalContract.Expectation(OperatingSystem.IsWindows(), committed,
            Path.Combine(evidence, "run"), syntheticId, oldBytes, delays,
            committed ? null : DoltOwnershipJournalContract.AccessDenied, Worker: authority);
        DoltOwnershipJournalContract.AssertReplacement(expected, observation);
    }
}
