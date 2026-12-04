using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace NukeBuild.Tests;

/// <summary>Shared Dolt fixture assertions for scripted and independently measured native observations.</summary>
/// <remarks>
/// 2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234.
/// ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
/// F01/F03-F05 remediation shares the mock validation assertions with the native Nuke integration lane.
/// </remarks>
internal static class DoltTestInstanceContract
{
    /// <summary>A public start result paired with separately measured process, listener, owner and SQL state.</summary>
    internal sealed record StartObservation(int ExitCode, int Port, int ProcessId, string Root, string Address,
        int[] ListenerOwners, int SqlResult, bool UsedElevation, bool CreatedService, int ResultCount,
        string ActualOwner, string ExpectedOwner, string Result, WindowsJobObservation? WindowsJob = null);

    /// <summary>Independent launch image and operating-system port-allocation observations.</summary>
    /// <param name="ProcessId">PID whose running image was inspected.</param>
    /// <param name="ImageSha256">SHA-256 of that executable's bytes.</param>
    /// <param name="AllocationAddress">Local address used in the port allocator's bind request.</param>
    /// <param name="RequestedPort">Port requested from the operating system.</param>
    /// <param name="AssignedPort">Port returned by the operating system for that request.</param>
    /// <param name="LaunchPort">Port in the subsequently launched Dolt command.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance. This is a test-owned seam for Planning; native capture must supply these independent observations later.</remarks>
    internal sealed record StartLaunchProvenance(int ProcessId, string? ImageSha256,
        string? AllocationAddress, int? RequestedPort, int? AssignedPort, int? LaunchPort);

    /// <summary>Correlates a public start with an independently measured image and OS-selected loopback port.</summary>
    /// <param name="start">The start observation checked against the public result.</param>
    /// <param name="provenance">Independent running-image and allocator observations.</param>
    /// <param name="expectedSha256">The independently reviewed executable pin for this host.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance. A listener alone does not identify how its port was chosen.</remarks>
    internal static void AssertStartLaunchProvenance(StartObservation start, StartLaunchProvenance? provenance, string expectedSha256)
    {
        Assert.NotNull(provenance);
        Assert.Equal(start.ProcessId, provenance.ProcessId);
        Assert.Matches("^[0-9A-Fa-f]{64}$", expectedSha256);
        Assert.Equal(expectedSha256, provenance.ImageSha256, ignoreCase: true);
        Assert.Equal("127.0.0.1", provenance.AllocationAddress);
        Assert.Equal(0, provenance.RequestedPort);
        Assert.Equal(start.Port, provenance.AssignedPort);
        Assert.Equal(start.Port, provenance.LaunchPort);
    }

    /// <summary>Independent physical directory readback for a successfully started Dolt PID.</summary>
    /// <param name="ProcessId">PID whose data directory was inspected.</param>
    /// <param name="Exists">Whether the observed path is an existing data directory.</param>
    /// <param name="ResolvedPath">Physical path after resolving directory aliases.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    internal sealed record StartDataDirectoryObservation(int ProcessId, bool Exists, string? ResolvedPath);

