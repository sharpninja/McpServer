using System;
using System.IO;
using Xunit;
using Xunit.Sdk;
using static NukeBuild.Tests.DoltTestInstanceContract;

namespace NukeBuild.Tests;

/// <summary>Exercises the Dolt test-instance contract against independent scripted observations and corrupted receipts.</summary>
/// <remarks>
/// 2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234;
/// ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
/// Remediation, 2026-11-24: F01, F03-F05 and U02-U04 share observation checks with the native fixture.
/// The mock gate proves that the assertions distinguish an isolated instance from wrong or incomplete observations.
/// </remarks>
public sealed class DoltTestInstanceContractTests
{
    [Fact]
    public void ConcurrentStartsPublishDistinctReadyLoopbackInstances()
    {
        var fixture = new ScriptedRunner();
        var pair = fixture.ConcurrentStarts();
        AssertStarts(pair.First, pair.Second, windows: false);
    }

    [Theory]
    [InlineData("port")]
    [InlineData("processId")]
    [InlineData("root")]
    [InlineData("listener")]
    [InlineData("listener-owner")]
    [InlineData("sql")]
    [InlineData("process-id-json-type")]
    [InlineData("admin")]
    [InlineData("service")]
    [InlineData("multiple-results")]
    [InlineData("wrong-owner")]
    public void StartAssertionsRejectInvalidObservations(string fault)
    {
        var pair = new ScriptedRunner().ConcurrentStarts();
        var second = fault switch
        {
            "port" => pair.Second with { Port = pair.First.Port, Result = """{"port":52761,"processId":1602}""" },
            "processId" => pair.Second with { ProcessId = pair.First.ProcessId, ListenerOwners = [pair.First.ProcessId], Result = """{"port":53101,"processId":1601}""" },
            "root" => pair.Second with { Root = pair.First.Root },
            "listener" => pair.Second with { Address = "0.0.0.0" },
            "listener-owner" => pair.Second with { ListenerOwners = [42] },
            "sql" => pair.Second with { SqlResult = 0 },
            "process-id-json-type" => pair.Second with { Result = """{"port":53101,"processId":"1602"}""" },
            "admin" => pair.Second with { UsedElevation = true },
            "service" => pair.Second with { CreatedService = true },
            "multiple-results" => pair.Second with { ResultCount = 2 },
            "wrong-owner" => pair.Second with { ActualOwner = "another-user" },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertStarts(pair.First, second, windows: false));
    }

