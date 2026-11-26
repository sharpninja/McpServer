using System;
using System.IO;
using Xunit;
using Xunit.Sdk;
using static NukeBuild.Tests.DoltTestInstanceContract;

namespace NukeBuild.Tests;

/// <summary>Proves that the shared F03 assertions discriminate evidence of public caller interruption.</summary>
/// <remarks>
/// 2026-11-25, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
/// Uses only scripted observations before the future native binding. It starts no processes.
/// </remarks>
public sealed class DoltInterruptedStartContractTests
{
    /// <summary>Accepts the exact caller and isolated fixture that public Stop reconciles after interruption.</summary>
    [Fact]
    public void ActualCallerLossBeforeConfirmationUsesExactPublicRecovery()
    {
        AssertInterruptedStart(ObserveScriptedCase());
    }

    /// <summary>Rejects distinct errors in caller identity, boundary observation, and retained recovery evidence.</summary>
    /// <param name="fault">One independently corrupted observation from the otherwise valid scripted case.</param>
    [Theory]
    [InlineData("missing-caller")]
    [InlineData("wrong-caller-pid")]
    [InlineData("recycled-caller-pid")]
    [InlineData("wrong-caller-owner")]
    [InlineData("wrong-caller-ancestry")]
    [InlineData("recycled-launcher-pid")]
    [InlineData("launcher-is-caller")]
    [InlineData("caller-already-exited-at-sample")]
    [InlineData("caller-exit-unverified")]
    [InlineData("different-caller-exited")]
    [InlineData("missed-checkpoint")]
    [InlineData("sample-is-prepared")]
    [InlineData("already-confirmed")]
    [InlineData("already-published")]
    [InlineData("fixture-not-live")]
    [InlineData("wrong-fixture-birth")]
    [InlineData("wrong-fixture-root")]
    [InlineData("private-recovery")]
    [InlineData("wrong-recovery-root")]
    [InlineData("missing-recovery")]
    [InlineData("wrong-recovery-reason")]
    [InlineData("wrong-recovery-run")]
    [InlineData("wrong-recovery-invocation")]
    [InlineData("wrong-recovery-selector")]
    [InlineData("cleanup-unverified")]
    [InlineData("wrong-listener-port")]
    [InlineData("owned-process-remains")]
    [InlineData("listener-remains")]
    [InlineData("selector-emitted")]
    [InlineData("sibling-unavailable")]
    public void RejectsInvalidInterruptionEvidence(string fault)
    {
        var observed = ObserveScriptedCase();
        var checkpoint = observed.Checkpoint!;
        var live = observed.Live!;
        var recovery = observed.Recovery!;
        var sameLauncherPid = observed.Launcher with { Birth = 411 };
        var corrupted = fault switch
        {
            "missing-caller" => observed with { Live = null },
            "wrong-caller-pid" => observed with { Live = live with { Caller = live.Caller with { ProcessId = 812 } } },
            "recycled-caller-pid" => observed with { Live = live with { Caller = live.Caller with { Birth = 543 } } },
            "wrong-caller-owner" => observed with { Live = live with { Caller = live.Caller with { Owner = "uid:1001" } } },
            "wrong-caller-ancestry" => observed with { Live = live with { CallerAncestors = [new(701, 431, "uid:1000")] } },
            "recycled-launcher-pid" => observed with { Live = live with { CallerAncestors = [sameLauncherPid] } },
            "launcher-is-caller" => observed with
            {
                Checkpoint = checkpoint with { Caller = observed.Launcher },
                Live = live with { Caller = observed.Launcher },
                ExitedCaller = observed.Launcher,
            },
            "caller-already-exited-at-sample" => observed with { Live = live with { CallerAlive = false } },
            "caller-exit-unverified" => observed with { ExitedCaller = null },
            "different-caller-exited" => observed with { ExitedCaller = live.Caller with { ProcessId = 812 } },
            "missed-checkpoint" => observed with { Checkpoint = null },
            "sample-is-prepared" => observed with { Checkpoint = checkpoint with { State = "Prepared" } },
            "already-confirmed" => observed with { Checkpoint = checkpoint with { State = "Ready" } },
            "already-published" => observed with { Checkpoint = checkpoint with { Published = true } },
            "fixture-not-live" => observed with { Live = live with { ListenerOwners = [] } },
            "wrong-fixture-birth" => observed with { Live = live with { DoltBirth = 652 } },
            "wrong-fixture-root" => observed with { Live = live with { RunRoot = live.RunRoot + "-foreign" } },
            "private-recovery" => observed with { Recovery = recovery with { Target = "Abandon" } },
            "wrong-recovery-root" => observed with { Recovery = recovery with { FixtureRoot = observed.FixtureRoot + "-foreign" } },
            "missing-recovery" => observed with { Recovery = null },
            "wrong-recovery-reason" => observed with { Recovery = recovery with { Reason = "invalid-result" } },
            "wrong-recovery-run" => observed with { Recovery = recovery with { RunId = "cccccccccccccccccccccccccccccccc" } },
            "wrong-recovery-invocation" => observed with { Recovery = recovery with { InvocationId = "cccccccccccccccccccccccccccccccc" } },
            "wrong-recovery-selector" => observed with { Recovery = recovery with { SelectedProcessId = 932 } },
            "cleanup-unverified" => observed with { Recovery = recovery with { CheckedOwnedProcessIds = [931] } },
            "wrong-listener-port" => observed with { Recovery = recovery with { CheckedListenerPort = 35822 } },
            "owned-process-remains" => observed with { Startup = observed.Startup with { ActiveOwnedProcesses = [901] } },
            "listener-remains" => observed with { Recovery = recovery with { RemainingListeners = 1 } },
            "selector-emitted" => observed with { Startup = observed.Startup with { ResultCount = 1 } },
            "sibling-unavailable" => observed with { Startup = observed.Startup with { SiblingSqlResult = 0 } },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.ThrowsAny<XunitException>(() => AssertInterruptedStart(corrupted));
    }

    /// <summary>Supplies independent scripted observations of one launcher, caller, run, and recovery.</summary>
    /// <returns>The known-good public interruption and recovery observations used by each control.</returns>
    private static InterruptedStartObservation ObserveScriptedCase()
    {
        const string runId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string invocation = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var fixture = Path.GetFullPath("task001-scripted-caller-interruption");
        var run = Path.Combine(fixture, "TestResults", "dolt-test-instances", runId);
        return new InterruptedStartObservation(
            fixture, new(700, 410, "uid:1000"),
            new(runId, invocation, run, "Starting", false, new(811, 542, "uid:1000"), 931, 651, 35821),
            new(new(811, 542, "uid:1000"), [new(710, 421, "uid:1000"), new(700, 410, "uid:1000")], true,
                run, 931, 651, 901, 35821, [931]),
            new(811, 542, "uid:1000"),
            new("StopDoltTestInstance", fixture, runId, invocation, 931, 1, 0, "Failed", "interrupted-start", false, [901, 931], 35821, 0),
            new(137, "interrupted-start", 1, false, [], true, 1, true, true, 0, TimeSpan.FromSeconds(4), true));
    }
}
