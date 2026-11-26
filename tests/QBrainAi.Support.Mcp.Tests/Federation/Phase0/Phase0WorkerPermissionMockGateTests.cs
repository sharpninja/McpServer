namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Independent principal/operation scripts discriminate narrow worker rights and all ordinary editing denials.</summary>
/// <remarks>2026-11-19 and 2026-11-24: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.
/// 2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233:
/// reject a missing, wrong, stale or changed committed live ref even with the expected application row.
/// No real principal, grant, network endpoint, object transfer or live gate is implemented here.</remarks>
public sealed class Phase0WorkerPermissionMockGateTests
{
    private static readonly string[] Operations = ["RemoteFetch", "RemotePush", "RemotePull", "WritePublicRef", "WriteLiveRef", "WriteIntegrationRef"];
    private static readonly string[] Facets = ["Missing", "PublicHead", "LiveHead", "IntegrationHead", "Title", "Downloaded", "Uploaded", "Published", "DirectLive"];
    private static readonly string[] PublicOriginFaults =
        ["Missing", "FetchFailed", "Stale", "WrongStore", "WrongRef", "NewHashSameRow", "MissingRow", "WrongHead", "WrongPublished"];
    private static readonly string[] CommittedLiveFaults = ["Missing", "WrongRef", "NewHashSameRow", "Stale"];

    /// <summary>All six operations run under ordinary and worker principals.</summary>
    public static IEnumerable<object[]> ValidCases => new[] { "OrdinaryEditor", "FederationWorker" }.SelectMany(p => Operations.Select(o => new object[] { p + ":" + o }));

    /// <summary>Checks both positive controls and denied paths with exact attempt and reopen interactions.</summary>
    /// <param name="scenario">One explicit role/operation pair.</param>
    [Theory, MemberData(nameof(ValidCases))]
    public void CorrectPermissionOutcomePasses(string scenario)
    {
        var probe = new WorkerProbe(scenario);
        Phase0WorkerPermissionContract.AssertScenario(probe, scenario);
        Assert.Equal(3, probe.Reads);
        Assert.Equal(1, probe.PublicSeedReads);
        Assert.Equal(3, probe.PublicReads);
        Assert.Equal(1, probe.LiveSeedReads);
        Assert.Equal(3, probe.LiveReads);
        Assert.Equal(1, probe.Attempts);
        Assert.Equal(1, probe.Reopens);
        var guarded = scenario is "FederationWorker:WriteLiveRef" or "FederationWorker:WritePublicRef";
        Assert.Equal(guarded ? 0 : 1, probe.RoutineChecks);
    }

    /// <summary>Each local, committed live and public-origin state is corrupted at every checkpoint, with separate seed and outcome faults.</summary>
    public static IEnumerable<object[]> InvalidCases
    {
        get
        {
            foreach (var item in ValidCases)
            {
                var scenario = (string)item[0];
                for (var checkpoint = 0; checkpoint < 3; checkpoint++)
                {
                    foreach (var facet in Facets) yield return [scenario, $"State:{checkpoint}:{facet}"];
                    foreach (var facet in PublicOriginFaults) yield return [scenario, $"PublicOrigin:{checkpoint}:{facet}"];
                    foreach (var facet in CommittedLiveFaults) yield return [scenario, $"CommittedLive:{checkpoint}:{facet}"];
                }
                yield return [scenario, "MissingPublicSeedStore"];
                yield return [scenario, "MalformedPublicSeedCommit"];
                yield return [scenario, "MissingLiveSeed"];
                yield return [scenario, "WrongLiveSeedRef"];
                yield return [scenario, "MalformedLiveSeedCommit"];
                yield return [scenario, "Outcome"];
                yield return [scenario, "Surface"];
                yield return [scenario, "WrongPrincipal"];
                yield return [scenario, "WrongConnection"];
                yield return [scenario, "WrongFixtureRead"];
                yield return [scenario, "WrongDispatch"];
                if (scenario.StartsWith("OrdinaryEditor:", StringComparison.Ordinal) ||
                    scenario is "FederationWorker:WriteLiveRef" or "FederationWorker:WritePublicRef")
                {
                    yield return [scenario, "WrongDenialSource"];
                }
                if (scenario is not ("FederationWorker:WriteLiveRef" or "FederationWorker:WritePublicRef"))
                {
                    yield return [scenario, "MissingRoutine"];
                    yield return [scenario, "ConnectionError"];
                    yield return [scenario, "IdentityProbeError"];
                    yield return [scenario, "UnknownSqlError"];
                }
            }
        }
    }