    /// <summary>Checks both independently observed physical data roots against their owned runs.</summary>
    /// <param name="first">First public start observation.</param>
    /// <param name="firstDirectory">First live instance's independently observed data directory.</param>
    /// <param name="second">Second public start observation.</param>
    /// <param name="secondDirectory">Second live instance's independently observed data directory.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    internal static void AssertStartDataDirectories(StartObservation first, StartDataDirectoryObservation? firstDirectory,
        StartObservation second, StartDataDirectoryObservation? secondDirectory)
    {
        var firstPath = AssertOwnedDataDirectory(first, firstDirectory);
        var secondPath = AssertOwnedDataDirectory(second, secondDirectory);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Assert.NotEqual(firstPath, secondPath, comparer);
    }

    /// <summary>Requires the started process to use the physical data directory belonging to its owned run.</summary>
    /// <param name="start">Start observation carrying the run's recorded root.</param>
    /// <param name="directory">Readback obtained from the physical directory used by that process.</param>
    /// <returns>The independently observed physical data directory for comparison against siblings.</returns>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    private static string AssertOwnedDataDirectory(StartObservation start, StartDataDirectoryObservation? directory)
    {
        Assert.NotNull(directory);
        Assert.Equal(start.ProcessId, directory.ProcessId);
        Assert.True(directory.Exists);
        Assert.False(string.IsNullOrWhiteSpace(start.Root));
        var resolved = Assert.IsType<string>(directory.ResolvedPath);
        Assert.True(Path.IsPathFullyQualified(resolved));
        var observed = Path.GetFullPath(resolved);
        var expected = Path.GetFullPath(Path.Combine(start.Root, "data"));
        Assert.Equal(expected, observed, ignoreCase: OperatingSystem.IsWindows());
        return observed;
    }

    /// <summary>Separately queried membership in the run-specific Windows Job Object.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance: require containment of both published Dolt and supervisor.</remarks>
    internal sealed record WindowsJobObservation(bool SupervisorIsMember, bool DoltIsMember);

    /// <summary>The selected tree, independent post-stop process state and the surviving sibling.</summary>
    internal sealed record StopObservation(int ExitCode, int SelectedProcessId, int[] OwnedBefore, int[] ExitedProcessIds,
        int[] AliveOwnedAfter, bool SelectedListenerGone, int SiblingSqlResult, bool RetainedData, bool RetainedLogs);

    /// <summary>Windows teardown when the recorded supervisor and its named job have disappeared.</summary>
    /// <remarks>
    /// 2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance: independently observe the remaining fixture before recovery and read its terminal receipt after stop.
    /// 2026-11-24, F04 follow-up: distinguish one public stop from a failed attempt followed by a second invocation.
    /// </remarks>
    internal sealed record DetachedWindowsStopObservation(bool SupervisorPresent, bool JobPresent, bool CreationTimeMatches,
        bool OwnerMatches, bool PinnedImageMatches, bool LoopbackListenerMatches, bool StoppedReceipt,
        int PublicStopCalls, StopObservation Teardown);

    /// <summary>Invalid selector classification and distinct foreign resource observations.</summary>
    internal sealed record RejectedStopObservation(int ExitCode, string Reason, int ResultCount, int[] ProtectedBefore,
        int[] ExitedProtectedIds, bool SiblingStillReady);

    /// <summary>Startup failure result, retry count, independently observed resource state and retained evidence.</summary>
    internal sealed record FailedStartObservation(int ExitCode, string Reason, int Attempts, bool ReadyRecordPublished,
        int[] ActiveOwnedProcesses, bool RetainedLogs, int SiblingSqlResult, bool RetainedData, bool TerminalFailed,
        int ResultCount, TimeSpan Elapsed, bool ForeignProcessAlive);

    /// <summary>Checks both public results against the measured ownership, listener and SQL observations.</summary>
    internal static void AssertStarts(StartObservation first, StartObservation second, bool windows)
    {
        Assert.NotEqual(first.Port, second.Port);
        Assert.NotEqual(first.ProcessId, second.ProcessId);
        Assert.NotEqual(first.Root, second.Root);
        foreach (var item in new[] { first, second })
        {
            Assert.Equal(0, item.ExitCode);
            Assert.InRange(item.Port, 1024, 65535);
            Assert.True(item.ProcessId > 0);
            Assert.Equal("127.0.0.1", item.Address);
            Assert.Equal([item.ProcessId], item.ListenerOwners);
            Assert.Equal(1, item.SqlResult);
            Assert.False(item.UsedElevation);
            Assert.False(item.CreatedService);
            Assert.NotEmpty(item.ExpectedOwner);
            Assert.Equal(item.ExpectedOwner, item.ActualOwner);
            if (windows)
            {
                Assert.NotNull(item.WindowsJob);
                Assert.True(item.WindowsJob.SupervisorIsMember, $"The recorded supervisor is outside the run job for {item.Root}.");
                Assert.True(item.WindowsJob.DoltIsMember, $"Dolt PID {item.ProcessId} is outside the run job for {item.Root}.");
            }
            Assert.Equal(1, item.ResultCount);
            using var document = JsonDocument.Parse(item.Result);
            var result = document.RootElement;
            Assert.Equal(JsonValueKind.Number, result.GetProperty("port").ValueKind);
            Assert.Equal(JsonValueKind.Number, result.GetProperty("processId").ValueKind);
            Assert.Equal(item.Port, result.GetProperty("port").GetInt32());
            Assert.Equal(item.ProcessId, result.GetProperty("processId").GetInt32());
        }
    }

    /// <summary>Checks that the selected owned tree exited, its listener is gone and sibling SQL survives.</summary>
    internal static void AssertStop(StopObservation actual)
    {
        Assert.Equal(0, actual.ExitCode);
        Assert.Contains(actual.SelectedProcessId, actual.OwnedBefore);
        Assert.Equal(actual.OwnedBefore.Order(), actual.ExitedProcessIds.Order());
        Assert.Empty(actual.AliveOwnedAfter);
        Assert.True(actual.SelectedListenerGone);
        Assert.Equal(1, actual.SiblingSqlResult);
        Assert.True(actual.RetainedData);
        Assert.True(actual.RetainedLogs);
    }

    /// <summary>Requires an exact remaining fixture before applying the shared teardown assertions.</summary>
    /// <param name="actual">Independent Windows job, process, listener, and stop observations.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance: refuse ambiguous evidence and require terminal readback.</remarks>
    internal static void AssertDetachedWindowsStop(DetachedWindowsStopObservation actual)
    {
        Assert.False(actual.SupervisorPresent);
        Assert.False(actual.JobPresent);
        Assert.True(actual.CreationTimeMatches);
        Assert.True(actual.OwnerMatches);
        Assert.True(actual.PinnedImageMatches);
        Assert.True(actual.LoopbackListenerMatches);
        Assert.True(actual.StoppedReceipt);
        Assert.Equal(1, actual.PublicStopCalls);
        AssertStop(actual.Teardown);
    }

    /// <summary>Checks that rejected selectors emit no result and preserve observed foreign identities.</summary>
    internal static void AssertRejected(RejectedStopObservation actual, string reason)
    {
        Assert.NotEqual(0, actual.ExitCode);
        Assert.Equal(reason, actual.Reason);
        Assert.Equal(0, actual.ResultCount);
        Assert.NotEmpty(actual.ProtectedBefore);
        Assert.Empty(actual.ExitedProtectedIds);
        Assert.True(actual.SiblingStillReady);
    }

    /// <summary>Checks the terminal public diagnostic for the bounded-retry failure class.</summary>
    /// <param name="failure">Independent terminal run and cleanup observations.</param>
    /// <param name="reason">Expected per-run failure classification for the controlled case.</param>
    /// <param name="publicDiagnostic">Rendered terminal diagnostic from the runner after stripping host framing.</param>
    /// <param name="retainedRegistryRoot">The independently located retained evidence registry.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp. Verifies the existing bounded-retry diagnostic at Invoke-DoltTestInstance.ps1, Start-DoltOwnedProcess, including the retained path without additional failure detail.</remarks>
    internal static void AssertBoundedFailureDiagnostic(FailedStartObservation failure, string reason,
        string? publicDiagnostic, string retainedRegistryRoot)
    {
        AssertFailedStart(failure, reason);
        Assert.Contains(reason, new[] { "port-lost", "process-exited", "sql-timeout" });
        Assert.True(Path.IsPathFullyQualified(retainedRegistryRoot));
        Assert.Equal($"Dolt test startup failed after bounded retries. Retained logs are under {retainedRegistryRoot}.", publicDiagnostic);
    }

    /// <summary>Checks a bounded failed start and the independently measured absence of leftover owned resources.</summary>
    internal static void AssertFailedStart(FailedStartObservation actual, string reason)
    {
        Assert.NotEqual(0, actual.ExitCode);
        Assert.Equal(reason, actual.Reason);
        Assert.InRange(actual.Attempts, 1, 3);
        Assert.False(actual.ReadyRecordPublished);
        Assert.Empty(actual.ActiveOwnedProcesses);
        Assert.True(actual.RetainedLogs);
        Assert.True(actual.RetainedData);
        Assert.True(actual.TerminalFailed);
        Assert.Equal(0, actual.ResultCount);
        Assert.InRange(actual.Elapsed, TimeSpan.Zero, TimeSpan.FromMinutes(4));
        Assert.Equal(1, actual.SiblingSqlResult);
        Assert.True(actual.ForeignProcessAlive);
    }

    /// <summary>Checks the supervisor's retained exit code for an exact failed child.</summary>
    /// <param name="diagnostic">The content of the run-owned worker exit file.</param>
    /// <param name="windows">Whether the native fixture terminates the child with a Windows handle.</param>
    /// <remarks>2026-12-04, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    /// The Windows failure must record a nonzero exit code. The Linux SIGKILL fixture expects 137.</remarks>
    internal static void AssertNativeChildExitDiagnostic(string? diagnostic, bool windows)
    {
        Assert.NotNull(diagnostic);
        Assert.Matches(windows
            ? @"\ADolt child exited with code -?[1-9][0-9]*\.\s*\z"
            : @"\ADolt child exited with code 137\.\s*\z", diagnostic);
    }

    /// <summary>Identifies a failed native attempt and the diagnostic read from its original journal.</summary>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp. Retained startup evidence can be the run's own structured diagnostic.</remarks>
    internal sealed record NativeStartupAttempt(string RunId, string Root, string Owner, string State,
        bool Published, int Port, string? Failure, string? Error);

    /// <summary>Pairs a real fixture observation with one attempted startup and its port.</summary>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    internal sealed record NativeStartupStimulus(string RunId, int Port, string Operation);

    /// <summary>Checks the failed command, authentic retained diagnostics and independently observed fixture stimulus.</summary>
    /// <param name="observed">The public command and terminal cleanup observations.</param>
    /// <param name="reason">The failure classification expected by the fixture.</param>
    /// <param name="operation">The fixture stimulus expected for each attempt.</param>
    /// <param name="publicDiagnostic">The rendered public failure message.</param>
    /// <param name="registry">The independently located registry that holds the original run records.</param>
    /// <param name="owner">The independently measured fixture owner.</param>
    /// <param name="attempts">The independently observed run-scoped journals.</param>
    /// <param name="stimuli">The fixture observations, correlated to run and port.</param>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    /// Require a meaningful diagnostic for each attempt even if cleanup completes before the child can emit a log.</remarks>
    internal static void AssertNativeStartupFailure(FailedStartObservation observed, string reason, string operation,
        string? publicDiagnostic, string registry, string owner, NativeStartupAttempt[] attempts, NativeStartupStimulus[] stimuli)
    {
        Assert.NotEqual(0, observed.ExitCode);
        Assert.False(observed.ReadyRecordPublished);
        Assert.Equal(0, observed.ResultCount);
        Assert.Equal(3, observed.Attempts);
        Assert.Equal(observed.Attempts, attempts.Length);
        Assert.Equal(attempts.Length, stimuli.Length);
        Assert.Equal(attempts.Length, attempts.Select(attempt => attempt.RunId).Distinct().Count());
        Assert.True(Path.IsPathFullyQualified(registry));
        Assert.False(string.IsNullOrWhiteSpace(owner));

        foreach (var attempt in attempts)
        {
            Assert.True(Guid.TryParseExact(attempt.RunId, "N", out _));
            Assert.Equal(Path.Combine(registry, attempt.RunId), attempt.Root,
                ignoreCase: OperatingSystem.IsWindows());
            Assert.Equal(owner, attempt.Owner);
            Assert.Equal("Failed", attempt.State);
            Assert.False(attempt.Published);
            Assert.Equal(reason, attempt.Failure);
            Assert.InRange(attempt.Port, 1024, 65535);
            var stimulus = Assert.Single(stimuli, candidate => candidate.RunId == attempt.RunId);
            Assert.Equal(attempt.Port, stimulus.Port);
            Assert.Equal(operation, stimulus.Operation);
            Assert.True(IsRetainedStartupDiagnostic(attempt), $"Missing or wrong journal diagnostic for {attempt.RunId}.");
        }

        // The verified journal evidence supplies the retained-diagnostic observation for the shared gate.
        AssertBoundedFailureDiagnostic(observed with { RetainedLogs = true }, reason, publicDiagnostic, registry);
    }

    /// <summary>Matches only the runner's safe diagnostic vocabulary for the measured failure and port.</summary>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    private static bool IsRetainedStartupDiagnostic(NativeStartupAttempt attempt) => attempt.Failure switch
    {
        "port-lost" => attempt.Error == $"Port {attempt.Port} is not exclusively owned by the expected Dolt loopback process."
            || attempt.Error == $"Dolt exited while a different process owned loopback port {attempt.Port}.",
        "process-exited" => attempt.Error is "Dolt child exited during launch."
            or "Dolt child did not report its launch."
            or "Dolt child exited before SQL readiness."
            or "Dolt child exited before its listener became ready.",
        "sql-timeout" => attempt.Error is "Dolt SQL readiness exceeded five seconds."
            or "Dolt SQL readiness did not receive a supervisor reply within ten seconds.",
        _ => false
    };

    /// <summary>Process identity independently read from the OS and pinned to a run journal or an owned launcher.</summary>
    /// <remarks>2026-11-25, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp. Compare birth and owner as well as PID.</remarks>
    internal sealed record InterruptedCallerIdentity(int ProcessId, long Birth, string Owner);

    /// <summary>Run journal sampled before public startup confirmed its private result.</summary>
    /// <remarks>2026-11-25, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp. Keep the run and invocation identifiers distinct.</remarks>
    internal sealed record InterruptedStartCheckpoint(string RunId, string InvocationId, string RunRoot, string State,
        bool Published, InterruptedCallerIdentity Caller, int DoltProcessId, long DoltBirth, int Port);

    /// <summary>Independent caller ancestry and live fixture observations at the sampled startup checkpoint.</summary>
    /// <remarks>2026-11-25, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp. The launcher is an ancestor of the actual Nuke caller.</remarks>
    internal sealed record InterruptedStartLiveWitness(InterruptedCallerIdentity Caller,
        InterruptedCallerIdentity[] CallerAncestors, bool CallerAlive, string RunRoot, int DoltProcessId,
        long DoltBirth, int SupervisorProcessId, int Port, int[] ListenerOwners);

    /// <summary>Public Stop and exact terminal journal, PID, and listener observations for the interrupted run.</summary>
    /// <remarks>2026-11-25, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp. Recovery reconciles the pending startup and rejects the unpublished selector.</remarks>
    internal sealed record InterruptedStartRecovery(string Target, string FixtureRoot, string RunId, string InvocationId,
        int SelectedProcessId, int ExitCode, int ResultCount, string State, string Reason, bool Published,
        int[] CheckedOwnedProcessIds, int CheckedListenerPort, int RemainingListeners);

    /// <summary>Complete test-owned observation of one disposable public Start interruption before confirmation.</summary>
    /// <remarks>2026-11-25, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp. The observer must capture a live, unpublished Starting fixture.</remarks>
    internal sealed record InterruptedStartObservation(string FixtureRoot, InterruptedCallerIdentity Launcher,
        InterruptedStartCheckpoint? Checkpoint, InterruptedStartLiveWitness? Live, InterruptedCallerIdentity? ExitedCaller,
        InterruptedStartRecovery? Recovery, FailedStartObservation Startup);

    /// <summary>Requires exact public caller provenance, an unpublished startup and scoped resource reconciliation.</summary>
    /// <param name="actual">Independently observed launcher, caller, owned run and public recovery results.</param>
    /// <remarks>2026-11-25, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp. A late or missed checkpoint supplies no interruption evidence.</remarks>
    internal static void AssertInterruptedStart(InterruptedStartObservation actual)
    {
        AssertFailedStart(actual.Startup, "interrupted-start");
        var checkpoint = actual.Checkpoint;
        var live = actual.Live;
        var recovery = actual.Recovery;
        Assert.NotNull(checkpoint);
        Assert.NotNull(live);
        Assert.NotNull(recovery);

        Assert.Matches("^[0-9a-f]{32}$", checkpoint.RunId);
        Assert.Matches("^[0-9a-f]{32}$", checkpoint.InvocationId);
        Assert.NotEqual(checkpoint.RunId, checkpoint.InvocationId);
        Assert.True(Path.IsPathFullyQualified(actual.FixtureRoot));
        var expectedRoot = Path.GetFullPath(Path.Combine(actual.FixtureRoot, "TestResults", "dolt-test-instances", checkpoint.RunId));
        Assert.Equal(expectedRoot, checkpoint.RunRoot);
        Assert.Equal("Starting", checkpoint.State);
        Assert.False(checkpoint.Published);

        Assert.True(actual.Launcher.ProcessId > 0 && actual.Launcher.Birth > 0);
        Assert.False(string.IsNullOrWhiteSpace(actual.Launcher.Owner));
        Assert.True(live.Caller.ProcessId > 0 && live.Caller.Birth > 0);
        Assert.Equal(actual.Launcher.Owner, live.Caller.Owner);
        Assert.Equal(checkpoint.Caller, live.Caller);
        Assert.NotEqual(actual.Launcher.ProcessId, live.Caller.ProcessId);
        Assert.Contains(actual.Launcher, live.CallerAncestors);
        Assert.True(live.CallerAlive);
        Assert.Equal(live.Caller, actual.ExitedCaller);

        Assert.Equal(expectedRoot, live.RunRoot);
        Assert.True(live.DoltProcessId > 0 && live.DoltBirth > 0 && live.SupervisorProcessId > 0);
        Assert.Equal(4, new[] { live.DoltProcessId, live.SupervisorProcessId, live.Caller.ProcessId, actual.Launcher.ProcessId }.Distinct().Count());
        Assert.Equal(checkpoint.DoltProcessId, live.DoltProcessId);
        Assert.Equal(checkpoint.DoltBirth, live.DoltBirth);
        Assert.InRange(live.Port, 1024, 65535);
        Assert.Equal(checkpoint.Port, live.Port);
        Assert.Equal([live.DoltProcessId], live.ListenerOwners);

        Assert.Equal("StopDoltTestInstance", recovery.Target);
        Assert.Equal(actual.FixtureRoot, recovery.FixtureRoot);
        Assert.Equal(checkpoint.RunId, recovery.RunId);
        Assert.Equal(checkpoint.InvocationId, recovery.InvocationId);
        Assert.Equal(live.DoltProcessId, recovery.SelectedProcessId);
        Assert.NotEqual(0, recovery.ExitCode);
        Assert.Equal(0, recovery.ResultCount);
        Assert.Equal("Failed", recovery.State);
        Assert.Equal(actual.Startup.Reason, recovery.Reason);
        Assert.False(recovery.Published);
        Assert.Contains(live.DoltProcessId, recovery.CheckedOwnedProcessIds);
        Assert.Contains(live.SupervisorProcessId, recovery.CheckedOwnedProcessIds);
        Assert.Equal(live.Port, recovery.CheckedListenerPort);
        Assert.Equal(0, recovery.RemainingListeners);
    }

    /// <summary>Correlates a readiness request and observed reply with one verified run supervisor.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.</remarks>
    internal sealed record ReadinessAuthority(string RunId, int WorkerId, long WorkerBirth);

    /// <summary>Describes the test-owned observations of the ordinary query's typed worker response.</summary>
    internal enum ReadinessReplyKind { Ready, QueryTimeout, OutputDeadline, Failed }

    /// <summary>Records the reply identity, query disposition and whether the reply arrived within the controller's wait.</summary>
    internal sealed record ReadinessReply(ReadinessAuthority Authority, ReadinessReplyKind Kind, bool WithinDeadline);

    /// <summary>Records the ordered ownership checks, probe lifetime and public publication after dispatch.</summary>
    internal sealed record ReadinessProbeObservation(ReadinessAuthority Launcher, bool ListenerVerifiedBeforeRequest,
        bool ContainedAtLaunch, TimeSpan ReplyWaitLimit, bool LeaderExited, bool OutputDrained, ReadinessReply? Reply,
        bool ReplyDeadlineExpired, bool ListenerAndProcessReverified, bool PublicationFollowedRecheck,
        bool ReadyPublished, int PublicResultCount);

    /// <summary>Measures the owned helpers before and after teardown, plus the recovery disposition.</summary>
    internal sealed record ReadinessCleanupObservation(int[] OwnedHelpersBefore, int[] OwnedHelpersAfter,
        bool AuthorityDrained, bool AnotherAttemptBegan, bool RecoverableUnpublished, string? PublicDiagnostic,
        FailedStartObservation Startup);

    /// <summary>Requires a ready result from the exact run authority before the normal public result is published.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    internal static void AssertReadyProbe(ReadinessProbeObservation observed, ReadinessAuthority expected)
    {
        AssertProbeDispatch(observed, expected);
        Assert.True(HasUsableReadyReply(observed, expected));
        Assert.True(observed.ListenerAndProcessReverified);
        Assert.True(observed.PublicationFollowedRecheck);
        Assert.True(observed.ReadyPublished);
        Assert.Equal(1, observed.PublicResultCount);
    }

    /// <summary>Requires failed readiness to drain the owned authority and leave the sibling and failure evidence intact.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    internal static void AssertFailedProbeCleanup(ReadinessProbeObservation observed, ReadinessCleanupObservation cleanup,
        ReadinessAuthority expected, string reason, int[] expectedHelpersBefore)
    {
        AssertRejectedProbe(observed, expected);
        Assert.Equal(expectedHelpersBefore, cleanup.OwnedHelpersBefore);
        Assert.True(cleanup.AuthorityDrained);
        Assert.Empty(cleanup.OwnedHelpersAfter);
        AssertFailedStart(cleanup.Startup, reason);
    }

    /// <summary>Measures the inherited-output deadline separately from the direct probe leader's exit.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    internal static void AssertOwnedProbeOutputDeadline(ReadinessProbeObservation observed)
    {
        Assert.True(observed.LeaderExited);
        Assert.False(observed.OutputDrained);
        Assert.Equal(ReadinessReplyKind.OutputDeadline, observed.Reply?.Kind);
    }

    /// <summary>Requires cleanup failure to preserve an unpublished, recoverable run when a known owned helper survives.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    internal static void AssertIncompleteProbeCleanup(ReadinessProbeObservation observed, ReadinessCleanupObservation cleanup,
        ReadinessAuthority expected, int[] expectedSurvivors, string retainedRunRoot)
    {
        AssertRejectedProbe(observed, expected);
        AssertOwnedProbeOutputDeadline(observed);
        Assert.NotEmpty(expectedSurvivors);
        Assert.All(expectedSurvivors, helper => Assert.Contains(helper, cleanup.OwnedHelpersBefore));
        Assert.Equal(expectedSurvivors, cleanup.OwnedHelpersAfter);
        Assert.All(expectedSurvivors, helper => Assert.Contains(helper, cleanup.Startup.ActiveOwnedProcesses));
        Assert.False(cleanup.AuthorityDrained);
        Assert.False(cleanup.AnotherAttemptBegan);
        Assert.True(cleanup.RecoverableUnpublished);
        Assert.False(cleanup.Startup.TerminalFailed);
        Assert.False(cleanup.Startup.ReadyRecordPublished);
        Assert.Equal(0, cleanup.Startup.ResultCount);
        Assert.NotEqual(0, cleanup.Startup.ExitCode);
        Assert.InRange(cleanup.Startup.Elapsed, TimeSpan.Zero, TimeSpan.FromMinutes(4));
        Assert.True(cleanup.Startup.RetainedData);
        Assert.True(cleanup.Startup.RetainedLogs);
        Assert.Equal(1, cleanup.Startup.SiblingSqlResult);
        Assert.True(cleanup.Startup.ForeignProcessAlive);
        Assert.True(Path.IsPathFullyQualified(retainedRunRoot));
        Assert.Equal($"Exact Dolt startup cleanup did not finish. See {retainedRunRoot}.", cleanup.PublicDiagnostic);
    }

    /// <summary>Requires a running, known authority to own the probe at launch after listener attribution.</summary>
    private static void AssertProbeDispatch(ReadinessProbeObservation observed, ReadinessAuthority expected)
    {
        Assert.Equal(expected, observed.Launcher);
        Assert.True(observed.ListenerVerifiedBeforeRequest);
        Assert.True(observed.ContainedAtLaunch);
        Assert.InRange(observed.ReplyWaitLimit, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(10));
    }

    /// <summary>Checks that no rejected query can publish a ready run or success result.</summary>
    private static void AssertRejectedProbe(ReadinessProbeObservation observed, ReadinessAuthority expected)
    {
        AssertProbeDispatch(observed, expected);
        Assert.False(HasUsableReadyReply(observed, expected));
        if (observed.Reply is null || !observed.Reply.WithinDeadline)
            Assert.True(observed.ReplyDeadlineExpired);
        Assert.False(observed.ReadyPublished);
        Assert.Equal(0, observed.PublicResultCount);
    }

    /// <summary>Rejects stale identity, expired replies, and reported success with output still open.</summary>
    private static bool HasUsableReadyReply(ReadinessProbeObservation observed, ReadinessAuthority expected) =>
        observed.Reply is { Kind: ReadinessReplyKind.Ready, WithinDeadline: true } reply &&
        reply.Authority == expected && !observed.ReplyDeadlineExpired && observed.LeaderExited && observed.OutputDrained;
}

