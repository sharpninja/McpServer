using System;
using System.Linq;
using System.Text.Json;

namespace NukeBuild.Tests;

/// <summary>Evidence for one physical store and a separately identified stock Dolt process epoch.</summary>
public sealed record DoltRestartEpoch(
    string RunId, string StoreIdentity, string StoreRoot, string ImageSha256, int ProcessId,
    long Birth, int Port, string ReceiptState, string? PredecessorRunId);

/// <summary>Independent observations of one restart, including history, process and endpoint state.</summary>
public sealed record DoltRestartEvidence(
    DoltRestartEpoch Previous, DoltRestartEpoch? NewEpoch, string PreviousReceiptBefore,
    string PreviousReceiptAfter, string? RefusedGuard, string? FailedStage, string[] Events,
    int[] PublishedPorts, int[] StoppedProcesses, int[] ActiveNewProcesses, int[] ActiveNewListeners,
    int SqlResult, int SiblingSqlResult, bool DiagnosticsRetained, bool PrivateResultDeleted);

/// <summary>One read of the exact selected Windows job, child incarnation and loopback port.</summary>
/// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.</remarks>
public sealed record DoltReleaseSample(
    string RunId, int ProcessId, long Birth, int Port, bool ChildLive, bool JobPresent, bool ListenerPresent);
/// <summary>Shared checks for the mock and safe native B6 restart adapters.</summary>
/// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance,
/// ac-StopOwnedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp. The B6
/// Phase0CandidateRetentionContract requires checkpoints on the retained repository.</remarks>
public static class DoltTestInstanceRestartContract
{
    private static readonly JsonSerializerOptions Input = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Checks exact history, retained store, authority and result publication.</summary>
    public static void AssertReady(DoltRestartEvidence evidence)
    {
        var next = AssertDistinctEpoch(evidence);
        Require(evidence.RefusedGuard is null && evidence.FailedStage is null, "Startup reports success and failure.");
        Require(next.ReceiptState == "Ready", "The new receipt is not Ready.");
        Require(evidence.PublishedPorts.SequenceEqual(new[] { next.Port }), "Published endpoint differs from the new epoch.");
        Require(evidence.ActiveNewProcesses.SequenceEqual(new[] { next.ProcessId }), "New process was not observed.");
        Require(evidence.ActiveNewListeners.SequenceEqual(new[] { next.Port }), "Exact new listener was not observed.");
        Require(evidence.SqlResult == 1, "Independent SQL did not verify the new endpoint.");
        Require(evidence.PrivateResultDeleted, "Private result remains at publication.");
        Require(evidence.StoppedProcesses.Length == 0, "Successful restart stopped a process.");
        Require(evidence.Events.TakeLast(7).SequenceEqual(new[]
        {
            "prepare", "owned-job", "sql", "confirm", "result-cleanup", "publish", "readback",
        }), "Successful restart stages are absent or out of order.");
    }

    /// <summary>Checks that a named invalid entry proof refused before any launch or publication.</summary>
    public static void AssertRefused(DoltRestartEvidence evidence, string guard)
    {
        AssertHistory(evidence);
        Require(evidence.RefusedGuard == guard && evidence.FailedStage is null, "The named refusal was not reached.");
        Require(evidence.Events.LastOrDefault() == "guard:" + guard, "The refusal did not stop at the named guard.");
        Require(evidence.NewEpoch is null && evidence.StoppedProcesses.Length == 0, "Refusal created or stopped a process.");
        AssertNoNewEndpoint(evidence);
    }

    /// <summary>Checks that a named failed phase compensated the new process and preserved the original store.</summary>
    public static void AssertCompensated(DoltRestartEvidence evidence, string stage)
    {
        var next = AssertDistinctEpoch(evidence);
        Require(evidence.FailedStage == stage && evidence.RefusedGuard is null, "The named failure was not reached.");
        Require(evidence.Events.TakeLast(2).SequenceEqual(new[] { stage, "abandon" }), "Exact failed stage or abandonment was not observed.");
        Require(next.ReceiptState == "Failed", "The new receipt is not terminal Failed.");
        Require(evidence.StoppedProcesses.SequenceEqual(new[] { next.ProcessId }), "Cleanup changed an unrelated process.");
        Require(evidence.DiagnosticsRetained, "The new failure diagnostics were lost.");
        AssertNoNewEndpoint(evidence);
    }

