using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;
using static NukeBuild.Tests.DoltOwnershipJournalContract;

namespace NukeBuild.Tests;

/// <summary>Proves the journal assertions discriminate capped atomic replacement using scripted observations.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.</remarks>
public sealed class DoltOwnershipJournalReplaceContractTests
{
    private const string RunId = "0e17a8b2d38e40faa3a3eace312c4b2f";
    private static readonly string Root = Path.Combine("scripted", "run");
    private static readonly JsonSerializerOptions WorkerJson = new(JsonSerializerDefaults.Web);
    private static readonly string Old = ToBytes("{ \"state\": \"Starting\", \"runId\": \"" + RunId + "\" }");
    private static readonly string New = ToBytes("{ \"state\": \"Prepared\", \"runId\": \"" + RunId + "\" }");

    /// <summary>Accepts exact first-attempt, recoverable, exhausted, portable and permanent observations.</summary>
    [Theory]
    [InlineData("windows-first-attempt")]
    [InlineData("windows-held-reader-releases")]
    [InlineData("windows-held-reader-exhausts")]
    [InlineData("linux-first-attempt")]
    [InlineData("linux-access-denied")]
    [InlineData("windows-permanent-stage-error")]
    public void AcceptsScriptedReplacement(string scenario)
    {
        var (expected, scripted) = Scripted(scenario);
        AssertReplacement(expected, scripted);
    }

    /// <summary>Checks the same replacement scenarios for the worker journal's launched identity.</summary>
    /// <remarks>2026-11-27, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.</remarks>
    [Theory]
    [InlineData("windows-first-attempt")]
    [InlineData("windows-held-reader-releases")]
    [InlineData("windows-held-reader-exhausts")]
    [InlineData("linux-first-attempt")]
    [InlineData("linux-access-denied")]
    [InlineData("windows-permanent-stage-error")]
    public void AcceptsScriptedWorkerReplacement(string scenario)
    {
        var (expected, scripted) = Scripted(scenario, worker: SyntheticWorker);
        AssertReplacement(expected, scripted);
    }

    /// <summary>Rejects worker replacements that weaken identity, bounded retry, or draft publication.</summary>
    [Theory]
    [InlineData("wrong-worker-path")]
    [InlineData("wrong-child-birth")]
    [InlineData("wrong-store")]
    [InlineData("duplicate-retry")]
    [InlineData("published-while-held")]
    [InlineData("lost-draft")]
    [InlineData("changed-error")]
    public void RejectsInvalidWorkerReplacement(string fault)
    {
        var (expected, observed) = Scripted("windows-held-reader-exhausts", worker: SyntheticWorker);
        var first = observed.Retries[0];
        var corrupted = fault switch
        {
            "wrong-worker-path" => observed with { Before = observed.Before with { JournalPath = Path.Combine(Root, "ownership.json") } },
            "wrong-child-birth" => WithFirst(observed, first with { BeforeRetry = first.BeforeRetry with
                { DraftBytes = WorkerBytes(SyntheticWorker with { ProcessBirth = SyntheticWorker.ProcessBirth + 1 }) } }),
            "wrong-store" => WithFirst(observed, first with { BeforeRetry = first.BeforeRetry with
                { DraftBytes = WorkerBytes(SyntheticWorker with { StoreIdentity = "other-store" }) } }),
            "duplicate-retry" => observed with { Retries = [.. observed.Retries, first] },
            "published-while-held" => observed with { After = observed.After with { JournalBytes = first.BeforeRetry.DraftBytes } },
            "lost-draft" => observed with { After = observed.After with { DraftBytes = null } },
            "changed-error" => observed with { OriginalErrorRetained = false },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertReplacement(expected, corrupted));
    }

