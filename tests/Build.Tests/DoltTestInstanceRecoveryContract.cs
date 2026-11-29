using System.Linq;

namespace NukeBuild.Tests;

/// <summary>Assertions shared by mocked and native Dolt fixture recovery observations.</summary>
/// <remarks>2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Covers ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance, and ac-DoltTestInstanceStartupCleansUp.</remarks>
internal static class DoltTestInstanceRecoveryContract
{
    /// <summary>A process incarnation with its associated run and listener port.</summary>
    internal sealed record Instance(string RunId, int Pid, long Birth, int Port);

    /// <summary>Before and after observations for one public Stop request.</summary>
    internal sealed record StopEvidence(int ExitCode, int Results, Instance[] Before, Instance[] After,
        string[] ChangedRuns, int SiblingSqlResult, bool RetainedEvidence);

    /// <summary>Public Start observations when the caller exits without receiving its selector.</summary>
    internal sealed record HandoffEvidence(string ExposedInvocation, string RecoveredInvocation,
        int MatchingPublishedRuns, int DeliveredSelectors, Instance Confirmed, Instance Recovered,
        bool ReadPrivateResult, StopEvidence Stop);

    /// <summary>Observations before and after cleanup of a Linux session whose supervisor has exited.</summary>
    internal sealed record SupervisorEvidence(int ChildPid, int SiblingPid, bool SupervisorExitedFirst,
        int[] Before, int[] After, bool ListenerBefore, bool ListenerAfter, bool Published,
        string JournalState, bool RetainedEvidence, int SiblingSqlResult);

    /// <summary>Verifies recovery through the public invocation correlation followed by ordinary Stop.</summary>
    internal static void AssertHandoff(HandoffEvidence evidence, Instance sibling)
    {
        Assert.Matches("^[0-9a-f]{32}$", evidence.ExposedInvocation);
        Assert.Equal(evidence.ExposedInvocation, evidence.RecoveredInvocation);
        Assert.Equal(1, evidence.MatchingPublishedRuns);
        Assert.Equal(0, evidence.DeliveredSelectors);
        Assert.False(evidence.ReadPrivateResult);
        Assert.Equal(evidence.Confirmed, evidence.Recovered);
        Assert.NotEqual(sibling, evidence.Recovered);
        Assert.Contains(sibling, evidence.Stop.After);
        AssertStop(evidence.Stop, evidence.Recovered, success: true);
    }

    /// <summary>Verifies the selected scope, including zero effects for an unowned selector.</summary>
    internal static void AssertStop(StopEvidence evidence, Instance? selected, bool success)
    {
        if (success)
            Assert.Equal(0, evidence.ExitCode);
        else
            Assert.NotEqual(0, evidence.ExitCode);

        Assert.Equal(success ? 1 : 0, evidence.Results);
        string[] changedRuns = selected is null ? [] : [selected.RunId];
        Assert.Equal(changedRuns, evidence.ChangedRuns);
        if (selected is not null)
            Assert.Contains(selected, evidence.Before);

        Assert.Equal(evidence.Before.Where(instance => instance != selected).OrderBy(instance => instance.Pid),
            evidence.After.OrderBy(instance => instance.Pid));
        Assert.Equal(1, evidence.SiblingSqlResult);
        Assert.True(evidence.RetainedEvidence);
    }

    /// <summary>Verifies the witnessed surviving child, exact session drainage, and preserved sibling.</summary>
    internal static void AssertSupervisorLoss(SupervisorEvidence evidence, bool hadListener)
    {
        Assert.True(evidence.SupervisorExitedFirst);
        Assert.Contains(evidence.ChildPid, evidence.Before);
        Assert.DoesNotContain(evidence.SiblingPid, evidence.Before);
        Assert.Empty(evidence.After);
        Assert.Equal(hadListener, evidence.ListenerBefore);
        Assert.False(evidence.ListenerAfter);
        Assert.False(evidence.Published);
        Assert.Equal("Failed", evidence.JournalState);
        Assert.True(evidence.RetainedEvidence);
        Assert.Equal(1, evidence.SiblingSqlResult);
    }
}
