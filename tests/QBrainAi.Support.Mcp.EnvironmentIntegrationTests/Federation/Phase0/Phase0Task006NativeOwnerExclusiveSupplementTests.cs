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
    /// <summary>Runs every approved exclusive-owner frame assertion against actual Windows owner process replacement.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [Fact]
    public void NativeExclusiveOwnerCrashBindsUnchangedSupplement()
    {
        using var probe = new ExclusiveOwnerSupplementProbe(this);
        Phase0Task006SupplementContract.AssertScenario("b9-exclusive-owner-crash", probe);
    }

    /// <summary>Captures native owner-process and SQL evidence for the unchanged supplemental contract.</summary>
    private sealed class ExclusiveOwnerSupplementProbe(Phase0Task006NativeOwnerCrashTests host)
        : IPhase0Task006SupplementProbe, IDisposable
    {
        private const string Atlas = "atlasowner";
        private const string Other = "otherowner";
        private const string Control = "ownerledger";
        private const string DraftBranch = "owner/draft";
        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();
        private readonly Dictionary<string, string> _hashAliases = new(StringComparer.Ordinal);
        private readonly Dictionary<int, string> _processAliases = new();
        private readonly List<Phase0Task006Frame> _frames = [];
        private Phase0Task006Command? _request;
        private string? _directory;
        private string? _connection;
        private string? _mutexName;
        private Mutex? _mutexAnchor;
        private Process? _firstOwner;
        private Process? _currentOwner;
        private JsonElement _firstObservation;
        private JsonElement? _contenderObservation;
        private JsonElement _ownerObservation;
        private int _firstExitCode;
        private string? _firstFeatureDraft;
        private string? _archivedSource;

        /// <inheritdoc />
        public void Prepare(Phase0Task006Command command)
        {
            _request = command;
            Assert.Equal("Atlas", command.Project);
            Assert.Equal("main", command.Branch);
            var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
            Assert.False(string.IsNullOrWhiteSpace(root));
            Assert.True(Path.IsPathFullyQualified(root));
            var run = Guid.NewGuid().ToString("N");
            _directory = Directory.CreateDirectory(Path.Combine(root, "b9-supplement-" + run)).FullName;
            _mutexName = "Local\\QBrainAi.Phase0.Task006.Supplement." + run;
            _mutexAnchor = new Mutex(false, _mutexName);
            _stores.CreateDoltDatabase(Atlas);
            _stores.CreateDoltDatabase(Other);
            InitializeDatabases(command);
            var before = Observe();
            FreezeAliases(before);

            _firstOwner = host.StartOwner("edit", LockPath(), _mutexName, _connection!);
            _firstObservation = ReadOwner(_firstOwner, "held");
            Assert.True(_processAliases.TryAdd(_firstOwner.Id, "owner-process-1"));
            Retain("immutable-owner-alias.json", _processAliases);
            Assert.Equal("uncommitted-owner-edit", _firstObservation.GetProperty("title").GetString());
            Assert.Equal(1, _firstObservation.GetProperty("rows").GetInt32());
            _ownerObservation = _firstObservation;
            _frames.Add(Capture("before", new { command = "start owner and hold SQL", processId = _firstOwner.Id }));
        }

        /// <inheritdoc />
        public void Execute(Phase0Task006Command command)
        {
            Assert.Equal(_request, command);
            Assert.NotNull(_firstOwner);
            using (var competitor = host.StartOwner("observe", LockPath(), _mutexName!, _connection!))
            {
                try
                {
                    Assert.NotEqual(_firstOwner.Id, competitor.Id);
                    _contenderObservation = ReadOwner(competitor, "sharing_violation");
                    Assert.Equal(32, _contenderObservation.Value.GetProperty("HResult").GetInt32() & ushort.MaxValue);
                    WaitForExit(competitor);
                    Assert.Equal(73, competitor.ExitCode);
                    Assert.False(_firstOwner.HasExited);
                    _frames.Add(Capture("held", new { command = "start competing owner", processId = competitor.Id, competitor.ExitCode }));
                }
                finally
                {
                    StopIfRunning(competitor);
                }
            }

            _firstOwner.Kill(entireProcessTree: true);
            WaitForExit(_firstOwner);
            _firstExitCode = _firstOwner.ExitCode;
            Assert.NotEqual(0, _firstExitCode);
            Assert.True(File.Exists(LockPath()));
            OpenReplacement();
            _frames.Add(Capture("after", new { command = "kill first owner, acquire in new process",
                oldProcess = _firstOwner.Id, _firstExitCode, newProcess = _currentOwner!.Id }));
        }

        /// <inheritdoc />
        public Phase0Task006Frame[] ReadFrames() => _frames.ToArray();

        /// <inheritdoc />
        public Phase0Task006Frame ReopenAndRead()
        {
            var previous = Assert.IsType<Process>(_currentOwner);
            var prior = previous.Id;
            previous.StandardInput.Close();
            WaitForExit(previous);
            Assert.Equal(0, previous.ExitCode);
            previous.Dispose();
            _currentOwner = null;
            OpenReplacement();
            Assert.NotEqual(prior, _currentOwner!.Id);
            return Capture("reopened", new { command = "close replacement, reopen in distinct process",
                previousProcess = prior, processId = _currentOwner.Id });
        }

        /// <summary>Creates the immutable original, operational ledger, unrelated project and protected branch graph.</summary>
        /// <param name="command">The fixed approved scenario context.</param>
        private void InitializeDatabases(Phase0Task006Command command)
        {
            using (var atlas = _stores.OpenDolt(Atlas))
            {
                _connection = atlas.ConnectionString;
                host._sql.Read(atlas, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL)");
                host._sql.Read(atlas, "INSERT INTO todos VALUES ('T1','shared seed'), ('T2','base')");
                host._sql.Commit(atlas, "C0");
                host._sql.Read(atlas, "CALL DOLT_BRANCH('public', 'main')");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('-b', 'feature/unpublished')");
                host._sql.Read(atlas, "UPDATE todos SET title='separate feature' WHERE id='T1'");
                host._sql.Commit(atlas, "F1");
                host._sql.Read(atlas, "UPDATE todos SET title='protected other agent draft' WHERE id='T1'");
                _firstFeatureDraft = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('main')");
                host._sql.Read(atlas, "CALL DOLT_CHECKOUT('-b', 'owner/draft')");
                host._sql.Read(atlas, "UPDATE todos SET title='local history' WHERE id='T2'");
                host._sql.Commit(atlas, "A-local");
                host._sql.Read(atlas, "UPDATE todos SET title='draft' WHERE id='T2'");
            }

            using (var other = _stores.OpenDolt(Other))
            {
                host._sql.Read(other, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL)");
                host._sql.Read(other, "INSERT INTO todos VALUES ('other-T1','independent project')");
                host._sql.Commit(other, "other base");
            }

            using (var local = _stores.OpenLocal(Control, create: true))
            {
                Phase0Task004NativeStateStore.Execute(local, """
                    CREATE TABLE scope(project TEXT NOT NULL, branch TEXT NOT NULL, request TEXT NOT NULL, owner_session TEXT NOT NULL);
                    CREATE TABLE external_dispatches(id TEXT PRIMARY KEY);
                    """);
                Phase0Task004NativeStateStore.Execute(local, "INSERT INTO scope VALUES (@p0,@p1,@p2,'agent1')",
                    command.Project, command.Branch, command.Request.ToString());
            }

            string originalPath;
            using (var original = _stores.OpenLocal("ownerseed", create: true))
            {
                originalPath = original.DataSource;
                Phase0Task004NativeStateStore.Execute(original, "CREATE TABLE todos(id TEXT PRIMARY KEY, title TEXT NOT NULL)");
                Phase0Task004NativeStateStore.Execute(original, "INSERT INTO todos VALUES ('T1','shared seed'), ('T2','base')");
            }

            _archivedSource = Path.Combine(_directory!, "source.sqlite");
            File.Copy(originalPath, _archivedSource);
            Assert.Equal(FileDigest(originalPath), FileDigest(_archivedSource));
        }

        /// <summary>Starts and verifies the actual replacement owner process and SQL witness.</summary>
        private void OpenReplacement()
        {
            Assert.NotNull(_firstOwner);
            Assert.True(_firstOwner.HasExited);
            _currentOwner = host.StartOwner("observe", LockPath(), _mutexName!, _connection!);
            Assert.NotEqual(_firstOwner.Id, _currentOwner.Id);
            _ownerObservation = ReadOwner(_currentOwner, "reopened");
            Assert.True(_ownerObservation.GetProperty("fileHandle").GetBoolean());
            Assert.True(_ownerObservation.GetProperty("mutex").GetBoolean());
        }

        /// <summary>Freezes a one-to-one set of logical names for independently read native identities.</summary>
        /// <param name="data">Pre-operation raw independent bindings.</param>
        private void FreezeAliases(IndependentData data)
        {
            Assert.Equal(data.Main, data.Public);
            Assert.NotEqual(data.OwnerStaged, data.OwnerWorking);
            foreach (var item in new (string Name, string Hash)[]
            {
                ("C0", data.Main), ("F1", data.Feature), ("A-local", data.OwnerHead), ("W-draft", data.OwnerWorking),
                ("other-rows-0", Digest(data.OtherRows)), ("other-refs-0", Digest(data.OtherRefs)), ("source-0", data.SourceHash),
            })
            {
                Assert.True(_hashAliases.TryAdd(item.Hash, item.Name), "Native aliases must be injective.");
            }

            _rawInitialMainCount = data.MainCount;
            Retain("immutable-aliases.json", _hashAliases);
        }

        /// <summary>Reads scope, versioned state and unrelated source bytes separately from the owner process.</summary>
        /// <returns>Complete raw independent witness for the supplemental facts.</returns>
        private IndependentData Observe()
        {
            using var atlas = _stores.OpenDolt(Atlas);
            var main = host._sql.Cell(atlas, "SELECT HASHOF('HEAD')");
            var refs = host._sql.Read(atlas, "SELECT name,hash FROM dolt_branches ORDER BY name").Single()
                .ToDictionary(row => (string)row[0]!, row => (string)row[1]!, StringComparer.Ordinal);
            var mainCount = host._sql.Read(atlas, "SELECT commit_hash,message FROM dolt_log").Single().Count;
            host._sql.Read(atlas, "CALL DOLT_CHECKOUT('feature/unpublished')");
            var featureDraft = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
            host._sql.Read(atlas, "CALL DOLT_CHECKOUT('owner/draft')");
            var owner = host._sql.Cell(atlas, "SELECT HASHOF('HEAD')");
            var staged = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('STAGED')");
            var working = host._sql.Cell(atlas, "SELECT DOLT_HASHOF_DB('WORKING')");
            var title = host._sql.Cell(atlas, "SELECT title FROM todos WHERE id='T2'");
            using var other = _stores.OpenDolt(Other);
            var otherRows = JsonSerializer.Serialize(host._sql.Read(other, "SELECT id,title FROM todos ORDER BY id").Single());
            var otherRefs = JsonSerializer.Serialize(host._sql.Read(other, "SELECT name,hash FROM dolt_branches ORDER BY name").Single());
            using var control = _stores.OpenLocal(Control);
            using var dispatch = Phase0Task004NativeStateStore.Command(control, "SELECT COUNT(*) FROM external_dispatches");
            var count = Assert.IsType<long>(dispatch.ExecuteScalar());
            using var scope = Phase0Task004NativeStateStore.Command(control, "SELECT project,branch,request,owner_session FROM scope");
            using var context = scope.ExecuteReader();
            Assert.True(context.Read());
            using var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _archivedSource, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ConnectionString);
            source.Open();
            using var original = Phase0Task004NativeStateStore.Command(source, "SELECT title FROM todos WHERE id='T1'");
            Assert.Equal("shared seed", original.ExecuteScalar());
            return new IndependentData(context.GetString(0), context.GetString(1), context.GetString(2), context.GetString(3),
                main, refs["public"], refs["feature/unpublished"], featureDraft, owner, staged, working, title, mainCount,
                otherRows, otherRefs, FileDigest(_archivedSource!), new SqliteConnectionStringBuilder(source.ConnectionString).Mode == SqliteOpenMode.ReadOnly, count);
        }

        /// <summary>Builds exact typed facts from independently observed raw native values and completed OS actions.</summary>
        /// <param name="boundary">The fixed chronological boundary.</param>
        /// <param name="command">The executed process operation and measured identity.</param>
        /// <returns>The frame and its byte-verified receipt address.</returns>
        private Phase0Task006Frame Capture(string boundary, object command)
        {
            var data = Observe();
            var originalExited = _firstOwner!.HasExited;
            var replacementAlive = _currentOwner is { HasExited: false };
            var originalHolding = !originalExited && _firstObservation.GetProperty("fileHandle").GetBoolean() &&
                _firstObservation.GetProperty("mutex").GetBoolean();
            Assert.True(originalHolding || replacementAlive);
            Assert.False(_mutexAnchor!.WaitOne(0));
            var ownerCount = (originalHolding ? 1 : 0) + (replacementAlive ? 1 : 0);
            Assert.False(originalHolding && replacementAlive);
            Assert.Equal("draft", data.OwnerTitle);

            if (replacementAlive)
            {
                Assert.Equal(data.OwnerHead, _ownerObservation.GetProperty("head").GetString());
                Assert.Equal(data.OwnerStaged, _ownerObservation.GetProperty("staged").GetString());
                Assert.Equal(data.OwnerWorking, _ownerObservation.GetProperty("working").GetString());
                Assert.Equal(data.OwnerTitle, _ownerObservation.GetProperty("title").GetString());
            }

            var observationLog = new[] { _firstObservation, _ownerObservation };
            var forcedResets = observationLog.SelectMany(item => item.EnumerateObject())
                .Count(property => property.Value.ValueKind == JsonValueKind.String &&
                    property.Value.GetString()!.Contains("DOLT_RESET", StringComparison.OrdinalIgnoreCase));
            var originalMainCount = _rawInitialMainCount;
            var ownerPid = _firstObservation.GetProperty("processId").GetInt32();
            Assert.Equal(_firstOwner.Id, ownerPid);
            var facts = new Phase0Task006Fact[]
            {
                new("project", "id", data.Project), new("branch", "id", data.Branch),
                new("other.rows", "hash", Alias(Digest(data.OtherRows))), new("other.refs", "hash", Alias(Digest(data.OtherRefs))),
                new("source.original", "hash", Alias(data.SourceHash)), new("source.retained", "bool", Boolean(File.Exists(_archivedSource))),
                new("source.readOnly", "bool", Boolean(data.SourceReadOnly)), new("external.dispatches", "int", Number(data.ExternalDispatches)),
                new("request.id", "uuid", data.Request), new("public.head", "hash", Alias(data.Public)),
                new("feature.head", "hash", Alias(data.Feature)), new("owner.session", "id", data.Session),
                new("owner.osIdentity", "id", _processAliases.GetValueOrDefault(ownerPid, Number(ownerPid))), new("live.head", "hash", Alias(data.Main)),
                new("history.newCommits", "int", Number(data.MainCount - originalMainCount)),
                new("live.forceReset", "int", Number(forcedResets)), new("otherAgent.captured", "int", data.FeatureDraft == _firstFeatureDraft ? "0" : "1"),
                new("secondOwner.admitted", "bool", Boolean(replacementAlive)),
                new("firstOwner.osLockHeld", "bool", Boolean(originalHolding)), new("firstOwner.exited", "bool", Boolean(originalExited)),
                new("owner.unpublished", "hash", Alias(data.OwnerHead)), new("owner.draft", "hash", Alias(data.OwnerWorking)),
                new("owner.concurrentCount", "int", Number(ownerCount))
            };

            var address = $"task006/{_request!.Scenario}/{boundary}";
            var assets = new[]
            {
                Retain($"{boundary}.command.json", new { address, request = _request, command }),
                Retain($"{boundary}.response.json", new { first = _firstObservation, contender = _contenderObservation, owner = _ownerObservation,
                    firstExited = originalExited, replacementAlive, ownerCount }),
                Retain($"{boundary}.query.json", new { address, data, facts, observedOwnerPid = ownerPid }),
            };
            Retain($"{boundary}.manifest.json", new { address, assets });
            return new Phase0Task006Frame(boundary, facts, address);
        }

        private int _rawInitialMainCount;

        /// <summary>Retains credential-free exact JSON bytes and checks the written bytes immediately.</summary>
        /// <param name="name">Stable filename local to this unique scenario run.</param>
        /// <param name="value">Actual naturally typed native evidence.</param>
        /// <returns>Read-back path and verified digest.</returns>
        private Asset Retain(string name, object value)
        {
            var path = Path.Combine(_directory!, name);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
            }

            var sha = Convert.ToHexString(SHA256.HashData(bytes));
            Assert.Equal(sha, FileDigest(path));
            host.ReportSupplement(JsonSerializer.Serialize(new { path, sha }));
            return new Asset(path, sha);
        }

        /// <summary>Reads one output boundary from the independently owned child process.</summary>
        /// <param name="process">The exact OS process being observed.</param>
        /// <param name="result">The literal expected owner result kind.</param>
        /// <returns>The raw child observation used alongside independent store reads.</returns>
        private static JsonElement ReadOwner(Process process, string result)
        {
            var raw = process.StandardOutput.ReadLineAsync().WaitAsync(Deadline).GetAwaiter().GetResult();
            Assert.False(string.IsNullOrWhiteSpace(raw));
            using var envelope = JsonDocument.Parse(raw);
            return AssertObservation(process, envelope, result).Clone();
        }

        /// <summary>Verifies actual process termination under the fixture's deadline.</summary>
        /// <param name="process">The owned process whose lifecycle is under assertion.</param>
        private static void WaitForExit(Process process) => Assert.True(process.WaitForExit((int)Deadline.TotalMilliseconds));

        /// <summary>Reclaims exactly the owned test process if still running.</summary>
        /// <param name="process">The process started by this fixture.</param>
        private static void StopIfRunning(Process process)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                WaitForExit(process);
            }
        }

        /// <summary>Resolves the actual digest through the pre-operation immutable alias inventory.</summary>
        private string Alias(string actual) => _hashAliases.GetValueOrDefault(actual, actual);

        /// <summary>Returns the isolated exact path of the native exclusive handle.</summary>
        private string LockPath() => Path.Combine(_directory!, "atlas.owner.lock");

        /// <summary>Canonicalizes an observed native boolean.</summary>
        private static string Boolean(bool value) => value ? "true" : "false";

        /// <summary>Canonicalizes an observed numeric fact invariantly.</summary>
        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>Hashes the complete typed JSON encoding of an independently queried projection.</summary>
        private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        /// <summary>Hashes exact retained bytes without modifying their file.</summary>
        private static string FileDigest(string path)
        {
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            foreach (var process in new[] { _currentOwner, _firstOwner })
            {
                if (process is not null)
                {
                    StopIfRunning(process);
                    process.Dispose();
                }
            }

            _mutexAnchor?.Dispose();
        }

        /// <summary>Immutable address for verified evidence bytes.</summary>
        private sealed record Asset(string Path, string Sha256);

        /// <summary>Typed evidence queried independently from native persisted stores.</summary>
        private sealed record IndependentData(string Project, string Branch, string Request, string Session, string Main, string Public,
            string Feature, string FeatureDraft, string OwnerHead, string OwnerStaged, string OwnerWorking, string OwnerTitle,
            int MainCount, string OtherRows, string OtherRefs, string SourceHash, bool SourceReadOnly, long ExternalDispatches);
    }
}