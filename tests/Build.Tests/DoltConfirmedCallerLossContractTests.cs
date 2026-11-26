using System;
using System.IO;
using Xunit;
using static NukeBuild.Tests.DoltConfirmedCallerLossContract;
using static NukeBuild.Tests.DoltTestInstanceContract;

namespace NukeBuild.Tests;

/// <summary>Validates one known-selector recovery from an already-confirmed private caller against scripted facts.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.</remarks>
public sealed class DoltConfirmedCallerLossContractTests
{
    /// <summary>Accepts an exact retained Ready run followed by a clean, authenticated public Stop.</summary>
    [Fact]
    public void StopsAnExactlyConfirmedRunAfterItsRegisteredCallerExits()
    {
        var (scope, actual) = Scripted();
        AssertConfirmedCallerLoss(scope, actual);
    }

    /// <summary>Rejects changes to the phase, known selector, caller process identity and isolated teardown.</summary>
    [Theory]
    [InlineData("missing-prepared")]
    [InlineData("confirm-before-caller-proof")]
    [InlineData("caller-was-gone-at-confirm")]
    [InlineData("missed-caller-exit")]
    [InlineData("wrong-caller-birth")]
    [InlineData("caller-output-published")]
    [InlineData("ready-not-retained")]
    [InlineData("ready-identity-changed")]
    [InlineData("fixture-already-gone")]
    [InlineData("foreign-live-listener")]
    [InlineData("wrong-live-owner")]
    [InlineData("wrong-stop-target")]
    [InlineData("wrong-stop-worktree")]
    [InlineData("wrong-stop-port")]
    [InlineData("second-stop-selector")]
    [InlineData("repeated-stop")]
    [InlineData("wrong-stop-result")]
    [InlineData("no-stopped-receipt")]
    [InlineData("selected-owned-child-left")]
    [InlineData("omitted-supervisor")]
    [InlineData("recycled-supervisor")]
    [InlineData("stopped-sibling")]
    [InlineData("sibling-sql-lost")]
    public void RejectsIncorrectKnownSelectorRecovery(string fault)
    {
        var (scope, actual) = Scripted();
        var stop = actual.Stop!;
        var wrong = fault switch
        {
            "missing-prepared" => actual with { Prepared = null },
            "confirm-before-caller-proof" => actual with { BeforeExit = actual.Prepared },
            "caller-was-gone-at-confirm" => actual with { CallerWasAliveAtConfirmation = false },
            "missed-caller-exit" => actual with { CallerAfter = actual.CallerAfter! with { Exited = false } },
            "wrong-caller-birth" => actual with { CallerAfter = actual.CallerAfter! with { Identity = scope.Caller with { Birth = 999L } } },
            "caller-output-published" => actual with { CallerAfter = actual.CallerAfter! with { PublishedSelectors = stop.Results } },
            "ready-not-retained" => actual with { AfterExit = actual.AfterExit! with { State = "Failed", Failure = "interrupted-start" } },
            "ready-identity-changed" => actual with { AfterExit = actual.AfterExit! with { ProcessBirth = 999L } },
            "fixture-already-gone" => actual with { LiveAfterExit = null },
            "foreign-live-listener" => actual with { LiveAfterExit = actual.LiveAfterExit! with { ListenerOwners = [900] } },
            "wrong-live-owner" => actual with { LiveAfterExit = actual.LiveAfterExit! with { Owner = "foreign-owner" } },
            "wrong-stop-target" => actual with { Stop = stop with { Target = "Abandon" } },
            "wrong-stop-worktree" => actual with { Stop = stop with { FixtureRoot = Path.GetFullPath("other-worktree") } },
            "wrong-stop-port" => actual with { Stop = stop with { PortSelector = 21555 } },
            "second-stop-selector" => actual with { Stop = stop with { ProcessIdSelector = 220 } },
            "repeated-stop" => actual with { Stop = stop with { Calls = 2 } },
            "wrong-stop-result" => actual with { Stop = stop with { Results = ["{\"port\":20555,\"processId\":900}"] } },
            "no-stopped-receipt" => actual with { Stop = stop with { Terminal = actual.AfterExit } },
            "selected-owned-child-left" => actual with { Stop = stop with { Teardown = stop.Teardown with { AliveOwnedAfter = [221] } } },
            "omitted-supervisor" => actual with { Stop = stop with { Teardown = stop.Teardown with { OwnedBefore = [220], ExitedProcessIds = [220] } } },
            "recycled-supervisor" => actual with { LiveAfterExit = actual.LiveAfterExit! with { SupervisorBirth = 1999 } },
            "stopped-sibling" => actual with { Stop = stop with { Teardown = stop.Teardown with { OwnedBefore = [220, 221, 900], ExitedProcessIds = [220, 221, 900] } } },
            "sibling-sql-lost" => actual with { SiblingAfter = actual.SiblingAfter with { SqlResult = 0 } },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertConfirmedCallerLoss(scope, wrong));
    }

    /// <summary>Supplies fixed journal, live process, held caller identity and CLI responses from the approved contract.</summary>
    private static (Scope, Observation) Scripted()
    {
        var caller = new InterruptedCallerIdentity(101, 601, "fixture-owner");
        var scope = new Scope(Path.GetFullPath("selected-worktree"), "3bd79020e70f4dd68ba28284656b2df3", caller, 73);
        const string runId = "de61ba3d4d2346aa8c30ea3c7b73f1c8";
        var root = Path.Combine(scope.FixtureRoot, "TestResults", "dolt-test-instances", runId);
        var prepared = new Journal(runId, scope.InvocationId, root, "Prepared", false, caller, 220, 750, 20555, null);
        var ready = prepared with { State = "Ready", Published = true };
        var terminal = ready with { State = "Stopped" };
        var selected = new LiveFixture(root, 220, 750, "fixture-owner", "127.0.0.1", 20555, [220], 1, 221, 751, [220, 221]);
        var siblingRoot = Path.GetFullPath(Path.Combine("sibling-worktree", "TestResults", "dolt-test-instances", "other-run"));
        var sibling = new LiveFixture(siblingRoot, 900, 991, "fixture-owner", "127.0.0.1", 21555, [900], 1, 901, 992, [900, 901]);
        var teardown = new StopObservation(0, 220, [220, 221], [221, 220], [], true, 1, true, true);
        var stop = new Recovery("StopDoltTestInstance", scope.FixtureRoot, 20555, null, 1,
            ["{\"port\":20555,\"processId\":220}"], terminal, teardown);
        return (scope, new Observation(prepared, ready, true, new CallerExit(caller, true, 73, []),
            ready, selected, selected, stop, sibling, sibling));
    }
}