using System.Security.Cryptography;
using System.Text;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Proves the compound Q1 contract discriminates exact recovery and its wrong observations.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains,
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. Runs before binding new native Q1 behavior.</remarks>
public sealed class Phase0Task006RecoveryQ1MockGateTests
{
    /// <summary>Runs the unchanged intact and omission cases using independent scripted store data.</summary>
    /// <param name="omission">The fixture disposition.</param>
    [Theory]
    [InlineData("none")]
    [InlineData("missing-memory")]
    [InlineData("missing-branch")]
    public void CorrectCompoundEvidencePasses(string omission) =>
        Phase0Task006RecoveryQ1Contract.AssertRecovery(omission, Script(omission));

    /// <summary>Enumerates one independently corrupted compound observation per existing case.</summary>
    public static TheoryData<string, string> Corruptions()
    {
        var cases = new TheoryData<string, string>();
        foreach (var omission in new[] { "none", "missing-memory", "missing-branch" })
        {
            foreach (var error in new[]
            {
                "project", "q1", "archive-scope", "provider", "write-open", "derived",
                "verification", "outcome", "error", "dispatch", "new-commit", "store-missing",
                "store-alias", "store-changed", "backup-changed", "typed-restore", "identity-scope",
                "source-byte", "source-omitted", "receipt-under-count", "receipt-membership",
                "pending-before", "first-dropped", "first-duplicate", "first-already-present",
                "retry-dropped", "retry-extra-insert", "retry-already-present",
                "pending-after", "reopened-lost", "reopened-pending"
            })
            {
                cases.Add(omission, error);
            }
        }
        return cases;
    }

    /// <summary>Requires a named single-observation corruption to be rejected.</summary>
    /// <param name="omission">The intact or omission fixture disposition.</param>
    /// <param name="error">The single scripted corruption.</param>
    [Theory]
    [MemberData(nameof(Corruptions))]
    public void WrongCompoundEvidenceFails(string omission, string error)
    {
        var valid = Script(omission);
        var bad = Corrupt(valid, error);
        Assert.NotEqual(valid, bad);
        Assert.ThrowsAny<XunitException>(() => Phase0Task006RecoveryQ1Contract.AssertRecovery(omission, bad));
    }

    /// <summary>Builds an independent consistent script for one approved case.</summary>
    /// <param name="omission">The isolated restored-copy omission.</param>
    /// <returns>The scripted compound observation.</returns>
    private static Phase0Task006Q1Evidence Script(string omission)
    {
        var scope = new Phase0Task006Q1Scope("Atlas", "Q1", "mock-A1", "mock-F1", "mock-draft-root");
        var events = Enumerable.Range(1, 120).Select(sequence =>
        {
            var id = $"LA/audit/{sequence:D3}";
            var bytes = Encoding.UTF8.GetBytes($"scripted audit text {id} café 文\r\n");
            return new Phase0Task006Q1Event(id, sequence <= 100 ? "todo" : "generic",
                Convert.ToBase64String(bytes), Convert.ToHexString(SHA256.HashData(bytes)));
        }).ToArray();
        var first = new Phase0Task006Q1Resend(["LA/audit/119", "LA/audit/120"], ["LA/audit/120"], ["LA/audit/119"]);
        var retry = new Phase0Task006Q1Resend(["LA/audit/119", "LA/audit/120"], [], ["LA/audit/119", "LA/audit/120"]);
        var stores = new[] { "control", "auditOutbox", "nodeIdentity" }.Select(kind =>
        {
            var retainedOriginal = Digest($"{kind}-original");
            var retainedBackup = Digest($"{kind}-backup");
            var typed = Digest($"{kind}-typed");
            return new Phase0Task006Q1Store(kind, $"{kind}/original", $"{kind}/backup", $"{kind}/restored",
                retainedOriginal, retainedOriginal, retainedBackup, retainedBackup, typed, typed, scope);
        }).ToArray();
        var prior = events[..119];
        return omission == "none"
            ? new(scope, scope, "dolt", false, "rebuild-required", "verified", "none", 0, 0, true,
                stores, events, prior, ["LA/audit/119", "LA/audit/120"], first, retry, events, [], events, [])
            : new(scope, scope, "dolt", false, "rebuild-required", "blocked", "migration_verification_failed", 0, 0, false,
                stores, events, prior, ["LA/audit/119", "LA/audit/120"], new([], [], []), new([], [], []),
                prior, ["LA/audit/119", "LA/audit/120"], prior, ["LA/audit/119", "LA/audit/120"]);
    }

