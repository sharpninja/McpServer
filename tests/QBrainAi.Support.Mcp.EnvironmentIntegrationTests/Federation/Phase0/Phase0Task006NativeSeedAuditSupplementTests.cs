using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

public sealed partial class Phase0Task006NativeClassifiedProjectionTests
{
    /// <summary>Exercises the original seed and missing-audit-receipt facts against native disposable stores.</summary>
    /// <param name="scenario">One of the preexisting B8 oracle cases.</param>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-SeedPhaseRejectsJoin, TR-MCP-FEDERATION-014,
    /// TEST-MCP-235. Reopen means all private writer connections close before the independent native reads;
    /// the owning Nuke Dolt SQL server continues running.</remarks>
    [Theory]
    [InlineData("b8-seed")]
    [InlineData("b8-audit-receipt-missing")]
    public void NativeSeedAuditExertsUnchangedSupplementFacts(string scenario) =>
        Phase0Task006SupplementContract.AssertScenario(scenario, new MigrationSupplementProbe(this));

    /// <summary>Combines the actual classified project projection with persisted seed accounting and independent audit acknowledgements.</summary>
    private sealed partial class MigrationSupplementProbe(Phase0Task006NativeClassifiedProjectionTests host) : IPhase0Task006SupplementProbe
    {
        private const string Source = "seedfullsource";
        private const string Target = "seedfulltarget";
        private const string Control = "seedfullcontrol";
        private const string Hub = "seedfullhub";
        private const string Other = "seedfullother";
        private static readonly string[] Domains =
            ["todo", "requirements", "usecases", "memories", "portableConfig", "promotedSessions", "aliases"];
        private static readonly string[] IdentityEntities =
        [
            "ActorEntity", "MemoryEntity", "MemoryVersionEntity", "RequirementAcceptanceCriterionEntity",
            "RequirementEntity", "RequirementScopeLayerEntity", "TodoCompletedGroupEntity", "TodoCompletedItemEntity",
            "TodoDocumentNoteEntity", "TodoItemEntity", "TodoItemListItemEntity", "TodoItemTaskEntity", "UseCaseEntity",
            "UseCaseExtensionPointEntity", "UseCaseFlowEntity", "UseCaseSpecialRequirementEntity", "UseCaseStepEntity",
            "WorkspaceBannedItemEntity"
        ];
        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();
        private readonly List<Phase0Task006Frame> _frames = [];
        private Phase0Task006NativeClassifiedProjectionTests Host => host;
        private Phase0Task006Command? _command;
        private ProjectionPlan? _plan;
        private string? _directory;
        private string? _sourceOriginal;
        private string? _sourceCopy;
        private string? _sourceHash;
        private string? _bootstrap;
        private string? _seed;
        private FixtureFacts? _original;
        private string? _expectedTargetProjection;

        /// <inheritdoc />
        public void Prepare(Phase0Task006Command command)
        {
            InitializeFixture(command);
            if (IsJoin)
            {
                PrepareJoin(command);
            }
            _frames.Add(Capture("before"));
        }

        /// <summary>Initializes the shared immutable classified source, native target and separate fixture audit stores.</summary>
        /// <param name="command">The test-owned scope, used to distinguish retained cases.</param>
        /// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains,
        /// TR-MCP-FEDERATION-014 and TEST-MCP-235. Reuses exact inputs for archive validation.</remarks>
        private void InitializeFixture(Phase0Task006Command command)
        {
            _command = command;
            _plan = host.ReadPlan();
            var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
            Assert.False(string.IsNullOrWhiteSpace(root));
            Assert.True(Path.IsPathFullyQualified(root));
            _directory = Directory.CreateDirectory(Path.Combine(root, command.Scenario + "-" + Guid.NewGuid().ToString("N"))).FullName;
            _stores.CreateDoltDatabase(Target);
            _stores.CreateDoltDatabase(Other);
            using (var target = _stores.OpenDolt(Target))
            {
                _bootstrap = host._sql.Cell(target, "SELECT HASHOF('HEAD')");
            }
            using (var other = _stores.OpenDolt(Other))
            {
                host._sql.Read(other, "CREATE TABLE items(id varchar(64) PRIMARY KEY, title varchar(128) NOT NULL)");
                host._sql.Read(other, "INSERT INTO items VALUES ('other','unrelated project')");
                host._sql.Commit(other, "other immutable root");
            }

            CreateSource(command);
            CreateReceipts(command.Scenario == "b8-audit-receipt-missing");
            var original = ObserveInputs();
            _original = original;
            Assert.All(Domains, domain => Assert.Contains(domain, original.Domains.Split(',')));
        }

