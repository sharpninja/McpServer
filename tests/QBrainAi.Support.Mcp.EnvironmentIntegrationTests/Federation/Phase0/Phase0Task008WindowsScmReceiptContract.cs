using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Text.Json;
using System.Text.RegularExpressions;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Expected immutable identities and earliest capture time for the authorized Task 008 acquisition.</summary>
/// <remarks>2026-11-27: TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-Task008ValidatesNativeReceiptWithoutElevation; TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
internal sealed record Task008ReceiptExpectation(string CleanRun, string SqlRun, string Revision, string Host,
    string SqlRoot, DateTimeOffset CaptureNotBefore, string RetirementRoot, string RetirementRevision, string RetirementSha256);

/// <summary>Independent observations of the finite probe, fresh SQL run, and historical retirement.</summary>
/// <remarks>2026-11-27: ac-Task008ValidatesNativeReceiptWithoutElevation. Both fresh run IDs share the acquisition revision and host.</remarks>
internal sealed record Task008NativeReceipt(string CleanRun, string SqlRun, string Revision, string Host, string BinarySha256,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, JsonElement CleanExit, JsonElement Registration,
    Task008FixtureObservation Fixture, IReadOnlyList<Task008PeerLifecycle> Peers, Task008RetirementObservation Retirement);

/// <summary>Provisioning, independent stops and unrelated-project readbacks in acquisition order.</summary>
/// <remarks>2026-11-27: ac-Task008ValidatesNativeReceiptWithoutElevation. Each readback describes an observed state.</remarks>
internal sealed record Task008FixtureObservation(IReadOnlyList<Phase0FixturePeer> Running, IReadOnlyList<Phase0FixturePeer> Stopped,
    IReadOnlyList<IReadOnlyDictionary<string, string>> Unrelated);

/// <summary>Exact peer and assigned loopback port with its ordered service observations.</summary>
/// <remarks>2026-11-27: ac-Task008ValidatesNativeReceiptWithoutElevation. Lifecycle labels identify the original observation points.</remarks>
internal sealed record Task008PeerLifecycle(string Suffix, int Port, Task008StoreObservation Seed,
    IReadOnlyList<Task008LifecycleObservation> Observations);

/// <summary>Explicit SQL, SCM, image, listener, event-source and artifact readback for one lifecycle point.</summary>
/// <remarks>2026-11-27: ac-Task008ValidatesNativeReceiptWithoutElevation. A stopped store uses the independent offline Dolt reader.</remarks>
internal sealed record Task008LifecycleObservation(string Point, string Service, bool Registered, string State, int ScmPid,
    IReadOnlyList<Task008ProcessObservation> Wrappers, IReadOnlyList<Task008ProcessObservation> Children,
    IReadOnlyList<Task008ListenerObservation> Listeners, bool EventSourceAbsent, Task008StoreObservation Store,
    IReadOnlyDictionary<string, string> Artifacts, IReadOnlyDictionary<string, string> Unrelated,
    long? StopElapsedMs = null, bool ForcedTermination = false, long? RecoveryElapsedMs = null,
    Task008ProcessObservation? FailedChild = null);

/// <summary>One independently queried listener on the exact peer lease, with owning PID.</summary>
/// <remarks>2026-11-27: ac-Task008ValidatesNativeReceiptWithoutElevation.</remarks>
internal sealed record Task008ListenerObservation(string Address, int Port, int ProcessId);

/// <summary>One observed Dolt row and retained local ref, including the read path.</summary>
/// <remarks>2026-11-27: ac-Task008ValidatesNativeReceiptWithoutElevation. The row and ref are separate from the service state.</remarks>
internal sealed record Task008StoreObservation(string ReadPath, string Database, string Marker, string RefName, string RefHash);