    /// <summary>Requires exact, ordered release observations and one final terminal decision.</summary>
    public static void AssertWindowsRelease(DoltRestartEpoch target, DoltReleaseSample[] observations, bool released)
    {
        Require(observations.Length > 0, "Windows release was not sampled.");
        for (var index = 0; index < observations.Length; index++)
        {
            var sample = observations[index];
            Require(sample.RunId == target.RunId && sample.ProcessId == target.ProcessId &&
                sample.Birth == target.Birth && sample.Port == target.Port, "Release sampled a different fixture.");
            var ready = !sample.ChildLive && !sample.JobPresent && !sample.ListenerPresent;
            Require(ready == (released && index == observations.Length - 1),
                "Observed release, continued polling or timeout disagrees with the terminal outcome.");
        }
    }

    /// <summary>Applies the Windows release checks to native observations emitted by the actual stop path.</summary>
    public static void AssertWindowsReleaseJson(string epochJson, string samplesJson, bool released) =>
        AssertWindowsRelease(
            JsonSerializer.Deserialize<DoltRestartEpoch>(epochJson, Input) ?? throw new InvalidOperationException("Release target is empty."),
            JsonSerializer.Deserialize<DoltReleaseSample[]>(samplesJson, Input) ?? throw new InvalidOperationException("Release observations are empty."),
            released);
    /// <summary>Applies the same ready checks to an independently collected JSON receipt.</summary>
    public static void AssertReadyJson(string json) => AssertReady(ReadEvidence(json));

    /// <summary>Applies the same refusal checks to an independently collected JSON receipt.</summary>
    public static void AssertRefusedJson(string json, string guard) => AssertRefused(ReadEvidence(json), guard);

    /// <summary>Applies the same compensation checks to an independently collected JSON receipt.</summary>
    public static void AssertCompensatedJson(string json, string stage) => AssertCompensated(ReadEvidence(json), stage);

    /// <summary>Deserializes the transport-neutral evidence shape.</summary>
    private static DoltRestartEvidence ReadEvidence(string json) =>
        JsonSerializer.Deserialize<DoltRestartEvidence>(json, Input) ?? throw new InvalidOperationException("Restart evidence is empty.");

    /// <summary>Checks same physical store and separate, observable runtime identities.</summary>
    private static DoltRestartEpoch AssertDistinctEpoch(DoltRestartEvidence evidence)
    {
        AssertHistory(evidence);
        var prior = evidence.Previous;
        var next = evidence.NewEpoch ?? throw new InvalidOperationException("The new epoch is missing.");
        Require(prior.ReceiptState == "Stopped", "The previous process is not recorded as Stopped.");
        Require(next.RunId != prior.RunId && next.PredecessorRunId == prior.RunId, "The epoch lineage differs.");
        Require(next.StoreIdentity == prior.StoreIdentity && next.StoreRoot == prior.StoreRoot, "The physical store changed.");
        Require(next.ImageSha256 == prior.ImageSha256 && next.ImageSha256.Length == 64, "The pinned image changed.");
        Require(next.ProcessId > 0 && next.ProcessId != prior.ProcessId, "The new process ID is not distinct.");
        Require(next.Birth > 0 && next.Birth != prior.Birth, "The new process birth is not distinct.");
        Require(next.Port is >= 1024 and <= 65535 && next.Port != prior.Port, "The new loopback port is not distinct.");
        return next;
    }

    /// <summary>Checks the independently sampled prior receipt and a healthy sibling in every outcome.</summary>
    private static void AssertHistory(DoltRestartEvidence evidence)
    {
        Require(!string.IsNullOrEmpty(evidence.PreviousReceiptBefore)
            && evidence.PreviousReceiptAfter == evidence.PreviousReceiptBefore, "The prior receipt changed.");
        Require(evidence.SiblingSqlResult == 1, "The independent sibling did not remain queryable.");
    }

    /// <summary>Checks that a terminal negative outcome published nothing and left no new resources.</summary>
    private static void AssertNoNewEndpoint(DoltRestartEvidence evidence) =>
        Require(evidence.PublishedPorts.Length == 0 && evidence.ActiveNewProcesses.Length == 0
            && evidence.ActiveNewListeners.Length == 0, "A failed restart left a public or live endpoint.");

    /// <summary>Fails with the mismatched evidence instead of allowing an adjacent proof to satisfy the check.</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}