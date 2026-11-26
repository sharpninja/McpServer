using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Observes all three native commit crash windows through the unchanged Task006 assertions.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-CommitRetryReturnsSameHash,
/// TR-MCP-FEDERATION-016 and TEST-MCP-237. Restarts the disposable owner against retained Dolt and SQLite stores.</remarks>
public sealed partial class Phase0Task006NativeOwnerCrashTests
{
    /// <summary>Checks one actual crash, retry and later reopen against the original observation contract.</summary>
    /// <param name="scenario">The immutable supplemental case address.</param>
    [Theory]
    [InlineData("b9-commit-before-history")]
    [InlineData("b9-commit-after-history")]
    [InlineData("b9-commit-after-receipt")]
    public void NativeCommitCrashBindsUnchangedSupplement(string scenario)
    {
        Assert.True(OperatingSystem.IsWindows());
        Phase0Task006SupplementContract.AssertScenario(scenario, new CommitSupplementProbe(this));
    }

    /// <summary>Orchestrates exact process barriers and independently reads the retained native data.</summary>
    private sealed class CommitSupplementProbe(Phase0Task006NativeOwnerCrashTests host) : IPhase0Task006SupplementProbe
    {
        private const string Atlas = "commitatlas";
        private const string Other = "commitother";
        private const string Control = "commitcontrol";
        private const string FeatureBranch = "feature/unpublished";
        private const string PayloadTitle = "payload-1";
        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();
        private readonly Dictionary<string, string> _environment = new(StringComparer.Ordinal)
        {
            ["QBRAIN_TEST_FEDERATION_COMMIT_BARRIER"] = "required",
            ["QBRAIN_TEST_FEDERATION_COMMIT_PAYLOAD"] = HashPayload(PayloadTitle)
        };
        private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
        private readonly Dictionary<int, string> _owners = [];
        private readonly List<Phase0Task006Frame> _frames = [];
        private Phase0Task006Command _request = null!;
        private string _directory = null!;
        private string _connection = null!;
        private string _mutexName = null!;
        private string _original = null!;
        private string _source = null!;
        private NativeData _baseline = null!;
        private ProcessEvidence _crash = null!;
        private ProcessEvidence _retry = null!;
        private int _exitCode;