/// <summary>Shared assertions for atomic ownership and worker journal replacement under Windows read contention.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.</remarks>
internal static class DoltOwnershipJournalContract
{
    /// <summary>The measured Windows access-denied and permanent missing-directory HRESULTs.</summary>
    internal const int AccessDenied = unchecked((int)0x80070005), DirectoryMissing = unchecked((int)0x80070003);

    /// <summary>The expected worker and started-process identities, plus the retained store identity.</summary>
    /// <remarks>2026-11-27, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.</remarks>
    internal sealed record WorkerAuthority(int Id, long Birth, string Owner, int ProcessId, long ProcessBirth, string StoreIdentity);

    /// <summary>Independent synthetic worker values shared by the mock and native observation assertions.</summary>
    internal static readonly WorkerAuthority SyntheticWorker = new(3112, 4101, "owned-fixture", 3113, 4102, "fixture-volume:fixture-store");

    /// <summary>The independent scenario expectations for one journal replacement call.</summary>
    internal sealed record Expectation(bool Windows, bool Committed, string Root, string RunId, string OldBytes,
        int[] RetryDelays, int? ErrorHResult = null, bool RetainsDraftOnFailure = false, WorkerAuthority? Worker = null);

    /// <summary>The exact on-disk bytes found at the paths used by a journal replacement.</summary>
    internal sealed record Snapshot(string JournalPath, string DraftPath, string? JournalBytes, string? DraftBytes);