    /// <summary>Proves the shared contract rejects missing Windows containment evidence and either missing member.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    [Fact]
    public void WindowsStartupRequiresBothMembersInTheRunJob()
    {
        var pair = new ScriptedRunner().ConcurrentStarts();
        var membership = new WindowsJobObservation(true, true);
        var first = pair.First with { WindowsJob = membership };
        var second = pair.Second with { WindowsJob = membership };

        AssertStarts(first, second, windows: true);
        Assert.ThrowsAny<XunitException>(() => AssertStarts(first, pair.Second, windows: true));
        Assert.ThrowsAny<XunitException>(() => AssertStarts(first,
            second with { WindowsJob = membership with { SupervisorIsMember = false } }, windows: true));
        Assert.ThrowsAny<XunitException>(() => AssertStarts(first,
            second with { WindowsJob = membership with { DoltIsMember = false } }, windows: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EitherStopSelectorReleasesOnlyTheSelectedInstance(bool byPort)
    {
        var fixture = new ScriptedRunner();
        AssertStop(fixture.Stop(byPort ? 52761 : null, byPort ? null : 1601));
    }

    [Theory]
    [InlineData("wrong-process")]
    [InlineData("listener")]
    [InlineData("sibling")]
    [InlineData("root")]
    [InlineData("logs")]
    [InlineData("descendant")]
    public void StopAssertionsRejectCollateralChangesAndIncompleteCleanup(string fault)
    {
        var stop = new ScriptedRunner().Stop(52761, null);
        var corrupted = fault switch
        {
            "wrong-process" => stop with { ExitedProcessIds = [1602] },
            "listener" => stop with { SelectedListenerGone = false },
            "sibling" => stop with { SiblingSqlResult = 0 },
            "root" => stop with { RetainedData = false },
            "logs" => stop with { RetainedLogs = false },
            "descendant" => stop with { AliveOwnedAfter = [1603] },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertStop(corrupted));
    }

    /// <summary>Either public selector can stop the exact remaining Windows fixture when supervisor and job are absent.</summary>
    /// <param name="byPort">True selects by port. False selects by process ID.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance: post-supervisor cleanup must preserve the sibling and original artifacts.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WindowsStopAfterSupervisorExitPreservesSiblingAndEvidence(bool byPort)
        => AssertDetachedWindowsStop(new ScriptedRunner().StopAfterSupervisorExit(byPort));

    /// <summary>Corrupts one detached Windows observation to prove that the shared assertions reject it.</summary>
    /// <param name="fault">One missing or inconsistent pre-stop or post-stop observation.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance: discriminate stale identity and incomplete cleanup.</remarks>
    [Theory]
    [InlineData("supervisor-alive")]
    [InlineData("job-present")]
    [InlineData("pid-reused")]
    [InlineData("owner-mismatch")]
    [InlineData("image-mismatch")]
    [InlineData("foreign-listener")]
    [InlineData("receipt-not-stopped")]
    [InlineData("separate-retry-required")]
    [InlineData("descendant-still-alive")]
    public void DetachedWindowsStopAssertionsRejectInvalidObservations(string fault)
    {
        var observation = new ScriptedRunner().StopAfterSupervisorExit(byPort: true);
        var corrupted = fault switch
        {
            "supervisor-alive" => observation with { SupervisorPresent = true },
            "job-present" => observation with { JobPresent = true },
            "pid-reused" => observation with { CreationTimeMatches = false },
            "owner-mismatch" => observation with { OwnerMatches = false },
            "image-mismatch" => observation with { PinnedImageMatches = false },
            "foreign-listener" => observation with { LoopbackListenerMatches = false },
            "receipt-not-stopped" => observation with { StoppedReceipt = false },
            "separate-retry-required" => observation with { PublicStopCalls = 2 },
            "descendant-still-alive" => observation with { Teardown = observation.Teardown with { AliveOwnedAfter = [1603] } },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertDetachedWindowsStop(corrupted));
    }

    [Theory]
    [InlineData("no-selector")]
    [InlineData("two-selectors")]
    [InlineData("unknown")]
    [InlineData("pid-recycled")]
    [InlineData("port-recycled")]
    [InlineData("image-mismatch")]
    [InlineData("root-mismatch")]
    [InlineData("foreign-listener")]
    [InlineData("ambiguous-record")]
    [InlineData("other-owner")]
    [InlineData("foreign-worktree")]
    public void RejectedStopNeverTerminatesAProcess(string fault)
    {
        var observed = new ScriptedRunner().RejectStop(fault);
        AssertRejected(observed, fault);
        Assert.ThrowsAny<XunitException>(() => AssertRejected(observed with { ExitedProtectedIds = [42] }, fault));
        Assert.ThrowsAny<XunitException>(() => AssertRejected(observed with { ResultCount = 1 }, fault));
        Assert.ThrowsAny<XunitException>(() => AssertRejected(observed with { ExitCode = 0 }, fault));
    }

    [Theory]
    [InlineData("port-lost")]
    [InlineData("sql-timeout")]
    [InlineData("process-exited")]
    [InlineData("result-write")]
    [InlineData("invalid-result")]
    [InlineData("interrupted-start")]
    [InlineData("owner-observation")]
    [InlineData("output-deadline")]
    public void FailedStartupCleansUpAndPreservesSiblingAndEvidence(string reason)
    {
        var observed = new ScriptedRunner().FailedStart(reason);
        AssertFailedStart(observed, reason);
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { ActiveOwnedProcesses = [1603] }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { ReadyRecordPublished = true }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { RetainedLogs = false }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { SiblingSqlResult = 0 }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { Attempts = 4 }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { ResultCount = 1 }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { Elapsed = TimeSpan.FromMinutes(5) }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { TerminalFailed = false }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { ForeignProcessAlive = false }, reason));
    }

    /// <summary>Accepts reason- and owner-correlated persisted diagnostics when sidecar logs do not exist.</summary>
    /// <param name="reason">The startup failure class observed by the fixture.</param>
    /// <param name="diagnostic">The safe diagnostic persisted by the runner.</param>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Theory]
    [InlineData("port-lost", "Port 52761 is not exclusively owned by the expected Dolt loopback process.")]
    [InlineData("port-lost", "Dolt exited while a different process owned loopback port 52761.")]
    [InlineData("process-exited", "Dolt child exited before its listener became ready.")]
    [InlineData("sql-timeout", "Dolt SQL readiness exceeded five seconds.")]
    public void NativeStartupFailureAcceptsTheExactRetainedJournal(string reason, string diagnostic)
    {
        var (observed, registry, attempts, stimuli) = NativeFailureEvidence(reason, diagnostic);

        AssertNativeStartupFailure(observed, reason, "fixture-observed", RetainedRegistryDiagnostic(registry),
            registry, "fixture-owner", attempts, stimuli);
    }

    /// <summary>Every native child-exit retry requires its own persisted nonzero exit code.</summary>
    /// <param name="windows">Whether the scripted observations use Windows exit codes.</param>
    /// <param name="loggedExit">The expected supervisor diagnostic for the scripted child exit.</param>
    /// <remarks>2026-12-04, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    /// Checks three recorded attempts and rejects a missing, zero, malformed, or wrong-platform code.</remarks>
    [Theory]
    [InlineData(true, "Dolt child exited with code -1.")]
    [InlineData(true, "Dolt child exited with code -1073741510.")]
    [InlineData(false, "Dolt child exited with code 137.")]
    public void FailedStartupRetainsExitDiagnosticForEachAttempt(bool windows, string loggedExit)
    {
        string?[] recorded = [loggedExit, loggedExit, loggedExit];
        Assert.All(recorded, diagnostic => AssertNativeChildExitDiagnostic(diagnostic, windows));

        foreach (var invalid in new[] { null, "Dolt child exited with code 0.", "Dolt child exited with code 13x." })
        {
            string?[] lost = [loggedExit, invalid, loggedExit];
            Assert.ThrowsAny<XunitException>(() =>
                Assert.All(lost, diagnostic => AssertNativeChildExitDiagnostic(diagnostic, windows)));
        }

        Assert.ThrowsAny<XunitException>(() => AssertNativeChildExitDiagnostic("Another child exited with code 137.", windows));

        if (!windows)
            Assert.ThrowsAny<XunitException>(() => AssertNativeChildExitDiagnostic("Dolt child exited with code 9.", windows));
    }

    /// <summary>Rejects incomplete, foreign or contradictory fixture evidence one field at a time.</summary>
    /// <param name="fault">The single proof value corrupted by this case.</param>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Theory]
    [InlineData("blank-diagnostic")]
    [InlineData("empty-diagnostic-with-fallback-log")]
    [InlineData("wrong-diagnostic")]
    [InlineData("wrong-diagnostic-port")]
    [InlineData("foreign-root")]
    [InlineData("foreign-owner")]
    [InlineData("wrong-failure")]
    [InlineData("wrong-stimulus-port")]
    [InlineData("wrong-stimulus-operation")]
    [InlineData("missing-stimulus")]
    [InlineData("duplicate-stimulus")]
    [InlineData("duplicate-attempt")]
    [InlineData("successful-command")]
    [InlineData("public-result")]
    [InlineData("published-attempt")]
    [InlineData("ready-attempt")]
    public void NativeStartupFailureRejectsInvalidEvidence(string fault)
    {
        const string reason = "port-lost";
        const string diagnostic = "Port 52761 is not exclusively owned by the expected Dolt loopback process.";
        var (observed, registry, attempts, stimuli) = NativeFailureEvidence(reason, diagnostic);
        var first = attempts[0];

        switch (fault)
        {
            case "blank-diagnostic": attempts[0] = first with { Error = " " }; break;
            case "empty-diagnostic-with-fallback-log":
                attempts[0] = first with { Error = null };
                observed = observed with { RetainedLogs = true };
                break;
            case "wrong-diagnostic": attempts[0] = first with { Error = "Another instance failed." }; break;
            case "wrong-diagnostic-port": attempts[0] = first with { Error = diagnostic.Replace("52761", "52762", StringComparison.Ordinal) }; break;
            case "foreign-root": attempts[0] = first with { Root = Path.Combine(registry, "foreign") }; break;
            case "foreign-owner": attempts[0] = first with { Owner = "other-owner" }; break;
            case "wrong-failure": attempts[0] = first with { Failure = "process-exited" }; break;
            case "wrong-stimulus-port": stimuli[0] = stimuli[0] with { Port = 52762 }; break;
            case "wrong-stimulus-operation": stimuli[0] = stimuli[0] with { Operation = "another-action" }; break;
            case "missing-stimulus": stimuli = stimuli[1..]; break;
            case "duplicate-stimulus": stimuli[0] = stimuli[1]; break;
            case "duplicate-attempt": attempts[0] = attempts[1]; break;
            case "successful-command": observed = observed with { ExitCode = 0 }; break;
            case "public-result": observed = observed with { ResultCount = 1 }; break;
            case "published-attempt": attempts[0] = first with { Published = true }; break;
            case "ready-attempt": attempts[0] = first with { State = "Ready", Failure = null }; break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }

        Assert.ThrowsAny<XunitException>(() =>
            AssertNativeStartupFailure(observed, reason, "fixture-observed", RetainedRegistryDiagnostic(registry),
                registry, "fixture-owner", attempts, stimuli));
    }

    /// <summary>Builds a scripted native startup evidence collection without writing files or starting processes.</summary>
    /// <param name="reason">The planned terminal startup failure class.</param>
    /// <param name="diagnostic">The per-attempt test diagnostic.</param>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    private static (FailedStartObservation Observed, string Registry, NativeStartupAttempt[] Attempts,
        NativeStartupStimulus[] Stimuli) NativeFailureEvidence(string reason, string diagnostic)
    {
        var registry = Path.GetFullPath(OperatingSystem.IsWindows() ? "C:/fixture/dolt-test-instances" : "/fixture/dolt-test-instances");
        NativeStartupAttempt[] attempts =
        [
            Attempt("00000000000000000000000000000001"),
            Attempt("00000000000000000000000000000002"),
            Attempt("00000000000000000000000000000003")
        ];
        NativeStartupStimulus[] stimuli =
        [
            new(attempts[0].RunId, 52761, "fixture-observed"),
            new(attempts[1].RunId, 52761, "fixture-observed"),
            new(attempts[2].RunId, 52761, "fixture-observed")
        ];
        return (new ScriptedRunner().FailedStart(reason) with { Attempts = 3, RetainedLogs = false },
            registry, attempts, stimuli);

        NativeStartupAttempt Attempt(string runId) =>
            new(runId, Path.Combine(registry, runId), "fixture-owner", "Failed", false, 52761, reason, diagnostic);
    }