        /// <inheritdoc />
        public void Prepare(Phase0Task006Command command)
        {
            _request = command;
            var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
            Assert.False(string.IsNullOrWhiteSpace(root));
            Assert.True(Path.IsPathFullyQualified(root));
            var run = Guid.NewGuid().ToString("N");
            _directory = Directory.CreateDirectory(Path.Combine(root, "b9-commit-supplement-" + run)).FullName;
            _mutexName = "Local\\QBrainAi.Phase0.Task006." + run;
            _stores.CreateDoltDatabase(Atlas);
            _stores.CreateDoltDatabase(Other);
            using (var atlas = _stores.OpenDolt(Atlas))
            {
                _connection = atlas.ConnectionString;
                host._sql.Read(atlas, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL)");
                host._sql.Read(atlas, "INSERT INTO todos VALUES ('T1','original'), ('T2','base')");
                _environment["QBRAIN_TEST_FEDERATION_COMMIT_PARENT"] = host._sql.Commit(atlas, "C0");
                host._sql.Read(atlas, "CALL DOLT_BRANCH('public', 'main')");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('-b', 'feature/unpublished')");
                host._sql.Read(atlas, "UPDATE todos SET title='feature committed' WHERE id='T2'");
                host._sql.Commit(atlas, "F1");
                host._sql.Read(atlas, "UPDATE todos SET title='another agent draft' WHERE id='T2'");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('main')");
                host._sql.Read(atlas, "UPDATE todos SET title=@p0 WHERE id='T1'", PayloadTitle);
            }

            using (var other = _stores.OpenDolt(Other))
            {
                host._sql.Read(other, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL)");
                host._sql.Read(other, "INSERT INTO todos VALUES ('other-T1','independent project')");
                host._sql.Commit(other, "unrelated");
            }

            using (var local = _stores.OpenLocal(Control, create: true))
            {
                _environment["QBRAIN_TEST_FEDERATION_COMMIT_CONTROL"] = local.DataSource;
                Phase0Task004NativeStateStore.Execute(local, """
                    CREATE TABLE receipts (request TEXT PRIMARY KEY, branch TEXT NOT NULL, parent TEXT NOT NULL, payload TEXT NOT NULL, hash TEXT NOT NULL);
                    CREATE TABLE intents (request TEXT PRIMARY KEY, branch TEXT NOT NULL, parent TEXT NOT NULL, payload TEXT NOT NULL, hash TEXT NOT NULL);
                    CREATE TABLE scope(project TEXT, branch TEXT, request TEXT, owner_session TEXT);
                    CREATE TABLE external_dispatches(id TEXT PRIMARY KEY);
                    """);
                Phase0Task004NativeStateStore.Execute(local, "INSERT INTO scope VALUES (@p0,@p1,@p2,'agent1')",
                    command.Project, command.Branch, command.Request.ToString());
            }

            using (var original = _stores.OpenLocal("commitseed", create: true))
            {
                _original = original.DataSource;
                Phase0Task004NativeStateStore.Execute(original, "CREATE TABLE todos(id TEXT PRIMARY KEY, title TEXT NOT NULL)");
                Phase0Task004NativeStateStore.Execute(original, "INSERT INTO todos VALUES ('T1','original'), ('T2','base')");
            }

            _source = Path.Combine(_directory, "source.sqlite");
            File.Copy(_original, _source);
            _baseline = Observe();
            Assert.Equal(Parent, _baseline.Head);
            Assert.Equal(_baseline.Head, _baseline.Refs["public"]);
            Assert.Empty(_baseline.History);
            Assert.Empty(_baseline.Receipts);
            Assert.Empty(_baseline.Intents);
            Bind("C0", Parent);
            Bind("F1", _baseline.Refs[FeatureBranch]);
            Bind("source-0", _baseline.SourceHash);
            Bind("other-rows-0", Digest(JsonSerializer.Serialize(_baseline.OtherRows)));
            Bind("other-refs-0", Digest(JsonSerializer.Serialize(_baseline.OtherRefs)));
            Bind("payload-1", _environment["QBRAIN_TEST_FEDERATION_COMMIT_PAYLOAD"]);
            Retain("initial-aliases.json", _aliases);
        }

        /// <inheritdoc />
        public void Execute(Phase0Task006Command command)
        {
            Assert.Equal(_request, command);
            var mode = command.Scenario[3..];
            using var mutex = new Mutex(false, _mutexName);
            using var first = Start(mode);
            try
            {
                var ready = Read(first, "owner-ready");
                Assert.Equal(mode, ready.Result.GetProperty("mode").GetString());
                _owners.Add(first.Id, "owner-process-1");
                Assert.False(first.HasExited);
                Assert.False(mutex.WaitOne(0));
                _frames.Add(Capture("before", Observe(), ready, ready, first.HasExited));
                Release(first);
                _crash = Read(first, mode);
                Assert.False(first.HasExited);
                first.Kill(entireProcessTree: true);
                WaitForExit(first);
                _exitCode = first.ExitCode;
                Assert.NotEqual(0, _exitCode);
                Assert.Equal(string.Empty, first.StandardOutput.ReadToEnd());
            }
            finally
            {
                Stop(first);
            }

            using var second = Start("commit-retry");
            try
            {
                var ready = Read(second, "owner-ready");
                _owners.Add(second.Id, "owner-process-2");
                Assert.False(second.HasExited);
                Assert.False(mutex.WaitOne(0));
                var held = Observe();
                var committed = _crash.Result.GetProperty("hash").GetString();
                if (committed is not null)
                {
                    Assert.Equal(committed, Assert.Single(held.History).Hash);
                    Bind("A1", committed);
                }

                _frames.Add(Capture("held", held, ready, _crash, first.HasExited));
                Release(second);
                _retry = Read(second, "acknowledged");
                AssertSuccessfulExit(second);
                var after = Observe();
                var hash = Assert.Single(after.History).Hash;
                Assert.Equal(hash, _retry.Result.GetProperty("hash").GetString());
                if (committed is null)
                {
                    Bind("A1", hash);
                }

                Assert.Equal(committed is null, _retry.Result.GetProperty("created").GetBoolean());
                Assert.Equal(held.History.Length, _retry.Result.GetProperty("scanned").GetInt32());
                Retain("immutable-aliases.json", new { hashes = _aliases, processIdentities = _owners });
                _frames.Add(Capture("after", after, _retry, _retry, first.HasExited));
            }
            finally
            {
                Stop(second);
            }
        }

