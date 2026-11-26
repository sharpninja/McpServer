using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the clean and conflicting engine branches of the shared schema-evolution assertions.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B7, FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade
/// and ac-FeatureBranchSchemaCatchUp, TR-MCP-FEDERATION-013, TEST-MCP-234. The native Dolt scope
/// uses fresh connections and a fixture review file. Application starts, admission, preflight,
/// binary swaps and process restarts remain in the complete separate assertion.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeSchemaEvolutionEngineTests(ITestOutputHelper output)
{
    private const string Database = "schemaevolution";
    private const string Maintenance = "maintenance/schema-2";
    private const string Feature = "feature/unpublished";
    private const string Integration = "integration/schema-feature";
    private const string ReviewStore = "evolutionreview";
    private static readonly long MomentTicks = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).Ticks + 1234567;

    private readonly Phase0Task006NativeSql _sql = new(output);
    private readonly Dictionary<string, string> _symbolsByHash = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _committedRoots = new(StringComparer.Ordinal);
    private readonly List<EngineFrame> _frames = [];
    private string[] _bootstrap = [];
    private string? _featureDraftRoot;

    /// <summary>Executes the shared typed branch observations across the real clean or conflicted native merge.</summary>
    /// <param name="kind">The existing clean or conflict evolution fixture.</param>
    [Theory]
    [InlineData("clean")]
    [InlineData("conflict")]
    public void NativeEngineRetainsExactSchemaEvolution(string kind)
    {
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        stores.CreateDoltDatabase(Database);
        var reviewPath = CreateReviewStore(stores);
        var (common, offline, unpublished, expand) = Prepare(stores, kind == "conflict");
        Observe(stores, kind, 0, expand);

        using (var mainWriter = OpenBranch(stores, "main"))
        {
            _sql.Read(mainWriter, "CALL DOLT_MERGE('--no-ff', '-m', 'M1 main catch-up', @p0)", Maintenance);
        }
        var mergedMain = ObserveMerge(stores, "main", "M1", offline, expand);
        Observe(stores, kind, 3, expand);

        using (var featureWriter = OpenBranch(stores, Feature))
        {
            var rejection = Assert.Throws<MySqlException>(() =>
                _sql.Read(featureWriter, "UPDATE todos SET added=@p0 WHERE id='TODO-007'", "domain-value"));
            Assert.Equal(1105, rejection.Number);
            Assert.Equal("HY000", rejection.SqlState);
            Assert.Contains("column \"added\" could not be found in any table in scope", rejection.Message, StringComparison.Ordinal);
        }
        Observe(stores, kind, 4, expand);

        if (kind == "conflict")
        {
            RetainConflict(stores, unpublished, expand);
            Observe(stores, kind, 5, expand, privateRef: unpublished);
            VerifyMainFieldIsStillRepresentable(stores, mergedMain);
            Observe(stores, kind, 6, expand, privateRef: unpublished);
        }
        else
        {
            using (var featureWriter = OpenBranch(stores, Feature))
            {
                _sql.Read(featureWriter, "CALL DOLT_MERGE('--no-ff', '-m', 'F2 feature catch-up', @p0)", Maintenance);
            }
            var mergedFeature = ObserveMerge(stores, Feature, "F2", unpublished, expand);
            Observe(stores, kind, 5, expand);
            using (var featureWriter = OpenBranch(stores, Feature))
            {
                _sql.Read(featureWriter, "UPDATE todos SET added=@p0 WHERE id='TODO-007'", "domain-value");
            }
            using (var independentDraftReader = OpenBranch(stores, Feature))
            {
                Assert.Equal(mergedFeature, Head(independentDraftReader));
                _featureDraftRoot = _sql.Cell(independentDraftReader, "SELECT DOLT_HASHOF_DB('WORKING')");
                Assert.NotEqual(_committedRoots[mergedFeature], _featureDraftRoot);
            }
            Observe(stores, kind, 6, expand);
            Observe(stores, kind, 7, expand);
        }

        Assert.All(_frames.Zip(_frames.Skip(1)), adjacent =>
        {
            Assert.NotEqual(adjacent.First.Branches[0].ConnectionId, adjacent.Second.Branches[0].ConnectionId);
            Assert.NotEqual(adjacent.First.Branches[1].ConnectionId, adjacent.Second.Branches[1].ConnectionId);
        });
        RetainEvidence(kind, common, reviewPath);
    }

    /// <summary>Creates independent old-schema branch histories and the sole hub-authored expansion.</summary>
    private (string Common, string Main, string Feature, string Expand) Prepare(Phase0Task004NativeStateStore stores, bool conflict)
    {
        string common;
        string offline;
        using (var main = OpenBranch(stores, "main"))
        {
            var bootstrapHead = Head(main);
            _bootstrap = ReadHashes(main);
            Assert.Contains(bootstrapHead, _bootstrap);
            _sql.Read(main, """
                CREATE TABLE todos (id varchar(32) PRIMARY KEY, title varchar(80) NOT NULL, amount decimal(10,4) NOT NULL,
                    instant_ticks BIGINT NOT NULL, note varchar(80) NULL)
                """);
            _sql.Read(main, "CREATE TABLE schema_history (version varchar(32) PRIMARY KEY)");
            _sql.Read(main, "INSERT INTO schema_history VALUES ('schema1')");
            _sql.Read(main, """
                INSERT INTO todos VALUES ('TODO-007','base-title',12.34,@p0,NULL),
                    ('TODO-008','legacy-feature',56.78,@p0,'résumé')
                """, MomentTicks);
            common = _sql.Commit(main, "C0 old schema");
            Bind("C0", common);
            AssertParents(main, common, bootstrapHead);
            _sql.Read(main, "CALL DOLT_BRANCH(@p0,@p1)", Maintenance, common);
            _sql.Read(main, "CALL DOLT_BRANCH(@p0,@p1)", Feature, common);
            _sql.Read(main, "UPDATE todos SET title='offline-κόσμος' WHERE id='TODO-007'");
            offline = _sql.Commit(main, "B1 offline main");
            Bind("B1", offline);
            AssertParents(main, offline, common);
        }

        string unpublished;
        using (var feature = OpenBranch(stores, Feature))
        {
            _sql.Read(feature, "UPDATE todos SET title='feature-title' WHERE id='TODO-008'");
            unpublished = _sql.Commit(feature, "F1 unpublished feature");
            Bind("F1", unpublished);
            AssertParents(feature, unpublished, common);
        }

        using var hub = OpenBranch(stores, Maintenance);
        Assert.Equal(common, Head(hub));
        _sql.Read(hub, "ALTER TABLE todos ADD COLUMN added varchar(80) NOT NULL DEFAULT 'expanded'");
        _sql.Read(hub, "INSERT INTO schema_history VALUES ('schema2')");
        if (conflict)
        {
            _sql.Read(hub, "UPDATE todos SET title='hub-title' WHERE id='TODO-008'");
        }
        _sql.Read(hub, "CALL DOLT_COMMIT('-Am','S1 hub expand','--author=Hub Maintenance <fixture@example.invalid>')");
        var expand = Head(hub);
        Bind("S1", expand);
        AssertParents(hub, expand, common);
        Assert.Equal(new object?[] { expand, "Hub Maintenance" }, Assert.Single(_sql.Read(hub,
            "SELECT commit_hash,committer FROM dolt_log WHERE message='S1 hub expand'").Single()));
        return (common, offline, unpublished, expand);
    }

    /// <summary>Binds a successful merge to its first independent head and the exact active-first parent order.</summary>
    private string ObserveMerge(Phase0Task004NativeStateStore stores, string branch, string symbol, string active, string incoming)
    {
        using var reader = OpenBranch(stores, branch);
        var result = Head(reader);
        AssertParents(reader, result, active, incoming);
        Bind(symbol, result);
        return result;
    }

    /// <summary>Reads the native three-way conflict in a private transaction and records the exact rejected candidate.</summary>
    private void RetainConflict(Phase0Task004NativeStateStore stores, string unpublished, string expand)
    {
        using (var observer = OpenBranch(stores, Feature))
        {
            Assert.Equal(unpublished, Head(observer));
            _sql.Read(observer, "CALL DOLT_BRANCH(@p0,@p1)", Integration, unpublished);
        }
        object?[] conflict;
        using (var attempt = OpenBranch(stores, Integration))
        {
            _sql.Read(attempt, "START TRANSACTION");
            _sql.Read(attempt, "CALL DOLT_MERGE('--no-commit','--no-ff',@p0)", Maintenance);
            conflict = Assert.Single(_sql.Read(attempt, """
                SELECT base_id,base_title,our_title,their_title FROM dolt_conflicts_todos ORDER BY base_id
                """).Single());
            Assert.Equal(4, conflict.Length);
            _sql.Read(attempt, "ROLLBACK");
        }
        using (var reader = OpenBranch(stores, Integration))
        {
            Assert.Equal(unpublished, Head(reader));
            Assert.Equal(_sql.Cell(reader, "SELECT DOLT_HASHOF_DB('HEAD')"), _sql.Cell(reader, "SELECT DOLT_HASHOF_DB('WORKING')"));
        }
        using var review = stores.OpenLocal(ReviewStore);
        Phase0Task004NativeStateStore.Execute(review, "INSERT INTO review VALUES (@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8)",
            Feature, unpublished, expand, "needs_review", conflict[0], "Title", conflict[1], conflict[2], conflict[3]);
    }

    /// <summary>Proves an independent main SQL transaction can represent the S1 operation without persisting a draft.</summary>
    private void VerifyMainFieldIsStillRepresentable(Phase0Task004NativeStateStore stores, string mergedMain)
    {
        using var main = OpenBranch(stores, "main");
        _sql.Read(main, "START TRANSACTION");
        _sql.Read(main, "UPDATE todos SET added=@p0 WHERE id='TODO-007'", "domain-value");
        Assert.Equal("domain-value", _sql.Cell(main, "SELECT added FROM todos WHERE id='TODO-007'"));
        _sql.Read(main, "ROLLBACK");
        Assert.Equal(mergedMain, Head(main));
        Assert.Equal(_committedRoots[mergedMain], _sql.Cell(main, "SELECT DOLT_HASHOF_DB('WORKING')"));
    }

    /// <summary>Reads all physical refs, observes the two scoped branches and invokes the unchanged branch assertions.</summary>
    private void Observe(Phase0Task004NativeStateStore stores, string kind, int stage, string expand, string? privateRef = null)
    {
        var branches = new[] { ReadBranch(stores, "main", "main"), ReadBranch(stores, Feature, "feature") };
        using var observer = stores.OpenDolt(Database);
        var refs = _sql.Read(observer, "SELECT name,hash FROM dolt_branches ORDER BY name").Single();
        var expected = branches.ToDictionary(branch => branch.NativeName, branch => branch.NativeHead, StringComparer.Ordinal);
        expected.Add(Maintenance, expand);
        if (privateRef is not null)
        {
            expected.Add(Integration, privateRef);
        }
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), refs.Select(row => Assert.IsType<string>(row[0])));
        Assert.All(refs, row => Assert.Equal(expected[Assert.IsType<string>(row[0])], Assert.IsType<string>(row[1])));
        var (review, reviewRows) = ReadReview(stores, branches[1].NativeHead, expand);
        _frames.Add(new(stage, branches, refs, reviewRows, review));
        Phase0SchemaEvolutionContract.AssertEngineState(kind, stage, branches.Select(branch => branch.Observation).ToArray(), review);
    }

    /// <summary>Independently reads one physical branch's exact current and committed roots, graph, rows and working draft.</summary>
    private EngineBranch ReadBranch(Phase0Task004NativeStateStore stores, string branch, string fixtureName)
    {
        using var reader = OpenBranch(stores, branch);
        var nativeHead = Head(reader);
        var head = _symbolsByHash[nativeHead];
        var committed = _sql.Cell(reader, "SELECT DOLT_HASHOF_DB('HEAD')");
        var staged = _sql.Cell(reader, "SELECT DOLT_HASHOF_DB('STAGED')");
        var working = _sql.Cell(reader, "SELECT DOLT_HASHOF_DB('WORKING')");
        Assert.Equal(committed, staged);
        if (_committedRoots.TryGetValue(nativeHead, out var prior))
        {
            Assert.Equal(prior, committed);
        }
        else
        {
            _committedRoots.Add(nativeHead, committed);
        }

        var definition = Assert.IsType<string>(Assert.Single(_sql.Read(reader, "SHOW CREATE TABLE todos").Single())[1]);
        var columns = _sql.Read(reader, "SHOW COLUMNS FROM todos LIKE 'added'").Single();
        var expanded = columns.Count > 0;
        var verified = false;
        if (expanded)
        {
            var added = Assert.Single(columns);
            Assert.Equal("added", added[0]);
            Assert.Equal("varchar(80)", added[1]);
            Assert.Equal("NO", added[2]);
            Assert.Equal("'expanded'", added[4]);
            verified = true;
        }

        var committedRows = ReadRows(reader, expanded, committed: true);
        var workRows = ReadRows(reader, expanded, committed: false);
        Assert.Equal(committedRows.Select(row => row.Id), workRows.Select(row => row.Id));
        var changes = committedRows.Zip(workRows).Where(pair => pair.First != pair.Second).ToArray();
        var draft = committed == working ? null : Assert.Single(changes).Second;
        if (draft is null)
        {
            Assert.Empty(changes);
        }
        else
        {
            Assert.Equal(_featureDraftRoot, working);
            Assert.Equal(Feature, branch);
        }

        var physicalHistory = ReadHashes(reader);
        Assert.All(_bootstrap, hash => Assert.Contains(hash, physicalHistory));
        var ancestry = physicalHistory.Except(_bootstrap, StringComparer.Ordinal).Select(hash => _symbolsByHash[hash]).ToArray();
        var migrationRows = _sql.Read(reader, "SELECT version FROM schema_history AS OF 'HEAD' ORDER BY version").Single();
        var migrated = migrationRows.Select(row => Assert.IsType<string>(Assert.Single(row))).ToArray();
        var workingAlias = draft is null ? $"clean-{head}" : $"working-{head}-domain-edit";
        var observation = new Phase0SchemaEvolutionBranch(fixtureName, head, expanded ? 2 : 1, verified,
            workingAlias, migrated, ancestry, committedRows, draft);
        return new(branch, reader.ServerThread, nativeHead, committed, staged, working, definition, physicalHistory, workRows, observation);
    }

    /// <summary>Projects a native two-row result while retaining the exact seven-digit UTC instant and decimal value.</summary>
    private Phase0SchemaEvolutionRow[] ReadRows(MySqlConnection connection, bool expanded, bool committed)
    {
        var fields = expanded ? "id,title,amount,instant_ticks,note,added" : "id,title,amount,instant_ticks,note";
        var atHead = committed ? " AS OF 'HEAD'" : "";
        return _sql.Read(connection, $"SELECT {fields} FROM todos{atHead} ORDER BY id").Single()
            .Select(row => new Phase0SchemaEvolutionRow(Assert.IsType<string>(row[0]), Assert.IsType<string>(row[1]),
                Assert.IsType<decimal>(row[2]), new(Assert.IsType<long>(row[3]), TimeSpan.Zero),
                (string?)row[4], expanded ? (string?)row[5] : null)).ToArray();
    }

    /// <summary>Creates the independent fixture-local receipt store for both the intact and conflicting cases.</summary>
    private static string CreateReviewStore(Phase0Task004NativeStateStore stores)
    {
        using var review = stores.OpenLocal(ReviewStore, create: true);
        Phase0Task004NativeStateStore.Execute(review, """
            CREATE TABLE review (branch TEXT PRIMARY KEY,local_ref TEXT NOT NULL,incoming_ref TEXT NOT NULL,
                state TEXT NOT NULL,row_id TEXT NOT NULL,field TEXT NOT NULL,
                base_value TEXT NOT NULL,local_value TEXT NOT NULL,incoming_value TEXT NOT NULL)
            """);
        return review.DataSource;
    }

    /// <summary>Checks the actual review row against the observed local and incoming native ref pair.</summary>
    private static (Phase0SchemaEvolutionReview? Review, string[][] Rows) ReadReview(
        Phase0Task004NativeStateStore stores, string local, string incoming)
    {
        using var observer = stores.OpenLocal(ReviewStore);
        using var command = Phase0Task004NativeStateStore.Command(observer, """
            SELECT branch,local_ref,incoming_ref,state,row_id,field,base_value,local_value,incoming_value FROM review ORDER BY branch
            """);
        using var reader = command.ExecuteReader();
        var rows = new List<string[]>();
        while (reader.Read())
        {
            rows.Add(Enumerable.Range(0, reader.FieldCount).Select(reader.GetString).ToArray());
        }
        if (rows.Count == 0)
        {
            return (null, []);
        }

        var row = Assert.Single(rows);
        Assert.Equal(new[] { Feature, local, incoming }, row[..3]);
        return (new("feature", row[3], row[4], row[5], row[6], row[7], row[8]), rows.ToArray());
    }

    /// <summary>Opens a private nonpooled native SQL handle and selects the named branch.</summary>
    private MySqlConnection OpenBranch(Phase0Task004NativeStateStore stores, string branch)
    {
        var connection = stores.OpenDolt(Database);
        try
        {
            _sql.Read(connection, "CALL DOLT_CHECKOUT(@p0)", branch);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Reads the exact committed hash from the selected native connection.</summary>
    private string Head(MySqlConnection connection) => _sql.Cell(connection, "SELECT HASHOF('HEAD')");

    /// <summary>Reads every reachable committed identity from the current real ref before normalization.</summary>
    private string[] ReadHashes(MySqlConnection connection) =>
        _sql.Read(connection, "SELECT commit_hash FROM dolt_log ORDER BY commit_hash").Single()
            .Select(row => Assert.IsType<string>(Assert.Single(row))).ToArray();

    /// <summary>Checks the exact ordered parent list from native commit history.</summary>
    private void AssertParents(MySqlConnection connection, string child, params string[] parents) =>
        Assert.Equal(parents, _sql.Read(connection, """
            SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_index
            """, child).Single().Select(row => Assert.IsType<string>(Assert.Single(row))));

    /// <summary>Records each fixture symbol as a permanent one-to-one native identity.</summary>
    private void Bind(string symbol, string hash)
    {
        Assert.DoesNotContain(symbol, _symbolsByHash.Values);
        Assert.DoesNotContain(hash, _bootstrap);
        _symbolsByHash.Add(hash, symbol);
    }

    /// <summary>Retains the typed snapshots, native identity mapping and a separate copy of the fixture-only review evidence.</summary>
    private void RetainEvidence(string kind, string common, string reviewPath)
    {
        var configuredRoot = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(configuredRoot));
        var directory = Directory.CreateDirectory(Path.Combine(configuredRoot, $"b7-engine-{kind}")).FullName;
        var retainedReview = Path.Combine(directory, "review.sqlite");
        File.Copy(reviewPath, retainedReview);
        var reviewDigest = FileDigest(reviewPath);
        Assert.Equal(reviewDigest, FileDigest(retainedReview));
        var ownership = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_DOLT_OWNERSHIP")!;
        var path = Path.Combine(directory, "engine.json");
        using (var receipt = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(receipt, new
            {
                kind, common, bootstrap = _bootstrap, symbolsByHash = _symbolsByHash, frames = _frames,
                review = new { source = reviewPath, copy = retainedReview, sha256 = reviewDigest, fixtureOnly = true },
                ownership = new { path = ownership, sha256 = FileDigest(ownership) },
                applicationLifecycleExercised = false, nativeProcessRestarted = false
            });
        }
        output.WriteLine(JsonSerializer.Serialize(new { path, sha256 = FileDigest(path) }));
    }

    /// <summary>Hashes the exact existing observed file bytes.</summary>
    private static string FileDigest(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    /// <summary>Retains physical branch identities and the typed projection used by the common contract.</summary>
    private sealed record EngineBranch(string NativeName, long ConnectionId, string NativeHead,
        string CommittedRoot, string StagedRoot, string WorkingRoot, string Definition, string[] PhysicalHistory,
        Phase0SchemaEvolutionRow[] WorkingRows, Phase0SchemaEvolutionBranch Observation);

    /// <summary>Retains each independently observed transition with complete fixture scope and review rows.</summary>
    private sealed record EngineFrame(int Stage, EngineBranch[] Branches, List<object?[]> Refs, string[][] ReviewRows,
        Phase0SchemaEvolutionReview? Review);
}