    /// <summary>Supplies the correct independently scoped public diagnostic to the scripted oracle.</summary>
    /// <param name="registry">The scripted fixture's canonical registry path.</param>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    private static string RetainedRegistryDiagnostic(string registry) =>
        $"Dolt test startup failed after bounded retries. Retained logs are under {registry}.";

    /// <summary>Correlates both successful starts with the independently witnessed image and allocation on each host.</summary>
    /// <param name="windows">Selects the Windows or LAB executable pin and fixture.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartsMatchPinnedImageAndOperatingSystemAllocation(bool windows)
    {
        var pair = new ScriptedRunner().ConcurrentStarts();
        var observations = ObserveLaunches(windows);
        var job = windows ? new WindowsJobObservation(true, true) : null;
        var first = pair.First with { WindowsJob = job };
        var second = pair.Second with { WindowsJob = job };

        AssertStarts(first, second, windows);
        AssertStartLaunchProvenance(first, observations.First, ExpectedImagePin(windows));
        AssertStartLaunchProvenance(second, observations.Second, ExpectedImagePin(windows));
    }

    /// <summary>Rejects absent, substituted or inconsistent launch evidence for either platform.</summary>
    /// <param name="fault">One independently observed field to corrupt.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    [Theory]
    [InlineData("absent")]
    [InlineData("other-process")]
    [InlineData("missing-digest")]
    [InlineData("wrong-digest")]
    [InlineData("non-loopback-allocation")]
    [InlineData("missing-request")]
    [InlineData("fixed-port")]
    [InlineData("missing-assignment")]
    [InlineData("different-assignment")]
    [InlineData("missing-launch-port")]
    [InlineData("different-launch-port")]
    public void StartProvenanceRejectsWrongImageAndAllocationWitnesses(string fault)
    {
        var start = new ScriptedRunner().ConcurrentStarts().First;
        foreach (var windows in new[] { true, false })
        {
            var actual = ObserveLaunches(windows).First;
            var corrupted = fault switch
            {
                "absent" => null,
                "other-process" => actual with { ProcessId = 1602 },
                "missing-digest" => actual with { ImageSha256 = null },
                "wrong-digest" => actual with { ImageSha256 = ObserveLaunches(!windows).First.ImageSha256 },
                "non-loopback-allocation" => actual with { AllocationAddress = "0.0.0.0" },
                "missing-request" => actual with { RequestedPort = null },
                "fixed-port" => actual with { RequestedPort = 52761 },
                "missing-assignment" => actual with { AssignedPort = null },
                "different-assignment" => actual with { AssignedPort = 53101 },
                "missing-launch-port" => actual with { LaunchPort = null },
                "different-launch-port" => actual with { LaunchPort = 53101 },
                _ => throw new ArgumentOutOfRangeException(nameof(fault)),
            };

            Assert.ThrowsAny<XunitException>(() => AssertStartLaunchProvenance(start, corrupted, ExpectedImagePin(windows)));
        }
    }

