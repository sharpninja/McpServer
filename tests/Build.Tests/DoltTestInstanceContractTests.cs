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
    }
}