/// <summary>Exact original retirement provenance, all preflights, and all terminal observations.</summary>
/// <remarks>2026-11-27: ac-Task008ValidatesNativeReceiptWithoutElevation. This is evidence about the retired R12 run.</remarks>
internal sealed record Task008RetirementObservation(string Run, string Revision, string Sha256,
    IReadOnlyList<JsonElement> Preflights, IReadOnlyList<Task008RetirementTerminal> Terminal);

/// <summary>Independent removal readback for one stopped historical service. Null listener count means the historic collector did not enumerate the port after stop.</summary>
/// <remarks>2026-11-27: ac-Task008ValidatesNativeReceiptWithoutElevation.</remarks>
internal sealed record Task008RetirementTerminal(string Service, string State, int WrapperCount, int ChildCount,
    int? ListenerCount, bool EventSourceAbsent);

/// <summary>Validates the Task 008 receipt with the existing candidate, registration, fixture and lifecycle oracles.</summary>
/// <remarks>2026-11-27: TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-Task008ValidatesNativeReceiptWithoutElevation; TR-MCP-FEDERATION-013 and TEST-MCP-234. The verifier consumes observations without starting a process.</remarks>
[SupportedOSPlatform("windows")]
internal static class Phase0Task008WindowsScmReceiptContract
{
    private const string Account = "NT AUTHORITY/LocalService";
    private const string RetiredRun = "398e1e62ff55";
    private static readonly string[] Suffixes = ["H", "A", "B"];
    private static readonly int[] RecoveryDelaysMs = [10000, 20000, 60000];
    private static readonly string[] RequiredArtifacts = ["seed-observation.json", "initial-dolt-output.log"];

    /// <summary>Requires acquisition provenance, native observations for every peer, and the exact retirement record.</summary>
    internal static void AssertVerified(Task008NativeReceipt? receipt, Task008ReceiptExpectation expected)
    {
        AssertHeaderAndCleanExit(receipt, expected);
        AssertSqlLifecycle(receipt!, expected.SqlRoot);
        AssertRetirement(receipt!.Retirement, expected);
    }

    /// <summary>Requires the exact fresh acquisition and finite clean-exit receipt.</summary>
    internal static void AssertHeaderAndCleanExit(Task008NativeReceipt? receipt, Task008ReceiptExpectation expected)
    {
        Assert.True(receipt is not null, "Missing Task 008 native receipt.");
        Assert.True(receipt.CleanRun == expected.CleanRun && receipt.SqlRun == expected.SqlRun
            && receipt.CleanRun != receipt.SqlRun && Regex.IsMatch(receipt.CleanRun, @"\A[a-f0-9]{12}\z")
            && Regex.IsMatch(receipt.SqlRun, @"\A[a-f0-9]{12}\z"), "Wrong Task 008 run identity.");
        Assert.True(receipt.Revision == expected.Revision && Regex.IsMatch(receipt.Revision, @"\A[a-f0-9]{40}\z"),
            "Wrong Task 008 checkout revision.");
        Assert.True(string.Equals(receipt.Host, expected.Host, StringComparison.OrdinalIgnoreCase),
            "Wrong Task 008 acquisition host.");
        Assert.True(receipt.BinarySha256 == Phase0Task008WindowsScmCandidateContract.WinSwSha256,
            "Wrong Task 008 executable hash.");
        Assert.True(receipt.StartedAt >= expected.CaptureNotBefore && receipt.FinishedAt >= receipt.StartedAt,
            "Stale or unordered Task 008 acquisition.");
        AssertCleanExit(receipt.CleanExit, receipt.CleanRun);
    }

    /// <summary>Checks the exact finite probe service and both independent image-drain observations.</summary>
    private static void AssertCleanExit(JsonElement cleanExit, string run)
    {
        Assert.True(cleanExit.GetProperty("service").GetString() == Service(run, "H")
            && cleanExit.GetProperty("operation").GetString() == "CleanExit", "Wrong finite probe identity.");
        Phase0Task008WindowsScmCandidateContract.AssertQualifies(cleanExit);
        Phase0Task008WindowsScmDrainContract.AssertDrained(cleanExit.GetProperty("qualificationImageDrain"));
        Phase0Task008WindowsScmDrainContract.AssertDrained(cleanExit.GetProperty("cleanupImageDrain"));
    }