        /// <inheritdoc />
        public Phase0Task006Frame[] ReadFrames() => _frames.ToArray();

        /// <inheritdoc />
        public Phase0Task006Frame ReopenAndRead()
        {
            using var reopened = Start("commit-retry");
            try
            {
                Assert.DoesNotContain(reopened.Id, _owners.Keys);
                var ready = Read(reopened, "owner-ready");
                Release(reopened);
                var reply = Read(reopened, "acknowledged");
                AssertSuccessfulExit(reopened);
                Assert.Equal(1, reply.Result.GetProperty("scanned").GetInt32());
                Assert.False(reply.Result.GetProperty("created").GetBoolean());
                Assert.Equal(_retry.Result.GetProperty("hash").GetString(), reply.Result.GetProperty("hash").GetString());
                Retain("reopen-process.json", new { ready, reply, distinctProcessId = reopened.Id, reopened.ExitCode });
                return Capture("reopened", Observe(), _retry, reply, _exitCode != 0);
            }
            finally
            {
                Stop(reopened);
            }
        }

        /// <summary>Queries scope, all protected branches, native ancestry and local ledger through separate connections.</summary>
        /// <returns>The unaliased snapshot recorded in the query receipt.</returns>
        private NativeData Observe()
        {
            using var atlas = _stores.OpenDolt(Atlas);
            var head = host._sql.Cell(atlas, "SELECT HASHOF('HEAD')");
            var committedRoot = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('HEAD')");
            var workingRoot = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
            var atlasRows = host._sql.Read(atlas, "SELECT id,title FROM todos ORDER BY id").Single().ToArray();
            var refs = host._sql.Read(atlas, "SELECT name,hash FROM dolt_branches ORDER BY name").Single()
                .ToDictionary(row => (string)row[0]!, row => (string)row[1]!, StringComparer.Ordinal);
            var history = host._sql.Read(atlas, """
                SELECT l.commit_hash, l.message, a.parent_hash FROM dolt_log AS l
                JOIN dolt_commit_ancestors AS a ON a.commit_hash=l.commit_hash WHERE a.parent_hash=@p0
                """, Parent).Single().Select(row => new History((string)row[0]!, (string)row[1]!, (string)row[2]!)).ToArray();
            var historyCount = host._sql.Read(atlas, "SELECT commit_hash FROM dolt_log").Single().Count;
            host._sql.Read(atlas, "CALL DOLT_CHECKOUT('feature/unpublished')");
            var featureDraft = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
            var featureRows = host._sql.Read(atlas, "SELECT id,title FROM todos ORDER BY id").Single().ToArray();
            using var other = _stores.OpenDolt(Other);
            var otherRows = host._sql.Read(other, "SELECT id,title FROM todos ORDER BY id").Single().ToArray();
            var otherRefs = host._sql.Read(other, "SELECT name,hash FROM dolt_branches ORDER BY name").Single().ToArray();
            using var control = _stores.OpenLocal(Control);
            var scope = Assert.Single(LocalRows(control, "SELECT project,branch,request,owner_session FROM scope"));
            var receipts = LocalRows(control, "SELECT request,branch,parent,payload,hash FROM receipts ORDER BY request");
            var intents = LocalRows(control, "SELECT request,branch,parent,payload,hash FROM intents ORDER BY request");
            using var dispatch = Phase0Task004NativeStateStore.Command(control, "SELECT COUNT(*) FROM external_dispatches");
            var count = Assert.IsType<long>(dispatch.ExecuteScalar());
            using var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _source, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ConnectionString);
            source.Open();
            Assert.Equal(new[] { new[] { "T1", "original" }, new[] { "T2", "base" } },
                LocalRows(source, "SELECT id,title FROM todos ORDER BY id"));
            var sourceHash = FileDigest(_source);
            Assert.Equal(FileDigest(_original), sourceHash);
            return new NativeData(scope, head, committedRoot, workingRoot, historyCount, refs, history, atlasRows,
                featureDraft, featureRows, otherRows, otherRefs, receipts, intents, sourceHash,
                new SqliteConnectionStringBuilder(source.ConnectionString).Mode == SqliteOpenMode.ReadOnly, count);
        }

