using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Verifies the approved disposable Windows service lifecycle and H/A/B provisioning through the common oracles.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008; FR-MCP-186 ac-RealHostAcceptanceMatrix;
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. This opt-in case requires the retained LocalService clean exit.
/// 2026-11-26: require the approved WinSW 2.14.0 x64 hash for the clean gate and each native peer.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmSqlTests(ITestOutputHelper output)
{
    /// <summary>Runs the unchanged fixture and lifecycle assertions on exact Windows SCM and independent SQL reads.</summary>
    [Fact]
    public void ThreeOwnedPeersKeepOriginalSqlAndRefsAcrossWindowsScmLifecycle()
    {
        var cleanId = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK008_CLEAN_RUN_ID");
        var sqlId = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK008_SQL_RUN_ID");
        Assert.Matches(@"\A[a-f0-9]{12}\z", cleanId ?? "");
        Assert.Matches(@"\A[a-f0-9]{12}\z", sqlId ?? "");
        Assert.NotEqual(cleanId, sqlId);
        using var gate = JsonDocument.Parse(File.ReadAllText($"{ScmSqlProbe.Results}/{cleanId}/clean-exit.json"));
        Assert.Equal(Phase0Task008WindowsScmCandidateContract.WinSwSha256,
            gate.RootElement.GetProperty("winSwSha256").GetString());
        Assert.True(gate.RootElement.GetProperty("qualified").GetBoolean());
        Assert.True(gate.RootElement.GetProperty("serviceUnregistered").GetBoolean());
        Assert.True(gate.RootElement.GetProperty("ownedProcessesAbsent").GetBoolean());
        Assert.True(gate.RootElement.GetProperty("eventSourceAbsent").GetBoolean());
        using var probe = new ScmSqlProbe(sqlId!, output);
        Phase0FixtureProvisioningContract.AssertIsolatedThreePeerLifecycle(probe, probe.Root);
        foreach (var peer in probe.Peers)
        {
            probe.Select(peer);
            Phase0HostLifecycleContract.AssertLifecycle(probe,
                new Phase0HostPolicy(sqlId!, peer.Service, "NT AUTHORITY/LocalService", "Manual",
                    Phase0Task008WindowsScmCandidateContract.WinSwSha256,
                    [10000, 20000, 60000], 60000, ["seed-observation.json", "initial-dolt-output.log"]));
        }
    }
}

