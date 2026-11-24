using System;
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
}
