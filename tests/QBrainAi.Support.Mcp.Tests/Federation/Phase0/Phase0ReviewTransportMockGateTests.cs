using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Discriminating scripted transport observations for the dedicated review-retention fixture.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Verify these assertions before native binding.</remarks>
public sealed class Phase0ReviewTransportMockGateTests
{
    private static readonly string[] Roles = ["base", "local", "incoming", "candidate"];
    private static readonly string MainHash = new('m', 32);
    private static readonly string CandidateBytes = new('A', 64);
    private static readonly Phase0ReviewTransportScope Scope = new(
        new("https://127.0.0.1:51231"), "atlas/review-35ce4ee2-297b-47e1-9df4-84555d8bc118",
        "fixture-source", "fixture-remote", "fixture-default", "fixture-explicit");

    /// <summary>Accepts legitimate discovery scoped to the dedicated repository and explicit results from a distinct receiver.</summary>
    /// <param name="allDiscovered">Whether native default discovery saw all selected refs or only the default branch.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExactAuthenticatedRoundTripAccepts(bool allDiscovered)
    {
        var (pins, observed) = MakeFixture(allDiscovered);
        Phase0ReviewTransportContract.AssertRoundTrip(Scope, pins, MainHash, observed);
    }

    /// <summary>Rejects independent perturbations to access, wire activity, physical refs, and protected or artifact readback.</summary>
    /// <param name="fault">The one incorrect observation in an otherwise valid fixture.</param>
    [Theory]
    [InlineData("non-loopback")]
    [InlineData("plain-http")]
    [InlineData("wrong-repo")]
    [InlineData("aliased-receiver")]
    [InlineData("invalid-hash")]
    [InlineData("same-candidate")]
    [InlineData("missing-source-ref")]
    [InlineData("preseeded")]
    [InlineData("missing-remote-ref")]
    [InlineData("wrong-remote-hash")]
    [InlineData("idempotent-changed-head")]
    [InlineData("public-main-moved")]
    [InlineData("remote-raw-artifact")]
    [InlineData("repeated-raw-artifact")]
    [InlineData("foreign-discovery")]
    [InlineData("discovery-stale-hash")]
    [InlineData("receiver-preseeded")]
    [InlineData("missing-fetched-ref")]
    [InlineData("wrong-fetched-hash")]
    [InlineData("receiver-raw-artifact")]
    [InlineData("reused-receiver-readback")]
    [InlineData("protected-hash-changed")]
    [InlineData("protected-observation-missing")]
    [InlineData("transfer-process-missing")]
    [InlineData("nonzero-exit")]
    [InlineData("file-clone")]
    [InlineData("implicit-fetch")]
    [InlineData("wrong-ref-requested")]
    [InlineData("missing-credential")]
    [InlineData("wrong-role")]
    [InlineData("wrong-origin")]
    [InlineData("public-route")]
    [InlineData("wrong-command-store")]
    [InlineData("replayed-operation")]
    [InlineData("missing-wire")]
    [InlineData("unpaired-backend-wire")]
    [InlineData("missing-seed")]
    [InlineData("missing-repeat")]
    [InlineData("missing-fetch")]
    public void WrongOrIncompleteTransportIsRejected(string fault)
    {
        var (pins, seen) = MakeFixture(allDiscovered: true);
        var scope = Scope;
        var candidate = Ref("candidate");
        var other = Ref("incoming");
        var main = "refs/heads/main";

        switch (fault)
        {
            case "non-loopback": scope = scope with { Origin = new("https://example.invalid:51231") }; break;
            case "plain-http": scope = scope with { Origin = new("http://127.0.0.1:51231") }; break;
            case "wrong-repo": scope = scope with { Repository = "atlas/public" }; break;
            case "aliased-receiver": scope = scope with { Receiver = Scope.Remote }; break;
            case "invalid-hash": pins[candidate] = "not-a-dolt-hash"; break;
            case "same-candidate": pins[candidate] = pins[other]; break;
            case "missing-source-ref": seen = seen with { Source = Drop(seen.Source, candidate) }; break;
            case "preseeded": seen = seen with { RemoteBefore = Change(seen.RemoteBefore, candidate, pins[candidate]) }; break;
            case "missing-remote-ref": seen = seen with { RemoteSeeded = Drop(seen.RemoteSeeded, candidate) }; break;
            case "wrong-remote-hash": seen = seen with { RemoteSeeded = Change(seen.RemoteSeeded, candidate, pins[other]) }; break;
            case "idempotent-changed-head": seen = seen with { RemoteRepeated = Change(seen.RemoteRepeated, candidate, pins[other]) }; break;
            case "public-main-moved": seen = seen with { RemoteRepeated = Change(seen.RemoteRepeated, main, pins[other]) }; break;
            case "remote-raw-artifact": seen = seen with { RemoteSeeded = seen.RemoteSeeded with { Evidence = null } }; break;
            case "repeated-raw-artifact": seen = seen with { RemoteRepeated = seen.RemoteRepeated with { Evidence = null } }; break;
            case "foreign-discovery": seen = seen with { Discovered = Change(seen.Discovered, "refs/heads/review/foreign/base", pins[other]) }; break;
            case "discovery-stale-hash": seen = seen with { Discovered = Change(seen.Discovered, candidate, pins[other]) }; break;
            case "receiver-preseeded": seen = seen with { ReceiverBefore = Change(seen.ReceiverBefore, candidate, pins[candidate]) }; break;
            case "missing-fetched-ref": seen = seen with { ReceiverAfter = Drop(seen.ReceiverAfter, candidate) }; break;
            case "wrong-fetched-hash": seen = seen with { ReceiverAfter = Change(seen.ReceiverAfter, candidate, pins[other]) }; break;
            case "receiver-raw-artifact": seen = seen with { ReceiverAfter = seen.ReceiverAfter with { Evidence = new('B', 64) } }; break;
            case "reused-receiver-readback": seen = seen with { ReceiverAfter = seen.Source }; break;
            case "protected-hash-changed":
                seen = seen with { ProtectedAfter = new Dictionary<string, string>(seen.ProtectedAfter) { ["atlas/local-main"] = "moved" } };
                break;
            case "protected-observation-missing":
                seen = seen with { ProtectedBefore = seen.ProtectedBefore.Where(pair => pair.Key != "foreign/review").ToDictionary() };
                break;
            case "transfer-process-missing": seen.Fetch[3] = seen.Fetch[3] with { ProcessId = 0 }; break;
            case "nonzero-exit": seen.Fetch[3] = seen.Fetch[3] with { Exit = 1 }; break;
            case "file-clone": seen.Fetch[3] = seen.Fetch[3] with { Command = "clone" }; break;
            case "implicit-fetch": seen.Fetch[3] = seen.Fetch[3] with { Ref = "" }; break;
            case "wrong-ref-requested": seen.Fetch[3] = seen.Fetch[3] with { Ref = other }; break;
            case "missing-credential": seen.Fetch[3] = seen.Fetch[3] with { Principal = "" }; break;
            case "wrong-role": seen.Fetch[3] = seen.Fetch[3] with { Principal = "review-retainer" }; break;
            case "wrong-origin": seen.Fetch[3] = seen.Fetch[3] with { Origin = new("https://127.0.0.1:51232") }; break;
            case "public-route": seen.Fetch[3] = seen.Fetch[3] with { Repository = "atlas/public" }; break;
            case "wrong-command-store": seen.Fetch[3] = seen.Fetch[3] with { Store = Scope.Discovery }; break;
            case "replayed-operation": seen.Fetch[3] = seen.Fetch[3] with { OperationId = seen.Seed[1].OperationId }; break;
            case "missing-wire": seen.Fetch[3] = seen.Fetch[3] with { GatewayFrames = 0, BackendFrames = 0 }; break;
            case "unpaired-backend-wire": seen.Fetch[3] = seen.Fetch[3] with { BackendFrames = 0 }; break;
            case "missing-seed": seen = seen with { Seed = seen.Seed[..3] }; break;
            case "missing-repeat": seen = seen with { Repeat = seen.Repeat[..3] }; break;
            case "missing-fetch": seen = seen with { Fetch = seen.Fetch[..3] }; break;
            default: throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown fixture fault.");
        }

        Assert.IsAssignableFrom<XunitException>(Record.Exception(() =>
            Phase0ReviewTransportContract.AssertRoundTrip(scope, pins, MainHash, seen)));
    }