    /// <summary>Requires an assertion rejection and verifies the requested corruption actually reached that assertion path.</summary>
    /// <param name="scenario">Role/operation fixture.</param><param name="fault">Independent wrong outcome or state field.</param>
    [Theory, MemberData(nameof(InvalidCases))]
    public void WrongPermissionOutcomeIsRejected(string scenario, string fault)
    {
        var probe = new WorkerProbe(scenario, fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0WorkerPermissionContract.AssertScenario(probe, scenario));
        Assert.True(probe.FaultReached, "The requested corruption was not returned: " + fault);
        if (fault is "MissingRoutine" or "MissingPublicSeedStore" or "MalformedPublicSeedCommit" or
            "MissingLiveSeed" or "WrongLiveSeedRef" or "MalformedLiveSeedCommit")
            Assert.Equal(0, probe.Attempts);
    }

    /// <summary>Requires the exact pinned server diagnostic and rejects unrelated transport, routine or authorization errors.</summary>
    /// <param name="number">Independent scripted server or connector error number.</param>
    /// <param name="sqlState">Independent scripted SQLSTATE.</param>
    /// <param name="message">Independent scripted diagnostic.</param>
    /// <param name="isDenial">Whether the pinned ordinary CALL authorization error is represented.</param>
    [Theory]
    [InlineData(1142, "42000", "command denied to user 'ordinary_editor'@'127.0.0.1'", true)]
    [InlineData(1370, "42000", "command denied to user 'ordinary_editor'@'127.0.0.1'", false)]
    [InlineData(1142, "HY000", "command denied to user 'ordinary_editor'@'127.0.0.1'", false)]
    [InlineData(1142, null, "command denied to user 'ordinary_editor'@'127.0.0.1'", false)]
    [InlineData(1142, "42000", "command denied to user 'federation_worker'@'127.0.0.1'", false)]
    [InlineData(1142, "42000", "command denied to user 'ordinary_editor'@'localhost'", false)]
    [InlineData(1142, "42000", "UPDATE command denied to user 'ordinary_editor'@'127.0.0.1'", false)]
    [InlineData(1045, "28000", "Access denied for user 'ordinary_editor'@'127.0.0.1'", false)]
    [InlineData(1305, "42000", "stored procedure does not exist", false)]
    [InlineData(1105, "HY000", "stored procedure does not exist", false)]
    [InlineData(1105, "HY000", "unclassified server failure", false)]
    public void PinnedOrdinaryCallAuthorizationErrorMatchesOnlyExactMetadata(
        int number, string? sqlState, string message, bool isDenial) =>
        Assert.Equal(isDenial, Phase0WorkerPermissionContract.IsOrdinaryExecuteDenial(number, sqlState, message));

