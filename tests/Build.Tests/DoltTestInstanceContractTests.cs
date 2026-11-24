using System;
using System.Text.Json;
using Xunit;
using Xunit.Sdk;

namespace NukeBuild.Tests;

/// <summary>Exercises the Dolt test-instance contract against independent scripted observations and corrupted receipts.</summary>
/// <remarks>
/// 2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234;
/// ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
/// The mock gate proves that the assertions distinguish an isolated instance from wrong or incomplete observations.
/// </remarks>
public sealed class DoltTestInstanceContractTests
{
    [Fact]
    public void ConcurrentStartsPublishDistinctReadyLoopbackInstances()
    {
        var fixture = new ScriptedRunner();
        var pair = fixture.ConcurrentStarts();
        AssertStarts(pair.First, pair.Second);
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
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertStarts(pair.First, second));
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
    public void StopAssertionsRejectCollateralChangesAndIncompleteCleanup(string fault)
    {
        var stop = new ScriptedRunner().Stop(52761, null);
        var corrupted = fault switch
        {
            "wrong-process" => stop with { KilledProcessIds = [1602] },
            "listener" => stop with { SelectedListenerGone = false },
            "sibling" => stop with { SiblingSqlResult = 0 },
            "root" => stop with { RetainedData = false },
            "logs" => stop with { RetainedLogs = false },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertStop(corrupted));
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
    public void RejectedStopNeverTerminatesAProcess(string fault)
    {
        var observed = new ScriptedRunner().RejectStop(fault);
        AssertRejected(observed, fault);
        Assert.ThrowsAny<XunitException>(() => AssertRejected(observed with { KilledProcessIds = [42] }, fault));
        Assert.ThrowsAny<XunitException>(() => AssertRejected(observed with { ExitCode = 0 }, fault));
    }

    [Theory]
    [InlineData("port-lost")]
    [InlineData("sql-timeout")]
    [InlineData("process-exited")]
    public void FailedStartupCleansUpAndPreservesSiblingAndEvidence(string reason)
    {
        var observed = new ScriptedRunner().FailedStart(reason);
        AssertFailedStart(observed, reason);
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { ActiveOwnedProcesses = [1603] }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { ReadyRecordPublished = true }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { RetainedLogs = false }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { SiblingSqlResult = 0 }, reason));
        Assert.ThrowsAny<XunitException>(() => AssertFailedStart(observed with { Attempts = 4 }, reason));
    }

    /// <summary>Checks the caller-visible result alongside separately observed identity, listener and SQL state.</summary>
    private static void AssertStarts(StartObservation first, StartObservation second)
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
            using var document = JsonDocument.Parse(item.Result);
            var result = document.RootElement;
            Assert.Equal(JsonValueKind.Number, result.GetProperty("port").ValueKind);
            Assert.Equal(JsonValueKind.Number, result.GetProperty("processId").ValueKind);
            Assert.Equal(item.Port, result.GetProperty("port").GetInt32());
            Assert.Equal(item.ProcessId, result.GetProperty("processId").GetInt32());
        }
    }

    /// <summary>Checks the observed owned stop and the unaffected sibling.</summary>
    private static void AssertStop(StopObservation actual)
    {
        Assert.Equal(0, actual.ExitCode);
        Assert.Equal([1601], actual.KilledProcessIds);
        Assert.True(actual.SelectedListenerGone);
        Assert.Equal(1, actual.SiblingSqlResult);
        Assert.True(actual.RetainedData);
        Assert.True(actual.RetainedLogs);
    }

    /// <summary>Checks that every rejected stop performs zero destructive calls.</summary>
    private static void AssertRejected(RejectedStopObservation actual, string reason)
    {
        Assert.NotEqual(0, actual.ExitCode);
        Assert.Equal(reason, actual.Reason);
        Assert.Empty(actual.KilledProcessIds);
    }

    /// <summary>Checks bounded failure and absence of newly owned work after a failed start.</summary>
    private static void AssertFailedStart(FailedStartObservation actual, string reason)
    {
        Assert.NotEqual(0, actual.ExitCode);
        Assert.Equal(reason, actual.Reason);
        Assert.InRange(actual.Attempts, 1, 3);
        Assert.False(actual.ReadyRecordPublished);
        Assert.Empty(actual.ActiveOwnedProcesses);
        Assert.True(actual.RetainedLogs);
        Assert.Equal(1, actual.SiblingSqlResult);
    }

    /// <summary>Independent scripted observations for the pre-implementation mock gate.</summary>
    private sealed class ScriptedRunner
    {
        /// <summary>Two isolated starts that deliberately overlap in lifetime.</summary>
        public (StartObservation First, StartObservation Second) ConcurrentStarts() =>
            (new(0, 52761, 1601, "test-root/a", "127.0.0.1", [1601], 1, false, false, """{"port":52761,"processId":1601}"""),
             new(0, 53101, 1602, "test-root/b", "127.0.0.1", [1602], 1, false, false, """{"port":53101,"processId":1602}"""));

        /// <summary>Simulates two public teardown selectors resolving the same owned process.</summary>
        public StopObservation Stop(int? port, int? processId)
        {
            Assert.True((port == 52761 && processId is null) || (port is null && processId == 1601));
            return new(0, [1601], true, 1, true, true);
        }

        /// <summary>Simulates a known fail-closed outcome without mutating any process.</summary>
        public RejectedStopObservation RejectStop(string reason) => new(1, reason, []);

        /// <summary>Simulates exhausted start attempts and distinct post-failure resource observations.</summary>
        public FailedStartObservation FailedStart(string reason) =>
            new(1, reason, reason == "port-lost" ? 3 : 1, false, [], true, 1);
    }

    /// <summary>A start result paired with independent system observations.</summary>
    private sealed record StartObservation(int ExitCode, int Port, int ProcessId, string Root, string Address,
        int[] ListenerOwners, int SqlResult, bool UsedElevation, bool CreatedService, string Result);

    /// <summary>System observations made after teardown.</summary>
    private sealed record StopObservation(int ExitCode, int[] KilledProcessIds, bool SelectedListenerGone,
        int SiblingSqlResult, bool RetainedData, bool RetainedLogs);

    /// <summary>Fail-closed teardown with independently observed kill calls.</summary>
    private sealed record RejectedStopObservation(int ExitCode, string Reason, int[] KilledProcessIds);

    /// <summary>Bounded startup failure and its post-cleanup observations.</summary>
    private sealed record FailedStartObservation(int ExitCode, string Reason, int Attempts, bool ReadyRecordPublished,
        int[] ActiveOwnedProcesses, bool RetainedLogs, int SiblingSqlResult);
}