    /// <summary>Builds independent fixed positive command and repository observations.</summary>
    /// <param name="allDiscovered">Selects the two allowed default discovery observations.</param><returns>Input pins and observations.</returns>
    private static (Dictionary<string, string> Pins, Phase0ReviewTransportObservation Seen) MakeFixture(bool allDiscovered)
    {
        var pins = new Dictionary<string, string> { [Ref("base")] = new('c', 32), [Ref("local")] = new('b', 32),
            [Ref("incoming")] = new('a', 32), [Ref("candidate")] = new('d', 32) };
        var remoteBaseline = new Dictionary<string, string> { ["refs/heads/main"] = MainHash };
        var remote = pins.Concat(remoteBaseline).ToDictionary();
        var protectedState = new Dictionary<string, string> { ["atlas/local-main"] = "locked-local", ["atlas/public-main"] = "locked-public",
            ["atlas/feature"] = "locked-feature", ["other/main"] = "locked-other", ["foreign/review"] = "locked-foreign" };
        var seen = new Phase0ReviewTransportObservation(
            new(Scope.Source, new Dictionary<string, string>(pins), CandidateBytes),
            new(Scope.Remote, remoteBaseline),
            Commands("seed", "push", "review-retainer", Scope.Source),
            new(Scope.Remote, remote, CandidateBytes),
            Commands("repeat", "push", "review-retainer", Scope.Source),
            new(Scope.Remote, new Dictionary<string, string>(remote), CandidateBytes),
            new("fetch", "", Scope.Discovery, Scope.Origin, Scope.Repository, "review-observer", 201, 0, "discovery", 7, 7),
            new(Scope.Discovery, allDiscovered ? new Dictionary<string, string>(remote) : new Dictionary<string, string>(remoteBaseline)),
            new(Scope.Receiver, new Dictionary<string, string>()),
            Commands("explicit", "fetch", "review-observer", Scope.Receiver),
            new(Scope.Receiver, new Dictionary<string, string>(pins), CandidateBytes),
            protectedState,
            new Dictionary<string, string>(protectedState));
        return (pins, seen);
    }

