using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

public sealed partial class Phase0Task006NativeOwnerCrashTests
{
    /// <summary>Runs the unchanged worker gate scenarios against the real Windows owner and a native Dolt transaction.</summary>
    /// <param name="scenario">The supplemental worker case.</param>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
    /// TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [Theory]
    [InlineData("b9-worker-fast-forward")]
    [InlineData("b9-worker-merge")]
    [InlineData("b9-worker-resolve")]
    [InlineData("b9-worker-schema")]
    [InlineData("b9-worker-recovery")]
    public void NativeWorkerRaceBindsUnchangedSupplement(string scenario)
    {
        using var probe = new WorkerRaceSupplementProbe(this);
        Phase0Task006SupplementContract.AssertScenario(scenario, probe);
    }

    /// <summary>Independently observes the original, held, after-edit and reopened state of the process-owned fixture.</summary>
    private sealed class WorkerRaceSupplementProbe(Phase0Task006NativeOwnerCrashTests host)
        : IPhase0Task006SupplementProbe, IDisposable
    {
        private const string Atlas = "workeratlas";
        private const string Other = "workerother";
        private const string Control = "workercontrol";
        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();
        private readonly List<Phase0Task006Frame> _frames = [];
        private Phase0Task006Command? _command;
        private string? _operation;
        private string? _directory;
        private string? _connection;
        private string? _controlFile;
        private string? _source;
        private string? _sourceOriginal;
        private string? _mutexName;
        private Process? _owner;
        private int _initialOwner;
        private WorkerData? _baseline;

        /// <inheritdoc />
        public void Prepare(Phase0Task006Command command)
        {
            _command = command;
            _operation = command.Scenario["b9-worker-".Length..];
            var evidence = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
            Assert.False(string.IsNullOrWhiteSpace(evidence));
            Assert.True(Path.IsPathFullyQualified(evidence));
            var run = Guid.NewGuid().ToString("N");
            _directory = Directory.CreateDirectory(Path.Combine(evidence, command.Scenario + "-" + run)).FullName;
            _mutexName = "Local\\QBrainAi.Phase0.Task006.Worker." + run;
            Seed(command);
            _baseline = Inspect();
            Assert.Equal(_baseline.PublicHead, _baseline.Head);
            Assert.Equal(_baseline.Staged, _baseline.Working);
            Assert.Equal(_baseline.Preview, _baseline.Working);
            Assert.Equal(_baseline.PreviewHead, _baseline.Head);
            _owner = Start("worker");
            _initialOwner = _owner.Id;
            _frames.Add(Capture("before", Read(_owner, "worker-ready")));
        }

        /// <inheritdoc />
        public void Execute(Phase0Task006Command command)
        {
            Assert.Equal(_command, command);
            var owner = Assert.IsType<Process>(_owner);
            Submit(owner, "edit");
            var edit = Read(owner, "owner-edit-admitted");
            Assert.Equal(1, edit.GetProperty("observation").GetProperty("editedRows").GetInt32());
            var baseline = Assert.IsType<WorkerData>(_baseline);
            Submit(owner, $"{baseline.Request}|{baseline.Operation}|{baseline.PreviewHead}|{baseline.Preview}");
            _frames.Add(Capture("held", Read(owner, "worker-held"), edit));
            Submit(owner, "release");
            _frames.Add(Capture("after", Read(owner, "worker-result")));
        }

        /// <inheritdoc />
        public Phase0Task006Frame[] ReadFrames() => _frames.ToArray();

        /// <inheritdoc />
        public Phase0Task006Frame ReopenAndRead()
        {
            Close();
            _owner = Start("worker-reopen");
            Assert.NotEqual(_initialOwner, _owner.Id);
            var frame = Capture("reopened", Read(_owner, "worker-reopened"));
            Close();
            return frame;
        }

        /// <summary>Creates the native live/public/feature identities and independently pinned worker preview.</summary>
        /// <param name="command">The existing exact worker scenario request.</param>
        private void Seed(Phase0Task006Command command)
        {
            _stores.CreateDoltDatabase(Atlas);
            _stores.CreateDoltDatabase(Other);
            string head;
            string preview;
            using (var atlas = _stores.OpenDolt(Atlas))
            {
                _connection = atlas.ConnectionString;
                host._sql.Read(atlas, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL)");
                host._sql.Read(atlas, "INSERT INTO todos VALUES ('T1','original'),('T2','protected')");
                head = host._sql.Commit(atlas, "C0");
                host._sql.Read(atlas, "CALL DOLT_BRANCH('public','main')");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('-b','feature/unpublished')");
                host._sql.Read(atlas, "UPDATE todos SET title='unpublished history' WHERE id='T2'");
                host._sql.Commit(atlas, "F1");
                host._sql.Read(atlas, "UPDATE todos SET title='other agent draft' WHERE id='T2'");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('main')");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('-b','worker/candidate')");
                host._sql.Read(atlas, "UPDATE todos SET title=@p0 WHERE id='T2'", _operation + " candidate");
                host._sql.Commit(atlas, "worker-proposal");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('main')");
                preview = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
            }

            using (var other = _stores.OpenDolt(Other))
            {
                host._sql.Read(other, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL)");
                host._sql.Read(other, "INSERT INTO todos VALUES ('other-T1','other project')");
                host._sql.Commit(other, "other project seed");
            }

            using (var original = _stores.OpenLocal("workersource", create: true))
            {
                _sourceOriginal = original.DataSource;
                Phase0Task004NativeStateStore.Execute(original, "CREATE TABLE todos(id TEXT PRIMARY KEY,title TEXT NOT NULL)");
                Phase0Task004NativeStateStore.Execute(original, "INSERT INTO todos VALUES ('T1','original'),('T2','protected')");
            }
            _source = Path.Combine(_directory!, "source.sqlite");
            File.Copy(_sourceOriginal, _source);
            Assert.Equal(FileDigest(_sourceOriginal), FileDigest(_source));

            using var control = _stores.OpenLocal(Control, create: true);
            _controlFile = control.DataSource;
            Phase0Task004NativeStateStore.Execute(control, """
                CREATE TABLE scope(project TEXT,branch TEXT,request TEXT PRIMARY KEY,session TEXT,operation TEXT,fence INTEGER,preview TEXT,head TEXT);
                CREATE TABLE observed_attempts(request TEXT PRIMARY KEY,owner_pid INTEGER,working TEXT,outcome TEXT);
                CREATE TABLE external_dispatches(id TEXT PRIMARY KEY);
                CREATE TABLE observed_sql(sequence INTEGER PRIMARY KEY,actor TEXT,access TEXT,statement TEXT);
                """);
            Phase0Task004NativeStateStore.Execute(control, "INSERT INTO scope VALUES (@p0,@p1,@p2,'agent1',@p3,4,@p4,@p5)",
                command.Project, command.Branch, command.Request.ToString(), _operation, preview, head);
        }