    /// <summary>The requested delay and observed storage before the following replacement attempt.</summary>
    internal sealed record Retry(int Milliseconds, Snapshot BeforeRetry);

    /// <summary>Independent storage, retry and completion observations from a journal replacement call.</summary>
    internal sealed record Observation(bool Windows, Snapshot Before, Retry[] Retries, Snapshot After,
        bool Committed, int OutputCount, int? ErrorHResult, bool OriginalErrorRetained);

    /// <summary>Checks the original or new complete journal, draft continuity, finite retries and failure metadata.</summary>
    internal static void AssertReplacement(Expectation expected, Observation? observed)
    {
        Assert.NotNull(observed);
        Assert.Equal(expected.Windows, observed.Windows);
        Assert.Equal(expected.Committed, observed.Committed);
        Assert.Equal(0, observed.OutputCount);
        Assert.Equal(expected.ErrorHResult, observed.ErrorHResult);
        if (expected.ErrorHResult.HasValue)
            Assert.True(observed.OriginalErrorRetained);

        AssertPaths(expected, observed.Before);
        AssertPaths(expected, observed.After);
        Assert.Equal(expected.OldBytes, observed.Before.JournalBytes);
        Assert.Null(observed.Before.DraftBytes);
        Assert.Equal(expected.RetryDelays, observed.Retries.Select(retry => retry.Milliseconds));

        string? pending = null;
        foreach (var step in observed.Retries)
        {
            AssertPaths(expected, step.BeforeRetry);
            Assert.Equal(expected.OldBytes, step.BeforeRetry.JournalBytes);
            AssertPrepared(step.BeforeRetry.DraftBytes, expected);
            pending ??= step.BeforeRetry.DraftBytes;
            Assert.Equal(pending, step.BeforeRetry.DraftBytes);
        }

        if (expected.Committed)
        {
            AssertPrepared(observed.After.JournalBytes, expected);
            if (pending is not null)
                Assert.Equal(pending, observed.After.JournalBytes);
            Assert.Null(observed.After.DraftBytes);
        }
        else
        {
            Assert.Equal(expected.OldBytes, observed.After.JournalBytes);
            if (pending is not null)
                Assert.Equal(pending, observed.After.DraftBytes);
            else if (expected.RetainsDraftOnFailure)
                AssertPrepared(observed.After.DraftBytes, expected);
            else
                Assert.Null(observed.After.DraftBytes);
        }
    }