    /// <summary>Changes one input independently so a global success flag cannot mask damage.</summary>
    /// <param name="value">The original correct mock result.</param>
    /// <param name="error">The exact selected corruption.</param>
    /// <returns>The same result with one inconsistent observation.</returns>
    private static Phase0Task006Q1Evidence Corrupt(Phase0Task006Q1Evidence value, string error) => error switch
    {
        "project" => value with { OriginalScope = value.OriginalScope with { Project = "Other" } },
        "q1" => value with { OriginalScope = value.OriginalScope with { Boundary = "Q2" } },
        "archive-scope" => value with { ArchiveScope = value.ArchiveScope with { FeatureWorkingRoot = "different" } },
        "provider" => value with { Provider = "sqlite" },
        "write-open" => value with { WriteOpen = true },
        "derived" => value with { Derived = "ready" },
        "verification" => value with { ArchiveVerified = !value.ArchiveVerified },
        "outcome" => value with { Outcome = "pending" },
        "error" => value with { Error = "some-other-error" },
        "dispatch" => value with { Dispatches = 1 },
        "new-commit" => value with { NewSourceCommits = 1 },
        "store-missing" => value with { Stores = value.Stores[..^1] },
        "store-alias" => value with { Stores = ChangeStore(value, store => store with { Restored = store.Original }) },
        "store-changed" => value with { Stores = ChangeStore(value, store => store with { OriginalAfter = Digest("changed") }) },
        "backup-changed" => value with { Stores = ChangeStore(value, store => store with { BackupAfter = Digest("changed") }) },
        "typed-restore" => value with { Stores = ChangeStore(value, store => store with { RestoredRows = Digest("changed") }) },
        "identity-scope" => value with { Stores = ChangeStore(value, store => store with { ReopenedScope = store.ReopenedScope with { Boundary = "Q2" } }) },
        "source-byte" => value with { SourceEvents = [value.SourceEvents[0] with { PayloadBase64 = "d3Jvbmc=" }, ..value.SourceEvents[1..]] },
        "source-omitted" => value with { SourceEvents = value.SourceEvents[..^1] },
        "receipt-under-count" => value with { HubBefore = value.HubBefore[..^1] },
        "receipt-membership" => value with { HubAfter = [value.HubAfter[0] with { Id = "LA/audit/999" }, ..value.HubAfter[1..]] },
        "pending-before" => value with { PendingBefore = ["LA/audit/120"] },
        "first-dropped" => value with { First = value.First with { Attempted = ["LA/audit/119"] } },
        "first-duplicate" => value with { First = value.First with { Inserted = ["LA/audit/119"] } },
        "first-already-present" => value with { First = value.First with { AlreadyPresent = ["LA/audit/120"] } },
        "retry-dropped" => value with { Retry = value.Retry with { Attempted = ["LA/audit/119"] } },
        "retry-extra-insert" => value with { Retry = value.Retry with { Inserted = ["LA/audit/120"] } },
        "retry-already-present" => value with { Retry = value.Retry with { AlreadyPresent = ["LA/audit/120"] } },
        "pending-after" => value with { PendingAfter = ["LA/audit/119"] },
        "reopened-lost" => value with { HubReopened = value.HubReopened[..^1] },
        "reopened-pending" => value with { PendingReopened = ["LA/audit/119"] },
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, "Unknown Q1 corruption.")
    };

    /// <summary>Mutates only the node identity observation among the three scripted stores.</summary>
    private static Phase0Task006Q1Store[] ChangeStore(Phase0Task006Q1Evidence value, Func<Phase0Task006Q1Store, Phase0Task006Q1Store> mutate) =>
        value.Stores.Select(store => store.Kind == "nodeIdentity" ? mutate(store) : store).ToArray();

    /// <summary>Hashes the independent scripted store or payload identity.</summary>
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
