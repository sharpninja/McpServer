using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Observes an ordered older-backup recovery across disposable native stores and a loopback ingress.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12; FR-MCP-179 ac-HubRestoreFromOlderBackup;
/// TR-MCP-FEDERATION-006/008; TEST-MCP-227. The operational stores are representative fixture projections.
/// 2026-12-04: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006 and TEST-MCP-227.
/// Runs the same independently observed restore sequence on Linux.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsRestoreTests(ITestOutputHelper output)
{
    /// <summary>Binds the pinned nine restore checkpoints to independent observed provider and socket state.</summary>
    [Fact]
    public void ReopensOlderBackupAndFencesBeforeRecoveringRetainedAncestry()
    {
        var ownership = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK007_HUB_OWNERSHIP");
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Supply the Nuke-owned Dolt receipt.");
        using var fixture = new NativeRestoreProbe(new Phase0Task004NativeStateStore(ownership), output);
        var inputs = fixture.Seed();
        Phase0OperationsReadinessContract.AssertRestoreOrdering(fixture, OperatingSystem.IsWindows() ? "PAYTON-LEGION2" : "LAB-OMARCHY", inputs);
    }

    /// <summary>Owns the private source, restored target, retained node and representative local checkpoint stores.</summary>
    private sealed class NativeRestoreProbe(Phase0Task004NativeStateStore stores, ITestOutputHelper output)
        : IPhase0OperationsReadinessProbe, IDisposable
    {
        private const string Original = "oldhub";
        private const string Restored = "restoredhub";
        private const string Node = "retainednode";
        private const string Unrelated = "other";
        private const string AuditEvent = "LG/evt-1 retained node audit event";
        private static readonly Guid OldEpoch = Guid.Parse("11000000-0000-0000-0000-000000000001");
        private static readonly (string Domain, string Store)[] Components =
        [
            ("control", "control"), ("audit", "audit"), ("outbox", "outbox"), ("identity-config", "idconfig"),
            ("identity-operational", "idoperations"), ("permissions", "permissions")
        ];
        private readonly List<Phase0RestoreCheckpoint> trace = [];
        private readonly Dictionary<string, (string Path, string Hash)> backups = new(StringComparer.Ordinal);
        private readonly List<string> originalFiles = [];
        private readonly Dictionary<string, string> nativeArchive = new(StringComparer.Ordinal);
        private readonly List<string> historyOperations = [];
        private readonly HashSet<string> retainedHistory = new(StringComparer.Ordinal);
        private string hub = Original;
        private string localPrefix = string.Empty;
        private string olderArchive = string.Empty;
        private string common = string.Empty;
        private string retained = string.Empty;
        private string reportCode = string.Empty;
        private int reportStatus = 200;
        private bool ancestryVerified;
        private WebApplication? ingress;
        private Uri? address;

        /// <summary>Freezes older history and six local snapshots before the remembered hub generation advances.</summary>
        internal Phase0OperationsInputs Seed()
        {
            stores.CreateDoltDatabase(Original);
            using (var source = stores.OpenDolt(Original))
            {
                Execute(source, "CREATE TABLE witness (id INT PRIMARY KEY, note VARCHAR(64) NOT NULL)");
                Execute(source, "INSERT INTO witness VALUES (1,'C0')");
                Commit(source, "C0");
                common = ReadText(source, "SELECT DOLT_HASHOF('HEAD')");
                var archive = Directory.CreateDirectory(Path.Combine(stores.ControlRoot, "older-dolt"));
                olderArchive = new Uri(archive.FullName).AbsoluteUri;
                Assert.Equal(0L, ScalarNumber(source, "CALL DOLT_BACKUP('sync-url', @p0)", olderArchive));
                foreach (var path in Directory.EnumerateFiles(archive.FullName, "*", SearchOption.AllDirectories))
                    nativeArchive.Add(path, HashFile(path));
                Assert.NotEmpty(nativeArchive);
            }

            stores.CloneDoltDatabase(Original, Node);
            using (var node = stores.OpenDolt(Node))
            {
                Execute(node, "UPDATE witness SET note='A1' WHERE id=1");
                Commit(node, "A1");
                retained = ReadText(node, "SELECT DOLT_HASHOF('HEAD')");
                Assert.NotEqual(common, retained);
                Assert.Equal(common, ReadText(node, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0", retained));
                retainedHistory.UnionWith(ReadStrings(node, "SELECT commit_hash FROM dolt_log"));
            }

            stores.CreateDoltDatabase(Unrelated);
            using (var other = stores.OpenDolt(Unrelated))
            {
                Execute(other, "CREATE TABLE witness (id INT PRIMARY KEY, note VARCHAR(64) NOT NULL)");
                Execute(other, "INSERT INTO witness VALUES (1,'X0')");
                Commit(other, "X0");
            }

            foreach (var component in Components)
            {
                using var live = stores.OpenLocal(component.Store, create: true);
                originalFiles.Add(live.DataSource);
                Execute(live, "CREATE TABLE entries (id TEXT PRIMARY KEY, value TEXT NOT NULL) STRICT");
                Execute(live, "INSERT INTO entries VALUES ('E0', @p0)", component.Domain + " at generation 40");
                if (component.Store == "control")
                {
                    Execute(live, "CREATE TABLE checkpoint (singleton INTEGER PRIMARY KEY CHECK(singleton=1), epoch TEXT NOT NULL, generation INTEGER NOT NULL) STRICT");
                    Execute(live, "INSERT INTO checkpoint VALUES (1,@p0,40)", OldEpoch.ToString());
                }

                var path = Path.Combine(stores.ControlRoot, component.Store + "-checkpoint.sqlite");
                using (var snapshot = OpenSnapshot(path, SqliteOpenMode.ReadWriteCreate))
                    live.BackupDatabase(snapshot);
                backups.Add(component.Domain, (path, HashFile(path)));
            }

            using (var control = stores.OpenLocal("control"))
                Assert.Equal(1, Execute(control, "UPDATE checkpoint SET generation=90 WHERE singleton=1 AND generation=40"));
            using (var nodeAudit = stores.OpenLocal("nodeaudit", create: true))
            {
                Execute(nodeAudit, "CREATE TABLE entries (id TEXT PRIMARY KEY, value TEXT NOT NULL) STRICT");
                Execute(nodeAudit, "INSERT INTO entries VALUES ('E1', @p0)", AuditEvent);
            }

            return new("", 0, 0, OriginalFingerprint(), Fingerprint(Unrelated), null!, "");
        }

        /// <inheritdoc />
        public void Prepare(string host)
        {
            Assert.Equal(host, Environment.MachineName);
            StartIngress();
            Assert.True(IngressListening());
        }

        /// <inheritdoc />
        public void RestoreOlderBackup()
        {
            StopIngress();
            Capture("ingress-disabled", $"listener closed {address!.Port}");

            using (var source = stores.OpenDolt(Original))
            {
                Assert.EndsWith("_" + Original, source.Database, StringComparison.Ordinal);
                var targetDatabase = source.Database[..^Original.Length] + Restored;
                Assert.Equal(0L, ScalarNumber(source, "CALL DOLT_BACKUP('restore', @p0, @p1)", olderArchive, targetDatabase));
            }
            foreach (var component in Components)
            {
                var backup = backups[component.Domain];
                using var snapshot = OpenSnapshot(backup.Path, SqliteOpenMode.ReadOnly);
                using var target = stores.OpenLocal("new" + component.Store, create: true);
                snapshot.BackupDatabase(target);
            }

            hub = Restored;
            localPrefix = "new";
            Capture("checkpoints-restored", "DOLT_BACKUP restore and six SQLite BackupDatabase readbacks");

            var epoch = Guid.NewGuid();
            using (var control = OpenCurrent("control"))
                Assert.Equal(1, Execute(control, "UPDATE checkpoint SET epoch=@p0 WHERE singleton=1 AND generation=40 AND epoch=@p1", epoch.ToString(), OldEpoch.ToString()));
            Capture("epoch-persisted", $"reopened control row {epoch}");

            Assert.Equal(common, ReadHead(hub));
            Assert.Equal(retained, ReadHead(Node));
            Capture("heads-verified", $"native refs {common}/{retained}");

            StartIngress();
            using var client = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };
            Assert.Equal("ready", client.GetStringAsync("/ready").GetAwaiter().GetResult());
            Capture("listeners-open", $"loopback /ready {address!.Port}");

            using (var response = client.PostAsJsonAsync("/report", new RestoreReport(OldEpoch, 91)).GetAwaiter().GetResult())
            {
                reportStatus = (int)response.StatusCode;
                reportCode = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            Capture("old-report-rejected", $"loopback POST /report {reportStatus}/{reportCode}");
            reportStatus = 200;
            reportCode = string.Empty;

            RecoverAncestry(epoch);
            Capture("ancestry-recovered", $"native exact parent {common}, fetched and fast-forwarded {retained}");

            using (var nodeAudit = stores.OpenLocal("nodeaudit"))
            using (var replica = OpenCurrent("audit"))
            {
                var body = ReadText(nodeAudit, "SELECT value FROM entries WHERE id='E1'");
                Assert.Equal(1, Execute(replica, "INSERT INTO entries VALUES ('E1',@p0) ON CONFLICT(id) DO NOTHING", body));
                Assert.Equal(0, Execute(replica, "INSERT INTO entries VALUES ('E1',@p0) ON CONFLICT(id) DO NOTHING", body));
            }
            Capture("audit-reconciled", "permanent-node E1 inserted and replay deduplicated");

            var previousAddress = address!;
            StopIngress();
            Assert.False(IngressListening());
            StartIngress();
            using var reopened = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };
            Assert.Equal("ready", reopened.GetStringAsync("/ready").GetAwaiter().GetResult());
            Capture("reopened", $"native SQL stores reopened, loopback {previousAddress.Port} closed and {address!.Port} verified");
        }

        /// <inheritdoc />
        public IReadOnlyList<Phase0RestoreCheckpoint> ReadRestoreTrace() => trace.AsReadOnly();

        /// <inheritdoc />
        public Phase0ScaleReport? RunScale() => throw new NotSupportedException("This probe exercises B12 restore only.");

        /// <inheritdoc />
        public Phase0ScaleCapture? ReadScaleCapture() => throw new NotSupportedException("This probe exercises B12 restore only.");

        /// <inheritdoc />
        public Phase0PublicTrust? ReadPublicTrust() => throw new NotSupportedException("This probe exercises B12 restore only.");

        /// <inheritdoc />
        public Phase0SecretResponse? PreviewAndHandleDisclosure(string canary) => throw new NotSupportedException("This probe exercises B12 restore only.");

        /// <inheritdoc />
        public void Dispose() => StopIngress();

        /// <summary>Captures independently reopened providers, live socket state, and physical backup hashes.</summary>
        private void Capture(string stage, string operation)
        {
            Guid epoch;
            long generation;
            using (var control = OpenCurrent("control"))
            {
                epoch = Guid.Parse(ReadText(control, "SELECT epoch FROM checkpoint WHERE singleton=1"));
                generation = ScalarNumber(control, "SELECT generation FROM checkpoint WHERE singleton=1");
            }
            string[] auditIds;
            using (var audit = OpenCurrent("audit"))
            {
                auditIds = ReadStrings(audit, "SELECT id FROM entries ORDER BY id");
                if (auditIds.Contains("E1"))
                    Assert.Equal(AuditEvent, ReadText(audit, "SELECT value FROM entries WHERE id='E1'"));
            }
            using var hubReader = stores.OpenDolt(hub);
            var hubHead = ReadText(hubReader, "SELECT DOLT_HASHOF('HEAD')");
            var nodeHead = ReadHead(Node);
            var newHistory = ReadStrings(hubReader, "SELECT commit_hash FROM dolt_log").Count(hash => !retainedHistory.Contains(hash));
            var componentList = new List<string>();
            foreach (var component in Components)
            {
                using var reader = OpenCurrent(component.Store);
                Assert.Equal(component.Domain + " at generation 40", ReadText(reader, "SELECT value FROM entries WHERE id='E0'"));
                var backup = backups[component.Domain];
                Assert.Equal(backup.Hash, HashFile(backup.Path));
                componentList.Add(component.Domain);
            }
            Assert.All(nativeArchive, pair => Assert.Equal(pair.Value, HashFile(pair.Key)));
            componentList.Add("objects-refs");
            var forceResets = historyOperations.Count(item => item.Contains("DOLT_RESET", StringComparison.OrdinalIgnoreCase)
                || item.Contains("--force", StringComparison.OrdinalIgnoreCase));
            var checkpoint = new Phase0RestoreCheckpoint(stage, IngressListening(), epoch, generation,
                Alias(hubHead), Alias(nodeHead), auditIds, componentList.ToArray(), ancestryVerified, forceResets, newHistory,
                reportStatus, reportCode.Length == 0 ? null : reportCode, OriginalFingerprint(), Fingerprint(Unrelated), operation);
            trace.Add(checkpoint);
            var localBackups = backups.Select(pair => new { domain = pair.Key, path = pair.Value.Path, sha256 = pair.Value.Hash });
            output.WriteLine(JsonSerializer.Serialize(new { checkpoint, hubHead, nodeHead, nativeArchive, localBackups, historyOperations, socket = address }));
        }

        /// <summary>Fetches from a temporary file remote, confirms native ancestry, then promotes by a fast-forward.</summary>
        private void RecoverAncestry(Guid epoch)
        {
            var remote = new Uri(Directory.CreateDirectory(Path.Combine(stores.ControlRoot, "retained-remote")).FullName).AbsoluteUri;
            using (var node = stores.OpenDolt(Node))
            {
                History(node, "CALL DOLT_REMOTE('add','retained',@p0)", remote);
                History(node, "CALL DOLT_PUSH('retained','main')");
            }
            using (var restored = stores.OpenDolt(hub))
            {
                History(restored, "CALL DOLT_REMOTE('add','retained',@p0)", remote);
                History(restored, "CALL DOLT_FETCH('retained')");
                History(restored, "CALL DOLT_BRANCH('incoming','retained/main')");
                using (var incoming = stores.OpenDolt(hub))
                {
                    History(incoming, "CALL DOLT_CHECKOUT('incoming')");
                    var fetched = ReadText(incoming, "SELECT DOLT_HASHOF('HEAD')");
                    Assert.Equal(retained, fetched);
                    Assert.Equal(common, ReadText(incoming, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0", fetched));
                }
                Assert.Equal(common, ReadText(restored, "SELECT DOLT_HASHOF('HEAD')"));
                History(restored, "CALL DOLT_MERGE('--ff-only','incoming')");
                Assert.Equal(retained, ReadText(restored, "SELECT DOLT_HASHOF('HEAD')"));
            }

            using var control = OpenCurrent("control");
            Assert.Equal(1, Execute(control, "UPDATE checkpoint SET generation=generation+1 WHERE singleton=1 AND epoch=@p0 AND generation=40", epoch.ToString()));
            ancestryVerified = true;
        }

        /// <summary>Starts the observed loopback listener and applies delayed reports only against the persisted epoch.</summary>
        private void StartIngress()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(configuration => configuration.Listen(IPAddress.Loopback, 0));
            ingress = builder.Build();
            ingress.MapGet("/ready", () => "ready");
            ingress.MapPost("/report", (RestoreReport report) =>
            {
                using var control = OpenCurrent("control");
                var applied = Execute(control, "UPDATE checkpoint SET generation=@p0 WHERE singleton=1 AND epoch=@p1 AND generation<@p0",
                    report.Generation, report.Epoch.ToString());
                var currentEpoch = Guid.Parse(ReadText(control, "SELECT epoch FROM checkpoint WHERE singleton=1"));
                if (currentEpoch != report.Epoch)
                    return Results.Text("hub_epoch_changed", statusCode: 409);
                return applied == 1 ? Results.Ok() : Results.NoContent();
            });
            ingress.StartAsync().GetAwaiter().GetResult();
            address = new Uri(Assert.Single(ingress.Urls));
            Assert.Equal(IPAddress.Loopback.ToString(), address.Host);
        }

        /// <summary>Closes the owned listener and verifies its port is gone before any restore can run.</summary>
        private void StopIngress()
        {
            if (ingress is null)
                return;
            ingress.StopAsync().GetAwaiter().GetResult();
            ingress.DisposeAsync().AsTask().GetAwaiter().GetResult();
            ingress = null;
            Assert.False(IngressListening());
        }

        /// <summary>Reads the fixture endpoint's bind from the operating system's listener table.</summary>
        private bool IngressListening() => address is not null && IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(listener => listener.Equals(new IPEndPoint(IPAddress.Loopback, address.Port)));

        /// <summary>Opens one current local component independently of the restore writer.</summary>
        private SqliteConnection OpenCurrent(string store) => stores.OpenLocal(localPrefix + store);

        /// <summary>Opens a named archive with the specified permissions and disabled pooling.</summary>
        private static SqliteConnection OpenSnapshot(string path, SqliteOpenMode mode)
        {
            var snapshot = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ConnectionString);
            snapshot.Open();
            return snapshot;
        }

        /// <summary>Independently combines original head/working fingerprints and original local files' retained bytes.</summary>
        private string OriginalFingerprint() => Fingerprint(Original) + "/" + string.Join("/", originalFiles.Select(HashFile));

        /// <summary>Reads the branch, working set and exact history identities of a protected repository.</summary>
        private string Fingerprint(string suffix)
        {
            using var reader = stores.OpenDolt(suffix);
            return ReadText(reader, "SELECT DOLT_HASHOF('HEAD')") + "/" + ReadText(reader, "SELECT DOLT_HASHOF_DB('WORKING')")
                + "/" + string.Join("/", ReadStrings(reader, "SELECT commit_hash FROM dolt_log ORDER BY commit_hash"));
        }

        /// <summary>Reads an exact native commit hash from a fresh connection.</summary>
        private string ReadHead(string repository)
        {
            using var reader = stores.OpenDolt(repository);
            return ReadText(reader, "SELECT DOLT_HASHOF('HEAD')");
        }

        /// <summary>Maps only the independently frozen engine hashes to the shared fixture's fixed labels.</summary>
        private string Alias(string hash) => hash == common ? "C0" : hash == retained ? "A1" : hash;

        /// <summary>Executes and records the actual native history operation, without logging arguments.</summary>
        private void History(DbConnection connection, string sql, params object[] input)
        {
            Execute(connection, sql, input);
            historyOperations.Add(sql);
        }

        /// <summary>Creates a fixture commit on its own connection before the restore's baseline.</summary>
        private static void Commit(DbConnection connection, string message)
            => Execute(connection, "CALL DOLT_COMMIT('-Am',@p0,'--author=Phase 0 Fixture <fixture@example.invalid>')", message);

        /// <summary>Executes an owned parameterized database command.</summary>
        private static int Execute(DbConnection connection, string sql, params object[] input)
        {
            using var command = Phase0Task004NativeStateStore.Command(connection, sql, input);
            return command.ExecuteNonQuery();
        }

        /// <summary>Observes a numeric scalar from a fresh command.</summary>
        private static long ScalarNumber(DbConnection connection, string sql, params object[] input)
        {
            using var command = Phase0Task004NativeStateStore.Command(connection, sql, input);
            return Convert.ToInt64(Assert.IsAssignableFrom<IConvertible>(command.ExecuteScalar()), CultureInfo.InvariantCulture);
        }

        /// <summary>Observes a textual scalar from a fresh command.</summary>
        private static string ReadText(DbConnection connection, string sql, params object[] input)
        {
            using var command = Phase0Task004NativeStateStore.Command(connection, sql, input);
            return Assert.IsType<string>(command.ExecuteScalar());
        }

        /// <summary>Observes all first-column values without keeping a provider connection in the trace.</summary>
        private static string[] ReadStrings(DbConnection connection, string sql)
        {
            using var command = Phase0Task004NativeStateStore.Command(connection, sql);
            using var reader = command.ExecuteReader();
            var values = new List<string>();
            while (reader.Read())
                values.Add(reader.GetString(0));
            return values.ToArray();
        }

        /// <summary>Hashes the unchanged recorded bytes of one native file.</summary>
        private static string HashFile(string path)
        {
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }

        /// <summary>Loopback-only disposable report input with the sender's remembered epoch and generation.</summary>
        private sealed record RestoreReport(Guid Epoch, int Generation);
    }
}