    /// <summary>Checks that both journal names are the fixed sibling paths in the independent run root.</summary>
    private static void AssertPaths(Expectation expected, Snapshot snapshot)
    {
        var journal = expected.Worker is null ? "ownership.json" : "worker.json";
        var draft = expected.Worker is null ? "ownership.next" : "worker.json.next";
        Assert.Equal(Path.Combine(expected.Root, journal), snapshot.JournalPath);
        Assert.Equal(Path.Combine(expected.Root, draft), snapshot.DraftPath);
    }

    /// <summary>Checks the complete prepared ownership or worker journal against its independent identity.</summary>
    /// <remarks>2026-11-27, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp. Include the worker's exact child birth and retained store.</remarks>
    private static void AssertPrepared(string? bytes, Expectation expected)
    {
        Assert.NotNull(bytes);
        using var record = JsonDocument.Parse(Convert.FromBase64String(bytes));
        var root = record.RootElement;
        if (expected.Worker is { } worker)
        {
            Assert.Equal(6, root.EnumerateObject().Count());
            Assert.Equal(worker.Id, root.GetProperty("id").GetInt32());
            Assert.Equal(worker.Birth, root.GetProperty("birth").GetInt64());
            Assert.Equal(worker.Owner, root.GetProperty("owner").GetString());
            Assert.Equal(worker.ProcessId, root.GetProperty("processId").GetInt32());
            Assert.Equal(worker.ProcessBirth, root.GetProperty("processBirth").GetInt64());
            Assert.Equal(worker.StoreIdentity, root.GetProperty("storeIdentity").GetString());
            return;
        }

        Assert.Equal(2, root.EnumerateObject().Count());
        Assert.Equal("Prepared", root.GetProperty("state").GetString());
        Assert.Equal(expected.RunId, root.GetProperty("runId").GetString());
    }
}