    /// <summary>Builds four correlated command observations for one transfer leg.</summary>
    /// <param name="tag">Fixture leg.</param><param name="verb">Dolt verb.</param><param name="role">Observed access role.</param>
    /// <param name="store">Opened store identity.</param><returns>One command per approved branch.</returns>
    private static Phase0ReviewTransferCommand[] Commands(string tag, string verb, string role, string store) =>
        Roles.Select((name, index) => new Phase0ReviewTransferCommand(verb, Ref(name), store, Scope.Origin,
            Scope.Repository, role, 301 + index, 0, tag + "/" + name, index + 1, index + 1)).ToArray();

    /// <summary>Constructs fixture expectations independently of the assertion implementation.</summary>
    /// <param name="role">Fixed role.</param><returns>Expected head.</returns>
    private static string Ref(string role) => "refs/heads/review/35ce4ee2-297b-47e1-9df4-84555d8bc118/" + role;

    /// <summary>Omission control for a physical read.</summary><param name="read">Valid read.</param><param name="name">Removed ref.</param>
    /// <returns>Modified read.</returns>
    private static Phase0ReviewTransferRead Drop(Phase0ReviewTransferRead read, string name) =>
        read with { Refs = read.Refs.Where(pair => pair.Key != name).ToDictionary() };

    /// <summary>Hash or extra-ref control for a physical read.</summary><param name="read">Valid read.</param>
    /// <param name="name">Affected ref.</param><param name="hash">Replacement target.</param><returns>Modified read.</returns>
    private static Phase0ReviewTransferRead Change(Phase0ReviewTransferRead read, string name, string hash) =>
        read with { Refs = new Dictionary<string, string>(read.Refs) { [name] = hash } };
}

/// <summary>Discriminates the process environment before and after the offline GC boundary.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Rejects the environment that blocked R3
/// and refuses to drop the transport/setup override before the GC phase.</remarks>
public sealed class Phase0ReviewRetentionJournalMockTests
{
    /// <summary>Accepts the expected environment for setup/transport and offline stock retention.</summary>
    /// <param name="offlineRetention">Whether the child opens an owned stopped store for GC or its readback.</param>
    /// <param name="journalOverride">The simulated compatible override before GC, or null for the engine default.</param>
    [Theory]
    [InlineData(false, "true")]
    [InlineData(true, null)]
    public void ExactJournalEnvironmentAccepts(bool offlineRetention, string? journalOverride) =>
        Phase0ReviewTransportContract.AssertJournalEnvironment(EnvironmentFor(journalOverride), offlineRetention);

    /// <summary>Rejects a leaked override in the GC phase or a missing or wrong transport compatibility override.</summary>
    /// <param name="offlineRetention">Whether the observed descriptor belongs to the offline GC boundary.</param>
    /// <param name="journalOverride">The deliberately incorrect value or its deliberate absence.</param>
    [Theory]
    [InlineData(true, "true")]
    [InlineData(true, "")]
    [InlineData(false, null)]
    [InlineData(false, "false")]
    public void IncorrectJournalEnvironmentIsRejected(bool offlineRetention, string? journalOverride) =>
        Assert.ThrowsAny<XunitException>(() =>
            Phase0ReviewTransportContract.AssertJournalEnvironment(EnvironmentFor(journalOverride), offlineRetention));

    /// <summary>Builds an independent child environment descriptor, including the case-insensitive Windows key.</summary>
    /// <param name="journalOverride">The value for the mock key, or null to omit the key.</param>
    /// <returns>Simulated process variables alongside an unrelated version-check control.</returns>
    private static Dictionary<string, string?> EnvironmentFor(string? journalOverride)
    {
        var result = new Dictionary<string, string?> { ["DOLT_DISABLE_VERSION_CHECKS"] = "true" };
        if (journalOverride is not null)
            result.Add("dolt_disable_chunk_journal", journalOverride);
        return result;
    }
}