        /// <inheritdoc />
        public void Execute(Phase0Task006Command command)
        {
            Assert.Equal(_command, command);
            var current = ObserveInputs();
            Assert.Equal(_original, current);
            _frames.Add(Capture("held"));

            var complete = current.ReceiptCount == current.TodoAudit + current.GenericAudit;
            if (IsJoin)
            {
                complete = complete && ApplyJoin(current);
            }
            else if (complete)
            {
                SeedTarget();
            }
            using (var state = _stores.OpenLocal(Control))
            {
                Phase0Task004NativeStateStore.Execute(state, "UPDATE route SET outcome=@p0,error=@p1", complete ? "verified" : "blocked",
                    complete ? "none" : "migration_verification_failed");
            }
            _frames.Add(Capture("after"));
        }

        /// <inheritdoc />
        public Phase0Task006Frame[] ReadFrames() => _frames.ToArray();

        /// <summary>Closes private writers before reading independent nonpooled native connections in a fresh observation scope.</summary>
        /// <returns>Reopened facts with no claim of a native SQL server restart.</returns>
        public Phase0Task006Frame ReopenAndRead() => Capture("reopened");

        /// <summary>Builds an immutable SQLite source with all catalog-derived fields and exact conditional seed data.</summary>
        /// <param name="command">The current approved seed fixture.</param>
        private void CreateSource(Phase0Task006Command command)
        {
            using (var original = _stores.OpenLocal(Source, create: true))
            {
                _sourceOriginal = original.DataSource;
                foreach (var table in _plan!.Tables)
                {
                    CreateSqliteTable(original, table);
                    Insert(original, table, table.Columns.Select(Specimen).ToArray());
                }
                Phase0Task004NativeStateStore.Execute(original, """
                    CREATE TABLE migration (id TEXT PRIMARY KEY,project TEXT,mode TEXT,provider TEXT,source_schema INTEGER,target_schema INTEGER,duplicate_decision TEXT,wildcard INTEGER);
                    CREATE TABLE divergence (ordinal INTEGER PRIMARY KEY,rule TEXT);
                    CREATE TABLE legacy (node TEXT,old_id TEXT,title TEXT,historical BLOB,deleted INTEGER,PRIMARY KEY(node,old_id));
                    CREATE TABLE aliases (node TEXT,old_id TEXT,canonical TEXT UNIQUE,decision TEXT,PRIMARY KEY(node,old_id));
                    CREATE TABLE promoted (id TEXT PRIMARY KEY,payload BLOB NOT NULL);
                    CREATE TABLE audit (id TEXT PRIMARY KEY,domain TEXT,payload BLOB,sha TEXT);
                    """);
                Phase0Task004NativeStateStore.Execute(original, "INSERT INTO migration VALUES ('migration-1',@p0,@p1,'sqlite',1,1,'explicit-keep-both',0)", command.Project, IsJoin ? "join" : "seed");
                Phase0Task004NativeStateStore.Execute(original, """
                    INSERT INTO divergence VALUES (1,'row-T1-title-take-reviewed'),(2,'row-T2-title-keep-reviewed');
                    INSERT INTO aliases VALUES ('LA','TODO-7','canonical-A','explicit-keep-both'),('LG','TODO-7','canonical-B','explicit-keep-both');
                    """);
                Phase0Task004NativeStateStore.Execute(original, "INSERT INTO legacy VALUES ('LA','TODO-7','first legacy title',@p0,0),('LG','TODO-7','second legacy title',@p1,0),('LA','TODO-deleted','retained tombstone',@p2,1)",
                    Encoding.UTF8.GetBytes("history: TODO-7 café\r\n"), Encoding.UTF8.GetBytes("history: TODO-7 文\r\n"),
                    Encoding.UTF8.GetBytes("history: TODO-deleted\r\n"));
                var promoted = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    originalSession = "legacy-session", snapshot = "SESSION-SNAPSHOT-fixture", branch = "main",
                    turns = new[] { new { requestId = "legacy-turn", planFile = "docs/plans/seed-fixture.md", todoId = "TODO-7",
                        actions = new[] { new { id = "action-1", kind = "read", input = "preserve café 文" } },
                        dialog = new[] { new { id = "dialog-1", category = "decision", text = "preserve output" } },
                        commits = new[] { new { id = "commit-1", files = new[] { new { id = "file-1", path = "docs/seed.md" } } } },
                        context = new[] { new { id = "context-1", path = "docs/plans/seed-fixture.md" } },
                        tags = new[] { "retained-turn" }, requirements = new[] { "FR-MCP-187" } } },
                    tags = new[] { "retained-session" }
                });
                Phase0Task004NativeStateStore.Execute(original, "INSERT INTO promoted VALUES ('SESSION-SNAPSHOT-fixture',@p0)", promoted);
                for (var sequence = 1; sequence <= 120; sequence++)
                {
                    var identity = $"LA/audit/{sequence:D3}";
                    var domain = sequence <= 100 ? "todo" : "generic";
                    var payload = JsonSerializer.SerializeToUtf8Bytes(new { identity, domain, sequence, text = "original café 文", origin = "LA" });
                    Phase0Task004NativeStateStore.Execute(original, "INSERT INTO audit VALUES (@p0,@p1,@p2,@p3)",
                        identity, domain, payload, HashBytes(payload));
                }
            }