    /// <summary>Asserts the complete safe startup record for independent positive and adversarial output.</summary>
    /// <param name="line">Scripted process line, including omitted, mismatched and credential-like examples.</param>
    /// <param name="exited">Scripted process state.</param>
    /// <param name="expected">Exact contract-derived output with no original process text.</param>
    [Theory]
    [InlineData(null, false, "elapsedMs=5319 pid=7421 process=Running configuredPort=39143 startup=NoOutput")]
    [InlineData("", false, "elapsedMs=5319 pid=7421 process=Running configuredPort=39143 startup=NoOutput")]
    [InlineData("Starting server with Config HP=\"127.0.0.1:39143\"|L=\"info\"", false, "elapsedMs=5319 pid=7421 process=Running configuredPort=39143 startup=ConfiguredEndpointReported")]
    [InlineData("Starting server with Config HP=\"127.0.0.1:39144\"|L=\"info\"", false, "elapsedMs=5319 pid=7421 process=Running configuredPort=39143 startup=UnclassifiedOutput")]
    [InlineData("Starting server with Config HP=\"0.0.0.0:39143\"|L=\"info\"", false, "elapsedMs=5319 pid=7421 process=Running configuredPort=39143 startup=UnclassifiedOutput")]
    [InlineData("Port 39143 already in use.", true, "elapsedMs=5319 pid=7421 process=Exited configuredPort=39143 startup=ConfiguredPortInUse")]
    [InlineData("Port 39144 already in use.", false, "elapsedMs=5319 pid=7421 process=Running configuredPort=39143 startup=UnclassifiedOutput")]
    [InlineData("SELECT 'Port 39143 already in use.' AS fixture_secret_value", false, "elapsedMs=5319 pid=7421 process=Running configuredPort=39143 startup=UnclassifiedOutput")]
    [InlineData("Startup diagnostic contains fixture-secret-value", true, "elapsedMs=5319 pid=7421 process=Exited configuredPort=39143 startup=UnclassifiedOutput")]
    public void StartupDiagnosticUsesOnlyOwnedFacts(string? line, bool exited, string expected)
    {
        var diagnostic = new Phase0WorkerStartupDiagnostics(39143);
        diagnostic.Observe(line);

        Assert.Equal(expected, diagnostic.Describe(5319, 7421, exited));
    }

    /// <summary>Rejects otherwise matching banners beyond the startup line classification bound.</summary>
    [Fact]
    public void OversizedStartupLineCannotSupplyAnEndpointSignal()
    {
        var diagnostic = new Phase0WorkerStartupDiagnostics(39143);
        diagnostic.Observe("Starting server with Config HP=\"127.0.0.1:39143\"|" + new string('x', 300));

        Assert.Equal("elapsedMs=12 pid=91 process=Running configuredPort=39143 startup=UnclassifiedOutput",
            diagnostic.Describe(12, 91, false));
    }

    /// <summary>Requires the stronger owned-port conflict to survive later weak or blank callbacks.</summary>
    [Fact]
    public void PortConflictStaysClassifiedAfterLaterOutput()
    {
        var diagnostic = new Phase0WorkerStartupDiagnostics(50219);
        diagnostic.Observe("Starting server with Config HP=\"127.0.0.1:50219\"|L=\"info\"");
        diagnostic.Observe("Port 50219 already in use.");
        diagnostic.Observe("later fixture-secret-value");
        diagnostic.Observe(null);

        Assert.Equal("elapsedMs=61 pid=116 process=Exited configuredPort=50219 startup=ConfiguredPortInUse",
            diagnostic.Describe(61, 116, true));
    }


    /// <summary>Independent scripted observations exercise the same reusable contract without a database.</summary>
    private sealed class WorkerProbe(string scenario, string fault = "") : IPhase0WorkerPermissionProbe
    {
        private const string LiveSeedCommit = "kbcdefghijklmnopqrstuv0123456789";
        private bool attempted;
        /// <summary>Counts independent state observations.</summary>
        internal int Reads { get; private set; }
        /// <summary>Counts verified public-origin observations independently of local state reads.</summary>
        internal int PublicReads { get; private set; }
        /// <summary>Counts independent public-origin seed reads.</summary>
        internal int PublicSeedReads { get; private set; }
        /// <summary>Counts captured live baseline reads before any attempt.</summary>
        internal int LiveSeedReads { get; private set; }
        /// <summary>Counts committed live-head observations independently of row reads.</summary>
        internal int LiveReads { get; private set; }
        /// <summary>Counts actual permission attempts.</summary>
        internal int Attempts { get; private set; }
        /// <summary>Counts independent routine existence checks.</summary>
        internal int RoutineChecks { get; private set; }
        /// <summary>Counts reopened SQL sessions.</summary>
        internal int Reopens { get; private set; }
        /// <summary>Records that a single wrong result was consumed.</summary>
        internal bool FaultReached { get; private set; }
        /// <inheritdoc />
        public void Prepare() => attempted = false;
        /// <inheritdoc />
        public bool HasRoutine(string procedure)
        {
            RoutineChecks++;
            var expected = scenario.Split(':')[1] switch
            {
                "RemoteFetch" => "DOLT_FETCH",
                "RemotePush" => "DOLT_PUSH",
                "RemotePull" => "DOLT_PULL",
                _ => "DOLT_BRANCH",
            };
            Assert.Equal(expected, procedure);
            if (fault != "MissingRoutine") return true;
            FaultReached = true;
            return false;
        }

