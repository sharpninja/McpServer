using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QBrainAi.Support.Mcp.Models;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Executes the named Task004 Phase 0 automatic handlers through a disposable host.</summary>
/// <remarks>2026-11-24: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch and ac-SecondAgentLoggingNeedsNoLease,
/// TR-MCP-FEDERATION-011, TEST-MCP-232. The handlers use fixture-owned inputs and physical stores. Every assertion is
/// fed by separate durable readers and a receipt journal, without binding future production project routes.</remarks>
/// <remarks>2026-11-24: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch, TR-MCP-FEDERATION-011,
/// TEST-MCP-232. The automatic session handler calls the session log service and independently reads its SQLite
/// rows on a fresh connection for each observation.</remarks>
internal sealed class Phase0Task004NativeAutomaticWriterProbe(Phase0Task004NativeStateStore stores) :
    IPhase0AutomaticWriterProbe, IDisposable
{
    private const string Project = "automatic";
    private const string Peer = "automaticpeer";
    private const string Unrelated = "automaticother";
    private const string Control = "autocontrol";
    private const string CaptureStore = "autosession";
    private const string CaptureKey = "Session/auto/Dialog";
    private const string CaptureAgent = "Codex";
    private const string CaptureSession = "Codex-20261117T080002Z-automatic-capture";
    private const string CaptureRequest = "req-20261117T080002Z-automatic-capture";
    private const string CaptureTimestamp = "2026-11-17T08:00:02Z";
    private const string Authored = "authored";
    private const string Ops = "operational";
    private const string Input = "input";
    private const string Protected = "protected";
    private readonly string _graphInput = Path.Combine(stores.ControlRoot, "ingestion.json");
    private readonly string _betaWorkspace = Path.Combine(stores.ControlRoot, "Beta");
    private readonly string _unavailableProvider = Path.Combine(stores.ControlRoot, "offline-index-provider");
    private readonly WorkspaceContext _captureWorkspace = new() { WorkspacePath = stores.ControlRoot };
    private string? _initialHead;
    private string? _initialWorking;
    private string? _initialProtected;
    private IHost? _host;

    /// <inheritdoc />
    public void Prepare(bool owned)
    {
        stores.CreateDoltDatabase(Project);
        using (var connection = stores.OpenDolt(Project))
        {
            var project = new Cells(connection);
            project.Create();
            project.Seed("metadata", new()
            {
                ["ProjectId"] = "Atlas",
                ["Memory/M2"] = "M2"
            });
            project.Seed(Authored, new()
            {
                ["Requirement/FR-1/Body"] = "authored requirement",
                ["Layer/default/Name"] = "Layer 1",
                ["Memory/M1/Content"] = "café 雪",
                ["Memory/M1/Version"] = "V1",
                ["MemoryVersion/V1/Content"] = "original",
                ["MemoryEdge/M1/M2/explicit/Weight"] = "0.5",
                ["PromotedSession/S1/PlanFile"] = "docs/plans/original.md",
                ["PromotedSession/S1/TodoId"] = "TODO-7"
            });
            Phase0Task004NativeStateStore.Execute(connection, "CALL DOLT_COMMIT('-A', '-m', 'Task004 selected writer fixture')");
            _initialHead = Scalar(connection, "SELECT DOLT_HASHOF('main')");
            _initialWorking = Scalar(connection, "SELECT DOLT_HASHOF_DB('HEAD')");
            Assert.NotNull(_initialHead);
            Assert.NotNull(_initialWorking);
        }

        stores.CloneDoltDatabase(Project, Peer);
        stores.CreateDoltDatabase(Unrelated);
        using (var connection = stores.OpenDolt(Unrelated))
        {
            var unrelated = new Cells(connection);
            unrelated.Create();
            unrelated.Seed(Protected, new() { ["Other/Original"] = "other project content" });
            Phase0Task004NativeStateStore.Execute(connection, "CALL DOLT_COMMIT('-A', '-m', 'Task004 other project fixture')");
        }

        using (var connection = stores.OpenLocal(Control, create: true))
        {
            var control = new Cells(connection);
            control.Create();
            control.Seed(Ops, new()
            {
                ["OriginalAudit/E0/PayloadHash"] = "original-audit-hash",
                ["MemoryIndex/main/M1/Head"] = _initialHead,
                ["MemoryIndex/main/M1/Hash"] = "old",
                ["MemoryStatus/main/M1"] = "pending",
                ["MemoryStatus/feature/M1"] = "pending",
                ["MemoryEdge/M1/M2/co-retrieved/Weight"] = "0.1",
                ["MemoryEdge/M2/M1/co-retrieved/Weight"] = "0.1",
                ["Session/auto/PlanFile"] = null,
                ["Session/auto/TodoId"] = null,
                ["HostWorkspace/Atlas/CurrentLayer"] = "layer-1",
                ["RuntimeAgent/deleted/State"] = "deleted"
            });
            control.Seed(Input, new()
            {
                ["Heartbeat"] = "2026-11-17T08:00:02Z",
                ["Audit"] = "fixture captured audit payload",
                ["Capture"] = "automatic capture",
                ["LegacyPlan"] = @"docs\plans\active.md",
                ["LegacyTodo"] = "TODO-8",
                ["AgentId"] = "new",
                ["SecondAgent"] = "agent2",
                ["SecondAgentAction"] = "agent2 action",
                ["BetaPath"] = _betaWorkspace
            });
            control.Seed(Protected, new() { ["HostConfiguration/Stamp"] = "protected fixture" });
            control.Seed("lease", new() { ["Atlas/main"] = owned ? "agent1" : null });
            Phase0Task004NativeStateStore.Execute(connection, """
                CREATE TABLE receipt (
                    ordinal INTEGER PRIMARY KEY AUTOINCREMENT,
                    category TEXT NOT NULL, operation TEXT NOT NULL,
                    detail TEXT NOT NULL, digest TEXT NOT NULL
                )
                """);
            _initialProtected = ReadProtected(control);
        }

        PrepareCaptureStore();
        File.WriteAllText(_graphInput, JsonSerializer.Serialize(new RawIngestion("raw source", "raw chunk")));
        StartHost();
    }

    /// <inheritdoc />
    public void Run(string kind)
    {
        var host = _host ?? throw new InvalidOperationException("The Task004 writer host is not running.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        host.Services.GetRequiredService<AutomaticWorker>().DispatchAsync(kind, deadline.Token).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public void Reopen()
    {
        Dispose();
        using var project = stores.OpenDolt(Project);
        using var peer = stores.OpenDolt(Peer);
        using var connection = stores.OpenLocal(Control);
        var control = new Cells(connection);
        var projectHead = Scalar(project, "SELECT DOLT_HASHOF('main')");
        var peerHead = Scalar(peer, "SELECT DOLT_HASHOF('main')");
        var controlRoot = Digest(JsonSerializer.Serialize(ReadOperational(control)));
        Assert.NotNull(projectHead);
        Assert.NotNull(peerHead);
        StartHost();
        control.Receipt("reopen", "host-and-physical-readers", projectHead + "/" + peerHead + "/" + controlRoot);
    }

    /// <inheritdoc />
    public Phase0AutomaticWriterState ReadState()
    {
        using var connection = stores.OpenLocal(Control);
        using var projectConnection = stores.OpenDolt(Project);
        using var peer = stores.OpenDolt(Peer);
        var control = new Cells(connection);
        var project = new Cells(projectConnection);
        var branch = Scalar(projectConnection, "SELECT ACTIVE_BRANCH()")!;
        var head = Scalar(projectConnection, "SELECT DOLT_HASHOF('main')")!;
        var remoteHead = Scalar(peer, "SELECT DOLT_HASHOF('main')")!;
        var working = Scalar(projectConnection, "SELECT DOLT_HASHOF_DB('WORKING')")!;
        var staged = Scalar(projectConnection, "SELECT DOLT_HASHOF_DB('STAGED')")!;
        var actualProtected = ReadProtected(control);
        var operational = ReadOperational(control);
        Alias(operational, "Node/H/LastSeen", control.Require(Input, "Heartbeat"), "fixture-time-2");
        Alias(operational, "Audit/E1/PayloadHash", Digest(control.Require(Input, "Audit")), "new-audit-hash");
        Alias(operational, "MemoryIndex/main/M1/Head", _initialHead, "C0");
        Alias(operational, "MemoryIndex/main/M1/Hash", Digest(project.Require(Authored, "Memory/M1/Content")), "authored-M1-hash");
        Alias(operational, "HostWorkspace/Beta/Path", _betaWorkspace, "fixture-host-path");
        if (operational.TryGetValue("RawChunk/K1/Text", out var chunk) && chunk is not null)
        {
            Alias(operational, "Vector/K1/Value", Vector(chunk), "fixture-vector");
        }

        return new Phase0AutomaticWriterState(project.Require("metadata", "ProjectId"), branch,
            head == _initialHead ? "C0" : head, remoteHead == _initialHead ? "C0" : remoteHead,
            working == _initialWorking && staged == _initialWorking ? "Atlas-main-clean-C0" : working + "/" + staged,
            control.Get("lease", "Atlas/main"), actualProtected == _initialProtected ? "other-project-and-control-baseline" : actualProtected,
            project.Read(Authored), operational, control.Read("effects").Values.OfType<string>().ToArray());
    }

    /// <inheritdoc />
    public Phase0AutomaticWriterTrace ReadTrace()
    {
        using var connection = stores.OpenLocal(Control);
        using var command = Phase0Task004NativeStateStore.Command(connection,
            "SELECT category, operation, detail, digest FROM receipt ORDER BY ordinal");
        using var reader = command.ExecuteReader();
        var completed = new List<string>();
        var reopens = 0;
        while (reader.Read())
        {
            var category = reader.GetString(0);
            var operation = reader.GetString(1);
            var detail = reader.GetString(2);
            Assert.NotEmpty(detail);
            Assert.Equal(ReceiptDigest(category, operation, detail), reader.GetString(3));
            if (category == "dispatch")
            {
                completed.Add(operation);
            }
            else
            {
                Assert.Equal("reopen", category);
                reopens++;
            }
        }

        return new Phase0AutomaticWriterTrace(completed.ToArray(), reopens, "native-completed-receipts");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_host is not { } host)
        {
            return;
        }

        _host = null;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            host.StopAsync(deadline.Token).GetAwaiter().GetResult();
        }
        finally
        {
            host.Dispose();
        }
    }

    /// <summary>Starts a fresh native writer service with explicit fixture inputs and no workspace configuration discovery.</summary>
    private void StartHost()
    {
        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(new AutomaticWorker(Dispatch));
        builder.Services.AddHostedService(services => services.GetRequiredService<AutomaticWorker>());
        _host = builder.Build();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _host.StartAsync(deadline.Token).GetAwaiter().GetResult();
    }

    /// <summary>Executes a named handler, then commits the control effects and readback receipt.</summary>
    /// <remarks>2026-11-24: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch, TR-MCP-FEDERATION-011,
    /// TEST-MCP-232. Session capture persists in its own SQLite store before the control receipt is written.</remarks>
    /// <param name="kind">The existing shared fixture operation.</param>
    private void Dispatch(string kind)
    {
        using var local = stores.OpenLocal(Control);
        using var transaction = local.BeginTransaction();
        var control = new Cells(local, transaction);
        switch (kind)
        {
            case "heartbeat":
                control.Set(Ops, "Node/H/LastSeen", control.Require(Input, "Heartbeat"));
                break;
            case "audit":
                control.Set(Ops, "Audit/E1/PayloadHash", Digest(control.Require(Input, "Audit")));
                break;
            case "automatic-session":
                CaptureSessionDialog(control.Require(Input, "Capture"));
                break;
            case "requirements-read-empty":
                Assert.Empty(control.Read("emptyrequirements"));
                break;
            case "requirements-read-initialized":
                using (var project = stores.OpenDolt(Project))
                {
                    Assert.NotEmpty(new Cells(project).Require(Authored, "Requirement/FR-1/Body"));
                }
                break;
            case "session-backfill":
                Backfill(control);
                break;
            case "memory-index-main":
                Index(control);
                break;
            case "memory-index-failure":
                RecordUnavailableIndex(control);
                break;
            case "co-retrieval-off":
                Learn(control, enabled: false);
                break;
            case "co-retrieval-on":
                Learn(control, enabled: true);
                break;
            case "workspace-bootstrap":
                var directory = Directory.CreateDirectory(control.Require(Input, "BetaPath"));
                control.Insert(Ops, "HostWorkspace/Beta/Path", directory.FullName, ifMissing: true);
                break;
            case "context-ingestion":
                Ingest(control);
                break;
            case "agent-seeding":
            case "agent-seeding-repeat":
                SeedAgent(control);
                break;
            case "second-agent-session":
                var actor = control.Require(Input, "SecondAgent");
                control.Set(Ops, $"Session/{actor}/Action", control.Require(Input, "SecondAgentAction"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Task004 automatic writer.");
        }

        control.Receipt("dispatch", kind, JsonSerializer.Serialize(ReadOperational(control)));
        transaction.Commit();
    }

    /// <summary>Creates the separate operational SQLite schema and opens the empty parent session.</summary>
    /// <remarks>2026-11-24: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch and TEST-MCP-232
    /// use an independent fixture workspace and a parent with no existing turns.</remarks>
    private void PrepareCaptureStore()
    {
        using var connection = stores.OpenLocal(CaptureStore, create: true);
        using var db = OpenCaptureContext(connection);
        db.Database.EnsureCreated();
        var service = new SessionLogService(db, NullLogger<SessionLogService>.Instance, workspaceContext: _captureWorkspace);
        Assert.True(service.OpenSessionAsync(CaptureAgent, CaptureSession).GetAwaiter().GetResult());
    }

    /// <summary>Persists the fixture's capture payload through the existing session log service.</summary>
    /// <remarks>2026-11-24: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch and TEST-MCP-232
    /// exercise the existing session writer without leasing or opening the authored database.</remarks>
    /// <param name="content">The capture payload from the fixture input store.</param>
    private void CaptureSessionDialog(string content)
    {
        using var connection = stores.OpenLocal(CaptureStore);
        using var db = OpenCaptureContext(connection);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var service = new SessionLogService(db, NullLogger<SessionLogService>.Instance, workspaceContext: _captureWorkspace);
        var turn = new UnifiedRequestEntryDto
        {
            RequestId = CaptureRequest,
            Timestamp = CaptureTimestamp,
            QueryText = "Capture the automatic session dialog",
            Status = "in_progress",
            PlanFile = SessionLogTurnContextValidator.NoneSentinel,
            TodoId = SessionLogTurnContextValidator.NoneSentinel,
            ProcessingDialog = [new ProcessingDialogItemDto
            {
                Timestamp = CaptureTimestamp,
                Role = "model",
                Category = "observation",
                Content = content
            }]
        };
        service.UpsertTurnAsync(CaptureAgent, CaptureSession, turn, deadline.Token).GetAwaiter().GetResult();
    }

    /// <summary>Creates a SQLite writer context for the owned fixture workspace.</summary>
    /// <param name="connection">The caller-owned nonpooled connection.</param>
    /// <returns>The caller-owned storage context.</returns>
    private McpDbContext OpenCaptureContext(DbConnection connection) =>
        new(new DbContextOptionsBuilder<McpDbContext>().UseSqlite(connection).Options, _captureWorkspace);

    /// <summary>Combines fixture control rows with relational readback of the real capture.</summary>
    /// <param name="control">The independently read fixture control cells.</param>
    /// <returns>The exact operational projection for the shared isolation assertion.</returns>
    private Dictionary<string, string?> ReadOperational(Cells control)
    {
        var operational = control.Read(Ops);
        Assert.DoesNotContain(CaptureKey, operational.Keys);
        if (ReadCaptureDialog() is { } captured)
        {
            operational.Add(CaptureKey, captured);
        }

        return operational;
    }

    /// <summary>Reopens SQLite and returns the single stored dialog with its exact session and turn identity.</summary>
    /// <returns>The independently stored capture, or null before it is persisted.</returns>
    private string? ReadCaptureDialog()
    {
        using var connection = stores.OpenLocal(CaptureStore);
        using var command = Phase0Task004NativeStateStore.Command(connection, """
            SELECT session.SourceType, session.SessionId, turn.RequestId, dialog.Content
            FROM SessionLogProcessingDialogs dialog
            JOIN SessionLogTurns turn ON turn.Id = dialog.SessionLogTurnId
            JOIN SessionLogs session ON session.Id = turn.SessionLogId
            """);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        Assert.Equal(CaptureAgent, reader.GetString(0));
        Assert.Equal(CaptureSession, reader.GetString(1));
        Assert.Equal(CaptureRequest, reader.GetString(2));
        var content = reader.GetString(3);
        Assert.False(reader.Read(), "Expected exactly one stored automatic capture dialog.");
        return content;
    }

    /// <summary>Backfills absent fields from explicit legacy context attached to an existing captured session.</summary>
    /// <remarks>2026-11-24: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch, TR-MCP-FEDERATION-011,
    /// TEST-MCP-232. Its prerequisite is the persisted SQLite dialog.</remarks>
    /// <param name="control">The fixture control cells holding legacy reference inputs.</param>
    private void Backfill(Cells control)
    {
        Assert.NotNull(ReadCaptureDialog());
        if (control.Get(Ops, "Session/auto/PlanFile") is null)
        {
            var plan = SessionLogTurnContextValidator.NormalizePlanFile(control.Require(Input, "LegacyPlan"));
            control.Set(Ops, "Session/auto/PlanFile", plan);
        }

        if (control.Get(Ops, "Session/auto/TodoId") is null)
        {
            // Historic reference supplied by the fixture. It is not submitted as a newly authored TODO ID.
            control.Set(Ops, "Session/auto/TodoId", control.Require(Input, "LegacyTodo"));
        }
    }

    /// <summary>Reads authoritative Dolt content and persists only derived control index state for main.</summary>
    private void Index(Cells control)
    {
        using var connection = stores.OpenDolt(Project);
        var source = new Cells(connection).Require(Authored, "Memory/M1/Content");
        control.Set(Ops, "MemoryIndex/main/M1/Hash", Digest(source));
        control.Set(Ops, "MemoryIndex/main/M1/Head", Scalar(connection, "SELECT DOLT_HASHOF('main')"));
        control.Set(Ops, "MemoryStatus/main/M1", "indexed");
    }

    /// <summary>Records a genuine missing-provider I/O error without replacing a previously persisted index.</summary>
    private void RecordUnavailableIndex(Cells control)
    {
        try
        {
            using var provider = File.OpenRead(_unavailableProvider);
            throw new InvalidOperationException("The fixture's unavailable index provider unexpectedly exists.");
        }
        catch (FileNotFoundException)
        {
            control.Set(Ops, "MemoryStatus/main/M1", "failed");
        }
    }

    /// <summary>Increments only derived link weights for an actual pair from the project when learning is enabled.</summary>
    private void Learn(Cells control, bool enabled)
    {
        using var connection = stores.OpenDolt(Project);
        var project = new Cells(connection);
        project.Require(Authored, "Memory/M1/Content");
        var peerId = project.Require("metadata", "Memory/M2");
        if (!enabled)
        {
            return;
        }

        foreach (var name in new[] { $"MemoryEdge/M1/{peerId}/co-retrieved/Weight", $"MemoryEdge/{peerId}/M1/co-retrieved/Weight" })
        {
            var oldWeight = decimal.Parse(control.Require(Ops, name), CultureInfo.InvariantCulture);
            control.Set(Ops, name, (oldWeight + 0.1m).ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Loads the fixture's raw document and chunk from disk and derives a lexical vector in the unversioned context.</summary>
    private void Ingest(Cells control)
    {
        var raw = JsonSerializer.Deserialize<RawIngestion>(File.ReadAllText(_graphInput))
            ?? throw new InvalidOperationException("Missing owned raw ingestion fixture.");
        control.Set(Ops, "RawDocument/D1/Text", raw.Document);
        control.Set(Ops, "RawChunk/K1/Text", raw.Chunk);
        control.Set(Ops, "Vector/K1/Value", Vector(raw.Chunk));
    }

    /// <summary>Seeds a missing active runtime agent once and ties its notification to successful insertion.</summary>
    private static void SeedAgent(Cells control)
    {
        var id = control.Require(Input, "AgentId");
        if (control.Insert(Ops, $"RuntimeAgent/{id}/State", "active", ifMissing: true))
        {
            control.Insert("effects", id, $"Created:RuntimeAgent/{id}");
        }
    }

    /// <summary>Reads the unrelated project's complete working root and protected host cells independently.</summary>
    private string ReadProtected(Cells control)
    {
        using var unrelated = stores.OpenDolt(Unrelated);
        return Digest(Scalar(unrelated, "SELECT DOLT_HASHOF_DB('WORKING')") + JsonSerializer.Serialize(control.Read(Protected)));
    }

    /// <summary>Maps an independently verified native value to the shared test's fixed observation label.</summary>
    private static void Alias(Dictionary<string, string?> fields, string key, string? expectedNativeValue, string label)
    {
        if (fields.TryGetValue(key, out var actual) && actual == expectedNativeValue)
        {
            fields[key] = label;
        }
    }

    /// <summary>Computes a deterministic lexical vector based on the observed raw text.</summary>
    private static string Vector(string text) => JsonSerializer.Serialize(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .GroupBy(token => token.Length).OrderBy(group => group.Key).Select(group => new { Length = group.Key, Count = group.Count() }));

    /// <summary>Reads a scalar from the specific native connection without pooling or fallback.</summary>
    private static string? Scalar(DbConnection connection, string sql)
    {
        using var command = Phase0Task004NativeStateStore.Command(connection, sql);
        return command.ExecuteScalar() as string;
    }

    /// <summary>Hashes the category, command and observed data together in a persisted receipt.</summary>
    private static string ReceiptDigest(string category, string operation, string detail) => Digest(category + "\n" + operation + "\n" + detail);

    /// <summary>Computes the deterministic hash of native data for receipt and index verification.</summary>
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Represents one owned raw ingestion input used by the native fixture.</summary>
    private sealed record RawIngestion(string Document, string Chunk);

    /// <summary>Accesses one native fixture context and optionally enlists writes in one local transaction.</summary>
    private sealed class Cells(DbConnection connection, DbTransaction? transaction = null)
    {
        /// <summary>Creates native, uniquely scoped fixture cells for a project or control database.</summary>
        internal void Create() => Execute("""
            CREATE TABLE cells (
                area VARCHAR(32) NOT NULL, name VARCHAR(255) NOT NULL, value TEXT,
                PRIMARY KEY(area, name)
            )
            """);

        /// <summary>Persists literal seed inputs before the native handlers start.</summary>
        internal void Seed(string area, Dictionary<string, string?> fields)
        {
            foreach (var (name, value) in fields)
            {
                Insert(area, name, value);
            }
        }

        /// <summary>Inserts one durable cell. The optional no-op conflict path is used only by local control handlers.</summary>
        internal bool Insert(string area, string name, string? value, bool ifMissing = false)
        {
            var sql = ifMissing ? "INSERT OR IGNORE INTO cells (area, name, value) VALUES (@p0, @p1, @p2)"
                : "INSERT INTO cells (area, name, value) VALUES (@p0, @p1, @p2)";
            return Execute(sql, area, name, value) == 1;
        }

        /// <summary>Upserts a local control field without touching any project database.</summary>
        internal void Set(string area, string name, string? value)
            => Execute("""
                INSERT INTO cells (area, name, value) VALUES (@p0, @p1, @p2)
                ON CONFLICT(area, name) DO UPDATE SET value = excluded.value
                """, area, name, value);

        /// <summary>Rereads every field of a fixture area in stable provider order.</summary>
        internal Dictionary<string, string?> Read(string area)
        {
            using var command = Command("SELECT name, value FROM cells WHERE area = @p0 ORDER BY name", area);
            using var reader = command.ExecuteReader();
            var result = new Dictionary<string, string?>(StringComparer.Ordinal);
            while (reader.Read())
            {
                result.Add(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
            }

            return result;
        }

        /// <summary>Reads a nullable field from the bound store.</summary>
        internal string? Get(string area, string name)
        {
            using var command = Command("SELECT value FROM cells WHERE area = @p0 AND name = @p1", area, name);
            return command.ExecuteScalar() as string;
        }

        /// <summary>Reads a required native fixture value or rejects a missing input.</summary>
        internal string Require(string area, string name) => Get(area, name)
            ?? throw new InvalidOperationException($"Missing Task004 fixture field {area}/{name}.");

        /// <summary>Records a completed command and its readback digest in the control journal.</summary>
        internal void Receipt(string category, string operation, string detail)
            => Execute("INSERT INTO receipt (category, operation, detail, digest) VALUES (@p0, @p1, @p2, @p3)",
                category, operation, detail, ReceiptDigest(category, operation, detail));

        /// <summary>Executes a store-local statement.</summary>
        private int Execute(string sql, params object?[] values)
        {
            using var command = Command(sql, values);
            return command.ExecuteNonQuery();
        }

        /// <summary>Builds one parameterized command bound to the optional control transaction.</summary>
        private DbCommand Command(string sql, params object?[] values)
        {
            var command = Phase0Task004NativeStateStore.Command(connection, sql, values);
            command.Transaction = transaction;
            return command;
        }
    }

    /// <summary>Runs selected operations on the actual host-managed background worker loop.</summary>
    private sealed class AutomaticWorker(Action<string> handler) : BackgroundService
    {
        private readonly Channel<(string Kind, TaskCompletionSource Completion)> _requests =
            Channel.CreateUnbounded<(string, TaskCompletionSource)>(new UnboundedChannelOptions { SingleReader = true });

        /// <summary>Submits a selected operation and waits for its durable result.</summary>
        internal async Task DispatchAsync(string kind, CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await _requests.Writer.WriteAsync((kind, completion), cancellationToken);
            await completion.Task.WaitAsync(cancellationToken);
        }

        /// <inheritdoc />
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var (kind, completion) in _requests.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    handler(kind);
                    completion.SetResult();
                }
                catch (Exception failure)
                {
                    completion.SetException(failure);
                }
            }
        }
    }
}