        /// <summary>Queries native main and feature roots, exact rows, protected scope and durable owner result without reusing the operation connection.</summary>
        /// <returns>Independently observed worker scenario state.</returns>
        private WorkerData Inspect()
        {
            using var atlas = _stores.OpenDolt(Atlas);
            var roots = Assert.Single(host._sql.Read(atlas, "SELECT HASHOF('HEAD'),DOLT_HASHOF_DB('STAGED'),DOLT_HASHOF_DB('WORKING')").Single());
            var rows = JsonSerializer.Serialize(host._sql.Read(atlas, "SELECT id,title FROM todos ORDER BY id").Single());
            var head = (string)roots[0]!;
            var refs = host._sql.Read(atlas, "SELECT name,hash FROM dolt_branches ORDER BY name").Single()
                .ToDictionary(row => (string)row[0]!, row => (string)row[1]!, StringComparer.Ordinal);
            var history = JsonSerializer.Serialize(host._sql.Read(atlas, "SELECT commit_hash,message FROM dolt_log").Single());
            var historyCount = int.Parse(host._sql.Cell(atlas, "SELECT COUNT(*) FROM dolt_log"), CultureInfo.InvariantCulture);
            host._sql.Read(atlas, "CALL DOLT_CHECKOUT('feature/unpublished')");
            var featureDraft = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
            using var other = _stores.OpenDolt(Other);
            var otherRows = JsonSerializer.Serialize(host._sql.Read(other, "SELECT id,title FROM todos ORDER BY id").Single());
            var otherRefs = JsonSerializer.Serialize(host._sql.Read(other, "SELECT name,hash FROM dolt_branches ORDER BY name").Single());
            using var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _source, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ConnectionString);
            source.Open();
            using var original = Phase0Task004NativeStateStore.Command(source, "SELECT title FROM todos WHERE id='T1'");
            Assert.Equal("original", original.ExecuteScalar());
            var readOnly = new SqliteConnectionStringBuilder(source.ConnectionString).Mode == SqliteOpenMode.ReadOnly;
            source.Close();
            Assert.Equal(FileDigest(_sourceOriginal!), FileDigest(_source!));

