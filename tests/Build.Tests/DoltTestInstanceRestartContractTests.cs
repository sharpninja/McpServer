using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace NukeBuild.Tests;

/// <summary>Mock gate for the private Windows retained-store restart boundary used by B6.</summary>
/// <remarks>2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234. Each negative injects one independently
/// observed release guard or new process phase. Native evidence uses the same assertion contract.</remarks>
public sealed class DoltTestInstanceRestartContractTests
{
    private static readonly string[] ReleaseStages =
    {
        "missing", "ambiguous", "active", "stale", "foreign", "historical", "wrong-pin", "reparse",
        "replaced-store", "child-still-live", "worker-still-live", "job-not-released",
        "listener-still-live", "store-in-use",
    };
    private static readonly string[] StartupStages = { "owned-job", "sql", "confirm", "result-cleanup" };

    /// <summary>Observes each guard, successful publication and the original physical store.</summary>
    [Fact]
    public void ReleasedStoreReopensWithFreshOwnedEpochAndUnchangedHistory()
    {
        var result = Run(new ReleaseProof(), new StartupProof());
        DoltTestInstanceRestartContract.AssertReady(result);
        Assert.Equal(new[] { "lock-registry" }.Concat(ReleaseStages.Select(stage => "guard:" + stage))
            .Concat(new[] { "prepare" }).Concat(StartupStages).Concat(new[] { "publish", "readback" }), result.Events);
    }

    /// <summary>Each independently incorrect release proof gates launch at that exact boundary.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("ambiguous")]
    [InlineData("active")]
    [InlineData("stale")]
    [InlineData("foreign")]
    [InlineData("historical")]
    [InlineData("wrong-pin")]
    [InlineData("reparse")]
    [InlineData("replaced-store")]
    [InlineData("child-still-live")]
    [InlineData("worker-still-live")]
    [InlineData("job-not-released")]
    [InlineData("listener-still-live")]
    [InlineData("store-in-use")]
    public void UnprovenReleaseFailsClosedBeforeLaunch(string guard)
    {
        var proof = new ReleaseProof();
        proof = guard switch
        {
            "missing" => proof with { ReceiptCount = 0 },
            "ambiguous" => proof with { ReceiptCount = 2 },
            "active" => proof with { State = "Ready" },
            "stale" => proof with { State = "Stale" },
            "foreign" => proof with { OwnerMatches = false },
            "historical" => proof with { Latest = false },
            "wrong-pin" => proof with { ImageMatches = false },
            "reparse" => proof with { PhysicalPath = false },
            "replaced-store" => proof with { IdentityMatches = false },
            "child-still-live" => proof with { ChildExited = false },
            "worker-still-live" => proof with { WorkerExited = false },
            "job-not-released" => proof with { JobReleased = false },
            "listener-still-live" => proof with { ListenerClosed = false },
            "store-in-use" => proof with { LeaseAvailable = false },
            _ => throw new ArgumentOutOfRangeException(nameof(guard)),
        };
        var result = Run(proof, new StartupProof());

        DoltTestInstanceRestartContract.AssertRefused(result, guard);
        Assert.Equal(new[] { "lock-registry" }.Concat(ReleaseStages.Take(Array.IndexOf(ReleaseStages, guard) + 1)
            .Select(stage => "guard:" + stage)), result.Events);
    }

    /// <summary>Each independently incorrect runtime phase cleans up only the fresh epoch.</summary>
    [Theory]
    [InlineData("owned-job")]
    [InlineData("sql")]
    [InlineData("confirm")]
    [InlineData("result-cleanup")]
    public void FailedNewEpochAbandonsOnlyItsOwnedProcess(string stage)
    {
        var proof = new StartupProof();
        proof = stage switch
        {
            "owned-job" => proof with { Job = false },
            "sql" => proof with { Sql = false },
            "confirm" => proof with { Confirm = false },
            "result-cleanup" => proof with { DeleteResult = false },
            _ => throw new ArgumentOutOfRangeException(nameof(stage)),
        };
        var result = Run(new ReleaseProof(), proof);

        DoltTestInstanceRestartContract.AssertCompensated(result, stage);
        Assert.Equal(new[] { "lock-registry" }.Concat(ReleaseStages.Select(guard => "guard:" + guard))
            .Concat(new[] { "prepare" }).Concat(StartupStages.Take(Array.IndexOf(StartupStages, stage) + 1))
            .Concat(new[] { "abandon" }), result.Events);
    }