        /// <summary>Maps measured native values and verified process chronology into canonical supplemental facts.</summary>
        /// <param name="boundary">The current contract frame address.</param>
        /// <param name="data">Fresh independent SQL and SQLite observations.</param>
        /// <param name="owner">Process responsible for the current logical recovery.</param>
        /// <param name="operation">Child trace proving the observed crash or retry.</param>
        /// <param name="stopped">Whether Windows has confirmed termination of the original owner.</param>
        /// <returns>The typed frame with the corresponding hashed raw assets.</returns>
        private Phase0Task006Frame Capture(string boundary, NativeData data, ProcessEvidence owner, ProcessEvidence operation, bool stopped)
        {
            Assert.Equal(_baseline.Refs.Keys, data.Refs.Keys);
            Assert.Equal(data.Head, data.Refs["main"]);
            Assert.Equal(new object?[][] { ["T1", PayloadTitle], ["T2", "base"] }, data.AtlasRows);
            Assert.Equal(_baseline.FeatureRows, data.FeatureRows);
            var history = data.History.SingleOrDefault();
            var trailer = history?.Message.Split('\n');
            var hash = operation.Result.TryGetProperty("hash", out var resultHash) ? resultHash.GetString() : null;
            var acknowledged = operation.Result.GetProperty("result").GetString() == "acknowledged";
            var events = operation.Trace.Select(value => value.GetProperty("observation").GetString()).ToArray();
            var scannedFirst = acknowledged && events.FirstOrDefault() == "history_scan";
            if (history is not null)
            {
                Assert.Equal(data.Head, history.Hash);
                Assert.Equal(data.CommittedRoot, data.WorkingRoot);
                Assert.Equal($"A1\n\nRequestId: {_request.Request}\nBranch: {_request.Branch}\nParent: {history.Parent}\n" +
                    $"PayloadHash: {_environment["QBRAIN_TEST_FEDERATION_COMMIT_PAYLOAD"]}", history.Message);
            }
            else
            {
                Assert.Equal(_baseline.CommittedRoot, data.CommittedRoot);
                Assert.Equal(_baseline.WorkingRoot, data.WorkingRoot);
                Assert.NotEqual(data.CommittedRoot, data.WorkingRoot);
            }

            foreach (var tuple in data.Receipts.Concat(data.Intents))
            {
                Assert.NotNull(history);
                Assert.Equal(new[] { data.Scope[2], data.Scope[1], history.Parent,
                    _environment["QBRAIN_TEST_FEDERATION_COMMIT_PAYLOAD"], history.Hash }, tuple);
            }

            var logicalOwner = _owners[owner.Result.GetProperty("processId").GetInt32()];
            var resets = operation.Trace.SelectMany(value => value.EnumerateObject())
                .Count(property => property.Value.ValueKind == JsonValueKind.String &&
                    property.Value.GetString()!.Contains("DOLT_RESET", StringComparison.OrdinalIgnoreCase));
            var facts = new Phase0Task006Fact[]
            {
                new("project", "id", data.Scope[0]), new("branch", "id", data.Scope[1]),
                new("other.rows", "hash", Alias(Digest(JsonSerializer.Serialize(data.OtherRows)))!),
                new("other.refs", "hash", Alias(Digest(JsonSerializer.Serialize(data.OtherRefs)))!),
                new("source.original", "hash", Alias(data.SourceHash)!),
                new("source.retained", "bool", Boolean(File.Exists(_original) && File.Exists(_source))),
                new("source.readOnly", "bool", Boolean(data.ReadOnly)), new("external.dispatches", "int", Number(data.Dispatches)),
                new("request.id", "uuid", data.Scope[2]), new("public.head", "hash", Alias(data.Refs["public"])!),
                new("feature.head", "hash", Alias(data.Refs[FeatureBranch])!), new("owner.session", "id", data.Scope[3]),
                new("owner.osIdentity", "id", logicalOwner), new("live.head", "hash", Alias(data.Head)!),
                new("history.newCommits", "int", Number(data.HistoryCount - _baseline.HistoryCount)),
                new("live.forceReset", "int", Number(resets)),
                new("otherAgent.captured", "int", Number(data.FeatureDraft == _baseline.FeatureDraft ? 0 : 1)),
                new("crash.boundary", "id", (stopped ? _crash.Result.GetProperty("result") : owner.Result.GetProperty("mode")).GetString()![7..]),
                new("crash.oldOwnerStopped", "bool", Boolean(stopped)), new("restart.owner", "id", logicalOwner),
                Optional("history.trailer.requestId", "uuid", trailer?[2]["RequestId: ".Length..]),
                Optional("history.parent", "hash", Alias(history?.Parent)), Optional("history.result", "hash", Alias(history?.Hash)),
                Optional("history.trailer.branch", "id", trailer?[3]["Branch: ".Length..]),
                Optional("history.trailer.payloadHash", "hash", Alias(trailer?[5]["PayloadHash: ".Length..])),
                Optional("retry.result", "hash", acknowledged ? Alias(hash) : null),
                new("receipt.count", "int", Number(data.Receipts.Length)), new("intent.count", "int", Number(data.Intents.Length)),
                new("reply.acknowledged", "bool", Boolean(acknowledged)), new("history.scannedBeforeRetry", "bool", Boolean(scannedFirst))
            };

            var address = $"task006/{_request.Scenario}/{boundary}";
            var assets = new[]
            {
                Retain($"{boundary}.command.json", new { address, request = _request, ownerBoundary = owner.Mode, operationBoundary = operation.Mode }),
                Retain($"{boundary}.response.json", new { owner, operation, originalOwnerStopped = stopped, originalExitCode = stopped ? _exitCode : (int?)null }),
                Retain($"{boundary}.query.json", new { address, data, facts })
            };
            Retain($"{boundary}.manifest.json", new { address, assets });
            return new Phase0Task006Frame(boundary, facts, address);
        }