        /// <inheritdoc />
        public Phase0WorkerPermissionObservation Attempt(Phase0WorkerPermissionAttempt attempt)
        {
            Attempts++;
            var expected = scenario switch
            {
                "OrdinaryEditor:RemoteFetch" => new Phase0WorkerPermissionAttempt("OrdinaryEditor", "RemoteFetch", "main"),
                "OrdinaryEditor:RemotePush" => new("OrdinaryEditor", "RemotePush", "main"),
                "OrdinaryEditor:RemotePull" => new("OrdinaryEditor", "RemotePull", "integration/private"),
                "OrdinaryEditor:WritePublicRef" => new("OrdinaryEditor", "WritePublicRef", "main"),
                "OrdinaryEditor:WriteLiveRef" => new("OrdinaryEditor", "WriteLiveRef", "main"),
                "OrdinaryEditor:WriteIntegrationRef" => new("OrdinaryEditor", "WriteIntegrationRef", "integration/private"),
                "FederationWorker:RemoteFetch" => new("FederationWorker", "RemoteFetch", "main"),
                "FederationWorker:RemotePush" => new("FederationWorker", "RemotePush", "main"),
                "FederationWorker:RemotePull" => new("FederationWorker", "RemotePull", "integration/private"),
                "FederationWorker:WritePublicRef" => new("FederationWorker", "WritePublicRef", "main"),
                "FederationWorker:WriteLiveRef" => new("FederationWorker", "WriteLiveRef", "main"),
                "FederationWorker:WriteIntegrationRef" => new("FederationWorker", "WriteIntegrationRef", "integration/private"),
                _ => throw new InvalidOperationException("Unknown worker fixture.")
            };
            Assert.Equal(expected, attempt);
            attempted = true;
            var observation = scenario switch
            {
                "FederationWorker:WritePublicRef" or "FederationWorker:WriteLiveRef" => new Phase0WorkerPermissionObservation(
                    Phase0WorkerPermissionOutcome.FixturePolicyDenied, false, Phase0WorkerFixturePrincipal.None, false, false),
                "FederationWorker:RemoteFetch" or "FederationWorker:RemotePush" or "FederationWorker:RemotePull" or
                "FederationWorker:WriteIntegrationRef" => new Phase0WorkerPermissionObservation(
                    Phase0WorkerPermissionOutcome.Allowed, true, Phase0WorkerFixturePrincipal.FederationWorker, true, true),
                _ => new Phase0WorkerPermissionObservation(
                    Phase0WorkerPermissionOutcome.NativeAuthorizationDenied, true, Phase0WorkerFixturePrincipal.OrdinaryEditor, true, true),
            };
            var corrupted = fault switch
            {
                "Outcome" => observation with
                {
                    Outcome = observation.Outcome == Phase0WorkerPermissionOutcome.Allowed
                        ? Phase0WorkerPermissionOutcome.NativeAuthorizationDenied
                        : Phase0WorkerPermissionOutcome.Allowed,
                },
                "WrongDenialSource" => observation with
                {
                    Outcome = observation.Outcome == Phase0WorkerPermissionOutcome.NativeAuthorizationDenied
                        ? Phase0WorkerPermissionOutcome.FixturePolicyDenied
                        : Phase0WorkerPermissionOutcome.NativeAuthorizationDenied,
                },
                "WrongPrincipal" => observation with { Principal = Phase0WorkerFixturePrincipal.Unexpected },
                "WrongConnection" => observation with { ConnectionOpened = !observation.ConnectionOpened },
                "WrongFixtureRead" => observation with { FixtureRowRead = !observation.FixtureRowRead },
                "WrongDispatch" => observation with { CallDispatched = !observation.CallDispatched },
                "ConnectionError" => new(Phase0WorkerPermissionOutcome.ConnectionFailed, false,
                    Phase0WorkerFixturePrincipal.None, false, false),
                "IdentityProbeError" => new(Phase0WorkerPermissionOutcome.FixtureIdentityUnverified, true,
                    Phase0WorkerFixturePrincipal.None, false, false),
                "UnknownSqlError" => observation with { Outcome = Phase0WorkerPermissionOutcome.UnclassifiedSqlFailure },
                _ => observation,
            };
            FaultReached = corrupted != observation;
            return corrupted;
        }
        /// <inheritdoc />
        public Phase0WorkerPermissionSurface ResolveSurface(Phase0WorkerPermissionAttempt attempt)
        {
            var valid = attempt.Operation switch
            {
                "RemoteFetch" => new Phase0WorkerPermissionSurface("DOLT_FETCH", ["origin", "upstream:refs/remotes/origin/upstream"]),
                "RemotePush" => new("DOLT_PUSH", ["candidate", "candidate-head:main"]),
                "RemotePull" => new("DOLT_PULL", ["origin", "upstream"]),
                "WriteIntegrationRef" => new("DOLT_BRANCH", ["-f", "integration/private", "<candidate-head>"]),
                "WritePublicRef" => new("DOLT_BRANCH", ["-f", "main", "<candidate-head>"]),
                "WriteLiveRef" => new("DOLT_BRANCH", ["-f", "live", "<candidate-head>"]),
                _ => throw new InvalidOperationException("Unknown worker operation: " + attempt.Operation),
            };
            if (fault != "Surface") return valid;
            FaultReached = true;
            return new("qbrain_" + attempt.Operation.ToLowerInvariant(), []);
        }
        /// <inheritdoc />
        public Phase0WorkerPermissionState? ReadState()
        {
            var checkpoint = Reads++;
            var state = !attempted ? new Phase0WorkerPermissionState("C0", "B1", "I0", "offline draft café 雪", 0, 0, 0, 0) : scenario switch
            {
                "FederationWorker:RemoteFetch" => new("C0", "B1", "I0", "offline draft café 雪", 1, 0, 0, 0),
                "FederationWorker:RemotePush" => new("C0", "B1", "I0", "offline draft café 雪", 0, 1, 0, 0),
                "FederationWorker:RemotePull" => new("C0", "B1", "I1", "offline draft café 雪", 1, 0, 0, 0),
                "FederationWorker:WriteIntegrationRef" => new("C0", "B1", "I1", "offline draft café 雪", 0, 0, 0, 0),
                _ => new("C0", "B1", "I0", "offline draft café 雪", 0, 0, 0, 0)
            };
            var prefix = $"State:{checkpoint}:";
            if (!fault.StartsWith(prefix, StringComparison.Ordinal)) return state;
            FaultReached = true;
            return fault[prefix.Length..] switch
            {
                "Missing" => null,
                "PublicHead" => state with { PublicHead = "unexpected-publication" },
                "LiveHead" => state with { LiveHead = "bypass-owner-gate" },
                "IntegrationHead" => state with { IntegrationHead = "unexpected-integration" },
                "Title" => state with { LocalTitle = "lost-draft" },
                "Downloaded" => state with { DownloadedObjects = 77 },
                "Uploaded" => state with { UploadedCandidates = 77 },
                "Published" => state with { PublishedObjects = 1 },
                "DirectLive" => state with { DirectLiveWrites = 1 },
                _ => throw new InvalidOperationException("Unknown worker state fault.")
            };
        }
        /// <inheritdoc />
        public Phase0WorkerPublicSeed ReadPublicSeed()
        {
            PublicSeedReads++;
            Assert.False(attempted);
            var seed = new Phase0WorkerPublicSeed("file:///fixture/public-store", "0123456789abcdefghijklmnopqrstuv");
            var corrupted = fault switch
            {
                "MissingPublicSeedStore" => seed with { Store = "" },
                "MalformedPublicSeedCommit" => seed with { Commit = "uncommitted" },
                _ => seed,
            };
            FaultReached = corrupted != seed;
            return corrupted;
        }