    /// <summary>Uses an independent series of exact observations to distinguish release from terminal timeout.</summary>
    [Theory]
    [InlineData("immediate")]
    [InlineData("delayed")]
    [InlineData("timeout")]
    public void WindowsReleaseUsesTheLastExactObservation(string outcome)
    {
        var target = Run(new ReleaseProof(), new StartupProof()).Previous;
        var live = new DoltReleaseSample(target.RunId, target.ProcessId, target.Birth, target.Port, true, true, true);
        var waiting = live with { ChildLive = false, JobPresent = false };
        var released = waiting with { ListenerPresent = false };
        var evidence = outcome switch
        {
            "immediate" => new[] { released },
            "delayed" => new[] { live, waiting, released },
            "timeout" => new[] { live, waiting, waiting },
            _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
        };

        DoltTestInstanceRestartContract.AssertWindowsRelease(target, evidence, outcome != "timeout");
        Assert.Throws<InvalidOperationException>(() =>
            DoltTestInstanceRestartContract.AssertWindowsRelease(target, evidence, outcome == "timeout"));
    }

    /// <summary>Rejects each missing release observation and changes to the exact observed identity or poll sequence.</summary>
    [Theory]
    [InlineData("child")]
    [InlineData("job")]
    [InlineData("listener")]
    [InlineData("run")]
    [InlineData("port")]
    [InlineData("process")]
    [InlineData("birth")]
    [InlineData("continued")]
    public void WindowsReleaseRejectsCorruptTerminalEvidence(string change)
    {
        var target = Run(new ReleaseProof(), new StartupProof()).Previous;
        var released = new DoltReleaseSample(target.RunId, target.ProcessId, target.Birth, target.Port, false, false, false);
        var faulty = change switch
        {
            "child" => released with { ChildLive = true },
            "job" => released with { JobPresent = true },
            "listener" => released with { ListenerPresent = true },
            "run" => released with { RunId = "sibling" },
            "port" => released with { Port = target.Port + 1 },
            "process" => released with { ProcessId = target.ProcessId + 1 },
            "birth" => released with { Birth = target.Birth + 1 },
            "continued" => released,
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        var evidence = change == "continued" ? new[] { faulty, released } : new[] { faulty };

        Assert.Throws<InvalidOperationException>(() =>
            DoltTestInstanceRestartContract.AssertWindowsRelease(target, evidence, released: true));
    }
    /// <summary>Discriminates successful evidence with a wrong store, prior receipt, new authority or publication.</summary>
    [Theory]
    [InlineData("store")]
    [InlineData("receipt")]
    [InlineData("epoch")]
    [InlineData("port")]
    [InlineData("pid")]
    [InlineData("birth")]
    [InlineData("listener")]
    [InlineData("sql")]
    [InlineData("cleanup")]
    [InlineData("order")]
    public void ReadyAssertionRejectsCorruptEvidence(string mutation)
    {
        var result = Run(new ReleaseProof(), new StartupProof());
        var next = Assert.IsType<DoltRestartEpoch>(result.NewEpoch);
        var invalid = mutation switch
        {
            "store" => result with { NewEpoch = next with { StoreIdentity = "another-directory-id" } },
            "receipt" => result with { PreviousReceiptAfter = "rewritten" },
            "epoch" => result with { NewEpoch = next with { RunId = result.Previous.RunId } },
            "port" => result with { NewEpoch = next with { Port = result.Previous.Port } },
            "pid" => result with { NewEpoch = next with { ProcessId = result.Previous.ProcessId } },
            "birth" => result with { NewEpoch = next with { Birth = result.Previous.Birth } },
            "listener" => result with { ActiveNewListeners = new[] { result.Previous.Port } },
            "sql" => result with { SqlResult = 0 },
            "cleanup" => result with { PrivateResultDeleted = false },
            "order" => result with { Events = result.Events.Reverse().ToArray() },
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.Throws<InvalidOperationException>(() => DoltTestInstanceRestartContract.AssertReady(invalid));
    }

    /// <summary>Discriminates a refusal that touched an endpoint, lost history or never reached its guard.</summary>
    [Theory]
    [InlineData("guard")]
    [InlineData("launch")]
    [InlineData("endpoint")]
    [InlineData("history")]
    [InlineData("sibling")]
    public void RefusalAssertionRejectsCorruptEvidence(string mutation)
    {
        var result = Run(new ReleaseProof(LeaseAvailable: false), new StartupProof());
        var invalid = mutation switch
        {
            "guard" => result with { RefusedGuard = "job-not-released" },
            "launch" => result with { NewEpoch = result.Previous },
            "endpoint" => result with { PublishedPorts = new[] { 42222 } },
            "history" => result with { PreviousReceiptAfter = "rewritten" },
            "sibling" => result with { SiblingSqlResult = 0 },
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.Throws<InvalidOperationException>(() => DoltTestInstanceRestartContract.AssertRefused(invalid, "store-in-use"));
    }

    /// <summary>Discriminates compensation that left resources, changed history or stopped the wrong process.</summary>
    [Theory]
    [InlineData("stage")]
    [InlineData("unrelated-stop")]
    [InlineData("child")]
    [InlineData("listener")]
    [InlineData("diagnostics")]
    [InlineData("history")]
    public void CompensationAssertionRejectsCorruptEvidence(string mutation)
    {
        var result = Run(new ReleaseProof(), new StartupProof(Sql: false));
        var next = Assert.IsType<DoltRestartEpoch>(result.NewEpoch);
        var invalid = mutation switch
        {
            "stage" => result with { FailedStage = "confirm" },
            "unrelated-stop" => result with { StoppedProcesses = new[] { next.ProcessId, result.Previous.ProcessId } },
            "child" => result with { ActiveNewProcesses = new[] { next.ProcessId } },
            "listener" => result with { ActiveNewListeners = new[] { next.Port } },
            "diagnostics" => result with { DiagnosticsRetained = false },
            "history" => result with { PreviousReceiptAfter = "rewritten" },
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        Assert.Throws<InvalidOperationException>(() => DoltTestInstanceRestartContract.AssertCompensated(invalid, "sql"));
    }

    /// <summary>Supplies independently configurable observations and records every boundary actually reached.</summary>
    private static DoltRestartEvidence Run(ReleaseProof release, StartupProof startup)
    {
        var prior = new DoltRestartEpoch("prior", "dir-id", "C:/fixture/data", new string('A', 64),
            1111, 100, 41111, release.State, null);
        var evidence = new DoltRestartEvidence(prior, null, "receipt-sha", "receipt-sha", null, null,
            Array.Empty<string>(), Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), 0, 1, true, false);
        var events = new List<string> { "lock-registry" };
        var gates = new (string Name, bool Accepted)[]
        {
            ("missing", release.ReceiptCount != 0), ("ambiguous", release.ReceiptCount <= 1),
            ("active", release.State != "Ready"), ("stale", release.State == "Stopped"),
            ("foreign", release.OwnerMatches), ("historical", release.Latest), ("wrong-pin", release.ImageMatches),
            ("reparse", release.PhysicalPath), ("replaced-store", release.IdentityMatches), ("child-still-live", release.ChildExited),
            ("worker-still-live", release.WorkerExited), ("job-not-released", release.JobReleased),
            ("listener-still-live", release.ListenerClosed), ("store-in-use", release.LeaseAvailable),
        };
        foreach (var (name, accepted) in gates)
        {
            events.Add("guard:" + name);
            if (!accepted)
                return evidence with { Events = events.ToArray(), RefusedGuard = name };
        }

        events.Add("prepare");
        var next = prior with { RunId = "fresh", ProcessId = 2222, Birth = 200, Port = 42222,
            ReceiptState = "Ready", PredecessorRunId = prior.RunId };
        var phases = new (string Name, bool Succeeded)[]
        {
            ("owned-job", startup.Job), ("sql", startup.Sql), ("confirm", startup.Confirm),
            ("result-cleanup", startup.DeleteResult),
        };
        foreach (var (name, succeeded) in phases)
        {
            events.Add(name);
            if (succeeded)
                continue;

            events.Add("abandon");
            return evidence with { NewEpoch = next with { ReceiptState = "Failed" }, Events = events.ToArray(),
                FailedStage = name, StoppedProcesses = new[] { next.ProcessId } };
        }
        events.AddRange(new[] { "publish", "readback" });
        return evidence with { NewEpoch = next, Events = events.ToArray(), PublishedPorts = new[] { next.Port },
            ActiveNewProcesses = new[] { next.ProcessId }, ActiveNewListeners = new[] { next.Port },
            SqlResult = 1, PrivateResultDeleted = true };
    }

    /// <summary>Distinct mocked registry, process, path, listener and lease observations.</summary>
    private sealed record ReleaseProof(int ReceiptCount = 1, string State = "Stopped", bool OwnerMatches = true,
        bool Latest = true, bool ImageMatches = true, bool PhysicalPath = true, bool IdentityMatches = true,
        bool ChildExited = true, bool WorkerExited = true, bool JobReleased = true,
        bool ListenerClosed = true, bool LeaseAvailable = true);

    /// <summary>Distinct mocked authority, readiness, confirmation and publication-cleanup observations.</summary>
    private sealed record StartupProof(bool Job = true, bool Sql = true, bool Confirm = true, bool DeleteResult = true);
}