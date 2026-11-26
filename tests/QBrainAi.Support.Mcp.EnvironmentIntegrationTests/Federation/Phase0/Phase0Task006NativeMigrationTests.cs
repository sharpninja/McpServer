using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Tests the seed capability and representative legacy divergence on owned native repositories.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-SeedPhaseRejectsJoin,
/// ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview,
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. Uses SQLite inputs and actual Dolt ancestry.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeMigrationTests(ITestOutputHelper output)
{
    /// <summary>Reuses the original seed-only capability contract on an empty native target.</summary>
    [Fact]
    public void SeedOnlyRefusesJoinWithoutNativeCommitOrRoutingChange() =>
        Phase0SafetyBoundaryContract.AssertSeedRejectsJoin(new NativeMigrationProbe(new Phase0Task006NativeSql(output), output));

    /// <summary>Confirms the same persisted capability gate permits the approved seed operation.</summary>
    [Fact]
    public void SeedOnlyCapabilityCreatesOneNativeRootForSeed()
    {
        var observed = new NativeMigrationProbe(new Phase0Task006NativeSql(output), output).RequestMigration("seed", "Ph3");
        Assert.Equal(new(200, "seeded", 1, "sqlite"), observed);
    }


    /// <summary>Requires review for two same-ID legacy alternatives and retains C0/J1 in actual merged ancestry.</summary>
    [Fact]
    public void ReviewedJoinPreservesSeedAncestryAndBothLegacyIdentities()
    {
        var probe = new NativeMigrationProbe(new Phase0Task006NativeSql(output), output);
        probe.Prepare();
        var seed = probe.MakeSource("seedsrc", "seed A", "seed B");
        var joining = probe.MakeSource("joinsrc", "changed A", "changed B");
        var common = probe.Seed(seed);
        var unchanged = probe.ReadTarget();
        Assert.Equal(common, unchanged.Head);
        Assert.False(unchanged.WriteOpen);
        Assert.Equal("sqlite", unchanged.Routing);

        var refused = probe.Join(joining, common, new Dictionary<string, string>(StringComparer.Ordinal));
        Assert.Equal("needs_review", refused.Code);
        Assert.Null(refused.Head);
        Assert.Equal(unchanged, probe.ReadTarget());

        var joined = probe.Join(joining, common, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["canonical-A"] = "take",
            ["canonical-B"] = "keep"
        });
        var imported = Assert.IsType<string>(joined.Head);
        Assert.Equal("reviewed", joined.Code);
        probe.AssertImported(imported, common, joining);
        var pending = probe.ReadTarget();
        Assert.Equal(common, pending.Head);
        Assert.False(pending.WriteOpen);
        Assert.Equal("sqlite", pending.Routing);

        var merged = probe.MergeReviewedJoin(common, imported);
        var final = probe.ReadTarget();
        Assert.Equal(merged, final.Head);
        Assert.False(final.WriteOpen);
        Assert.Equal("sqlite", final.Routing);
        probe.AssertRetainedInputs(seed, joining);
    }

    /// <summary>Immutable legacy row including exact historical text bytes.</summary>
    /// <param name="Node">Legacy origin node tag.</param>
    /// <param name="Id">Legacy local identity. Another origin can use the same local identity.</param>
    /// <param name="Title">The current legacy title.</param>
    /// <param name="Historical">Byte-exact historical reference text.</param>
    private sealed record LegacyRow(string Node, string Id, string Title, byte[] Historical);

    /// <summary>Independently measured typed source and raw on-disk backup witness.</summary>
    /// <param name="Database">Named source snapshot inside the run's control directory.</param>
    /// <param name="Path">Exact retained local source path.</param>
    /// <param name="RetainedPath">Verified byte-identical retained copy.</param>
    /// <param name="Sha256">Immutable file digest.</param>
    /// <param name="Rows">Exact ordered typed source content.</param>
    private sealed record SourceSnapshot(string Database, string Path, string RetainedPath, string Sha256, LegacyRow[] Rows);

    /// <summary>Independent target history, routing and open/closed state.</summary>
    /// <param name="Head">Observed native target main head.</param>
    /// <param name="Refs">Stable native branch/ref inventory.</param>
    /// <param name="Routing">Observed active provider.</param>
    /// <param name="WriteOpen">Whether target write routing is enabled.</param>
    private sealed record TargetSnapshot(string Head, string Refs, string Routing, bool WriteOpen);

    /// <summary>Disposable native B8 probe and capability gate.</summary>
    private sealed class NativeMigrationProbe(Phase0Task006NativeSql sql, ITestOutputHelper output) : IPhase0SchemaSeedProbe
    {
        private const string Target = "migration";
        private const string Routing = "routing";
        private const string LegacyId = "TODO-7";
        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();

        /// <inheritdoc />
        public Phase0SeedObservation RequestMigration(string mode, string implementedPhase)
        {
            Prepare();
            var before = ReadTarget();
            var legacy = MakeSource("capsource", "source A", "source B");
            bool supported;
            using (var registry = _stores.OpenLocal(Routing))
            {
                using var capability = Phase0Task004NativeStateStore.Command(registry,
                    "SELECT enabled FROM capability WHERE phase=@p0 AND mode=@p1", implementedPhase, mode);
                supported = Equals(capability.ExecuteScalar(), 1L);
            }

            if (supported)
            {
                Seed(legacy);
            }

            var after = ReadTarget();
            if (!supported)
            {
                Assert.Equal(before, after);
            }

            AssertRetainedInputs(legacy);
            using var observer = _stores.OpenDolt(Target);
            var committed = sql.Read(observer, "SELECT commit_hash FROM dolt_log WHERE commit_hash<>@p0", before.Head).Single();
            output.WriteLine(JsonSerializer.Serialize(new { implementedPhase, mode, supported, commits = committed.Count }));
            return supported ? new Phase0SeedObservation(200, "seeded", committed.Count, after.Routing)
                : new Phase0SeedObservation(501, "unsupported_capability", committed.Count, after.Routing);
        }

        /// <inheritdoc />
        public Phase0MaintenanceObservation RequestContract(bool allPublicBranchesCurrent, bool unpublishedBranchAttested) =>
            throw new NotSupportedException("The migration fixture does not implement maintenance preflight.");

        /// <summary>Creates an initially empty target and an independent original-provider routing record.</summary>
        internal void Prepare()
        {
            _stores.CreateDoltDatabase(Target);
            using var route = _stores.OpenLocal(Routing, create: true);
            Phase0Task004NativeStateStore.Execute(route, """
                CREATE TABLE route (project TEXT PRIMARY KEY, provider TEXT NOT NULL, target_open INTEGER NOT NULL);
                INSERT INTO route VALUES ('Atlas', 'sqlite', 0);
                CREATE TABLE capability (phase TEXT NOT NULL, mode TEXT NOT NULL, enabled INTEGER NOT NULL, PRIMARY KEY(phase,mode));
                INSERT INTO capability VALUES ('Ph3','seed',1), ('Ph3','join',0);
                """);
        }

        /// <summary>Creates and freezes one original legacy source snapshot.</summary>
        /// <param name="database">The distinct private snapshot database suffix.</param>
        /// <param name="titleA">The first legacy node's title.</param>
        /// <param name="titleB">The second legacy node's title.</param>
        /// <returns>Captured exact SQLite bytes and decoded typed rows.</returns>
        internal SourceSnapshot MakeSource(string database, string titleA, string titleB)
        {
            string path;
            using (var source = _stores.OpenLocal(database, create: true))
            {
                path = source.DataSource;
                Phase0Task004NativeStateStore.Execute(source, """
                    CREATE TABLE todo (node TEXT NOT NULL, id TEXT NOT NULL, title TEXT NOT NULL, historical BLOB NOT NULL, PRIMARY KEY (node,id));
                    """);
                Phase0Task004NativeStateStore.Execute(source, "INSERT INTO todo VALUES (@p0,@p1,@p2,@p3)",
                    "LA", LegacyId, titleA, Encoding.UTF8.GetBytes("history: TODO-7 café\r\n"));
                Phase0Task004NativeStateStore.Execute(source, "INSERT INTO todo VALUES (@p0,@p1,@p2,@p3)",
                    "LG", LegacyId, titleB, Encoding.UTF8.GetBytes("history: TODO-7 文\r\n"));
            }

            var rows = ReadSource(path);
            var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
            Assert.False(string.IsNullOrWhiteSpace(root));
            Assert.True(Path.IsPathFullyQualified(root));
            var retained = Directory.CreateDirectory(Path.Combine(root, "b8-source-" + Guid.NewGuid().ToString("N")));
            var copy = Path.Combine(retained.FullName, database + ".sqlite");
            File.Copy(path, copy);
            var snapshot = new SourceSnapshot(database, path, copy, HashFile(path), rows);
            Assert.Equal(snapshot.Sha256, HashFile(copy));
            output.WriteLine(JsonSerializer.Serialize(snapshot));
            return snapshot;
        }

        /// <summary>Seeds one immutable target root, retaining both aliases and exact historical bytes.</summary>
        /// <param name="source">The independent typed and raw original source snapshot.</param>
        /// <returns>The original common Dolt commit hash.</returns>
        internal string Seed(SourceSnapshot source)
        {
            using var target = _stores.OpenDolt(Target);
            sql.Read(target, "CREATE TABLE todos (id varchar(64) PRIMARY KEY, title varchar(256) NOT NULL, historical varbinary(256) NOT NULL)");
            sql.Read(target, "CREATE TABLE aliases (node char(2), legacy varchar(64), canonical varchar(64) NOT NULL UNIQUE, PRIMARY KEY(node,legacy))");
            sql.Read(target, "CREATE TABLE legacy_links (node char(2), legacy varchar(64), target varchar(64) NOT NULL, PRIMARY KEY(node,legacy))");
            sql.Read(target, "CREATE TABLE migration_manifest (mode varchar(16) PRIMARY KEY, provider varchar(16) NOT NULL, source_sha char(64) NOT NULL, source_schema int NOT NULL, target_schema int NOT NULL, policy varchar(32) NOT NULL)");
            sql.Read(target, "CREATE TABLE row_review (canonical varchar(64) PRIMARY KEY, choice varchar(8) NOT NULL, source_title varchar(256) NOT NULL)");
            foreach (var row in source.Rows)
            {
                var canonical = Map(row.Node);
                sql.Read(target, "INSERT INTO todos VALUES (@p0,@p1,@p2)", canonical, row.Title, row.Historical);
                sql.Read(target, "INSERT INTO aliases VALUES (@p0,@p1,@p2)", row.Node, row.Id, canonical);
                sql.Read(target, "INSERT INTO legacy_links VALUES (@p0,@p1,@p2)", row.Node, row.Id, canonical);
            }

            sql.Read(target, "INSERT INTO migration_manifest VALUES ('seed','sqlite',@p0,1,1,'explicit-keep-both')", source.Sha256);
            var common = sql.Commit(target, "C0");
            AssertAliases(target);
            Assert.Equal(source.Rows.Select(row => Convert.ToHexString(row.Historical)),
                sql.Read(target, "SELECT HEX(historical) FROM todos ORDER BY id").Single().Select(row => row[0] as string));
            return common;
        }

        /// <summary>Creates exactly one join commit if every divergent row has an explicit disposition.</summary>
        /// <param name="source">The retained source snapshot from the joining node.</param>
        /// <param name="common">The independently verified original seed commit.</param>
        /// <param name="decisions">Per-canonical-row keep or take instructions.</param>
        /// <returns>The logical reviewed/refusal outcome and actual imported head, if any.</returns>
        internal (string Code, string? Head) Join(SourceSnapshot source, string common, IReadOnlyDictionary<string, string> decisions)
        {
            using var target = _stores.OpenDolt(Target);
            Assert.Equal(common, sql.Cell(target, "SELECT HASHOF('HEAD')"));
            var current = sql.Read(target, "SELECT id,title FROM todos ORDER BY id").Single()
                .ToDictionary(row => (string)row[0]!, row => (string)row[1]!, StringComparer.Ordinal);
            var divergent = source.Rows.Where(row => current[Map(row.Node)] != row.Title).ToArray();
            Assert.Equal(2, divergent.Length);
            if (decisions.Count != divergent.Length || divergent.Any(row =>
                    !decisions.TryGetValue(Map(row.Node), out var choice) || choice is not ("keep" or "take")))
            {
                output.WriteLine(JsonSerializer.Serialize(new { project = "Atlas", source = source.Sha256,
                    parent = common, cases = divergent.Select(row => new { target = Map(row.Node), row.Title }), result = "needs_review" }));
                return ("needs_review", null);
            }

            sql.Read(target, "CALL DOLT_CHECKOUT('-b', 'migration/join')");
            sql.Read(target, "INSERT INTO migration_manifest VALUES ('join','sqlite',@p0,1,1,'explicit-per-row')", source.Sha256);
            foreach (var row in divergent)
            {
                var canonical = Map(row.Node);
                var choice = decisions[canonical];
                sql.Read(target, "INSERT INTO row_review VALUES (@p0,@p1,@p2)", canonical, choice, row.Title);
                if (choice == "take")
                {
                    sql.Read(target, "UPDATE todos SET title=@p0 WHERE id=@p1", row.Title, canonical);
                }
            }

            return ("reviewed", sql.Commit(target, "J1 reviewed source import"));
        }

        /// <summary>Independently verifies the immutable imported branch's direct parent, manifest and two review records.</summary>
        /// <param name="imported">The verified J1.</param>
        /// <param name="common">The original C0.</param>
        /// <param name="joining">The retained immutable source snapshot.</param>
        internal void AssertImported(string imported, string common, SourceSnapshot joining)
        {
            using var reader = _stores.OpenDolt(Target);
            sql.Read(reader, "CALL DOLT_CHECKOUT('migration/join')");
            Assert.Equal(imported, sql.Cell(reader, "SELECT HASHOF('HEAD')"));
            Assert.Equal(new[] { common }, Parents(reader, imported));
            Assert.Equal(joining.Sha256, sql.Cell(reader, "SELECT source_sha FROM migration_manifest WHERE mode='join'"));
            Assert.Equal(new[] { "canonical-A/take/changed A", "canonical-B/keep/changed B" },
                sql.Read(reader, "SELECT CONCAT(canonical,'/',choice,'/',source_title) FROM row_review ORDER BY canonical").Single().Select(row => row[0] as string));
            AssertAliases(reader);
        }

        /// <summary>Creates the local reviewed no-fast-forward merge and checks its exact parents and rows.</summary>
        /// <param name="common">The original C0.</param>
        /// <param name="imported">The reviewed immutable J1.</param>
        /// <returns>The actual candidate M1.</returns>
        internal string MergeReviewedJoin(string common, string imported)
        {
            using (var writer = _stores.OpenDolt(Target))
            {
                sql.Read(writer, "CALL DOLT_MERGE('--no-ff','-m','M1 reviewed migration','migration/join')");
            }

            using var observer = _stores.OpenDolt(Target);
            var head = sql.Cell(observer, "SELECT HASHOF('HEAD')");
            Assert.Equal(new[] { common, imported }.Order(StringComparer.Ordinal), Parents(observer, head));
            Assert.Equal(new[] { "changed A", "seed B" }, sql.Read(observer, "SELECT title FROM todos ORDER BY id").Single().Select(row => row[0] as string));
            AssertAliases(observer);
            return head;
        }

        /// <summary>Checks both retained source files and their typed rows still match the original observations.</summary>
        /// <param name="snapshots">The frozen original source captures.</param>
        internal void AssertRetainedInputs(params SourceSnapshot[] snapshots)
        {
            foreach (var snapshot in snapshots)
            {
                Assert.Equal(snapshot.Sha256, HashFile(snapshot.Path));
                Assert.Equal(snapshot.Sha256, HashFile(snapshot.RetainedPath));
                Assert.Equal(JsonSerializer.Serialize(snapshot.Rows), JsonSerializer.Serialize(ReadSource(snapshot.Path)));
            }
        }

        /// <summary>Independently observes target refs and active routing.</summary>
        /// <returns>Current physical history and control state.</returns>
        internal TargetSnapshot ReadTarget()
        {
            using var target = _stores.OpenDolt(Target);
            using var route = _stores.OpenLocal(Routing);
            using var command = Phase0Task004NativeStateStore.Command(route, "SELECT provider,target_open FROM route WHERE project='Atlas'");
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            var witness = new TargetSnapshot(sql.Cell(target, "SELECT HASHOF('HEAD')"),
                JsonSerializer.Serialize(sql.Read(target, "SELECT name,hash FROM dolt_branches ORDER BY name").Single()),
                reader.GetString(0), reader.GetBoolean(1));
            output.WriteLine(JsonSerializer.Serialize(witness));
            return witness;
        }

        /// <summary>Reads both original identities and byte-exact source payloads independently.</summary>
        /// <param name="path">The exact original SQLite snapshot path.</param>
        /// <returns>Ordered preserved legacy rows.</returns>
        private static LegacyRow[] ReadSource(string path)
        {
            var settings = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
                Pooling = false
            };
            using var source = new Microsoft.Data.Sqlite.SqliteConnection(settings.ConnectionString);
            source.Open();
            using var command = Phase0Task004NativeStateStore.Command(source, "SELECT node,id,title,historical FROM todo ORDER BY node,id");
            using var reader = command.ExecuteReader();
            var rows = new List<LegacyRow>();
            while (reader.Read())
            {
                rows.Add(new LegacyRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<byte[]>(3)));
            }

            return rows.ToArray();
        }

        /// <summary>Checks both native permanent aliases and active structured linkage.</summary>
        /// <param name="connection">An independently selected Dolt branch connection.</param>
        private void AssertAliases(MySqlConnection connection)
        {
            var rows = sql.Read(connection, """
                SELECT CONCAT(a.node,'/',a.legacy,'=',a.canonical,'/',l.target)
                FROM aliases a JOIN legacy_links l ON a.node=l.node AND a.legacy=l.legacy
                ORDER BY a.node,a.legacy
                """).Single();
            Assert.Equal(new[] { "LA/TODO-7=canonical-A/canonical-A", "LG/TODO-7=canonical-B/canonical-B" }, rows.Select(row => row[0] as string));
        }

        /// <summary>Reads actual direct ancestry from the native commit graph.</summary>
        /// <param name="connection">The observer's Dolt connection.</param>
        /// <param name="head">A measured history commit.</param>
        /// <returns>Exact actual direct parent hashes in stable order.</returns>
        private string[] Parents(MySqlConnection connection, string head) =>
            sql.Read(connection, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_hash", head).Single()
                .Select(row => Assert.IsType<string>(row[0])).ToArray();

        /// <summary>Resolves the two independently fixed fixture identities without any wildcard decision.</summary>
        /// <param name="node">The required explicit originating node.</param>
        /// <returns>Its fixture canonical identifier.</returns>
        private static string Map(string node) => node switch
        {
            "LA" => "canonical-A",
            "LG" => "canonical-B",
            _ => throw new InvalidOperationException("The source has an unaccounted identity.")
        };

        /// <summary>Hashes the exact retained source bytes without mutating the original file.</summary>
        /// <param name="path">The already closed, run-owned SQLite database.</param>
        /// <returns>The full byte digest.</returns>
        private static string HashFile(string path)
        {
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }
    }
}