/// <summary>Checks native Windows result deletion and the exact compensation that follows it.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
/// F03 measures the existing result handoff without a new public fault switch.</remarks>
internal static class DoltPrivateResultDeleteContract
{
    /// <summary>The Windows sharing-violation HRESULT pinned by the ordinary-user filesystem control.</summary>
    internal const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>Independent fixture scope, caller process identity and authenticated user.</summary>
    internal sealed record Scope(string FixtureRoot, string InvocationId, string ResultPath, int CallerId, long CallerBirth, string Owner);

    /// <summary>A process instance distinguished from later reuse of its numeric PID.</summary>
    internal sealed record Member(int Id, long Birth);

    /// <summary>State read from the retained ownership journal for one operation.</summary>
    internal sealed record Journal(string RunId, string RunRoot, string InvocationId, int CallerId, long CallerBirth,
        string Owner, string State, bool Published, string? Failure, int Port, int ProcessId, long ProcessBirth);

    /// <summary>Actual runner operation and arguments at the production handoff boundary.</summary>
    internal sealed record Request(string Operation, string FixtureRoot, string InvocationId, string? ResultPath, int CallerId);

    /// <summary>File sharing, deletion attempt, original failure and before/after file bytes.</summary>
    internal sealed record Deletion(string Path, FileAccess HolderAccess, FileShare HolderShare, bool HolderOpenAtFailure,
        string PreparedBytes, string HeldBytesAtFailure, string PathBytesAfterAbandon, Exception? DeleteError,
        Exception? HandoffError, bool RemovedAfterRelease);

    /// <summary>Measured identity and SQL readback from the sibling before and after compensation.</summary>
    internal sealed record Sibling(string RunId, Member Process, int Port, int SqlResult);

    /// <summary>Independent process-list and accounting results for the exact Windows fixture job.</summary>
    internal sealed record KernelJobInventory(int[] ProcessIds, int ActiveCount);

    /// <summary>Filesystem identity, physical presence and measured size of the Windows Dolt server log.</summary>
    internal sealed record ServerLogObservation(string Path, long Length, bool IsReparsePoint);

    /// <summary>Independent runner, filesystem, publication, process and sibling observations.</summary>
    internal sealed record Observation(string[] Steps, Request[] Requests, Journal? Prepared, Journal? Ready, Journal? Terminal,
        Deletion File, string[] PublishedResults, Member[] JobMembersBefore, Member[] ExitedMembers,
        bool JobGone, int? ReadyListenerOwner, int[] SelectedListenersAfter, bool RetainedData, ServerLogObservation? RetainedServerLog,
        Sibling SiblingBefore, Sibling SiblingAfter, KernelJobInventory? KernelJob = null);

