using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Proves the Task 008 receipt assertions with independently scripted native observations and targeted corruptions.</summary>
/// <remarks>2026-11-27: TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-Task008ValidatesNativeReceiptWithoutElevation; TR-MCP-FEDERATION-013 and TEST-MCP-234. Every case is in memory.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
[SupportedOSPlatform("windows")]
public sealed class Phase0Task008WindowsScmReceiptMockGateTests
{
    private const string Clean = "a0123456789b";
    private const string Sql = "c0123456789d";
    private const string Host = "TASK008-MOCK-HOST";
    private const string Revision = "0123456789abcdef0123456789abcdef01234567";
    private const string OtherRevision = "fedcba9876543210fedcba9876543210fedcba98";
    private const string WinSw = "4EBD9DC3E817F80B2BD8C18F5BFE0D550241C1D08B57BD9694777A6E56A7B24F";
    private const string SqlRoot = "E:/Task008Mock/c0123456789d";
    private const string Retired = "398e1e62ff55";
    private const string RetiredRoot = "E:/Task008Mock/398e1e62ff55";
    private const string RetiredSha = "707097B443390E70C6E5AC870F52406E2FC1E45D764F187069E1785AFE040C6E";
    private const string LocalService = "NT AUTHORITY/LocalService";
    private static readonly string[] Suffixes = ["H", "A", "B"];
    private static readonly DateTimeOffset Watermark = new(2026, 11, 27, 9, 0, 0, TimeSpan.Zero);
    private static readonly Task008ReceiptExpectation Expected = new(Clean, Sql, Revision, Host, SqlRoot,
        Watermark, RetiredRoot, OtherRevision, RetiredSha);

    /// <summary>Drives the same verifier through a full matching receipt and through each single changed observation.</summary>
    [Theory]
    [MemberData(nameof(ReceiptCases))]
    public void AcceptanceDiscriminatesIndependentNativeReceipt(string fault, string? expectedFailure)
    {
        AssertReceiptCase(NativeReceipt(), Expected, fault, expectedFailure);
    }

    /// <summary>The same mock and native case IDs and expected assertion failures.</summary>
    public static TheoryData<string, string?> ReceiptCases { get; } = new()
    {
        { "matching", null },
        { "missing-receipt", "Missing Task 008 native receipt" },
        { "stale-receipt", "Stale or unordered" },
        { "unordered-timestamps", "Stale or unordered" },
        { "wrong-clean-run", "Wrong Task 008 run identity" },
        { "wrong-sql-run", "Wrong Task 008 run identity" },
        { "wrong-revision", "Wrong Task 008 checkout revision" },
        { "wrong-host", "Wrong Task 008 acquisition host" },
        { "wrong-hash", "Wrong Task 008 executable hash" },
        { "wrong-finite-service", "Wrong finite probe identity" },
        { "wrong-clean-exit", "childExitedZero" },
        { "wrong-clean-drain", "state must be Drained" },
        { "wrong-peer", "Unexpected service" },
        { "missing-peer", "Unexpected registration peer count" },
        { "wrong-executable", "Wrong registered executable" },
        { "wrong-account", "NT AUTHORITY/LocalSystem" },
        { "wrong-start-mode", "Auto" },
        { "wrong-registered-hash", "BAD-BINARY-HASH" },
        { "wrong-recovery-policy", "11000" },
        { "wrong-data-acl", "SCM ACL grants incorrect service SID access" },
        { "wrong-binary-acl", "SCM ACL grants incorrect service SID access" },
        { "wrong-peer-database", "Wrong provisioned peer identity or endpoint" },
        { "missing-observation", "Missing lifecycle observation" },
        { "duplicate-observation", "Unexpected trailing lifecycle observations" },
        { "wrong-order", "Wrong lifecycle order or service identity" },
        { "wrong-ancestry", "Wrong parentPid" },
        { "wrong-live-listener", "Wrong live SQL listener" },
        { "wrong-read-path", "Wrong independent SQL read path" },
        { "wrong-row", "Wrong SQL marker row" },
        { "wrong-ref", "Wrong retained Dolt ref hash." },
        { "wrong-seed-ref", "Wrong retained Dolt ref hash." },
        { "wrong-artifact", "BBBBBBBB" },
        { "wrong-unrelated", "foreign-change" },
        { "early-restart", "Assert.True() Failure" },
        { "wrong-failed-child", "9999:" },
        { "forced-stop", "Assert.False() Failure" },
        { "residual-registration", "Residual SCM registration" },
        { "residual-process", "Residual service process" },
        { "residual-listener", "Residual SQL listener" },
        { "residual-source", "Residual event source" },
        { "wrong-retirement-hash", "Wrong historical retirement provenance" },
        { "wrong-retirement-preview", "Retirement sourceMatched" },
        { "wrong-retirement-terminal", "Historical retirement did not remove the exact service" },
    };