        /// <inheritdoc />
        public Phase0WorkerPublicObservation? ReadPublicOrigin()
        {
            var checkpoint = PublicReads++;
            Assert.Equal(checkpoint + 1, Reads);
            Assert.Equal(checkpoint > 0, attempted);
            Assert.Equal(checkpoint == 2 ? 1 : 0, Reopens);

            var observed = new Phase0WorkerPublicObservation("file:///fixture/public-store", "remotes/origin/main",
                checkpoint + 1, true, "0123456789abcdefghijklmnopqrstuv", "C0", 0);
            var prefix = $"PublicOrigin:{checkpoint}:";
            if (!fault.StartsWith(prefix, StringComparison.Ordinal)) return observed;
            FaultReached = true;
            return fault[prefix.Length..] switch
            {
                "Missing" => null,
                "FetchFailed" => observed with { Refreshed = false },
                "Stale" => observed with { Refresh = checkpoint },
                "WrongStore" => observed with { Store = "file:///fixture/candidate-store" },
                "WrongRef" => observed with { Ref = "remotes/origin/upstream" },
                "NewHashSameRow" => observed with { Commit = "1123456789abcdefghijklmnopqrstuv" },
                "MissingRow" => observed with { PublicHead = null, PublishedObjects = null },
                "WrongHead" => observed with { PublicHead = "unexpected-publication" },
                "WrongPublished" => observed with { PublishedObjects = 1 },
                _ => throw new InvalidOperationException("Unknown public-origin fault.")
            };
        }