    /// <summary>Returns a synthetic policy pin independent of the scripted launch observations.</summary>
    /// <param name="windows">Whether to use the Windows policy pin.</param>
    /// <returns>Independent synthetic pin for the selected host.</returns>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    private static string ExpectedImagePin(bool windows) => new(windows ? 'A' : 'B', 64);

    /// <summary>Returns scripted image and allocation observations independent of the policy and public results.</summary>
    /// <param name="windows">Whether to use the Windows scripted image fixture.</param>
    /// <returns>Two independent launch observations.</returns>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    private static (StartLaunchProvenance First, StartLaunchProvenance Second) ObserveLaunches(bool windows)
    {
        var observedDigest = windows
            ? "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            : "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        return (new(1601, observedDigest, "127.0.0.1", 0, 52761, 52761),
            new(1602, observedDigest, "127.0.0.1", 0, 53101, 53101));
    }

    /// <summary>Requires both live instances to have independently observed run-owned data directories.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    [Fact]
    public void ConcurrentStartsRetainTheirOwnedPhysicalDataDirectories()
    {
        var starts = new ScriptedRunner().ConcurrentStarts();
        var directories = ObserveDataDirectories();

        AssertStarts(starts.First, starts.Second, windows: false);
        AssertStartDataDirectories(starts.First, directories.First, starts.Second, directories.Second);
    }