/// <summary>Runs the separate exact R12 retirement gate through Nuke TestGroups.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Preflight all three stopped peers before removing any registration.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmRetirementTests(ITestOutputHelper output)
{
    /// <summary>Previews and then unregisters only the exact retired run while retaining all fixture files.</summary>
    [Fact]
    public async Task RetiresOnlyObservedStoppedR12RegistrationAsync()
    {
        const string retiredId = "398e1e62ff55";
        Assert.Equal(retiredId, Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK008_SQL_RUN_ID"));
        var root = $"{ScmSqlProbe.Results}/{retiredId}";
        string[] suffixes = ["H", "A", "B"];
        foreach (var suffix in suffixes)
        {
            var service = $"QBrainDoltPh0{retiredId}{suffix}";
            using var proof = await Phase0Task008WindowsScmScript.RunSqlRetirementAsync(retiredId, suffix, true, output);
            Phase0Task008WindowsScmRegistrationContract.AssertRetirement(
                proof.RootElement, root, service, $"{root}/tools/{suffix}/{service}.exe");
        }

        var errors = new List<Exception>();
        foreach (var suffix in suffixes)
        {
            try
            {
                using var receipt = await Phase0Task008WindowsScmScript.RunSqlRetirementAsync(retiredId, suffix, false, output);
                var result = receipt.RootElement;
                Assert.Equal("Absent", result.GetProperty("state").GetString());
                Assert.Equal(0, result.GetProperty("wrapperCount").GetInt32());
                Assert.Equal(0, result.GetProperty("childCount").GetInt32());
                Assert.True(result.GetProperty("eventSourceAbsent").GetBoolean());
            }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count > 0) { throw new AggregateException("Exact R12 retirement findings.", errors); }
    }
}

/// <summary>Binds the live regression receipt to the same registration oracle as the mock gate.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, TR-MCP-FEDERATION-013 and TEST-MCP-234. The ordinary
/// verification reads the byte-pinned native failed-run TRX and never starts an SCM operation.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmRegistrationReceiptsTests
{
    /// <summary>Checks the exact retained native service fields against the corrected adapter mapping.</summary>
    [Fact]
    public void RetainedNativeServiceRowsBindWithoutRunningScm()
    {
        const string trx = "E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527/task008-scm-sql-398e1e62ff55.trx";
        using var evidence = File.OpenRead(trx);
        Assert.Equal("4828CA1605C136F800702E33126FABBB5B5C8A4268A57FB2BDB428A08B5FBA99",
            Convert.ToHexString(SHA256.HashData(evidence)));
        evidence.Position = 0;
        var xml = XDocument.Load(evidence);
        var stdout = Assert.Single(xml.Descendants(), item => item.Name.LocalName == "StdOut" &&
            item.Parent?.Parent?.Name.LocalName == "UnitTestResult").Value;
        var payload = Assert.Single(stdout.Split('\n', StringSplitOptions.TrimEntries),
            line => line.StartsWith("{\"root\":", StringComparison.Ordinal) && line.Contains("\"peers\":[", StringComparison.Ordinal));
        using var json = JsonDocument.Parse(payload);
        string[] expected = ["QBrainDoltPh0398e1e62ff55H", "QBrainDoltPh0398e1e62ff55A", "QBrainDoltPh0398e1e62ff55B"];
        var observed = Phase0Task008WindowsScmRegistrationContract.ReadRegistration(
            json.RootElement, $"{ScmSqlProbe.Results}/398e1e62ff55", expected);
        Assert.Equal(expected, observed.Keys);
        Assert.All(observed.Values, value =>
        {
            Assert.Equal("NT AUTHORITY/LocalService", value.Account);
            Assert.Equal("Manual", value.StartMode);
            Assert.Equal(Phase0Task008WindowsScmCandidateContract.WinSwSha256, value.BinaryHash);
            Assert.Equal([10000, 20000, 60000], value.RecoveryDelaysMs);
            Assert.False(value.RebootsMachine);
        });
    }
}

/// <summary>Adapts run-owned Windows observations to the unchanged Task008 host and fixture assertion contracts.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008; FR-MCP-186 ac-RealHostAcceptanceMatrix;
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Uses independent SQL/ref reads and actual SCM status.</remarks>
internal sealed class ScmSqlProbe : IPhase0FixtureProvisioningProbe, IPhase0HostLifecycleProbe, IDisposable
{
    internal const string Results = "E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527/TestResults";
    private readonly string runId;
    private readonly ITestOutputHelper output;
    private readonly IReadOnlyDictionary<string, Phase0HostConfiguration> configuration;
    private readonly List<TcpListener> reservations = [];
    private readonly List<Phase0FixturePeer> provisioned = [];
    private Peer selected;
    private long? stopElapsed;
    private bool forced;
    private long? recoveryElapsed;
    private string? failedChild;

    /// <summary>Reserves distinct loopback ports and registers the three stopped run-owned peers through Nuke.</summary>
    internal ScmSqlProbe(string runId, ITestOutputHelper output)
    {
        this.runId = runId;
        this.output = output;
        Root = $"{Results}/{runId}";
        try
        {
            foreach (var suffix in new[] { "H", "A", "B" })
            {
                var reservation = new TcpListener(IPAddress.Loopback, 0);
                reservation.Start();
                reservations.Add(reservation);
            }
            Peers = new[] { "H", "A", "B" }.Select((suffix, i) => new Peer(suffix, Root, runId,
                ((IPEndPoint)reservations[i].LocalEndpoint).Port)).ToArray();
            selected = Peers[0];
            var ports = string.Join(',', Peers.Select(peer => peer.Port.ToString(CultureInfo.InvariantCulture)));
            if (Directory.Exists(Root) || File.Exists(Root))
            {
                throw new InvalidDataException("The selected SQL run root already exists.");
            }
            Action[] compensation = Peers.Select(peer => new Action(() => CompensateInitializationPeer(peer))).ToArray();
            configuration = Phase0Task008WindowsScmRegistrationContract.Initialize(() =>
            {
                using var receipt = Phase0Task008WindowsScmScript.RunSqlAsync(runId, "Initialize", "H", ports,
                    whatIf: false, output).GetAwaiter().GetResult();
                return Phase0Task008WindowsScmRegistrationContract.ReadRegistration(
                    receipt.RootElement, Root, Peers.Select(peer => peer.Service).ToArray());
            }, compensation);
        }
        catch
        {
            foreach (var reservation in reservations) { reservation.Stop(); }
            throw;
        }
    }

    /// <summary>Releases partial registration only when the captured run still owns its exact port lease.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-008, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    private void CompensateInitializationPeer(Peer peer)
    {
        var lease = $"{Root}/ports.json";
        if (!File.Exists(lease)) { return; }
        if ((File.GetAttributes(lease) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(Root) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Refusing constructor cleanup of a reparse SQL port lease.");
        }
        using var document = JsonDocument.Parse(File.ReadAllText(lease));
        var rows = document.RootElement.EnumerateArray().ToArray();
        if (rows.Length != Peers.Count || !Peers.All(expected => rows.Count(row =>
            row.GetProperty("suffix").GetString() == expected.Suffix &&
            row.GetProperty("port").GetInt32() == expected.Port) == 1))
        {
            throw new InvalidDataException("Refusing constructor cleanup of a different SQL port lease.");
        }
        using var receipt = Phase0Task008WindowsScmScript.RunSqlAsync(
            runId, "Unregister", peer.Suffix, ports: null, whatIf: false, output).GetAwaiter().GetResult();
        Assert.Equal("Absent", receipt.RootElement.GetProperty("state").GetString());
        Assert.True(receipt.RootElement.GetProperty("eventSourceAbsent").GetBoolean());
    }

    /// <summary>Gets the exact registered test root.</summary>
    internal string Root { get; }

    /// <summary>Gets the three distinct registered logical peers.</summary>
    internal IReadOnlyList<Peer> Peers { get; }

    /// <summary>Selects one previously registered peer for the existing host assertion contract.</summary>
    internal void Select(Peer peer)
    {
        selected = peer;
        stopElapsed = recoveryElapsed = null;
        forced = false;
        failedChild = null;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string>? ReadUnrelatedProjects()
    {
        using var receipt = Run("Unrelated");
        return receipt.RootElement.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetString()!, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public IReadOnlyList<Phase0FixturePeer>? Provision(string runRoot)
    {
        Assert.Equal(Root, runRoot);
        for (var i = 0; i < Peers.Count; i++)
        {
            Select(Peers[i]);
            reservations[i].Stop();
            Start();
            SeedStore(selected);
            using var receipt = Run("Read");
            var state = receipt.RootElement;
            _ = AssertOwnedProcessChain(state);
            var listener = Assert.Single(state.GetProperty("listeners").EnumerateArray());
            using var connection = OpenSql(selected, selected.Database);
            var database = Assert.IsType<string>(Query(connection, "SELECT DATABASE()"));
            provisioned.Add(new Phase0FixturePeer(selected.Name, database, selected.Root,
                listener.GetProperty("LocalAddress").GetString()!, listener.GetProperty("LocalPort").GetInt32(),
                state.GetProperty("child").GetProperty("pid").GetInt32(), state.GetProperty("ready").GetBoolean(),
                ProductionEnrolled: false));
        }
        return provisioned.ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<Phase0FixturePeer>? StopAndRead()
    {
        foreach (var peer in Peers)
        {
            Select(peer);
            StopGracefully();
            Assert.False(forced);
            Assert.InRange(stopElapsed!.Value, 0, 60000);
            using var receipt = Run("Read");
            Assert.Equal("Stopped", receipt.RootElement.GetProperty("state").GetString());
            Assert.Equal(0, receipt.RootElement.GetProperty("childCount").GetInt32());
            Assert.Equal(0, receipt.RootElement.GetProperty("wrapperCount").GetInt32());
        }
        return provisioned.Select(peer => peer with { IsRunning = false }).ToArray();
    }

    /// <inheritdoc />
    public void Prepare(Phase0HostPolicy policy)
    {
        Assert.Equal(selected.Service, policy.ServiceName);
        Assert.Equal(runId, policy.Owner);
        Assert.Equal("Stopped", ReadState()?.State);
    }

    /// <inheritdoc />
    public Phase0HostConfiguration? ReadConfiguration() => configuration[selected.Service];

    /// <inheritdoc />
    public Phase0HostState? ReadState()
    {
        using var receipt = Run("Read");
        var actual = receipt.RootElement;
        var state = actual.GetProperty("state").GetString()!;
        var processes = string.Equals(state, "Running", StringComparison.Ordinal)
            ? AssertOwnedProcessChain(actual)
            : [];
        Assert.Equal(processes.Count,
            actual.GetProperty("wrapperCount").GetInt32() + actual.GetProperty("childCount").GetInt32());
        var store = processes.Count > 0 ? ReadOnlineStore(selected) : ReadOfflineStore(selected);
        var artifacts = new[] { "seed-observation.json", "initial-dolt-output.log" }.ToDictionary(key => key, key =>
        {
            using var input = File.OpenRead($"{selected.Root}/{key}");
            return Convert.ToHexString(SHA256.HashData(input));
        }, StringComparer.Ordinal);
        return new Phase0HostState(actual.GetProperty("registered").GetBoolean(), state, processes,
            store.Marker, store.Head, artifacts, ReadUnrelatedProjects(), stopElapsed, forced, recoveryElapsed, failedChild);
    }

    /// <inheritdoc />
    public void Start()
    {
        using var receipt = Run("Start");
        _ = AssertOwnedProcessChain(receipt.RootElement);
    }

    /// <inheritdoc />
    public void StopGracefully()
    {
        using var receipt = Run("Stop");
        stopElapsed = receipt.RootElement.GetProperty("elapsed").GetInt64();
        forced = receipt.RootElement.GetProperty("forced").GetBoolean();
    }

    /// <inheritdoc />
    public void FailChildAndWait(int ordinal)
    {
        Assert.InRange(ordinal, 0, 2);
        using var receipt = Run("Recover");
        var result = receipt.RootElement;
        recoveryElapsed = result.GetProperty("elapsed").GetInt64();
        _ = AssertOwnedProcessChain(result.GetProperty("state"));
        failedChild = Phase0Task008WindowsScmAncestryContract.ToProcess(
            ReadProcessObservation(result.GetProperty("failedChild")), "dolt", null).Identity;
    }

    /// <inheritdoc />
    public void Unregister()
    {
        using var receipt = Run("Unregister");
        Assert.Equal("Absent", receipt.RootElement.GetProperty("state").GetString());
    }

    /// <summary>Unregisters every owned service even if an earlier assertion failed.</summary>
    public void Dispose()
    {
        var errors = new List<Exception>();
        foreach (var reservation in reservations) { reservation.Stop(); }
        foreach (var peer in Peers)
        {
            Select(peer);
            try { Unregister(); }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count > 0) { throw new AggregateException("Task008 exact SCM cleanup findings.", errors); }
    }

    /// <summary>Runs one step through the test-owned PowerShell adapter.</summary>
    private JsonDocument Run(string operation)
        => Phase0Task008WindowsScmScript.RunSqlAsync(runId, operation, selected.Suffix, ports: null,
            whatIf: false, output).GetAwaiter().GetResult();

    /// <summary>Binds the exact staged-image process graph captured for the current SCM observation.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-008, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// Retain a naturally nested WinSW process as a real helper in the shared lifecycle graph.</remarks>
    private IReadOnlyList<Phase0HostProcess> AssertOwnedProcessChain(JsonElement state)
    {
        Assert.True(state.GetProperty("ready").GetBoolean(), state.ToString());
        var wrappers = state.GetProperty("wrappers").EnumerateArray().Select(ReadProcessObservation).ToArray();
        Assert.Equal(state.GetProperty("wrapperCount").GetInt32(), wrappers.Length);
        Assert.Equal(1, state.GetProperty("childCount").GetInt32());
        var toolRoot = $"{Root}/tools/{selected.Suffix}";
        return Phase0Task008WindowsScmAncestryContract.Bind(state.GetProperty("scmPid").GetInt32(),
            wrappers, ReadProcessObservation(state.GetProperty("child")), runId,
            $"{toolRoot}/{selected.Service}.exe", $"{toolRoot}/dolt.exe");
    }

    /// <summary>Reads the checked process identity and original parent PID from the native receipt.</summary>
    private static Task008ProcessObservation ReadProcessObservation(JsonElement observation)
        => observation.Deserialize<Task008ProcessObservation>(JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing exact process observation.");

    /// <summary>Creates original committed fixture data and an unpublished local reference, then checks an independent read.</summary>
    private void SeedStore(Peer peer)
    {
        using (var initial = OpenSql(peer, database: null))
        {
            Query(initial, $"CREATE DATABASE {peer.Database}");
        }
        using (var db = OpenSql(peer, peer.Database))
        {
            Query(db, "CREATE TABLE evidence (id INT PRIMARY KEY, marker VARCHAR(32) NOT NULL)");
            using var insert = db.CreateCommand();
            insert.CommandText = "INSERT INTO evidence VALUES (1,@marker)";
            insert.Parameters.AddWithValue("@marker", $"{runId}-{peer.Suffix}");
            Assert.Equal(1, insert.ExecuteNonQuery());
            Query(db, "CALL DOLT_ADD('.')");
            Query(db, "CALL DOLT_COMMIT('--author', 'Task008 <task008@localhost>', '-m', 'Task008 owned seed')");
            var main = Assert.IsType<string>(Query(db, "SELECT DOLT_HASHOF('HEAD')"));
            Query(db, "CALL DOLT_CHECKOUT('-b', 'retained_fixture')");
            Query(db, "CREATE TABLE retained_note (id INT PRIMARY KEY)");
            Query(db, "CALL DOLT_ADD('.')");
            Query(db, "CALL DOLT_COMMIT('--author', 'Task008 <task008@localhost>', '-m', 'Task008 unpublished local ref')");
            Assert.NotEqual(main, Query(db, "SELECT DOLT_HASHOF('HEAD')"));
            Query(db, "CALL DOLT_CHECKOUT('main')");
        }
        var observed = ReadOnlineStore(peer);
        Assert.Equal($"{runId}-{peer.Suffix}", observed.Marker);
        Assert.Matches(@"\A[0-9a-v]{32}\z", observed.Head);
        File.WriteAllText($"{peer.Root}/seed-observation.json", JsonSerializer.Serialize(observed));
        File.Copy($"{peer.Root}/logs/{peer.Service}.out.log", $"{peer.Root}/initial-dolt-output.log");
    }

    /// <summary>Requeries the data and unpublished head through the observed service endpoint.</summary>
    private static StoreSnapshot ReadOnlineStore(Peer peer)
    {
        using var db = OpenSql(peer, peer.Database);
        return new StoreSnapshot(Assert.IsType<string>(Query(db, "SELECT marker FROM evidence WHERE id=1")),
            Assert.IsType<string>(Query(db, "SELECT DOLT_HASHOF('retained_fixture')")));
    }

    /// <summary>Independently reopens the original on-disk database after exact service release.</summary>
    private static StoreSnapshot ReadOfflineStore(Peer peer)
    {
        var start = new ProcessStartInfo($"{peer.Tools}/dolt.exe")
        {
            WorkingDirectory = $"{peer.Root}/store/{peer.Database}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.Environment["DOLT_ROOT_PATH"] = $"{peer.Root}/profile";
        foreach (var arg in new[] { "sql", "-r", "csv", "-q",
                     "SELECT marker, DOLT_HASHOF('retained_fixture') FROM evidence WHERE id=1" })
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start);
        Assert.NotNull(process);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(20_000), "Timed out reopening the stopped exact fixture.");
        Assert.True(process.ExitCode == 0, stderr.GetAwaiter().GetResult());
        var lines = stdout.GetAwaiter().GetResult().Split('\n', StringSplitOptions.TrimEntries |
            StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        var fields = lines[1].Split(',');
        Assert.Equal(2, fields.Length);
        return new StoreSnapshot(fields[0], fields[1]);
    }

    /// <summary>Uses only the run-owned credential record and exact loopback endpoint.</summary>
    private static MySqlConnection OpenSql(Peer peer, string? database)
    {
        var document = XDocument.Load($"{peer.Tools}/{peer.Service}.xml");
        var environment = Assert.Single(document.Root!.Elements("env"),
            item => string.Equals((string?)item.Attribute("name"), "DOLT_ROOT_PASSWORD", StringComparison.Ordinal));
        var address = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1", Port = (uint)peer.Port, UserID = "root",
            Password = (string?)environment.Attribute("value"), Database = database ?? "",
            Pooling = false, SslMode = MySqlSslMode.None, ConnectionTimeout = 5,
        };
        var result = new MySqlConnection(address.ConnectionString);
        try { result.Open(); return result; }
        catch { result.Dispose(); throw; }
    }

    /// <summary>Runs a stock SQL query against the selected disposable connection.</summary>
    private static object? Query(MySqlConnection connection, string text)
    {
        using var command = connection.CreateCommand();
        command.CommandText = text;
        return command.ExecuteScalar();
    }

    /// <summary>A SQL-observed value and unpublished ref obtained from the actual stored contents.</summary>
    private sealed record StoreSnapshot(string Marker, string Head);

    /// <summary>One exact run-scoped logical identity and its reserved endpoint.</summary>
    internal sealed record Peer(string Suffix, string RunRoot, string RunId, int Port)
    {
        /// <summary>Gets the logical fixture name.</summary>
        internal string Name => $"FED-ATLAS-{Suffix}";

        /// <summary>Gets the exact SCM service name.</summary>
        internal string Service => $"QBrainDoltPh0{RunId}{Suffix}";

        /// <summary>Gets the original peer root.</summary>
        internal string Root => $"{RunRoot}/{Name}";

        /// <summary>Gets the private pinned executable directory.</summary>
        internal string Tools => $"{RunRoot}/tools/{Suffix}";

        /// <summary>Gets the isolated database identifier.</summary>
        internal string Database => $"task008_{Suffix.ToLowerInvariant()}";
    }
}