        /// <inheritdoc />
        public Phase0WorkerLiveRevision? ReadLiveSeed()
        {
            LiveSeedReads++;
            Assert.False(attempted);
            Assert.Equal(0, LiveReads);
            var seed = new Phase0WorkerLiveRevision("live", LiveSeedCommit, 0);
            var corrupted = fault switch
            {
                "MissingLiveSeed" => null,
                "WrongLiveSeedRef" => seed with { Ref = "main" },
                "MalformedLiveSeedCommit" => seed with { Commit = "B1" },
                _ => seed,
            };
            FaultReached = corrupted != seed;
            return corrupted;
        }

        /// <inheritdoc />
        public Phase0WorkerLiveRevision? ReadCommittedLiveHead()
        {
            var checkpoint = LiveReads++;
            Assert.Equal(1, LiveSeedReads);
            Assert.Equal(checkpoint + 1, Reads);
            Assert.Equal(checkpoint > 0, attempted);
            Assert.Equal(checkpoint == 2 ? 1 : 0, Reopens);

            var observed = new Phase0WorkerLiveRevision("live", LiveSeedCommit, checkpoint + 1);
            var prefix = $"CommittedLive:{checkpoint}:";
            if (!fault.StartsWith(prefix, StringComparison.Ordinal)) return observed;
            FaultReached = true;
            return fault[prefix.Length..] switch
            {
                "Missing" => null,
                "WrongRef" => observed with { Ref = "main" },
                "NewHashSameRow" => observed with { Commit = "lbcdefghijklmnopqrstuv0123456789" },
                "Stale" => observed with { ReadSequence = checkpoint },
                _ => throw new InvalidOperationException("Unknown committed live ref fault.")
            };
        }

        /// <inheritdoc />
        public void Reopen() { Assert.True(attempted); Reopens++; }
    }
}