    /// <summary>Applies one deliberate change to a verified source observation and invokes the shared oracle.</summary>
    internal static void AssertReceiptCase(Task008NativeReceipt receipt, Task008ReceiptExpectation expected,
        string fault, string? expectedFailure)
    {
        var input = ApplyFault(receipt, expected, fault);
        var failure = Record.Exception(() => Phase0Task008WindowsScmReceiptContract.AssertVerified(input, expected));
        if (expectedFailure is null)
        {
            Assert.Null(failure);
            return;
        }

        Assert.NotNull(failure);
        Assert.True(failure is XunitException or InvalidDataException, failure.ToString());
        Assert.Contains(expectedFailure, failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Constructs the independently observed mock acquisition and original historical observations.</summary>
    private static Task008NativeReceipt NativeReceipt() => new(Clean, Sql, Revision, Host, WinSw,
        Watermark.AddSeconds(1), Watermark.AddMinutes(10), Finite(), Registration(), Fixture(),
        Suffixes.Select(Peer).ToArray(), Retirement());

    /// <summary>Applies the same single-observation corruption to independent mock or collected native input.</summary>
    private static Task008NativeReceipt? ApplyFault(Task008NativeReceipt receipt, Task008ReceiptExpectation expected, string fault)
    {
        switch (fault)
        {
            case "matching": return receipt;
            case "missing-receipt": return null;
            case "wrong-clean-run": return receipt with { CleanRun = receipt.SqlRun };
            case "wrong-sql-run": return receipt with { SqlRun = receipt.CleanRun };
            case "wrong-revision": return receipt with { Revision = OtherRevision };
            case "wrong-host": return receipt with { Host = "MISMATCHED-MOCK-HOST" };
            case "wrong-hash": return receipt with { BinarySha256 = new string('0', 64) };
            case "stale-receipt": return receipt with { StartedAt = expected.CaptureNotBefore.AddSeconds(-1) };
            case "unordered-timestamps": return receipt with { FinishedAt = receipt.StartedAt.AddSeconds(-1) };
            case "wrong-finite-service":
                return receipt with { CleanExit = SetField(receipt.CleanExit, "service", $"QBrainDoltPh0{receipt.CleanRun}A") };
            case "wrong-clean-exit":
                return receipt with { CleanExit = SetField(receipt.CleanExit, "childExitedZero", false) };
            case "wrong-clean-drain":
                var clean = JsonNode.Parse(receipt.CleanExit.GetRawText())!;
                clean["cleanupImageDrain"]!["state"] = "Timeout";
                return receipt with { CleanExit = JsonSerializer.SerializeToElement(clean) };
            case "wrong-peer-database":
                var running = receipt.Fixture.Running.ToArray();
                var stoppedPeers = receipt.Fixture.Stopped.ToArray();
                running[2] = running[2] with { DatabaseIdentity = "unexpected-database" };
                stoppedPeers[2] = stoppedPeers[2] with { DatabaseIdentity = "unexpected-database" };
                return receipt with { Fixture = receipt.Fixture with { Running = running, Stopped = stoppedPeers } };
            case "wrong-retirement-hash":
                return receipt with { Retirement = receipt.Retirement with { Sha256 = new string('0', 64) } };
            case "wrong-retirement-preview":
                var previews = receipt.Retirement.Preflights.ToArray();
                previews[1] = SetField(previews[1], "sourceMatched", false);
                return receipt with { Retirement = receipt.Retirement with { Preflights = previews } };
            case "wrong-retirement-terminal":
                var terminal = receipt.Retirement.Terminal.ToArray();
                terminal[2] = terminal[2] with { ListenerCount = 1 };
                return receipt with { Retirement = receipt.Retirement with { Terminal = terminal } };
            case "wrong-peer" or "missing-peer" or "wrong-executable" or "wrong-account" or "wrong-start-mode"
                or "wrong-registered-hash" or "wrong-recovery-policy" or "wrong-data-acl" or "wrong-binary-acl":
                return receipt with { Registration = CorruptRegistration(receipt.Registration, expected.SqlRoot, fault) };
            default:
                var peers = receipt.Peers.ToArray();
                var observations = peers[2].Observations.ToList();
                CorruptLifecycle(observations, fault);
                var seed = peers[2].Seed;
                if (fault == "wrong-seed-ref")
                {
                    seed = seed with { RefHash = new string('v', 32) };
                }

                peers[2] = peers[2] with { Seed = seed, Observations = observations };
                return receipt with { Peers = peers };
        }
    }

    /// <summary>Changes one root property in a raw observation while preserving the remaining original fields.</summary>
    private static JsonElement SetField<T>(JsonElement raw, string name, T value)
    {
        var node = JsonNode.Parse(raw.GetRawText())!;
        node[name] = JsonSerializer.SerializeToNode(value);
        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>Alters one raw native registration field or removes a peer, independently of other current fields.</summary>
    private static JsonElement CorruptRegistration(JsonElement registration, string sqlRoot, string fault)
    {
        var node = JsonNode.Parse(registration.GetRawText())!;
        var peers = node["peers"]!.AsArray();
        var peer = peers[1]!;
        switch (fault)
        {
            case "missing-peer": peers.RemoveAt(2); break;
            case "wrong-peer": peer["service"] = "foreign-service"; break;
            case "wrong-executable": peer["executable"] = $"{sqlRoot}/tools/foreign.exe"; break;
            case "wrong-account": peer["account"] = "NT AUTHORITY/LocalSystem"; break;
            case "wrong-start-mode": peer["startMode"] = "Auto"; break;
            case "wrong-registered-hash": peer["binaryHash"] = "BAD-BINARY-HASH"; break;
            case "wrong-recovery-policy": peer["recoveryDelaysMs"]![0] = 11000; break;
            case "wrong-data-acl" or "wrong-binary-acl":
                var sid = peer["serviceSid"]!.GetValue<string>();
                var target = fault == "wrong-data-acl" ? "dataAcl" : "binaryAcl";
                var access = fault == "wrong-data-acl" ? "0x1200a9" : "0x1301bf";
                peer[target] = $"O:BAG:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;{access};;;{sid})";
                break;
        }

        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>Scripts the finite service exit and both image-drain samples.</summary>
    private static JsonElement Finite()
    {
        var drained = new
        {
            state = "Drained",
            consecutiveEmptySamples = 2,
            wrapperRemaining = 0,
            childRemaining = 0,
        };
        return JsonSerializer.SerializeToElement(new
        {
            service = $"QBrainDoltPh0{Clean}H",
            operation = "CleanExit",
            winSwSha256 = WinSw,
            terminalScmState = "Stopped",
            restrictedStopSignalError = false,
            childExitedZero = true,
            unregistered = true,
            ownedProcessesAbsent = true,
            eventSourceAbsent = true,
            qualified = true,
            qualificationImageDrain = drained,
            cleanupImageDrain = drained,
        });
    }

    /// <summary>Scripts native registration readback, including distinct service SIDs and observed protected DACLs.</summary>
    private static JsonElement Registration()
    {
        var peers = Suffixes.Select((suffix, index) =>
        {
            var name = $"QBrainDoltPh0{Sql}{suffix}";
            var sid = $"S-1-5-80-20-30-40-50-{index + 60}";
            var acl = $"O:BAG:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;";
            return new
            {
                service = name,
                executable = $"\"{SqlRoot}/tools/{suffix}/{name}.exe\"".Replace('/', '\\'),
                account = LocalService,
                startMode = "Manual",
                binaryHash = WinSw,
                recoveryDelaysMs = new[] { 10000, 20000, 60000 },
                rebootsMachine = false,
                sidType = "SERVICE_SID_TYPE:  UNRESTRICTED",
                serviceSid = sid,
                dataAcl = acl + "0x1301bf" + $";;;{sid})",
                binaryAcl = acl + "0x1200a9" + $";;;{sid})",
            };
        });
        return JsonSerializer.SerializeToElement(new { root = SqlRoot, peers });
    }

    /// <summary>Scripts independent initial online, stopped, and unrelated-project readbacks.</summary>
    private static Task008FixtureObservation Fixture()
    {
        var running = Suffixes.Select((suffix, index) => new Phase0FixturePeer($"FED-ATLAS-{suffix}",
            $"task008_{suffix.ToLowerInvariant()}",
            $"{SqlRoot}/FED-ATLAS-{suffix}", "127.0.0.1", 53101 + index, 601 + index,
            IsRunning: true, ProductionEnrolled: false)).ToArray();
        var stopped = running.Select(peer => peer with { IsRunning = false }).ToArray();
        return new Task008FixtureObservation(running, stopped, [Unrelated(), Unrelated(), Unrelated()]);
    }

    /// <summary>Scripts one full peer lifecycle and keeps before/after values independent of the verifier.</summary>
    private static Task008PeerLifecycle Peer(string suffix, int index)
    {
        var service = $"QBrainDoltPh0{Sql}{suffix}";
        var toolRoot = $"{SqlRoot}/tools/{suffix}";
        var port = 53101 + index;
        var firstPid = 1000 + index * 100;
        var head = new string((char)('a' + index), 32);
        Task008ProcessObservation Process(int pid, int parent, string image) => new(pid, parent,
            Watermark.AddMilliseconds(pid).ToString("O", CultureInfo.InvariantCulture), image,
            "S-1-5-19", Sql, LocalService);
        Task008ProcessObservation Dolt(int pid) => Process(pid + 1, pid, $"{toolRoot}/dolt.exe");
        Task008LifecycleObservation Snapshot(string point, string state, int pid = 0, long? stopMs = null,
            int failedPid = 0, long? recoveryMs = null)
        {
            var running = state == "Running";
            return new Task008LifecycleObservation(point, service, state != "Absent", state, pid,
                running ? [Process(pid, 45, $"{toolRoot}/{service}.exe")] : [], running ? [Dolt(pid)] : [],
                running ? [new Task008ListenerObservation("127.0.0.1", port, pid + 1)] : [], state == "Absent",
                new Task008StoreObservation(running ? "online" : "offline", $"task008_{suffix.ToLowerInvariant()}",
                    $"{Sql}-{suffix}", "retained_fixture", head),
                Artifacts(), Unrelated(), stopMs, false, recoveryMs, failedPid == 0 ? null : Dolt(failedPid));
        }

        List<Task008LifecycleObservation> observations =
        [
            Snapshot("baseline", "Stopped"),
            Snapshot("start", "Running", firstPid),
            Snapshot("stop", "Stopped", stopMs: 1200),
            Snapshot("start", "Running", firstPid + 10),
            Snapshot("recover-1", "Running", firstPid + 20, failedPid: firstPid + 10, recoveryMs: 10100),
            Snapshot("recover-2", "Running", firstPid + 30, failedPid: firstPid + 20, recoveryMs: 20100),
            Snapshot("recover-3", "Running", firstPid + 40, failedPid: firstPid + 30, recoveryMs: 60100),
            Snapshot("stop", "Stopped", stopMs: 1500),
            Snapshot("unregister", "Absent"),
        ];
        var seed = new Task008StoreObservation("online", $"task008_{suffix.ToLowerInvariant()}", $"{Sql}-{suffix}",
            "retained_fixture", head);
        return new Task008PeerLifecycle(suffix, port, seed, observations);
    }

    /// <summary>Alters one raw fact or its position, leaving all other observations intact.</summary>
    private static void CorruptLifecycle(List<Task008LifecycleObservation> observations, string fault)
    {
        var started = observations[1];
        var stopped = observations[2];
        var recovered = observations[4];
        var terminal = observations[^1];
        switch (fault)
        {
            case "missing-observation":
                observations.RemoveAt(observations.Count - 1);
                break;
            case "duplicate-observation":
                observations.Add(terminal);
                break;
            case "wrong-order":
                (observations[1], observations[2]) = (stopped, started);
                break;
            case "wrong-ancestry":
                observations[1] = started with { Children = [started.Children[0] with { ParentPid = 9999 }] };
                break;
            case "wrong-live-listener":
                observations[1] = started with { Listeners = [started.Listeners[0] with { ProcessId = 9999 }] };
                break;
            case "wrong-read-path":
                observations[1] = started with { Store = started.Store with { ReadPath = "offline" } };
                break;
            case "wrong-row":
                observations[1] = started with { Store = started.Store with { Marker = "wrong-seeded-row" } };
                break;
            case "wrong-ref":
                observations[1] = started with { Store = started.Store with { RefHash = new string('v', 32) } };
                break;
            case "wrong-artifact":
                observations[1] = started with { Artifacts = Artifacts('B') };
                break;
            case "wrong-unrelated":
                observations[1] = started with { Unrelated = Unrelated("foreign-change") };
                break;
            case "early-restart":
                observations[4] = recovered with { RecoveryElapsedMs = 9999 };
                break;
            case "wrong-failed-child":
                observations[4] = recovered with { FailedChild = recovered.FailedChild! with { Pid = 9999 } };
                break;
            case "forced-stop":
                observations[2] = stopped with { ForcedTermination = true };
                break;
            case "residual-registration":
                observations[^1] = terminal with { State = "Stopped", Registered = true };
                break;
            case "residual-process":
                observations[^1] = terminal with { Wrappers = started.Wrappers };
                break;
            case "residual-listener":
                observations[^1] = terminal with { Listeners = started.Listeners };
                break;
            case "residual-source":
                observations[^1] = terminal with { EventSourceAbsent = false };
                break;
            case "wrong-seed-ref":
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown Task 008 receipt case.");
        }
    }

    /// <summary>Scripts the separate historical stopped checks and terminal removal receipts.</summary>
    private static Task008RetirementObservation Retirement()
    {
        var preflights = Suffixes.Select(suffix =>
        {
            var service = $"QBrainDoltPh0{Retired}{suffix}";
            return JsonSerializer.SerializeToElement(new
            {
                root = RetiredRoot,
                service,
                image = $"{RetiredRoot}/tools/{suffix}/{service}.exe",
                sourceMatched = true,
                imagesAbsent = true,
                state = "Stopped",
                scmPid = 0,
            });
        }).ToArray();
        var terminal = Suffixes.Select(suffix => new Task008RetirementTerminal(
            $"QBrainDoltPh0{Retired}{suffix}", "Absent", 0, 0,
            0, true)).ToArray();
        return new Task008RetirementObservation(Retired, OtherRevision,
            RetiredSha, preflights, terminal);
    }

    /// <summary>Returns fresh independent values for the retained evidence artifacts.</summary>
    private static Dictionary<string, string> Artifacts(char seedDigit = 'A') => new(StringComparer.Ordinal)
    {
        ["seed-observation.json"] = new string(seedDigit, 64),
        ["initial-dolt-output.log"] = new string('C', 64),
    };

    /// <summary>Returns a fresh independent fingerprint for the unrelated fixture.</summary>
    private static Dictionary<string, string> Unrelated(string fingerprint = "unrelated-fingerprint") => new(StringComparer.Ordinal)
    {
        ["unrelatedProject"] = fingerprint,
    };
}