    /// <summary>Rejects a missing directory, unrelated process or a path shared by multiple starts.</summary>
    /// <param name="fault">One false observation or canonical directory alias.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    [Theory]
    [InlineData("absent-observation")]
    [InlineData("absent-directory")]
    [InlineData("absent-path")]
    [InlineData("other-process")]
    [InlineData("foreign-directory")]
    [InlineData("sibling-directory")]
    [InlineData("canonical-alias")]
    public void StartDataDirectoryAssertionsRejectMissingForeignOrAliasedEvidence(string fault)
    {
        var starts = new ScriptedRunner().ConcurrentStarts();
        var directories = ObserveDataDirectories();
        var second = fault == "canonical-alias" ? starts.Second with { Root = "test-root/a/." } : starts.Second;
        var observed = fault switch
        {
            "absent-observation" => null,
            "absent-directory" => directories.Second with { Exists = false },
            "absent-path" => directories.Second with { ResolvedPath = null },
            "other-process" => directories.Second with { ProcessId = 42 },
            "foreign-directory" => directories.Second with { ResolvedPath = Path.GetFullPath("test-root/foreign/data") },
            "sibling-directory" or "canonical-alias" => directories.Second with { ResolvedPath = directories.First.ResolvedPath },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.ThrowsAny<XunitException>(() => AssertStartDataDirectories(starts.First, directories.First, second, observed));
    }

    /// <summary>Returns scripted physical directory observations independent of the run receipt objects.</summary>
    /// <returns>The two observed data paths and their running process identities.</returns>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    private static (StartDataDirectoryObservation First, StartDataDirectoryObservation Second) ObserveDataDirectories() =>
        (new(1601, true, Path.GetFullPath("./test-root/a/data")),
         new(1602, true, Path.GetFullPath("./test-root/b/data")));

    /// <summary>Requires the safe bounded-retry diagnostic and independent retained evidence for each approved failure.</summary>
    /// <param name="reason">Expected failure from the three bounded startup scenarios.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Theory]
    [InlineData("port-lost")]
    [InlineData("process-exited")]
    [InlineData("sql-timeout")]
    public void BoundedStartupFailureReportsItsRetainedEvidence(string reason)
    {
        var observation = new ScriptedRunner().FailedStart(reason);
        AssertBoundedFailureDiagnostic(observation, reason, ObserveBoundedFailureDiagnostic(), Path.GetFullPath("test-root/registry"));
    }

    /// <summary>Discriminates an absent, misleading or unsafe public terminal diagnostic.</summary>
    /// <param name="fault">One missing field or deliberate corruption of the terminal diagnostic.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Theory]
    [InlineData("absent")]
    [InlineData("blank")]
    [InlineData("different-class")]
    [InlineData("missing-retained-location")]
    [InlineData("foreign-retained-location")]
    [InlineData("untrusted-detail")]
    public void BoundedStartupFailureRejectsMissingUnsafeOrUnrelatedDiagnostics(string fault)
    {
        var observation = new ScriptedRunner().FailedStart("sql-timeout");
        var diagnostic = fault switch
        {
            "absent" => null,
            "blank" => " ",
            "different-class" => "Dolt result handoff failed. See " + Path.GetFullPath("test-root/registry") + ".",
            "missing-retained-location" => "Dolt test startup failed after bounded retries.",
            "foreign-retained-location" => "Dolt test startup failed after bounded retries. Retained logs are under "
                + Path.GetFullPath("test-root/foreign") + ".",
            "untrusted-detail" => ObserveBoundedFailureDiagnostic() + "\nUntrusted fixture marker: example-only.",
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.ThrowsAny<XunitException>(() =>
            AssertBoundedFailureDiagnostic(observation, "sql-timeout", diagnostic, Path.GetFullPath("test-root/registry")));
    }

    /// <summary>Returns scripted public diagnostic text independently of assertion inputs.</summary>
    /// <returns>The normalized existing runner error pointing at the scripted retained registry.</returns>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    private static string ObserveBoundedFailureDiagnostic() =>
        "Dolt test startup failed after bounded retries. Retained logs are under " + Path.GetFullPath("./test-root/registry") + ".";


    private static readonly ReadinessAuthority ExpectedProbeAuthority = new("ca978112ca1bbdcafac231b39a23dc4d", 1600, 155901L);
    private static readonly string RetainedProbeRoot = Path.GetFullPath("test-root/registry/ca978112ca1bbdcafac231b39a23dc4d");

    /// <summary>Accepts ordinary readiness only after the exact owned probe and final listener recheck.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    [Fact]
    public void OwnedProbeCanPublishOneReadyResult() =>
        AssertReadyProbe(new ScriptedRunner().ObserveReadinessProbe("ready"), ExpectedProbeAuthority);

    /// <summary>Corrupts one readback at a time to prove it cannot authorize public readiness.</summary>
    /// <param name="fault">A bad launch, reply, lifetime, or publication observation.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.</remarks>
    [Theory]
    [InlineData("foreign-launcher")]
    [InlineData("listener-not-verified")]
    [InlineData("unowned-at-launch")]
    [InlineData("unbounded-wait")]
    [InlineData("wrong-run")]
    [InlineData("wrong-worker")]
    [InlineData("worker-birth-reused")]
    [InlineData("late-reply")]
    [InlineData("missing-reply")]
    [InlineData("leader-running")]
    [InlineData("output-held")]
    [InlineData("recheck-missing")]
    [InlineData("published-before-recheck")]
    [InlineData("result-absent")]
    [InlineData("duplicate-result")]
    public void ReadinessPublicationRejectsInvalidEvidence(string fault)
    {
        var fixture = new ScriptedRunner();
        var ready = fixture.ObserveReadinessProbe("ready");
        var corrupted = fault switch
        {
            "foreign-launcher" => ready with { Launcher = new("other-run", 41, 124L) },
            "listener-not-verified" => ready with { ListenerVerifiedBeforeRequest = false },
            "unowned-at-launch" => ready with { ContainedAtLaunch = false },
            "unbounded-wait" => ready with { ReplyWaitLimit = TimeSpan.MaxValue },
            "wrong-run" or "wrong-worker" or "worker-birth-reused" or "late-reply" or "missing-reply" =>
                ready with { Reply = fixture.ObserveReadinessProbe(fault).Reply },
            "leader-running" => ready with { LeaderExited = false },
            "output-held" => ready with { OutputDrained = false },
            "recheck-missing" => ready with { ListenerAndProcessReverified = false },
            "published-before-recheck" => ready with { PublicationFollowedRecheck = false },
            "result-absent" => ready with { PublicResultCount = 0 },
            "duplicate-result" => ready with { PublicResultCount = 2 },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertReadyProbe(corrupted, ExpectedProbeAuthority));
    }

    /// <summary>Requires rejected probe replies and timeouts to drain the exact run and preserve the sibling.</summary>
    /// <param name="scenario">The single fault observed by the scripted worker or controller.</param>
    /// <param name="reason">The existing startup failure classification.</param>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Theory]
    [InlineData("wrong-run", "sql-readiness")]
    [InlineData("wrong-worker", "sql-readiness")]
    [InlineData("worker-birth-reused", "sql-readiness")]
    [InlineData("worker-failed", "sql-readiness")]
    [InlineData("late-reply", "sql-timeout")]
    [InlineData("missing-reply", "sql-timeout")]
    [InlineData("query-timeout", "sql-timeout")]
    [InlineData("output-held", "sql-timeout")]
    public void RejectedProbeDrainsExactAuthorityAndPreservesSibling(string scenario, string reason)
    {
        var fixture = new ScriptedRunner();
        var observed = fixture.ObserveReadinessProbe(scenario);
        var cleanup = fixture.ObserveReadinessCleanup(scenario, reason, drainSucceeds: true);
        int[] before = scenario switch { "output-held" => [1604], "query-timeout" => [1603], _ => [] };
        if (scenario == "output-held")
            AssertOwnedProbeOutputDeadline(observed);
        else if (scenario == "query-timeout")
        {
            Assert.False(observed.LeaderExited);
            Assert.Equal(ReadinessReplyKind.QueryTimeout, observed.Reply?.Kind);
        }
        AssertFailedProbeCleanup(observed, cleanup, ExpectedProbeAuthority, reason, before);
    }

    /// <summary>Proves terminal cleanup cannot be inferred merely from a direct probe leader's exit.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Fact]
    public void OutputDeadlineCannotPassWithLiveOrUnmeasuredOwnedHelpers()
    {
        var fixture = new ScriptedRunner();
        var observed = fixture.ObserveReadinessProbe("output-held");
        var cleanup = fixture.ObserveReadinessCleanup("output-held", "sql-timeout", drainSucceeds: true);
        AssertOwnedProbeOutputDeadline(observed);
        Assert.ThrowsAny<XunitException>(() => AssertOwnedProbeOutputDeadline(observed with { LeaderExited = false }));
        Assert.ThrowsAny<XunitException>(() => AssertOwnedProbeOutputDeadline(observed with { OutputDrained = true }));

        var faults = new[]
        {
            cleanup with { OwnedHelpersBefore = [] },
            cleanup with { OwnedHelpersAfter = [1604] },
            cleanup with { AuthorityDrained = false },
            cleanup with { Startup = cleanup.Startup with { ActiveOwnedProcesses = [1604] } },
            cleanup with { Startup = cleanup.Startup with { SiblingSqlResult = 0 } },
            cleanup with { Startup = cleanup.Startup with { ForeignProcessAlive = false } },
        };
        foreach (var fault in faults)
            Assert.ThrowsAny<XunitException>(() =>
                AssertFailedProbeCleanup(observed, fault, ExpectedProbeAuthority, "sql-timeout", [1604]));
        Assert.ThrowsAny<XunitException>(() =>
            AssertFailedProbeCleanup(observed with { PublicResultCount = 1 }, cleanup, ExpectedProbeAuthority, "sql-timeout", [1604]));

        var absent = fixture.ObserveReadinessProbe("missing-reply") with { ReplyDeadlineExpired = false };
        Assert.ThrowsAny<XunitException>(() =>
            AssertFailedProbeCleanup(absent, fixture.ObserveReadinessCleanup("missing-reply", "sql-timeout", drainSucceeds: true),
                ExpectedProbeAuthority, "sql-timeout", []));
    }

    /// <summary>Requires visible, recoverable failure if a known owned holder is still live after teardown.</summary>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Fact]
    public void IncompleteOwnedDrainRemainsUnpublishedAndRecoverable()
    {
        var fixture = new ScriptedRunner();
        var observed = fixture.ObserveReadinessProbe("output-held");
        var retained = fixture.ObserveReadinessCleanup("output-held", "sql-timeout", drainSucceeds: false);
        AssertIncompleteProbeCleanup(observed, retained, ExpectedProbeAuthority, [1604], RetainedProbeRoot);

        var faults = new[]
        {
            retained with { OwnedHelpersAfter = [], Startup = retained.Startup with { ActiveOwnedProcesses = [] } },
            retained with { Startup = retained.Startup with { ActiveOwnedProcesses = [] } },
            retained with { AuthorityDrained = true },
            retained with { AnotherAttemptBegan = true },
            retained with { RecoverableUnpublished = false },
            retained with { PublicDiagnostic = null },
            retained with { Startup = retained.Startup with { TerminalFailed = true } },
            retained with { Startup = retained.Startup with { SiblingSqlResult = 0 } },
        };
        foreach (var fault in faults)
            Assert.ThrowsAny<XunitException>(() =>
                AssertIncompleteProbeCleanup(observed, fault, ExpectedProbeAuthority, [1604], RetainedProbeRoot));
    }

    /// <summary>Independent scripted observations for the pre-implementation mock gate.</summary>
    private sealed class ScriptedRunner
    {
        /// <summary>Two isolated starts that deliberately overlap in lifetime.</summary>
        public (StartObservation First, StartObservation Second) ConcurrentStarts() =>
            (new(0, 52761, 1601, "test-root/a", "127.0.0.1", [1601], 1, false, false, 1, "ordinary-user", "ordinary-user", """{"port":52761,"processId":1601}"""),
             new(0, 53101, 1602, "test-root/b", "127.0.0.1", [1602], 1, false, false, 1, "ordinary-user", "ordinary-user", """{"port":53101,"processId":1602}"""));

        /// <summary>Simulates two public teardown selectors resolving the same owned process.</summary>
        public StopObservation Stop(int? port, int? processId)
        {
            Assert.True((port == 52761 && processId is null) || (port is null && processId == 1601));
            return new(0, 1601, [1601, 1603], [1601, 1603], [], true, 1, true, true);
        }

        /// <summary>Supplies fixed mock observations after a Windows supervisor and its job have exited.</summary>
        /// <param name="byPort">True selects the same fixture by its port.</param>
        /// <remarks>2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.</remarks>
        public DetachedWindowsStopObservation StopAfterSupervisorExit(bool byPort) =>
            new(false, false, true, true, true, true, true, 1, Stop(byPort ? 52761 : null, byPort ? null : 1601));

        /// <summary>Simulates a known fail-closed outcome without mutating any process.</summary>
        public RejectedStopObservation RejectStop(string reason) => new(1, reason, 0, [42], [], true);

        /// <summary>Simulates exhausted start attempts and distinct post-failure resource observations.</summary>
        public FailedStartObservation FailedStart(string reason) =>
            new(1, reason, reason == "port-lost" ? 3 : 1, false, [], true, 1,
                true, true, 0, TimeSpan.FromSeconds(12), true);

        /// <summary>Returns one deterministic worker/controller observation without launching a query or process.</summary>
        /// <param name="scenario">The event staged at the simulated readiness seam.</param>
        public ReadinessProbeObservation ObserveReadinessProbe(string scenario)
        {
            var authority = new ReadinessAuthority("ca978112ca1bbdcafac231b39a23dc4d", 1600, 155901L);
            var verified = new ReadinessReply(authority, ReadinessReplyKind.Ready, WithinDeadline: true);
            var reply = scenario switch
            {
                "ready" => verified,
                "wrong-run" => verified with { Authority = authority with { RunId = "other-run" } },
                "wrong-worker" => verified with { Authority = authority with { WorkerId = 1606 } },
                "worker-birth-reused" => verified with { Authority = authority with { WorkerBirth = 155902L } },
                "late-reply" => verified with { WithinDeadline = false },
                "missing-reply" => null,
                "query-timeout" => verified with { Kind = ReadinessReplyKind.QueryTimeout },
                "output-held" => verified with { Kind = ReadinessReplyKind.OutputDeadline },
                "worker-failed" => verified with { Kind = ReadinessReplyKind.Failed },
                _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
            };
            var ready = scenario == "ready";
            return new(authority, ListenerVerifiedBeforeRequest: true, ContainedAtLaunch: true, ReplyWaitLimit: TimeSpan.FromSeconds(8),
                LeaderExited: scenario != "query-timeout", OutputDrained: scenario is not ("query-timeout" or "output-held"), Reply: reply,
                ReplyDeadlineExpired: scenario is "late-reply" or "missing-reply", ListenerAndProcessReverified: ready,
                PublicationFollowedRecheck: ready, ReadyPublished: ready, PublicResultCount: ready ? 1 : 0);
        }

        /// <summary>Supplies independent before/after membership and terminal observations for the selected run.</summary>
        /// <param name="scenario">The simulated source of the startup rejection.</param>
        /// <param name="reason">The existing public-start failure classification.</param>
        /// <param name="drainSucceeds">Whether the owned authority has actually drained.</param>
        public ReadinessCleanupObservation ObserveReadinessCleanup(string scenario, string reason, bool drainSucceeds)
        {
            int[] ownedBefore = scenario switch { "output-held" => [1604], "query-timeout" => [1603], _ => [] };
            if (drainSucceeds)
                return new(ownedBefore, [], true, false, false, null, FailedStart(reason));

            var knownSurvivor = new[] { 1604 };
            var run = Path.GetFullPath("./test-root/registry/ca978112ca1bbdcafac231b39a23dc4d");
            var failure = FailedStart(reason) with { TerminalFailed = false, ActiveOwnedProcesses = knownSurvivor };
            return new(ownedBefore, knownSurvivor, false, false, true,
                "Exact Dolt startup cleanup did not finish. See " + run + ".", failure);
        }
    }
}