    /// <summary>Rejects incorrect ownership, staged bytes, retry bounds, published output or original error.</summary>
    [Theory]
    [InlineData("wrong-platform")]
    [InlineData("wrong-journal")]
    [InlineData("draft-outside-run")]
    [InlineData("stale-draft-at-start")]
    [InlineData("missing-old-journal-at-retry")]
    [InlineData("changed-old-journal-at-retry")]
    [InlineData("wrong-run-in-draft")]
    [InlineData("changed-staged-bytes")]
    [InlineData("excess-retries")]
    [InlineData("wrong-backoff")]
    [InlineData("retry-on-linux")]
    [InlineData("retry-permanent-stage-error")]
    [InlineData("early-success")]
    [InlineData("output-on-failure")]
    [InlineData("wrong-error-code")]
    [InlineData("lost-original-error")]
    [InlineData("lost-last-committed-bytes")]
    [InlineData("lost-exhausted-draft")]
    [InlineData("published-different-bytes")]
    [InlineData("leftover-draft-on-success")]
    public void RejectsInvalidReplacementObservation(string fault)
    {
        var (expected, scripted) = Scripted(fault switch
        {
            "retry-on-linux" => "linux-access-denied",
            "retry-permanent-stage-error" => "windows-permanent-stage-error",
            "published-different-bytes" or "leftover-draft-on-success" => "windows-held-reader-releases",
            _ => "windows-held-reader-exhausts"
        });
        var retry = new Retry(20, State(Old, New));
        var first = scripted.Retries.FirstOrDefault();
        var corrupted = fault switch
        {
            "wrong-platform" => scripted with { Windows = false },
            "wrong-journal" => scripted with { Before = scripted.Before with { JournalPath = "unowned.json" } },
            "draft-outside-run" => scripted with { After = scripted.After with { DraftPath = "unowned.next" } },
            "stale-draft-at-start" => scripted with { Before = scripted.Before with { DraftBytes = New } },
            "missing-old-journal-at-retry" => WithFirst(scripted, first! with { BeforeRetry = State(null, New) }),
            "changed-old-journal-at-retry" => WithFirst(scripted, first! with { BeforeRetry = State(New, New) }),
            "wrong-run-in-draft" => WithFirst(scripted, first! with { BeforeRetry = State(Old, ToBytes("{\"state\":\"Prepared\",\"runId\":\"other\"}")) }),
            "changed-staged-bytes" => WithFirst(scripted, first! with { BeforeRetry = State(Old, ToBytes("{\"state\":\"Prepared\",\"runId\":\"" + RunId + "\"}")) }),
            "excess-retries" => scripted with { Retries = [.. scripted.Retries, retry] },
            "wrong-backoff" => WithFirst(scripted, first! with { Milliseconds = 100 }),
            "retry-on-linux" or "retry-permanent-stage-error" => scripted with { Retries = [retry] },
            "early-success" => scripted with { Committed = true },
            "output-on-failure" => scripted with { OutputCount = 1 },
            "wrong-error-code" => scripted with { ErrorHResult = DirectoryMissing },
            "lost-original-error" => scripted with { OriginalErrorRetained = false },
            "lost-last-committed-bytes" => scripted with { After = State(null, New) },
            "lost-exhausted-draft" => scripted with { After = State(Old, null) },
            "published-different-bytes" => scripted with { After = State(ToBytes("{\"state\":\"Prepared\",\"runId\":\"" + RunId + "\"}"), null) },
            "leftover-draft-on-success" => scripted with { After = State(New, New) },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertReplacement(expected, corrupted));
    }

    /// <summary>Replaces one scripted retry while preserving the observations from subsequent attempts.</summary>
    private static Observation WithFirst(Observation source, Retry replacement) =>
        source with { Retries = [replacement, .. source.Retries.Skip(1)] };

    /// <summary>Provides authored expected outcomes and independently scripted observations.</summary>
    private static (Expectation Expected, Observation Scripted) Scripted(string scenario, WorkerAuthority? worker = null)
    {
        var original = worker is null ? Old : WorkerBytes(worker with { ProcessId = 0, ProcessBirth = 0 });
        var replacement = worker is null ? New : WorkerBytes(worker);
        var initial = State(original, null, worker);
        var held = State(original, replacement, worker);
        var finished = State(replacement, null, worker);
        (Expectation Expected, Observation Scripted) result = scenario switch
        {
            "windows-first-attempt" => (new(true, true, Root, RunId, original, []), new(true, initial, [], finished, true, 0, null, true)),
            "windows-held-reader-releases" => (new(true, true, Root, RunId, original, [20]), new(true, initial, [new(20, held)], finished, true, 0, null, true)),
            "windows-held-reader-exhausts" => (new(true, false, Root, RunId, original, [20, 40, 80], AccessDenied),
                new(true, initial, [new(20, held), new(40, held), new(80, held)], held, false, 0, AccessDenied, true)),
            "linux-first-attempt" => (new(false, true, Root, RunId, original, []), new(false, initial, [], finished, true, 0, null, true)),
            "linux-access-denied" => (new(false, false, Root, RunId, original, [], AccessDenied, true),
                new(false, initial, [], held, false, 0, AccessDenied, true)),
            "windows-permanent-stage-error" => (new(true, false, Root, RunId, original, [], DirectoryMissing),
                new(true, initial, [], initial, false, 0, DirectoryMissing, true)),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        return (result.Expected with { Worker = worker }, result.Scripted);
    }

    /// <summary>Fills the exact supported path pair and a scripted byte snapshot.</summary>
    private static Snapshot State(string? journal, string? draft, WorkerAuthority? worker = null) =>
        new(Path.Combine(Root, worker is null ? "ownership.json" : "worker.json"),
            Path.Combine(Root, worker is null ? "ownership.next" : "worker.json.next"), journal, draft);

    /// <summary>Serializes independent mock worker values rather than deriving them from the real writer.</summary>
    private static string WorkerBytes(WorkerAuthority worker) =>
        ToBytes(JsonSerializer.Serialize(worker, WorkerJson));

    /// <summary>Encodes independently supplied fixture bytes for exact comparisons.</summary>
    private static string ToBytes(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
}