            _sourceCopy = Path.Combine(_directory!, "source.sqlite");
            File.Copy(_sourceOriginal, _sourceCopy);
            _sourceHash = FileHash(_sourceCopy);
            Assert.Equal(_sourceHash, FileHash(_sourceOriginal));
            using var local = _stores.OpenLocal(Control, create: true);
            Phase0Task004NativeStateStore.Execute(local, """
                CREATE TABLE route(provider TEXT NOT NULL,write_open INTEGER NOT NULL,outcome TEXT NOT NULL,error TEXT NOT NULL,derived TEXT NOT NULL);
                INSERT INTO route VALUES ('sqlite',0,'pending','none','rebuild-required');
                CREATE TABLE external_effects(id TEXT PRIMARY KEY);
                """);
        }

        /// <summary>Populates an independent hub acknowledgement store from actual source payload rows.</summary>
        /// <param name="omitReceipt">Whether the fixture deliberately withholds one acknowledgement.</param>
        private void CreateReceipts(bool omitReceipt)
        {
            using var source = OpenSource();
            using var hub = _stores.OpenLocal(Hub, create: true);
            Phase0Task004NativeStateStore.Execute(hub, """
                CREATE TABLE receipt(id TEXT PRIMARY KEY,domain TEXT,payload BLOB,sha TEXT);
                """);
            var events = ReadRows(source, "SELECT id,domain,payload,sha FROM audit ORDER BY id");
            foreach (var item in omitReceipt ? events[..^1] : events)
            {
                Phase0Task004NativeStateStore.Execute(hub, "INSERT INTO receipt VALUES (@p0,@p1,@p2,@p3)", item);
            }
        }

        /// <summary>Uses fresh original, provider-route, hub and target-independent queries to observe exact inputs and receipt membership.</summary>
        /// <returns>The complete immutable seed projection and independently checked audit facts.</returns>
        private FixtureFacts ObserveInputs()
        {
            Assert.Equal(_sourceHash, FileHash(_sourceOriginal!));
            Assert.Equal(_sourceHash, FileHash(_sourceCopy!));
            using var source = OpenSource();
            using var hub = _stores.OpenLocal(Hub);
            var manifest = Assert.Single(ReadRows(source, "SELECT * FROM migration"));
            var divergence = ReadRows(source, "SELECT rule FROM divergence ORDER BY ordinal");
            var sourceEvents = ReadRows(source, "SELECT id,domain,payload,sha FROM audit ORDER BY id");
            var received = ReadRows(hub, "SELECT id,domain,payload,sha FROM receipt ORDER BY id");
            Assert.All(sourceEvents, item => Assert.Equal(item[3], HashBytes(Assert.IsType<byte[]>(item[2]))));
            var byId = sourceEvents.ToDictionary(item => Assert.IsType<string>(item[0]), StringComparer.Ordinal);
            Assert.All(received, item => Assert.Equal(JsonSerializer.Serialize(byId[(string)item[0]!]), JsonSerializer.Serialize(item)));

            var typedRows = ReadProjectRows(source);
            var aliasRows = ReadRows(source, "SELECT node,old_id,canonical,decision FROM aliases ORDER BY node,old_id");
            var legacy = ReadRows(source, "SELECT node,old_id,title,historical,deleted FROM legacy ORDER BY node,old_id");
            var promoted = ReadRows(source, "SELECT id,payload FROM promoted ORDER BY id");
            var aliasKeys = aliasRows.Select(row => $"{row[0]}/{row[1]}").ToHashSet(StringComparer.Ordinal);
            var allLegacy = legacy.Select(row => $"{row[0]}/{row[1]}").ToHashSet(StringComparer.Ordinal);
            var deleted = legacy.Where(row => Convert.ToInt64(row[4], CultureInfo.InvariantCulture) == 1)
                .Select(row => $"{row[0]}/{row[1]}").ToHashSet(StringComparer.Ordinal);
            Assert.Empty(aliasKeys.Intersect(deleted));
            var unaccounted = allLegacy.Except(aliasKeys.Union(deleted)).Count();
            Assert.All(aliasRows, pair => Assert.Equal(manifest[6], pair[3]));
            Assert.All(typedRows, table => Assert.NotEmpty(table.Rows));
            var preserve = typedRows.Where(table => IdentityEntities.Contains(table.Entity, StringComparer.Ordinal)).Sum(table => table.Rows.Length)
                + promoted.Length;
            var schema = SourceSchema(source);
            var domains = ObservedDomains(typedRows, promoted, aliasRows);
            var histories = legacy.Select(row => new { node = row[0], legacyId = row[1], bytes = row[3] }).ToArray();
            return new FixtureFacts((string)manifest[0]!, (string)manifest[1]!, (string)manifest[2]!, (string)manifest[3]!,
                Number(Convert.ToInt64(manifest[4], CultureInfo.InvariantCulture)), Number(Convert.ToInt64(manifest[5], CultureInfo.InvariantCulture)),
                (string)manifest[6]!, Convert.ToInt64(manifest[7], CultureInfo.InvariantCulture) != 0, _sourceHash!, domains,
                JsonHash(schema), JsonHash(new { typedRows, aliasRows, legacy, promoted }), JsonHash(histories),
                $"preserved={preserve},aliased={aliasRows.Length},deleted={deleted.Count},unaccounted={unaccounted}",
                (string)Assert.Single(aliasRows, row => Equals(row[0], "LA") && Equals(row[1], "TODO-7"))[2]!,
                (string)Assert.Single(aliasRows, row => Equals(row[0], "LG") && Equals(row[1], "TODO-7"))[2]!,
                string.Join(",", divergence.Select(row => row[0])), sourceEvents.Count(item => Equals(item[1], "todo")),
                sourceEvents.Count(item => Equals(item[1], "generic")), JsonHash(sourceEvents), received.Length,
                new SqliteConnectionStringBuilder(source.ConnectionString).Mode == SqliteOpenMode.ReadOnly);
        }

        /// <summary>Writes exact original classified rows and explicit legacy decisions only after the independent audit gate accepts.</summary>
        /// <param name="initialJoinRoot">Whether to prepare the earlier C0 baseline before the frozen divergent import.</param>
        private void SeedTarget(bool initialJoinRoot = false)
        {
            using var source = OpenSource();
            using var target = _stores.OpenDolt(Target);
            var typedRows = ReadProjectRows(source);
            foreach (var table in _plan!.Tables)
            {
                host.CreateDoltTable(target, table);
                foreach (var row in typedRows.Single(item => item.Name == table.Name).Rows)
                {
                    Insert(target, table, row);
                }
            }

            host._sql.Read(target, "CREATE TABLE PermanentAliases (node varchar(2), legacy varchar(64), canonical varchar(64) NOT NULL UNIQUE, decision varchar(64) NOT NULL, PRIMARY KEY(node,legacy)) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin");
            host._sql.Read(target, "CREATE TABLE LegacyHistory (node varchar(2), legacy varchar(64), title varchar(128), historical longblob, deleted tinyint, PRIMARY KEY(node,legacy)) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin");
            host._sql.Read(target, "CREATE TABLE PromotedSnapshots (id varchar(128) PRIMARY KEY,payload longblob NOT NULL) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin");
            var aliases = ReadRows(source, "SELECT node,old_id,canonical,decision FROM aliases ORDER BY node,old_id");
            var legacy = ReadRows(source, "SELECT node,old_id,title,historical,deleted FROM legacy ORDER BY node,old_id");
            var promoted = ReadRows(source, "SELECT id,payload FROM promoted ORDER BY id");
            foreach (var alias in aliases)
            {
                host._sql.Read(target, "INSERT INTO PermanentAliases VALUES (@p0,@p1,@p2,@p3)", alias);
            }
            foreach (var row in legacy)
            {
                host._sql.Read(target, "INSERT INTO LegacyHistory VALUES (@p0,@p1,@p2,@p3,@p4)", row);
            }
            foreach (var row in promoted)
            {
                host._sql.Read(target, "INSERT INTO PromotedSnapshots VALUES (@p0,@p1)", row);
            }

            var todo = _plan.Tables.Single(table => table.Name == "TodoItems");
            var fixture = Assert.Single(typedRows.Single(table => table.Name == "TodoItems").Rows);
            var mapped = legacy.Select(row =>
            {
                var identity = aliases.SingleOrDefault(alias => Equals(alias[0], row[0]) && Equals(alias[1], row[1]))?[2]
                    ?? row[1];
                var result = fixture.ToArray();
                result[Array.FindIndex(todo.Columns, column => column.Name == "Id")] = identity;
                result[Array.FindIndex(todo.Columns, column => column.Name == "Title")] = initialJoinRoot ? identity switch
                {
                    "canonical-A" => "base canonical A", "canonical-B" => "base canonical B", _ => row[2]
                } : row[2];
                result[Array.FindIndex(todo.Columns, column => column.Name == "IsDeleted")] = row[4];
                return result;
            }).ToArray();
            foreach (var row in mapped)
            {
                Insert(target, todo, row);
            }
            var normalized = typedRows.Select(table => table.Name == "TodoItems"
                ? table with { Rows = Ordered(table.Rows.Concat(mapped)) } : table).ToArray();
            _expectedTargetProjection = JsonHash(new { typedRows = normalized, aliases, legacy, promoted });
            Assert.Equal(_expectedTargetProjection, TargetProjection(target, false).Hash);
            host.AssertLinks(target, _plan);
            _seed = host._sql.Commit(target, "C0 verified seed root");
        }

        /// <summary>Reads the native target projection, including all mapped legacy records and their separate historical bytes.</summary>
        private TargetCapture TargetProjection(MySqlConnection connection, bool committed)
        {
            var revision = committed ? " AS OF 'HEAD'" : "";
            foreach (var table in _plan!.Tables)
            {
                var fields = host._sql.Read(connection, """
                    SELECT COLUMN_NAME,COLUMN_TYPE,IS_NULLABLE FROM information_schema.COLUMNS
                    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@p0
                    """, table.Name).Single().OrderBy(row => (string)row[0]!, StringComparer.Ordinal);
                Assert.Equal(table.Columns.Select(column => new object?[] { column.Name, column.DoltType, column.Nullable ? "YES" : "NO" }), fields);
                var keys = host._sql.Read(connection, """
                    SELECT COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE
                    WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@p0 AND CONSTRAINT_NAME='PRIMARY' ORDER BY ORDINAL_POSITION
                    """, table.Name).Single().Select(row => (string)row[0]!);
                Assert.Equal(table.Keys, keys);
            }

            var typedRows = ReadProjectRows(connection, revision);
            var aliases = ReadRows(connection, $"SELECT node,legacy,canonical,decision FROM PermanentAliases{revision} ORDER BY node,legacy");
            var legacy = ReadRows(connection, $"SELECT node,legacy,title,historical,deleted FROM LegacyHistory{revision} ORDER BY node,legacy");
            var promoted = ReadRows(connection, $"SELECT id,payload FROM PromotedSnapshots{revision} ORDER BY id");
            var edges = ReadRows(connection, "SELECT a.node,a.legacy,t.Id FROM PermanentAliases a JOIN TodoItems t ON a.canonical=t.Id ORDER BY a.node");
            Assert.Equal(new object?[][] { ["LA","TODO-7","canonical-A"], ["LG","TODO-7","canonical-B"] }, edges);
            var native = new TargetData(typedRows, aliases, legacy, promoted, edges);
            return new TargetCapture(JsonHash(new { typedRows, aliases, legacy, promoted }), native);
        }

        /// <summary>Observes exact source/provider routing, unrelated project protection, target root and verification at each barrier.</summary>
        private Phase0Task006Frame Capture(string boundary)
        {
            var input = ObserveInputs();
            var original = Assert.IsType<FixtureFacts>(_original);
            Assert.Equal(original, input);
            using var route = _stores.OpenLocal(Control);
            using var hub = _stores.OpenLocal(Hub);
            using var native = _stores.OpenDolt(Target);
            using var other = _stores.OpenDolt(Other);
            var state = Assert.Single(ReadRows(route, "SELECT provider,write_open,outcome,error,derived FROM route"));
            var external = Assert.Single(Assert.Single(ReadRows(route, "SELECT COUNT(*) FROM external_effects")));
            var targetHead = host._sql.Cell(native, "SELECT HASHOF('HEAD')");
            var nativeCommits = host._sql.Read(native, "SELECT commit_hash,message FROM dolt_log WHERE commit_hash<>@p0", _bootstrap).Single();
            var join = IsJoin ? ObserveJoin(native, route, input, targetHead) : null;
            var target = join?.MainProjection ?? (state[2] as string == "verified" ? TargetProjection(native, true) : null);
            var verified = join?.FinalValidated ?? (target is not null && target.Hash == _expectedTargetProjection);
            if (join is null && verified)
            {
                Assert.Equal(_seed, targetHead);
                Assert.Equal(host._sql.Cell(native, "SELECT DOLT_HASHOF_DB('HEAD')"), host._sql.Cell(native, "SELECT DOLT_HASHOF_DB('WORKING')"));
                Assert.Equal(new object?[] { targetHead,"C0 verified seed root" }, Assert.Single(nativeCommits));
            }
            else if (join is null)
            {
                Assert.Equal(_bootstrap, targetHead);
                Assert.Empty(nativeCommits);
                Assert.Empty(host._sql.Read(native, "SHOW TABLES").Single());
            }
            var otherRows = JsonHash(ReadRows(other, "SELECT id,title FROM items ORDER BY id"));
            var otherRefs = JsonHash(ReadRows(other, "SELECT name,hash FROM dolt_branches ORDER BY name"));
            _otherRows ??= otherRows;
            _otherRefs ??= otherRefs;
            var externalCount = Convert.ToInt64(external, CultureInfo.InvariantCulture);
            var facts = new List<Phase0Task006Fact>
            {
                new("project","id",input.Project), new("branch","id",host._sql.Cell(native,"SELECT active_branch()")),
                new("other.rows","hash",Alias(otherRows,_otherRows,"other-rows-0")),
                new("other.refs","hash",Alias(otherRefs,_otherRefs,"other-refs-0")),
                new("source.original","hash",Alias(input.Source,original.Source,"source-0")),
                new("source.retained","bool",Bool(File.Exists(_sourceCopy) && File.Exists(_sourceOriginal))),
                new("source.readOnly","bool",Bool(input.SourceReadOnly)), new("external.dispatches","int",Number(externalCount)),
                new("manifest.migration","id",input.Migration), new("manifest.project","id",input.Project),
                new("manifest.mode","id",input.Mode), new("manifest.provider","id",input.Provider),
                new("manifest.source","hash",Alias(input.Source,original.Source,"source-0")),
                new("manifest.sourceSchema","int",input.SourceSchema), new("manifest.targetSchema","int",input.TargetSchema),
                new("manifest.domainInventory","vector",input.Domains),
                new("manifest.schemaInventory","hash",Alias(input.Schema,original.Schema,"B2-projection-0")),
                new("manifest.typedCanonicalHash","hash",Alias(input.Typed,original.Typed,"typed-source-0")),
                new("manifest.identityAccounting","vector",input.Accounting),
                new("manifest.historicalText","hash",Alias(input.Historical,original.Historical,"historical-text-0")),
                new("manifest.alias.LA.TODO-7","id",input.AliasLa), new("manifest.alias.LG.TODO-7","id",input.AliasLg),
                new("manifest.duplicateDecision","id",input.DuplicateDecision), new("manifest.divergenceRules","vector",input.DivergenceRules),
                new("manifest.wildcardDefault","bool",Bool(input.Wildcard)), new("audit.todoRows","int",Number(input.TodoAudit)),
                new("audit.genericRows","int",Number(input.GenericAudit)),
                new("audit.payloadHashes","hash",Alias(input.Audit,original.Audit,"audit-120")),
                new("audit.receipts","int",Number(input.ReceiptCount)), new("source.activeRouting","id",(string)state[0]!),
                new("target.writeOpen","bool",Bool(Convert.ToInt64(state[1],CultureInfo.InvariantCulture) != 0)),
                new("public.forceUpdates","int",Number(externalCount)), new("external.commandsReplayed","int",Number(externalCount)),
                new("derivedIndex","id",(string)state[4]!),
                new("verification.outcome","id",(string)state[2]!), new("verification.error","code",(string)state[3]!)
            };
            facts.AddRange(join?.Facts ??
            [
                new("seed.root","hash",verified ? Alias(targetHead,_seed!,"C0") : "absent"),
                new("seed.roots","int",Number(nativeCommits.Count)), new("seed.verified","bool",Bool(verified))
            ]);
            var address = $"task006/{_command!.Scenario}/{boundary}";
            var assets = new[]
            {
                Retain(boundary + ".command.json", new { address, command = _command, nativeConnection = "nonpooled", sourceMode = "read-only", nativeServerRestarted = false }),
                Retain(boundary + ".response.json", new { state, targetHead, target, expectedProjection = _expectedTargetProjection, verified, join }),
                Retain(boundary + ".query.json", new { address, input, facts, otherRows, otherRefs, nativeCommits, original = _sourceOriginal, source = _sourceCopy })
            };
            Retain(boundary + ".manifest.json", new { address, assets });
            if (boundary == "reopened")
            {
                var controlFile = route.DataSource;
                var hubFile = hub.DataSource;
                route.Close();
                hub.Close();
                Retain("retained-stores.json", new[] { RetainStore(controlFile, "route.sqlite"), RetainStore(hubFile, "hub.sqlite") });
            }
            return new Phase0Task006Frame(boundary, facts.ToArray(), address);
        }

        private string? _otherRows;
        private string? _otherRefs;

        /// <summary>Rereads catalog-selected physical rows with provider values normalized into exact canonical fields.</summary>
        private TableRows[] ReadProjectRows(DbConnection connection, string revision = "") =>
            _plan!.Tables.Select(table => new TableRows(table.Entity, table.Name,
                Ordered(ReadRows(connection, $"SELECT {Columns(table)} FROM {Quote(table.Name)}{revision}")
                    .Select(row => Normalize(table, row))))).ToArray();

        /// <summary>Reads source schemas independently and confirms selected column declarations and keys.</summary>
        private object[] SourceSchema(SqliteConnection source) => _plan!.Tables.Select(table =>
        {
            var observed = ReadRows(source, $"PRAGMA table_info({Quote(table.Name)})");
            Assert.Equal(table.Columns.Select(column => new object?[] { column.Name, column.SqliteType, column.Nullable ? 0L : 1L,
                Array.IndexOf(table.Keys, column.Name) + 1L }), observed.Select(row => new object?[] { row[1],row[2],row[3],row[5] }));
            return new { table.Name, observed };
        }).Cast<object>().ToArray();

        /// <summary>Requires independently inspected physical rows for each of the seven documented domains.</summary>
        private static string ObservedDomains(TableRows[] tables, object?[][] promoted, object?[][] aliases) =>
            string.Join(",", Domains.Where(domain => domain switch
            {
                "todo" => tables.Any(item => item.Name == "TodoItems" && item.Rows.Length > 0),
                "requirements" => tables.Any(item => item.Name == "Requirements" && item.Rows.Length > 0),
                "usecases" => tables.Any(item => item.Name == "UseCases" && item.Rows.Length > 0),
                "memories" => tables.Any(item => item.Name == "Memories" && item.Rows.Length > 0),
                "portableConfig" => tables.Any(item => item.Name == "Workspaces" && item.Rows.Length > 0),
                "promotedSessions" => promoted.Length > 0,
                "aliases" => aliases.Length > 0,
                _ => false
            }));

        /// <summary>Reads every real row with nulls and native values preserved.</summary>
        private static object?[][] ReadRows(DbConnection connection, string sql)
        {
            using var command = Phase0Task004NativeStateStore.Command(connection, sql);
            using var reader = command.ExecuteReader();
            var rows = new List<object?[]>();
            while (reader.Read())
            {
                rows.Add(Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? null : reader.GetValue(index)).ToArray());
            }
            return rows.ToArray();
        }

        /// <summary>Opens a fresh read-only, nonpooled handle to the retained original SQLite snapshot.</summary>
        private SqliteConnection OpenSource()
        {
            var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _sourceCopy, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ConnectionString);
            source.Open();
            return source;
        }

        /// <summary>Copies a closed operational fixture store and verifies exact retained bytes.</summary>
        private object RetainStore(string path, string name)
        {
            var retained = Path.Combine(_directory!, name);
            File.Copy(path, retained);
            var sha256 = FileHash(path);
            Assert.Equal(sha256, FileHash(retained));
            return new { path, retained, sha256 };
        }

        /// <summary>Retains and verifies a byte-exact manifest, command, result or independent query evidence item.</summary>
        private object Retain(string name, object payload)
        {
            var path = Path.Combine(_directory!, name);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
            }
            var sha256 = HashBytes(bytes);
            Assert.Equal(sha256, FileHash(path));
            host.ReportSeed(JsonSerializer.Serialize(new { path, sha256 }));
            return new { path, sha256 };
        }

        /// <summary>Orders normalized rows by exact serialized typed bytes consistently across both providers.</summary>
        private static object?[][] Ordered(IEnumerable<object?[]> rows) =>
            rows.OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal).ToArray();

        /// <summary>Resolves a fixture label only when actual evidence still equals the immutable baseline.</summary>
        private static string Alias(string actual, string expected, string name) => actual == expected ? name : actual;

        /// <summary>Formats the independently recovered numeric observation in invariant form.</summary>
        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>Formats a typed Boolean observation.</summary>
        private static string Bool(bool value) => value ? "true" : "false";

        /// <summary>Hashes the exact serialized typed payload.</summary>
        private static string JsonHash(object value) => HashBytes(JsonSerializer.SerializeToUtf8Bytes(value));

        /// <summary>Hashes raw bytes without changing the source.</summary>
        private static string HashBytes(byte[] value) => Convert.ToHexString(SHA256.HashData(value));

        /// <summary>Exact independently read native hashes and typed data for the retained seed identity.</summary>
        private sealed record TargetCapture(string Hash, TargetData Raw);

        /// <summary>The exact physical project rows and identity graphs independently read from Dolt.</summary>
        private sealed record TargetData(TableRows[] TypedRows, object?[][] Aliases, object?[][] Legacy, object?[][] Promoted, object?[][] Edges);

        /// <summary>One physical table projection with its typed rows.</summary>
        private sealed record TableRows(string Entity, string Name, object?[][] Rows);

        /// <summary>The independently read immutable original facts and exact durable audit membership totals.</summary>
        private sealed record FixtureFacts(string Migration, string Project, string Mode, string Provider, string SourceSchema, string TargetSchema,
            string DuplicateDecision, bool Wildcard, string Source, string Domains, string Schema, string Typed, string Historical, string Accounting,
            string AliasLa, string AliasLg, string DivergenceRules, int TodoAudit, int GenericAudit, string Audit, int ReceiptCount, bool SourceReadOnly);
    }
}