        /// <summary>Returns the independently verified commit parent given to the helper.</summary>
        private string Parent => _environment["QBRAIN_TEST_FEDERATION_COMMIT_PARENT"];

        /// <summary>Starts a supervised owner using only the unique mutex and isolated loopback database.</summary>
        /// <param name="mode">The fixed crash or retry operation.</param>
        /// <returns>The exact launched owner process.</returns>
        private Process Start(string mode) =>
            host.StartOwner(mode, Path.Combine(_directory, "atlas.owner.lock"), _mutexName, _connection, _environment);

        /// <summary>Retains each command observation until the named result boundary from this process.</summary>
        /// <param name="process">Previously launched test-owned process.</param>
        /// <param name="boundary">The exact result marker to verify.</param>
        /// <returns>Verified result and preceding raw command observations.</returns>
        private ProcessEvidence Read(Process process, string boundary)
        {
            var trace = new List<JsonElement>();
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < Deadline)
            {
                var line = process.StandardOutput.ReadLineAsync().WaitAsync(Deadline - deadline.Elapsed).GetAwaiter().GetResult();
                Assert.False(string.IsNullOrWhiteSpace(line));
                host.ReportSupplement(line);
                using var item = JsonDocument.Parse(line);
                var row = item.RootElement;
                Assert.Equal(process.Id, row.GetProperty("processId").GetInt32());
                if (row.TryGetProperty("result", out _))
                {
                    return new ProcessEvidence(boundary, AssertObservation(process, item, boundary).Clone(), trace.ToArray());
                }

                trace.Add(row.Clone());
            }

