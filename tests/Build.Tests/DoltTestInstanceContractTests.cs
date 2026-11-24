using System;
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
