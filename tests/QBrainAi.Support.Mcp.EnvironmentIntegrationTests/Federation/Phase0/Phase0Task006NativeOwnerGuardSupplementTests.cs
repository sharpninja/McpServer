using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

public sealed partial class Phase0Task006NativeOwnerCrashTests
{
    /// <summary>Runs all existing fenced admission and idempotency refusal assertions on the native test owner.</summary>
    /// <param name="scenario">The independently scripted supplemental guard case.</param>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-LeaseLostDuringWriteRejected and
    /// ac-CommitRetryReturnsSameHash, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [Theory]
    [InlineData("b9-stale-fence")]
    [InlineData("b9-stale-preview")]
    [InlineData("b9-dirty-takeover")]
    [InlineData("b9-request-conflict")]
    public void NativeOwnerGuardsBindUnchangedSupplement(string scenario)
    {
        using var probe = new OwnerGuardSupplementProbe(this);
        Phase0Task006SupplementContract.AssertScenario(scenario, probe);
    }

    /// <summary>Feeds persisted and independently reopened native guard facts through the existing assertion seam.</summary>
    private sealed class OwnerGuardSupplementProbe(Phase0Task006NativeOwnerCrashTests host)
        : IPhase0Task006SupplementProbe, IDisposable
    {
        private const string Atlas = "guardatlas";
        private const string Other = "guardother";
        private const string Control = "guardcontrol";
        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();
        private readonly List<Phase0Task006Frame> _frames = [];
        private Phase0Task006Command? _command;
        private string? _directory;
        private string? _connection;
        private string? _controlFile;
        private string? _source;
        private string? _sourceOriginal;
        private string? _mutex;
        private Process? _owner;
        private int _originalOwner;
        private string? _workingBeforeDraft;
        private GuardData? _baseline;

        /// <inheritdoc />
        public void Prepare(Phase0Task006Command command)
        {
            _command = command;
            var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
            Assert.False(string.IsNullOrWhiteSpace(root));
            Assert.True(Path.IsPathFullyQualified(root));
            var run = Guid.NewGuid().ToString("N");
            _directory = Directory.CreateDirectory(Path.Combine(root, command.Scenario + "-" + run)).FullName;
            _mutex = "Local\\QBrainAi.Phase0.Task006.Guard." + run;
            Seed(command);
            _baseline = Observe();
            Assert.Equal(_baseline.LiveHead, _baseline.PublicHead);
            Assert.Equal(_baseline.LiveHead, _baseline.OriginalResult);
            Assert.Equal(_workingBeforeDraft, _baseline.Staged);
            Assert.NotEqual(_baseline.Staged, _baseline.Working);
            Assert.Equal("draft", _baseline.DraftTitle);
            Assert.Equal(_baseline.OriginalParent, _baseline.HistoryParent);
            Assert.Contains("PayloadHash: " + _baseline.OriginalPayload, _baseline.HistoryMessage, StringComparison.Ordinal);

            _owner = Start("guard");
            _originalOwner = _owner.Id;
            _frames.Add(Capture("before", ObserveChild(_owner, "guard-ready")));
        }

        /// <inheritdoc />
        public void Execute(Phase0Task006Command command)
        {
            Assert.Equal(_command, command);
            var owner = Assert.IsType<Process>(_owner);
            Send(owner, "submit");
            _frames.Add(Capture("held", ObserveChild(owner, "guard-held")));
            Send(owner, "go");
            _frames.Add(Capture("after", ObserveChild(owner, "guard-result")));
        }

        /// <inheritdoc />
        public Phase0Task006Frame[] ReadFrames() => _frames.ToArray();

        /// <inheritdoc />
        public Phase0Task006Frame ReopenAndRead()
        {
            Close();
            _owner = Start("guard-reopen");
            Assert.NotEqual(_originalOwner, _owner.Id);
            var reopened = Capture("reopened", ObserveChild(_owner, "guard-reopened"));
            Close();
            return reopened;
        }

        /// <summary>Builds the immutable previous receipt tuple, a subsequent owner draft and protected unrelated state.</summary>
        /// <param name="command">The fixture's observed request address.</param>
        private void Seed(Phase0Task006Command command)
        {
            var payload = Digest("payload-1");
            _stores.CreateDoltDatabase(Atlas);
            _stores.CreateDoltDatabase(Other);
            string parent;
            string result;
            string working;
            using (var atlas = _stores.OpenDolt(Atlas))
            {
                _connection = atlas.ConnectionString;
                host._sql.Read(atlas, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL)");
                host._sql.Read(atlas, "INSERT INTO todos VALUES ('T1','base'), ('T2','protected')");
                parent = host._sql.Commit(atlas, "original-parent");
                host._sql.Read(atlas, "UPDATE todos SET title='payload-1' WHERE id='T1'");
                host._sql.Read(atlas, "CALL DOLT_ADD('-A')");
                host._sql.Read(atlas, "CALL DOLT_COMMIT('-m', @p0)",
                    $"C0\n\nRequestId: {command.Request}\nBranch: {command.Branch}\nParent: {parent}\nPayloadHash: {payload}");
                result = host._sql.Cell(atlas, "SELECT HASHOF('HEAD')");
                host._sql.Read(atlas, "CALL DOLT_BRANCH('public','main')");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('-b','feature/unpublished')");
                host._sql.Read(atlas, "UPDATE todos SET title='feature' WHERE id='T2'");
                host._sql.Commit(atlas, "F1");
                host._sql.Read(atlas, "UPDATE todos SET title='other agent protected draft' WHERE id='T2'");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('main')");
                _workingBeforeDraft = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
                host._sql.Read(atlas, "UPDATE todos SET title='draft' WHERE id='T1'");
                working = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
            }

            using (var other = _stores.OpenDolt(Other))
            {
                host._sql.Read(other, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL)");
                host._sql.Read(other, "INSERT INTO todos VALUES ('other-T1','other project')");
                host._sql.Commit(other, "independent-base");
            }

            using (var original = _stores.OpenLocal("guardseed", create: true))
            {
                _sourceOriginal = original.DataSource;
                Phase0Task004NativeStateStore.Execute(original, "CREATE TABLE todos(id TEXT PRIMARY KEY,title TEXT NOT NULL)");
                Phase0Task004NativeStateStore.Execute(original, "INSERT INTO todos VALUES ('T1','base'), ('T2','protected')");
            }
            _source = Path.Combine(_directory!, "source.sqlite");
            File.Copy(_sourceOriginal, _source);
            Assert.Equal(FileDigest(_sourceOriginal), FileDigest(_source));

            using var local = _stores.OpenLocal(Control, create: true);
            _controlFile = local.DataSource;
            Phase0Task004NativeStateStore.Execute(local, """
                CREATE TABLE scope(project TEXT,branch TEXT,request TEXT PRIMARY KEY,owner_session TEXT,fence INTEGER);
                CREATE TABLE request(project TEXT,branch TEXT,request TEXT PRIMARY KEY,session TEXT,fence INTEGER,preview TEXT,payload TEXT);
                CREATE TABLE original_receipt(request TEXT PRIMARY KEY,branch TEXT,parent TEXT,payload TEXT,hash TEXT);
                CREATE TABLE attempt(request TEXT PRIMARY KEY, owner_pid INTEGER, status INTEGER, code TEXT);
                CREATE TABLE external_dispatches(id TEXT PRIMARY KEY);
                """);
            Phase0Task004NativeStateStore.Execute(local, "INSERT INTO scope VALUES (@p0,@p1,@p2,'agent1',5)",
                command.Project, command.Branch, command.Request.ToString());
            Phase0Task004NativeStateStore.Execute(local, "INSERT INTO original_receipt VALUES (@p0,@p1,@p2,@p3,@p4)",
                command.Request.ToString(), command.Branch, parent, payload, result);
            Phase0Task004NativeStateStore.Execute(local, "INSERT INTO request VALUES (@p0,@p1,@p2,@p3,@p4,@p5,@p6)",
                command.Project, command.Branch, command.Request.ToString(), command.Scenario == "b9-dirty-takeover" ? "agent2" : "agent1",
                command.Scenario == "b9-stale-fence" ? 4 : 5, command.Scenario == "b9-stale-preview" ? _workingBeforeDraft : working,
                command.Scenario == "b9-request-conflict" ? Digest("payload-2") : payload);
        }

        /// <summary>Uses fresh native connections to observe rows, roots, history and the actual guarded SQLite request.</summary>
        /// <returns>Complete independent witness for retained facts.</returns>
        private GuardData Observe()
        {
            using var atlas = _stores.OpenDolt(Atlas);
            using var other = _stores.OpenDolt(Other);
            var refs = host._sql.Read(atlas, "SELECT name,hash FROM dolt_branches ORDER BY name").Single()
                .ToDictionary(row => (string)row[0]!, row => (string)row[1]!, StringComparer.Ordinal);
            var live = Assert.Single(host._sql.Read(atlas, "SELECT HASHOF('HEAD'), DOLT_HASHOF_DB('STAGED'), DOLT_HASHOF_DB('WORKING'), title FROM todos WHERE id='T1'").Single());
            var history = host._sql.Read(atlas, "SELECT commit_hash,message FROM dolt_log").Single();
            var historyParent = host._sql.Cell(atlas, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=HASHOF('HEAD')");
            host._sql.Read(atlas, "CALL DOLT_CHECKOUT('feature/unpublished')");
            var featureDraft = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
            var otherRows = JsonSerializer.Serialize(host._sql.Read(other, "SELECT id,title FROM todos ORDER BY id").Single());
            var otherRefs = JsonSerializer.Serialize(host._sql.Read(other, "SELECT name,hash FROM dolt_branches ORDER BY name").Single());
            using var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _source, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ConnectionString);
            source.Open();
            using var original = Phase0Task004NativeStateStore.Command(source, "SELECT title FROM todos WHERE id='T1'");
            Assert.Equal("base", original.ExecuteScalar());
            var sourceReadOnly = new SqliteConnectionStringBuilder(source.ConnectionString).Mode == SqliteOpenMode.ReadOnly;
            source.Close();
            Assert.Equal(FileDigest(_sourceOriginal!), FileDigest(_source!));

            using var local = _stores.OpenLocal(Control);
            using var context = Phase0Task004NativeStateStore.Command(local, """
                SELECT s.project,s.branch,s.request,s.owner_session,s.fence, q.session,q.fence,q.preview,q.payload,
                       r.parent,r.payload,r.hash,a.owner_pid,a.status,a.code,(SELECT COUNT(*) FROM external_dispatches)
                FROM scope s JOIN request q ON q.request=s.request
                JOIN original_receipt r ON r.request=s.request LEFT JOIN attempt a ON a.request=s.request
                """);
            using var row = context.ExecuteReader();
            Assert.True(row.Read());
            var observed = new GuardData(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetInt64(4),
                row.GetString(5), row.GetInt64(6), row.GetString(7), row.GetString(8), row.GetString(9), row.GetString(10), row.GetString(11),
                row.IsDBNull(12) ? null : row.GetInt32(12), row.IsDBNull(13) ? null : row.GetInt32(13), row.IsDBNull(14) ? null : row.GetString(14),
                row.GetInt64(15), (string)live[0]!, (string)live[1]!, (string)live[2]!, (string)live[3]!, refs["public"], refs["feature/unpublished"],
                featureDraft, historyParent, (string)Assert.Single(history, item => Equals(item[0], live[0]))[1]!, JsonSerializer.Serialize(history),
                JsonSerializer.Serialize(refs), history.Count, otherRows, otherRefs, FileDigest(_source!), sourceReadOnly);
            Assert.False(row.Read());
            return observed;
        }

        /// <summary>Compares independent data against the frozen native baseline and retains addressed scenario evidence.</summary>
        /// <param name="boundary">The actual barrier observed by the fixture supervisor.</param>
        /// <param name="child">The original or reopened owner's independent output envelope.</param>
        /// <returns>The frame passed to the unmodified behavioral oracle.</returns>
        private Phase0Task006Frame Capture(string boundary, JsonElement child)
        {
            var data = Observe();
            var baseline = Assert.IsType<GuardData>(_baseline);
            Assert.Equal(baseline, data with { ReplyOwner = null, ReplyStatus = null, ReplyCode = null });
            var childData = child.GetProperty("observation");
            var observedPid = child.GetProperty("processId").GetInt32();
            using var mutex = Mutex.OpenExisting(_mutex!);
            Assert.False(mutex.WaitOne(0), "The reporting owner must still hold its native mutex.");
            var denial = Assert.Throws<IOException>(() =>
            {
                using var competingHandle = new FileStream(Path.Combine(_directory!, "atlas.owner.lock"),
                    FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            });
            Assert.Equal(32, denial.HResult & ushort.MaxValue);
            if (boundary == "held")
            {
                Assert.Equal(data.Request, childData.GetProperty("targetRequest").GetString());
                Assert.Equal(data.RequestSession, childData.GetProperty("suppliedSession").GetString());
                Assert.Equal(data.RequestFence, childData.GetProperty("suppliedFence").GetInt64());
                Assert.Equal(data.Preview, childData.GetProperty("preview").GetString());
                Assert.Equal(data.Payload, childData.GetProperty("payload").GetString());
            }
            if (data.ReplyOwner is { } responsePid)
            {
                Assert.Equal(_originalOwner, responsePid);
                Assert.Equal(responsePid, childData.GetProperty("ownerPid").GetInt32());
                Assert.Equal(data.ReplyStatus, childData.GetProperty("status").GetInt32());
                Assert.Equal(data.ReplyCode, childData.GetProperty("code").GetString());
                Assert.Equal(data.Working, childData.GetProperty("working").GetString());
                Assert.Equal(data.OriginalResult, childData.GetProperty("originalResult").GetString());
            }

            var receipt = Digest(JsonSerializer.Serialize(new { data.Request, data.Branch, data.OriginalParent, data.OriginalPayload, data.OriginalResult }));
            var baselineReceipt = Digest(JsonSerializer.Serialize(new { baseline.Request, baseline.Branch, baseline.OriginalParent, baseline.OriginalPayload, baseline.OriginalResult }));
            var owner = data.ReplyOwner ?? observedPid;
            var facts = new Phase0Task006Fact[]
            {
                new("project", "id", data.Project), new("branch", "id", data.Branch),
                new("other.rows", "hash", Alias(Digest(data.OtherRows), Digest(baseline.OtherRows), "other-rows-0")),
                new("other.refs", "hash", Alias(Digest(data.OtherRefs), Digest(baseline.OtherRefs), "other-refs-0")),
                new("source.original", "hash", Alias(data.SourceHash, baseline.SourceHash, "source-0")),
                new("source.retained", "bool", Bool(File.Exists(_source) && File.Exists(_sourceOriginal))),
                new("source.readOnly", "bool", Bool(data.SourceReadOnly)), new("external.dispatches", "int", Number(data.Dispatches)),
                new("request.id", "uuid", data.Request), new("public.head", "hash", Alias(data.PublicHead, baseline.LiveHead, "C0")),
                new("feature.head", "hash", Alias(data.FeatureHead, baseline.FeatureHead, "F1")), new("owner.session", "id", data.OwnerSession),
                new("owner.osIdentity", "id", owner == _originalOwner ? "owner-process-1" : Number(owner)),
                new("live.head", "hash", Alias(data.LiveHead, baseline.LiveHead, "C0")),
                new("history.newCommits", "int", Number(data.HistoryCount - baseline.HistoryCount)),
                new("live.forceReset", "int", data.Refs == baseline.Refs && data.Working == baseline.Working ? "0" : "1"),
                new("otherAgent.captured", "int", data.FeatureDraft == baseline.FeatureDraft ? "0" : "1"),
                new("owner.draft", "hash", Alias(data.Working, baseline.Working, "W-draft")), new("gate.ownerFence", "int64", Number(data.OwnerFence)),
                new("request.session", "id", data.RequestSession),
                new("preview.expected", "hash", data.Preview == _workingBeforeDraft ? "W1" : Alias(data.Preview, baseline.Working, "W2")),
                new("preview.current", "hash", Alias(data.Working, baseline.Working, "W2")),
                new("request.suppliedFence", "int64", Number(data.RequestFence)),
                new("request.payloadHash", "hash", data.Payload == Digest("payload-2") ? "payload-2" : Alias(data.Payload, Digest("payload-1"), "payload-1")),
                new("receipt.payloadHash", "hash", Alias(data.OriginalPayload, Digest("payload-1"), "payload-1")),
                new("receipt.original", "hash", Alias(receipt, baselineReceipt, "receipt-1")),
                new("reply", "http", data.ReplyStatus is { } code ? Number(code) + " " + data.ReplyCode : "none")
            };
            var address = $"task006/{_command!.Scenario}/{boundary}";
            var assets = new[]
            {
                Retain(boundary + ".command.json", new { address, request = _command, control = _controlFile, observedPid, originalPid = _originalOwner }),
                Retain(boundary + ".response.json", child),
                Retain(boundary + ".query.json", new { address, data, facts, frozenCleanWorking = _workingBeforeDraft, observedReceipt = receipt, competingHandleHResult = denial.HResult })
            };
            Retain(boundary + ".manifest.json", new { address, assets });
            return new Phase0Task006Frame(boundary, facts, address);
        }

        /// <summary>Starts the exclusive process with its owned control path and its existing isolated SQL connection.</summary>
        /// <param name="mode">The disposable guard or reopen operation.</param>
        /// <returns>The actual child process.</returns>
        private Process Start(string mode) => host.StartOwner(mode, Path.Combine(_directory!, "atlas.owner.lock"), _mutex!, _connection!,
            new Dictionary<string, string> { ["QBRAIN_TEST_FEDERATION_GUARD_CONTROL"] = _controlFile! });

        /// <summary>Reads and verifies a boundary emitted by the actual process.</summary>
        /// <param name="owner">The scoped process owning the file handle and mutex.</param>
        /// <param name="result">The expected protocol boundary.</param>
        /// <returns>The complete child output for that boundary.</returns>
        private JsonElement ObserveChild(Process owner, string result) =>
            host.ReadOwnerAsync(owner, result).GetAwaiter().GetResult();

        /// <summary>Advances one held child process boundary.</summary>
        /// <param name="owner">The scoped process being driven.</param>
        /// <param name="input">The exact input for this barrier.</param>
        private static void Send(Process owner, string input)
        {
            owner.StandardInput.WriteLine(input);
            owner.StandardInput.Flush();
        }

        /// <summary>Closes the owned child before another owner opens the retained stores.</summary>
        private void Close()
        {
            var owner = Assert.IsType<Process>(_owner);
            owner.StandardInput.Close();
            Assert.True(owner.WaitForExit((int)Deadline.TotalMilliseconds));
            Assert.Equal(0, owner.ExitCode);
            owner.Dispose();
            _owner = null;
        }

        /// <summary>Retains and verifies the exact observation bytes before emitting the reference.</summary>
        /// <param name="name">Unique name within this scenario.</param>
        /// <param name="value">The raw typed native observation.</param>
        /// <returns>The verified receipt reference.</returns>
        private object Retain(string name, object value)
        {
            var path = Path.Combine(_directory!, name);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
            }
            var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            Assert.Equal(sha256, FileDigest(path));
            var reference = new { path, sha256 };
            host.ReportSupplement(JsonSerializer.Serialize(reference));
            return reference;
        }

        /// <summary>Derives a logical name only from identity with an independently pinned native value.</summary>
        private static string Alias(string value, string original, string name) => value == original ? name : value;

        /// <summary>Encodes a native boolean as a canonical fact.</summary>
        private static string Bool(bool value) => value ? "true" : "false";

        /// <summary>Encodes a native integer as a canonical fact.</summary>
        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>Hashes the exact serialized observation values.</summary>
        private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        /// <summary>Hashes the retained file without changing it.</summary>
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

        /// <summary>Exact SQL and SQLite fields independently queried for every barrier.</summary>
        private sealed record GuardData(string Project, string Branch, string Request, string OwnerSession, long OwnerFence,
            string RequestSession, long RequestFence, string Preview, string Payload, string OriginalParent, string OriginalPayload,
            string OriginalResult, int? ReplyOwner, int? ReplyStatus, string? ReplyCode, long Dispatches, string LiveHead, string Staged,
            string Working, string DraftTitle, string PublicHead, string FeatureHead, string FeatureDraft, string HistoryParent, string HistoryMessage,
            string History, string Refs, int HistoryCount, string OtherRows, string OtherRefs, string SourceHash, bool SourceReadOnly);
    }
}