    /// <summary>Requires actual Ready before deletion denial and a single exact, fully drained compensation.</summary>
    internal static void AssertDeleteDenial(Scope expected, Observation actual)
    {
        Assert.True(Path.IsPathFullyQualified(expected.FixtureRoot));
        Assert.Matches("^[0-9a-f]{32}$", expected.InvocationId);
        Assert.True(expected.CallerId > 0 && expected.CallerBirth > 0);
        Assert.False(string.IsNullOrWhiteSpace(expected.Owner));
        Assert.Equal(Path.GetFullPath(Path.Combine(expected.FixtureRoot, "private-result.tmp")), expected.ResultPath);
        Assert.Equal(["Start", "Read", "Confirm", "Delete", "Abandon"], actual.Steps);
        Assert.Equal(new[]
        {
            new Request("Start", expected.FixtureRoot, expected.InvocationId, expected.ResultPath, expected.CallerId),
            new Request("Confirm", expected.FixtureRoot, expected.InvocationId, expected.ResultPath, expected.CallerId),
            new Request("Abandon", expected.FixtureRoot, expected.InvocationId, null, expected.CallerId)
        }, actual.Requests);

        var prepared = Assert.IsType<Journal>(actual.Prepared);
        Assert.Matches("^[0-9a-f]{32}$", prepared.RunId);
        Assert.Equal(Path.GetFullPath(Path.Combine(expected.FixtureRoot, "TestResults", "dolt-test-instances", prepared.RunId)),
            prepared.RunRoot, ignoreCase: OperatingSystem.IsWindows());
        Assert.Equal(expected.InvocationId, prepared.InvocationId);
        Assert.Equal(expected.CallerId, prepared.CallerId);
        Assert.Equal(expected.CallerBirth, prepared.CallerBirth);
        Assert.Equal(expected.Owner, prepared.Owner);
        Assert.Equal("Prepared", prepared.State);
        Assert.False(prepared.Published);
        Assert.Null(prepared.Failure);
        var ready = prepared with { State = "Ready", Published = true };
        Assert.Equal(ready, actual.Ready);
        Assert.Equal(ready with { State = "Failed", Failure = "invalid-result" }, actual.Terminal);
        Assert.InRange(prepared.Port, 1024, 65535);
        Assert.True(prepared.ProcessId > 0 && prepared.ProcessBirth > 0);
        Assert.NotEqual(expected.CallerId, prepared.ProcessId);
        Assert.Equal(prepared.ProcessId, actual.ReadyListenerOwner);

        var file = actual.File;
        Assert.Equal(expected.ResultPath, file.Path);
        Assert.Equal(FileAccess.Read, file.HolderAccess);
        Assert.Equal(FileShare.ReadWrite, file.HolderShare);
        Assert.True(file.HolderOpenAtFailure);
        var error = Assert.IsType<IOException>(file.DeleteError);
        Assert.Equal(SharingViolation, error.HResult);
        Assert.Same(error, file.HandoffError);
        Assert.False(string.IsNullOrWhiteSpace(file.PreparedBytes));
        Assert.Equal(file.PreparedBytes, file.HeldBytesAtFailure);
        Assert.Equal(file.PreparedBytes, file.PathBytesAfterAbandon);
        using var payload = JsonDocument.Parse(Convert.FromBase64String(file.PreparedBytes));
        var result = payload.RootElement;
        Assert.Equal(2, result.EnumerateObject().Count());
        Assert.Equal(prepared.Port, result.GetProperty("port").GetInt32());
        Assert.Equal(prepared.ProcessId, result.GetProperty("processId").GetInt32());
        Assert.True(file.RemovedAfterRelease);
        Assert.Empty(actual.PublishedResults);

        var kernelJob = Assert.IsType<KernelJobInventory>(actual.KernelJob);
        Assert.Equal(kernelJob.ProcessIds.Length, kernelJob.ActiveCount);
        Assert.Equal(kernelJob.ProcessIds.Order(), actual.JobMembersBefore.Select(member => member.Id).Order());
        Assert.True(actual.JobMembersBefore.Length >= 2);
        Assert.Equal(actual.JobMembersBefore.Length, actual.JobMembersBefore.Select(member => member.Id).Distinct().Count());
        Assert.All(actual.JobMembersBefore, member => Assert.True(member.Id > 0 && member.Birth > 0));
        Assert.Contains(new Member(prepared.ProcessId, prepared.ProcessBirth), actual.JobMembersBefore);
        Assert.DoesNotContain(actual.JobMembersBefore, member => member.Id == expected.CallerId);
        Assert.Equal(actual.JobMembersBefore.OrderBy(member => member.Id), actual.ExitedMembers.OrderBy(member => member.Id));
        Assert.True(actual.JobGone);
        Assert.Empty(actual.SelectedListenersAfter);
        Assert.True(actual.RetainedData);
        // Windows starts the supervisor in a detached hidden console. The server log is the durable run-owned diagnostic.
        var serverLog = Assert.IsType<ServerLogObservation>(actual.RetainedServerLog);
        Assert.Equal(Path.GetFullPath(Path.Combine(prepared.RunRoot, "server.log")), serverLog.Path, ignoreCase: OperatingSystem.IsWindows());
        Assert.True(serverLog.Length > 0);
        Assert.False(serverLog.IsReparsePoint);

        var sibling = actual.SiblingBefore;
        Assert.Matches("^[0-9a-f]{32}$", sibling.RunId);
        Assert.NotEqual(prepared.RunId, sibling.RunId);
        Assert.InRange(sibling.Port, 1024, 65535);
        Assert.NotEqual(prepared.Port, sibling.Port);
        Assert.True(sibling.Process.Id > 0 && sibling.Process.Birth > 0);
        Assert.NotEqual(expected.CallerId, sibling.Process.Id);
        Assert.DoesNotContain(actual.JobMembersBefore, member => member.Id == sibling.Process.Id);
        Assert.Equal(1, sibling.SqlResult);
        Assert.Equal(sibling, actual.SiblingAfter);
    }
}

/// <summary>Checks recovery of an already-confirmed Dolt run after the registered caller exits.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
/// The recovery entry point is public Stop. The caller uses the private Start and Confirm protocol.</remarks>
internal static class DoltConfirmedCallerLossContract
{
    /// <summary>Scoped fixture and the test-created caller identity independently captured at launch.</summary>
    internal sealed record Scope(string FixtureRoot, string InvocationId,
        DoltTestInstanceContract.InterruptedCallerIdentity Caller, int ExpectedExitCode);

    /// <summary>Exact journal state and recorded caller/server identities at a handoff boundary.</summary>
    internal sealed record Journal(string RunId, string InvocationId, string RunRoot, string State, bool Published,
        DoltTestInstanceContract.InterruptedCallerIdentity Caller, int ProcessId, long ProcessBirth, int Port, string? Failure);

    /// <summary>Measured live server incarnation, physical scope, loopback listener and SQL response.</summary>
    internal sealed record LiveFixture(string RunRoot, int ProcessId, long ProcessBirth, string Owner, string ListeningAddress,
        int Port, int[] ListenerOwners, int SqlResult, int SupervisorId, long SupervisorBirth, int[] OwnedProcessIds);

    /// <summary>Stable tracked child exit and capture of its emitted selector records.</summary>
    internal sealed record CallerExit(DoltTestInstanceContract.InterruptedCallerIdentity Identity, bool Exited, int ExitCode,
        string[] PublishedSelectors);

    /// <summary>The ordinary public recovery request, its result, terminal journal and owned teardown.</summary>
    internal sealed record Recovery(string Target, string FixtureRoot, int? PortSelector, int? ProcessIdSelector, int Calls,
        string[] Results, Journal? Terminal, DoltTestInstanceContract.StopObservation Teardown);

