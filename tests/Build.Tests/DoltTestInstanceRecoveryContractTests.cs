using System;
using Xunit;
using Xunit.Sdk;
using static NukeBuild.Tests.DoltTestInstanceRecoveryContract;

namespace NukeBuild.Tests;

/// <summary>Discriminates Dolt lifecycle evidence using independently scripted observations.</summary>
/// <remarks>2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Covers ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance, and ac-DoltTestInstanceStartupCleansUp.</remarks>
public sealed class DoltTestInstanceRecoveryContractTests
{
    private static readonly Instance Owned = new("selected", 3101, 4101, 52101);
    private static readonly Instance Sibling = new("sibling", 3102, 4102, 52102);
    private static readonly Instance Interrupted = new("interrupted", 3103, 4103, 52103);

    /// <summary>Valid, unowned and interrupted selectors preserve every other run in the same worktree.</summary>
    [Theory]
    [InlineData("unowned")]
    [InlineData("valid-ready")]
    [InlineData("exact-interrupted")]
    [InlineData("reused-live-pid")]
    public void StopScopesEffectsToOneVerifiedRun(string scenario)
    {
        var reused = Owned with { Birth = 9988 };
        (Instance? Selected, StopEvidence Observed) evidence = scenario switch
        {
            "valid-ready" => (Owned, new(0, 1, [Owned, Interrupted, Sibling], [Interrupted, Sibling],
                [Owned.RunId], 1, true)),
            "exact-interrupted" => (Interrupted, new(1, 0, [Interrupted, Sibling], [Sibling],
                [Interrupted.RunId], 1, true)),
            "reused-live-pid" => (null, new(1, 0, [reused, Interrupted, Sibling], [reused, Interrupted, Sibling],
                [], 1, true)),
            "unowned" => (null, new(1, 0, [Interrupted, Sibling], [Interrupted, Sibling], [], 1, true)),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        var (selected, observed) = evidence;
        var success = scenario == "valid-ready";
        AssertStop(observed, selected, success);
        Assert.ThrowsAny<XunitException>(() =>
            AssertStop(observed with { ChangedRuns = [.. observed.ChangedRuns, "unrelated"] }, selected, success));
        Assert.ThrowsAny<XunitException>(() => AssertStop(observed with { After = [] }, selected, success));
        Assert.ThrowsAny<XunitException>(() => AssertStop(observed with { RetainedEvidence = false }, selected, success));
    }

    /// <summary>Both interruption windows permit recovery using only the public invocation correlation.</summary>
    [Theory]
    [InlineData("after-confirm-before-delete", "b1c387a9886149b596f8d283f862acb2")]
    [InlineData("after-delete-before-flush", "00112233445566778899aabbccddeeff")]
    public void UndeliveredPublicStartRecoversExactRun(string checkpoint, string invocation)
    {
        Assert.Contains(checkpoint, new[] { "after-confirm-before-delete", "after-delete-before-flush" });
        var stop = new StopEvidence(0, 1, [Owned, Sibling], [Sibling], [Owned.RunId], 1, true);
        var observed = new HandoffEvidence(invocation, invocation, 1, 0, Owned, Owned, false, stop);
        AssertHandoff(observed, Sibling);
        Assert.ThrowsAny<XunitException>(() => AssertHandoff(observed with { MatchingPublishedRuns = 2 }, Sibling));
        Assert.ThrowsAny<XunitException>(() => AssertHandoff(observed with { RecoveredInvocation = "wrong" }, Sibling));
        Assert.ThrowsAny<XunitException>(() => AssertHandoff(observed with { Recovered = Sibling }, Sibling));
        Assert.ThrowsAny<XunitException>(() => AssertHandoff(observed with { ReadPrivateResult = true }, Sibling));
        Assert.ThrowsAny<XunitException>(() => AssertHandoff(observed with { Stop = stop with { After = [] } }, Sibling));
    }

    /// <summary>Each supervisor-loss checkpoint leaves an independently observed child before cleanup.</summary>
    [Theory]
    [InlineData("spawn-before-report", false)]
    [InlineData("sql-ready-before-confirm", true)]
    [InlineData("retry-after-controller-exit", true)]
    public void LinuxSupervisorLossDrainsExactAuthority(string checkpoint, bool hadListener)
    {
        Assert.Contains(checkpoint, new[] { "spawn-before-report", "sql-ready-before-confirm", "retry-after-controller-exit" });
        int[] members = checkpoint == "retry-after-controller-exit" ? [Owned.Pid, 3104] : [Owned.Pid];
        var observed = new SupervisorEvidence(Owned.Pid, Sibling.Pid, true, members, [], hadListener, false,
            false, "Failed", true, 1);
        AssertSupervisorLoss(observed, hadListener);
        Assert.ThrowsAny<XunitException>(() =>
            AssertSupervisorLoss(observed with { SupervisorExitedFirst = false }, hadListener));
        Assert.ThrowsAny<XunitException>(() =>
            AssertSupervisorLoss(observed with { After = [Owned.Pid] }, hadListener));
        Assert.ThrowsAny<XunitException>(() =>
            AssertSupervisorLoss(observed with { Before = [Owned.Pid, Sibling.Pid] }, hadListener));
        Assert.ThrowsAny<XunitException>(() =>
            AssertSupervisorLoss(observed with { ListenerAfter = true }, hadListener));
        Assert.ThrowsAny<XunitException>(() =>
            AssertSupervisorLoss(observed with { SiblingSqlResult = 0 }, hadListener));
    }
}