    /// <summary>Checks the three registered peers and replays observations through the existing fixture and lifecycle oracles.</summary>
    internal static void AssertSqlLifecycle(Task008NativeReceipt receipt, string root)
    {
        var services = Suffixes.Select(suffix => Service(receipt.SqlRun, suffix)).ToArray();
        var configuration = Phase0Task008WindowsScmRegistrationContract.ReadRegistration(receipt.Registration, root, services);
        Assert.Equal(Suffixes, receipt.Peers.Select(peer => peer.Suffix));
        var rows = receipt.Registration.GetProperty("peers").EnumerateArray()
            .ToDictionary(row => row.GetProperty("service").GetString()!, StringComparer.Ordinal);
        Phase0FixtureProvisioningContract.AssertIsolatedThreePeerLifecycle(new FixtureReadback(receipt.Fixture), root);
        foreach (var peer in receipt.Peers)
        {
            var service = Service(receipt.SqlRun, peer.Suffix);
            var toolRoot = $"{root}/tools/{peer.Suffix}";
            var image = $"{toolRoot}/{service}.exe";
            var observed = Assert.Single(receipt.Fixture.Running, item => item.Name == $"FED-ATLAS-{peer.Suffix}");
            Assert.True(observed.Port == peer.Port && observed.DatabaseIdentity == Database(peer.Suffix)
                && observed.Root == $"{root}/FED-ATLAS-{peer.Suffix}", "Wrong provisioned peer identity or endpoint.");
            AssertRegistration(rows[service], image);
            var replay = new LifecycleReadback(peer, receipt.SqlRun, configuration[service], image, $"{toolRoot}/dolt.exe",
                receipt.Fixture.Unrelated[0]);
            Phase0HostLifecycleContract.AssertLifecycle(replay,
                new Phase0HostPolicy(receipt.SqlRun, service, Account, "Manual",
                    Phase0Task008WindowsScmCandidateContract.WinSwSha256, RecoveryDelaysMs, 60000, RequiredArtifacts));
            Assert.True(replay.IsExhausted, "Unexpected trailing lifecycle observations.");
        }
    }

    /// <summary>Validates the observed staged image, service SID and exact restricted access on data and binary directories.</summary>
    private static void AssertRegistration(JsonElement row, string executable)
    {
        Assert.True(string.Equals(row.GetProperty("executable").GetString()?.Trim('"').Replace('\\', '/'), executable,
            StringComparison.OrdinalIgnoreCase), "Wrong registered executable.");
        Assert.True(Regex.IsMatch(row.GetProperty("sidType").GetString() ?? "",
            @"(?m)^\s*SERVICE_SID_TYPE:\s+UNRESTRICTED[^\S\r\n]*\r?$"),
            "Wrong service SID type.");
        var serviceSid = row.GetProperty("serviceSid").GetString();
        Assert.True(serviceSid?.StartsWith("S-1-5-80-", StringComparison.Ordinal) == true, "Wrong service SID.");
        AssertAcl(row.GetProperty("dataAcl").GetString()!, serviceSid!, 0x1301bf);
        AssertAcl(row.GetProperty("binaryAcl").GetString()!, serviceSid!, 0x1200a9);
    }