    /// <summary>Chronological witnesses for the private caller, persisted Ready run and public known-selector recovery.</summary>
    internal sealed record Observation(Journal? Prepared, Journal? BeforeExit, bool CallerWasAliveAtConfirmation,
        CallerExit? CallerAfter, Journal? AfterExit, LiveFixture? LiveBeforeExit, LiveFixture? LiveAfterExit,
        Recovery? Stop, LiveFixture SiblingBefore, LiveFixture SiblingAfter);

    /// <summary>Requires Ready to survive the exact caller's exit and a single verified public Stop to clean the run.</summary>
    internal static void AssertConfirmedCallerLoss(Scope expected, Observation actual)
    {
        Assert.True(Path.IsPathFullyQualified(expected.FixtureRoot));
        Assert.Matches("^[0-9a-f]{32}$", expected.InvocationId);
        Assert.True(expected.Caller.ProcessId > 0 && expected.Caller.Birth > 0);
        Assert.False(string.IsNullOrWhiteSpace(expected.Caller.Owner));
        Assert.NotEqual(0, expected.ExpectedExitCode);
        var prepared = Assert.IsType<Journal>(actual.Prepared);
        Assert.Matches("^[0-9a-f]{32}$", prepared.RunId);
        Assert.NotEqual(expected.InvocationId, prepared.RunId);
        Assert.Equal(expected.InvocationId, prepared.InvocationId);
        Assert.Equal(expected.Caller, prepared.Caller);
        Assert.Equal(Path.GetFullPath(Path.Combine(expected.FixtureRoot, "TestResults", "dolt-test-instances", prepared.RunId)),
            prepared.RunRoot, ignoreCase: OperatingSystem.IsWindows());
        Assert.Equal("Prepared", prepared.State);
        Assert.False(prepared.Published);
        Assert.Null(prepared.Failure);
        Assert.True(prepared.ProcessId > 0 && prepared.ProcessBirth > 0);
        Assert.NotEqual(expected.Caller.ProcessId, prepared.ProcessId);
        Assert.InRange(prepared.Port, 1024, 65535);

        var confirmed = prepared with { State = "Ready", Published = true };
        Assert.Equal(confirmed, actual.BeforeExit);
        Assert.True(actual.CallerWasAliveAtConfirmation);
        var beforeExit = AssertSelectedFixture(confirmed, actual.LiveBeforeExit);

        var caller = Assert.IsType<CallerExit>(actual.CallerAfter);
        Assert.Equal(expected.Caller, caller.Identity);
        Assert.True(caller.Exited);
        Assert.Equal(expected.ExpectedExitCode, caller.ExitCode);
        Assert.Empty(caller.PublishedSelectors);
        Assert.Equal(confirmed, actual.AfterExit);
        var afterExit = AssertSelectedFixture(confirmed, actual.LiveAfterExit);
        Assert.Equal(beforeExit.SupervisorId, afterExit.SupervisorId);
        Assert.Equal(beforeExit.SupervisorBirth, afterExit.SupervisorBirth);

        var stop = Assert.IsType<Recovery>(actual.Stop);
        Assert.Equal("StopDoltTestInstance", stop.Target);
        Assert.Equal(expected.FixtureRoot, stop.FixtureRoot);
        Assert.Equal(1, stop.Calls);
        Assert.Equal(confirmed.Port, stop.PortSelector);
        Assert.Null(stop.ProcessIdSelector);
        Assert.Equal(confirmed with { State = "Stopped" }, stop.Terminal);
        using var response = JsonDocument.Parse(Assert.Single(stop.Results));
        var result = response.RootElement;
        Assert.Equal(2, result.EnumerateObject().Count());
        Assert.Equal(confirmed.Port, result.GetProperty("port").GetInt32());
        Assert.Equal(confirmed.ProcessId, result.GetProperty("processId").GetInt32());

        var sibling = actual.SiblingBefore;
        Assert.True(Path.IsPathFullyQualified(sibling.RunRoot));
        Assert.NotEqual(prepared.RunRoot, sibling.RunRoot);
        Assert.NotEqual(confirmed.Port, sibling.Port);
        Assert.InRange(sibling.Port, 1024, 65535);
        Assert.True(sibling.ProcessId > 0 && sibling.ProcessBirth > 0);
        Assert.NotEqual(expected.Caller.ProcessId, sibling.ProcessId);
        Assert.NotEqual(confirmed.ProcessId, sibling.ProcessId);
        Assert.Equal(expected.Caller.Owner, sibling.Owner);
        Assert.Equal("127.0.0.1", sibling.ListeningAddress);
        Assert.Equal([sibling.ProcessId], sibling.ListenerOwners);
        Assert.Equal(1, sibling.SqlResult);
        var siblingAfter = actual.SiblingAfter;
        Assert.Equal(sibling.ListenerOwners, siblingAfter.ListenerOwners);
        Assert.Equal(sibling.OwnedProcessIds.Order(), siblingAfter.OwnedProcessIds.Order());
        Assert.Equal(sibling with { ListenerOwners = siblingAfter.ListenerOwners, OwnedProcessIds = siblingAfter.OwnedProcessIds }, siblingAfter);
        Assert.Equal(confirmed.ProcessId, stop.Teardown.SelectedProcessId);
        Assert.Equal(afterExit.OwnedProcessIds.Order(), stop.Teardown.OwnedBefore.Order());
        Assert.DoesNotContain(expected.Caller.ProcessId, stop.Teardown.OwnedBefore);
        Assert.DoesNotContain(sibling.ProcessId, stop.Teardown.OwnedBefore);
        DoltTestInstanceContract.AssertStop(stop.Teardown);
    }

    /// <summary>Correlates a fresh live operating-system and SQL sample to an exact journal.</summary>
    private static LiveFixture AssertSelectedFixture(Journal journal, LiveFixture? observation)
    {
        var live = Assert.IsType<LiveFixture>(observation);
        Assert.Equal(journal.RunRoot, live.RunRoot);
        Assert.Equal(journal.ProcessId, live.ProcessId);
        Assert.Equal(journal.ProcessBirth, live.ProcessBirth);
        Assert.Equal(journal.Caller.Owner, live.Owner);
        Assert.Equal("127.0.0.1", live.ListeningAddress);
        Assert.Equal(journal.Port, live.Port);
        Assert.Equal([journal.ProcessId], live.ListenerOwners);
        Assert.Equal(1, live.SqlResult);
        Assert.True(live.SupervisorId > 0 && live.SupervisorBirth > 0);
        Assert.NotEqual(journal.ProcessId, live.SupervisorId);
        Assert.NotEqual(journal.Caller.ProcessId, live.SupervisorId);
        Assert.Contains(live.SupervisorId, live.OwnedProcessIds);
        Assert.Contains(journal.ProcessId, live.OwnedProcessIds);
        return live;
    }
}