            throw new TimeoutException($"Owner process {process.Id} did not reach {boundary}.");
        }

        /// <summary>Releases the verified owner's starting barrier into its requested operation.</summary>
        private static void Release(Process process)
        {
            process.StandardInput.WriteLine("go");
            process.StandardInput.Flush();
        }

        /// <summary>Waits for the independently observed Windows process to exit.</summary>
        private static void WaitForExit(Process process) => Assert.True(process.WaitForExit((int)Deadline.TotalMilliseconds));

        /// <summary>Checks a recovery reply was the final stdout boundary and that the process exited successfully.</summary>
        private static void AssertSuccessfulExit(Process process)
        {
            WaitForExit(process);
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(string.Empty, process.StandardOutput.ReadToEnd());
            Assert.Equal(string.Empty, process.StandardError.ReadToEnd());
        }

        /// <summary>Cleans up a test-owned helper after a failed boundary assertion.</summary>
        private static void Stop(Process process)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                WaitForExit(process);
            }
        }

        /// <summary>Reads complete string-preserving rows from the fixture ledger or source.</summary>
        /// <param name="database">A fresh native SQLite connection.</param>
        /// <param name="sql">Fixed observation command.</param>
        /// <returns>Raw projected fields in query order.</returns>
        private static string[][] LocalRows(SqliteConnection database, string sql)
        {
            using var command = Phase0Task004NativeStateStore.Command(database, sql);
            using var reader = command.ExecuteReader();
            var rows = new List<string[]>();
            while (reader.Read())
            {
                rows.Add(Enumerable.Range(0, reader.FieldCount).Select(reader.GetString).ToArray());
            }

            return rows.ToArray();
        }

        /// <summary>Pins a logical alias to one measured digest for the entire fixture.</summary>
        private void Bind(string name, string value) => Assert.True(_aliases.TryAdd(value, name));

        /// <summary>Applies the frozen identity address to a measured value, preserving unknown values.</summary>
        private string? Alias(string? value) => value is null ? null : _aliases.GetValueOrDefault(value, value);

        /// <summary>Encodes an independently observed typed value, preserving SQL absence.</summary>
        private static Phase0Task006Fact Optional(string path, string type, string? value) =>
            value is null ? new(path, "null", string.Empty) : new(path, type, value);

        /// <summary>Writes and rehashes the exact create-once receipt bytes.</summary>
        private EvidenceAsset Retain(string name, object data)
        {
            var path = Path.Combine(_directory, name);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
            }

            var sha = Convert.ToHexString(SHA256.HashData(bytes));
            Assert.Equal(sha, FileDigest(path));
            host.ReportSupplement(JsonSerializer.Serialize(new { path, sha }));
            return new EvidenceAsset(path, sha);
        }

        /// <summary>Formats a measured scalar using the contract's invariant boolean encoding.</summary>
        private static string Boolean(bool value) => value ? "true" : "false";

        /// <summary>Formats a measured scalar using the contract's invariant numeric encoding.</summary>
        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>Hashes a complete observed UTF-8 payload.</summary>
        private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        /// <summary>Hashes retained file bytes with no file mutation.</summary>
        private static string FileDigest(string path)
        {
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }

        /// <summary>Verified part of one per-frame manifest.</summary>
        private sealed record EvidenceAsset(string Path, string Sha256);

        /// <summary>Native history record including its independently read direct parent.</summary>
        private sealed record History(string Hash, string Message, string Parent);

        /// <summary>Child process proof with the ordered native command and observation trace.</summary>
        private sealed record ProcessEvidence(string Mode, JsonElement Result, JsonElement[] Trace);

        /// <summary>Unaliased independent snapshot of both projects, control and retained source.</summary>
        private sealed record NativeData(string[] Scope, string Head, string CommittedRoot, string WorkingRoot,
            int HistoryCount, Dictionary<string, string> Refs, History[] History, object?[][] AtlasRows, string FeatureDraft,
            object?[][] FeatureRows, object?[][] OtherRows, object?[][] OtherRefs, string[][] Receipts, string[][] Intents,
            string SourceHash, bool ReadOnly, long Dispatches);
    }
}