    /// <summary>Checks the independent protected Windows DACL with only the three approved principals.</summary>
    private static void AssertAcl(string sddl, string serviceSid, int access)
    {
        var descriptor = new RawSecurityDescriptor(sddl);
        Assert.True(descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected), "SCM ACL permits inheritance.");
        Assert.NotNull(descriptor.DiscretionaryAcl);
        var aces = descriptor.DiscretionaryAcl.OfType<CommonAce>().ToArray();
        Assert.True(descriptor.DiscretionaryAcl.Count == 3 && aces.Length == 3 && aces.All(ace => ace.AceQualifier == AceQualifier.AccessAllowed
            && ace.AceFlags == (AceFlags.ObjectInherit | AceFlags.ContainerInherit)), "SCM ACL has unexpected ACEs.");
        Assert.Equal(0x1f01ff, Assert.Single(aces, ace => ace.SecurityIdentifier.Value == "S-1-5-18").AccessMask);
        Assert.Equal(0x1f01ff, Assert.Single(aces, ace => ace.SecurityIdentifier.Value == "S-1-5-32-544").AccessMask);
        Assert.True(Assert.Single(aces, ace => ace.SecurityIdentifier.Value == serviceSid).AccessMask == access,
            "SCM ACL grants incorrect service SID access.");
    }

    /// <summary>Checks original retirement provenance and all preflight and terminal observations for exact H/A/B services.</summary>
    internal static void AssertRetirement(Task008RetirementObservation retirement, Task008ReceiptExpectation expected)
    {
        Assert.True(retirement.Run == RetiredRun && retirement.Revision == expected.RetirementRevision
            && retirement.Sha256 == expected.RetirementSha256, "Wrong historical retirement provenance.");
        Assert.Equal(Suffixes.Length, retirement.Preflights.Count);
        Assert.Equal(Suffixes.Length, retirement.Terminal.Count);
        for (var index = 0; index < Suffixes.Length; index++)
        {
            var suffix = Suffixes[index];
            var service = Service(RetiredRun, suffix);
            Phase0Task008WindowsScmRegistrationContract.AssertRetirement(retirement.Preflights[index],
                expected.RetirementRoot, service, $"{expected.RetirementRoot}/tools/{suffix}/{service}.exe");
            var observed = retirement.Terminal[index];
            Assert.True(observed.Service == service && observed.State == "Absent" && observed.WrapperCount == 0
                && observed.ChildCount == 0 && observed.ListenerCount is null or 0 && observed.EventSourceAbsent,
                "Historical retirement did not remove the exact service, images, listener and event source.");
        }
    }

    /// <summary>Gets the exact scoped SCM name.</summary>
    private static string Service(string run, string suffix) => $"QBrainDoltPh0{run}{suffix}";

    /// <summary>Gets the exact isolated Dolt database name.</summary>
    private static string Database(string suffix) => $"task008_{suffix.ToLowerInvariant()}";

    /// <summary>Replays the separately recorded fixture reads without starting or stopping any process.</summary>
    private sealed class FixtureReadback(Task008FixtureObservation fixture) : IPhase0FixtureProvisioningProbe
    {
        private int next;

        /// <inheritdoc />
        public IReadOnlyDictionary<string, string>? ReadUnrelatedProjects()
        {
            Assert.True(fixture.Unrelated.Count == 3, "Missing or extra fixture unrelated-project observations.");
            return fixture.Unrelated[next++];
        }

        /// <inheritdoc />
        public IReadOnlyList<Phase0FixturePeer>? Provision(string runRoot) => fixture.Running;

        /// <inheritdoc />
        public IReadOnlyList<Phase0FixturePeer>? StopAndRead() => fixture.Stopped;
    }

    /// <summary>Replays a distinct observation at each operation boundary in the existing lifecycle oracle.</summary>
    private sealed class LifecycleReadback(Task008PeerLifecycle peer, string run, Phase0HostConfiguration configuration,
        string image, string dolt, IReadOnlyDictionary<string, string> unrelated) : IPhase0HostLifecycleProbe
    {
        private int next;
        private string point = "baseline";

        /// <summary>Whether the oracle required every retained observation.</summary>
        internal bool IsExhausted => next == peer.Observations.Count;

        /// <inheritdoc />
        public void Prepare(Phase0HostPolicy policy) => Assert.Equal(Service(run, peer.Suffix), policy.ServiceName);

        /// <inheritdoc />
        public Phase0HostConfiguration? ReadConfiguration() => configuration;

        /// <inheritdoc />
        public Phase0HostState? ReadState()
        {
            Assert.True(next < peer.Observations.Count, "Missing lifecycle observation.");
            var observed = peer.Observations[next++];
            Assert.True(observed.Point == point && observed.Service == Service(run, peer.Suffix),
                "Wrong lifecycle order or service identity.");
            var processes = observed.State == "Running" ? BindRunning(observed) : BindStopped(observed);
            var store = observed.Store;
            Assert.True(store.ReadPath == (observed.State == "Running" ? "online" : "offline")
                && store.Database == Database(peer.Suffix) && store.RefName == "retained_fixture",
                "Wrong independent SQL read path, database or ref name.");
            Assert.True(store.Marker == $"{run}-{peer.Suffix}", "Wrong SQL marker row.");
            Assert.True(peer.Seed.ReadPath == "online" && peer.Seed.Database == store.Database && peer.Seed.Marker == store.Marker
                && peer.Seed.RefName == "retained_fixture" && Regex.IsMatch(peer.Seed.RefHash, @"\A[0-9a-v]{32}\z"),
                "Wrong independent Dolt seed observation.");
            Assert.True(store.RefHash == peer.Seed.RefHash, "Wrong retained Dolt ref hash.");
            Assert.All(observed.Artifacts.Values,
                hash => Assert.Matches(@"\A[0-9A-F]{64}\z", hash));
            Assert.Equal(unrelated.OrderBy(pair => pair.Key, StringComparer.Ordinal),
                observed.Unrelated.OrderBy(pair => pair.Key, StringComparer.Ordinal));

            var failedIdentity = observed.FailedChild is null ? null : Phase0Task008WindowsScmAncestryContract
                .ToProcess(observed.FailedChild, "dolt", null).Identity;
            return new Phase0HostState(observed.Registered, observed.State, processes, store.Marker, store.RefHash,
                observed.Artifacts, observed.Unrelated, observed.StopElapsedMs, observed.ForcedTermination,
                observed.RecoveryElapsedMs, failedIdentity);
        }

        /// <inheritdoc />
        public void Start() => point = "start";

        /// <inheritdoc />
        public void StopGracefully() => point = "stop";

        /// <inheritdoc />
        public void FailChildAndWait(int ordinal) => point = $"recover-{ordinal + 1}";

        /// <inheritdoc />
        public void Unregister() => point = "unregister";

        /// <summary>Checks exact observed process ancestry and ownership of the configured loopback listener.</summary>
        private IReadOnlyList<Phase0HostProcess> BindRunning(Task008LifecycleObservation observed)
        {
            var child = Assert.Single(observed.Children);
            var listener = Assert.Single(observed.Listeners);
            Assert.True(listener.Address == "127.0.0.1" && listener.Port == peer.Port && listener.ProcessId == child.Pid,
                "Wrong live SQL listener.");
            return Phase0Task008WindowsScmAncestryContract.Bind(observed.ScmPid, observed.Wrappers, child, run, image, dolt);
        }

        /// <summary>Requires no residual service process or exact-port listener, and no event source after unregister.</summary>
        private static IReadOnlyList<Phase0HostProcess> BindStopped(Task008LifecycleObservation observed)
        {
            Assert.True(observed.ScmPid == 0 && observed.Wrappers.Count == 0 && observed.Children.Count == 0,
                "Residual service process.");
            Assert.True(observed.Listeners.Count == 0, "Residual SQL listener.");
            if (observed.Point == "unregister")
            {
                Assert.True(!observed.Registered && observed.State == "Absent", "Residual SCM registration.");
                Assert.True(observed.EventSourceAbsent, "Residual event source.");
            }

            return [];
        }
    }
}