            using var control = _stores.OpenLocal(Control);
            using var read = Phase0Task004NativeStateStore.Command(control, """
                SELECT s.project,s.branch,s.request,s.session,s.operation,s.fence,s.preview,s.head,a.owner_pid,a.working,a.outcome,
                       (SELECT COUNT(*) FROM external_dispatches),
                       (SELECT COUNT(*) FROM observed_sql WHERE actor='owner-for-worker' AND access='write'),
                       (SELECT COUNT(*) FROM observed_sql WHERE actor='worker' AND access='write'),
                       (SELECT COUNT(*) FROM observed_sql WHERE actor='owner' AND access='write'),
                       (SELECT COUNT(*) FROM observed_sql WHERE actor='owner-for-worker' AND access='read')
                FROM scope s LEFT JOIN observed_attempts a ON a.request=s.request
                """);
            using var result = read.ExecuteReader();
            Assert.True(result.Read());
            var data = new WorkerData(result.GetString(0), result.GetString(1), result.GetString(2), result.GetString(3),
                result.GetString(4), result.GetInt64(5), result.GetString(6), result.GetString(7),
                result.IsDBNull(8) ? null : result.GetInt32(8), result.IsDBNull(9) ? null : result.GetString(9),
                result.IsDBNull(10) ? null : result.GetString(10), result.GetInt64(11), result.GetInt64(12), result.GetInt64(13),
                result.GetInt64(14), result.GetInt64(15), head, (string)roots[1]!, (string)roots[2]!, rows, refs["public"], refs["feature/unpublished"], featureDraft,
                JsonSerializer.Serialize(refs), history, historyCount, otherRows, otherRefs, FileDigest(_source!), readOnly);
            Assert.False(result.Read());
            return data;
        }

        /// <summary>Checks actual process/barrier evidence and binds observed native values into the fixed oracle frame.</summary>
        /// <param name="boundary">The current ordered checkpoint.</param>
        /// <param name="child">The complete receipt sent by the owner process.</param>
        /// <param name="edit">The prior native edit admission evidence, present at the held barrier.</param>
        /// <returns>The independently observed complete frame.</returns>
        private Phase0Task006Frame Capture(string boundary, JsonElement child, JsonElement? edit = null)
        {
            var actual = Inspect();
            var initial = Assert.IsType<WorkerData>(_baseline);
            Assert.Equal(initial, actual with { Working = initial.Working, Rows = initial.Rows, Outcome = null,
                Revalidated = null, OriginalOwner = null, OwnerWrites = 0, WorkerGateReads = 0 });
            Assert.Equal(boundary == "before" ? 0 : 1, actual.OwnerWrites);
            Assert.Equal(boundary is "after" or "reopened" ? 1 : 0, actual.WorkerGateReads);
            var observed = child.GetProperty("observation");
            var pid = child.GetProperty("processId").GetInt32();
            var held = observed.GetProperty("gateHeld").GetBoolean();
            var waiting = observed.GetProperty("waiting").GetBoolean();
            using var observedMutex = Mutex.OpenExisting(_mutexName!);
            Assert.False(observedMutex.WaitOne(0), "The owner must still hold its native mutex.");
            Assert.Equal(actual.Request, observed.GetProperty("requestId").GetString());
            Assert.Equal(actual.Operation, observed.GetProperty("operation").GetString());
            Assert.Equal(actual.Fence, observed.GetProperty("fence").GetInt64());
            Assert.Equal(actual.Preview, observed.GetProperty("preview").GetString());
            Assert.Equal(actual.PreviewHead, observed.GetProperty("head").GetString());
            var completed = actual.Revalidated is not null;
            Assert.Equal(boundary is "after" or "reopened", completed);
            if (completed)
            {
                var saved = observed.GetProperty("stored");
                Assert.Equal(_initialOwner, actual.OriginalOwner);
                Assert.Equal(actual.OriginalOwner, saved.GetProperty("OwnerPid").GetInt32());
                Assert.Equal(actual.Revalidated, saved.GetProperty("Working").GetString());
                Assert.Equal(actual.Outcome, saved.GetProperty("Outcome").GetString());
                Assert.Equal(actual.Working, actual.Revalidated);
                Assert.NotEqual(initial.Preview, actual.Working);
            }
            else
            {
                Assert.Equal(initial.Working, actual.Working);
            }

            if (observed.TryGetProperty("native", out var native))
            {
                Assert.Equal(actual.Head, native.GetProperty("Head").GetString());
                Assert.Equal(actual.Staged, native.GetProperty("Staged").GetString());
                Assert.Equal(actual.Working, native.GetProperty("Working").GetString());
            }

            var expectedRowsBefore = JsonSerializer.Serialize(new[] { new[] { "T1", "original" }, new[] { "T2", "protected" } });
            var expectedRowsAfter = JsonSerializer.Serialize(new[] { new[] { "T1", "admitted" }, new[] { "T2", "protected" } });
            var rowAlias = actual.Rows == expectedRowsBefore ? "rows-W1" : Alias(actual.Rows, expectedRowsAfter, "draft-W2");
            var workerRoot = completed ? actual.Revalidated! : actual.Preview;
            var owner = actual.OriginalOwner ?? pid;
            var facts = new Phase0Task006Fact[]
            {
                new("project","id",actual.Project), new("branch","id",actual.Branch),
                new("other.rows","hash",Alias(actual.OtherRows,initial.OtherRows,"other-rows-0")),
                new("other.refs","hash",Alias(actual.OtherRefs,initial.OtherRefs,"other-refs-0")),
                new("source.original","hash",Alias(actual.SourceHash,initial.SourceHash,"source-0")),
                new("source.retained","bool",Bool(File.Exists(_source) && File.Exists(_sourceOriginal))),
                new("source.readOnly","bool",Bool(actual.SourceReadOnly)), new("external.dispatches","int",Number(actual.Dispatches)),
                new("request.id","uuid",actual.Request), new("public.head","hash",Alias(actual.PublicHead,initial.Head,"C0")),
                new("feature.head","hash",Alias(actual.FeatureHead,initial.FeatureHead,"F1")), new("owner.session","id",actual.Session),
                new("owner.osIdentity","id",owner == _initialOwner ? "owner-process-1" : Number(owner)),
                new("live.head","hash",Alias(actual.Head,initial.Head,"C0")),
                new("history.newCommits","int",Number(actual.HistoryCount - initial.HistoryCount)),
                new("live.forceReset","int",actual.Refs == initial.Refs && actual.History == initial.History ? "0" : "1"),
                new("otherAgent.captured","int",actual.FeatureDraft == initial.FeatureDraft ? "0" : "1"),
                new("worker.operation","id",actual.Operation), new("gate.admittedEdit","bool",Bool(held && edit is not null)),
                new("worker.waiting","bool",Bool(waiting)), new("gate.ownerFence","int64",Number(actual.Fence)),
                new("worker.liveMutations","int",Number(actual.WorkerDispatches)), new("owner.rows","hash",rowAlias),
                new("worker.revalidatedWorkingSet","hash",workerRoot == initial.Working ? "W1" : Alias(workerRoot,actual.Working,"W2")),
                new("worker.outcome","id",actual.Outcome ?? "pending"),
                new("worker.directSqlLiveWrites","int",Number(actual.WorkerLiveSqlWrites))
            };

            var address = $"task006/{_command!.Scenario}/{boundary}";
            var assets = new[]
            {
                Retain(boundary + ".command.json", new { address, _command, control = _controlFile, origin = _initialOwner, observedPid = pid, edit }),
                Retain(boundary + ".response.json", child),
                Retain(boundary + ".query.json", new { address, actual, facts })
            };
            Retain(boundary + ".manifest.json", new { address, assets });
            return new Phase0Task006Frame(boundary, facts, address);
        }

        /// <summary>Starts the exclusive owner or reopened independent observer through the existing test helper.</summary>
        private Process Start(string mode) => host.StartOwner(mode, Path.Combine(_directory!, "atlas.owner.lock"), _mutexName!, _connection!,
            new Dictionary<string, string> { ["QBRAIN_TEST_FEDERATION_WORKER_CONTROL"] = _controlFile! });

        /// <summary>Verifies the emitting process identity and keeps its complete boundary envelope.</summary>
        private JsonElement Read(Process owner, string result) =>
            host.ReadOwnerAsync(owner, result).GetAwaiter().GetResult();

        /// <summary>Submits an edit barrier or a worker request carrying the previously persisted preview scope.</summary>
        private static void Submit(Process owner, string label)
        {
            owner.StandardInput.WriteLine(label);
            owner.StandardInput.Flush();
        }

        /// <summary>Releases and verifies exit of the precise owner before reopening the same fixture state.</summary>
        private void Close()
        {
            var owner = Assert.IsType<Process>(_owner);
            owner.StandardInput.Close();
            Assert.True(owner.WaitForExit((int)Deadline.TotalMilliseconds));
            Assert.Equal(0, owner.ExitCode);
            owner.Dispose();
            _owner = null;
        }

        /// <summary>Retains exact receipt bytes and verifies the resulting file independently.</summary>
        private object Retain(string name, object payload)
        {
            var path = Path.Combine(_directory!, name);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
            }
            var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            Assert.Equal(sha256, FileDigest(path));
            var reference = new { path, sha256 };
            host.ReportSupplement(JsonSerializer.Serialize(reference));
            return reference;
        }

        /// <summary>Aliases only matching independently observed native identities.</summary>
        private static string Alias(string value, string original, string alias) => value == original ? alias : value;

        /// <summary>Formats a measured native boolean as a typed canonical fact.</summary>
        private static string Bool(bool value) => value ? "true" : "false";

        /// <summary>Formats an observed count without locale-dependent changes.</summary>
        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>Hashes exact bytes of retained fixture evidence.</summary>
        private static string FileDigest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

        /// <inheritdoc />
        public void Dispose()
        {
            if (_owner is { } process)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    Assert.True(process.WaitForExit((int)Deadline.TotalMilliseconds));
                }
                process.Dispose();
            }
        }

        /// <summary>The independently queried SQL/SQLite state required at the four original worker boundaries.</summary>
        private sealed record WorkerData(string Project, string Branch, string Request, string Session, string Operation, long Fence,
            string Preview, string PreviewHead, int? OriginalOwner, string? Revalidated, string? Outcome, long Dispatches,
            long WorkerDispatches, long WorkerLiveSqlWrites, long OwnerWrites, long WorkerGateReads,
            string Head, string Staged, string Working, string Rows,
            string PublicHead, string FeatureHead, string FeatureDraft, string Refs, string History, int HistoryCount,
            string OtherRows, string OtherRefs, string SourceHash, bool SourceReadOnly);
    }
}
