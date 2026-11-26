using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Measures the versioned schema transition and older-feature write edges of the disposable Windows fixture.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B7, FR-MCP-181/186, TR-MCP-FEDERATION-008/013, TEST-MCP-229/234,
/// ac-IncompatibleSchemaDoesNotApply, ac-CompatibleSchemaDifferenceDoesNotBlockSync, ac-UnsupportedSchemaRejected
/// and ac-FeatureBranchSchemaCatchUp. Engine observations do not exercise an application binary or claim a full exact fixture pass.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeSchemaTransitionTests(ITestOutputHelper output)
{
    private readonly Phase0Task006NativeSql _sql = new(output);
    private static readonly long MomentTicks = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).Ticks + 1234567;

    /// <summary>Observes which independent native roots move when a competing versioned DDL change becomes visible.</summary>
    [Theory]
    [InlineData("changed-schema", "ALTER TABLE todos MODIFY COLUMN amount decimal(10,2) NOT NULL")]
    [InlineData("schema-revalidated", "ALTER TABLE todos COMMENT 'only-unrelated-metadata'")]
    [InlineData("stale", "ALTER TABLE todos ALTER COLUMN note SET DEFAULT 'changed-during-check'")]
    public void VersionedDdlChangesWorkingRootBeforeItChangesTheRef(string fixture, string ddl)
    {
        const string name = "schemaddl";
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        stores.CreateDoltDatabase(name);
        using var writer = stores.OpenDolt(name);
        CreateRows(writer);
        var beforeHead = _sql.Commit(writer, "D0 original settled destination");
        string beforeRoot;
        string beforeSchema;
        using (var before = stores.OpenDolt(name))
        {
            beforeRoot = Working(before);
            Assert.Equal(beforeRoot, Committed(before));
            beforeSchema = Definition(before);
        }

        _sql.Read(writer, ddl);
        using (var held = stores.OpenDolt(name))
        {
            Assert.Equal(beforeHead, Head(held));
            Assert.Equal(beforeRoot, Committed(held));
            Assert.NotEqual(beforeRoot, Working(held));
            Assert.NotEqual(beforeSchema, Definition(held));
            Assert.Equal(12.34m, Assert.IsType<decimal>(_sql.Read(held, "SELECT amount FROM todos WHERE id='TODO-007'").Single().Single()[0]));
        }

        var ddlHead = _sql.Commit(writer, "Competing destination DDL");
        using var after = stores.OpenDolt(name);
        Assert.NotEqual(beforeHead, ddlHead);
        Assert.Equal(ddlHead, Head(after));
        Assert.NotEqual(beforeRoot, Committed(after));
        Assert.Equal(Committed(after), Working(after));
        output.WriteLine("native transition case={0} originalHead={1} publishedHead={2}", fixture, beforeHead, ddlHead);
    }

    /// <summary>Uses actual old feature storage for a supported shared-field write and a refused S1-only write.</summary>
    [Fact]
    public void OlderFeatureCanPersistACompatibleDraftAndNeedsItsOwnS1CatchUpForDependentValues()
    {
        const string name = "olderfeature";
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        stores.CreateDoltDatabase(name);
        using var main = stores.OpenDolt(name);
        CreateRows(main);
        var common = _sql.Commit(main, "C0 schema1 common");
        _sql.Read(main, "CALL DOLT_BRANCH('feature', 'main')");
        _sql.Read(main, "CALL DOLT_BRANCH('hubexpand', 'main')");
        using var feature = stores.OpenDolt(name);
        _sql.Read(feature, "CALL DOLT_CHECKOUT('feature')");
        _sql.Read(feature, "UPDATE todos SET title='feature-title' WHERE id='TODO-008'");
        var onFeature = _sql.Commit(feature, "F1 unpublished");
        _sql.Read(feature, "CALL DOLT_BRANCH('cleanfeature', 'feature')");
        _sql.Read(main, "UPDATE todos SET title='offline-κόσμος' WHERE id='TODO-007'");
        var onMain = _sql.Commit(main, "B1 offline main");
        using var hub = stores.OpenDolt(name);
        _sql.Read(hub, "CALL DOLT_CHECKOUT('hubexpand')");
        _sql.Read(hub, "ALTER TABLE todos ADD COLUMN added varchar(80) NOT NULL DEFAULT 'expanded'");
        _sql.Read(hub, "INSERT INTO schema_history VALUES ('schema2')");
        var schema = _sql.Commit(hub, "S1 hub only");
        _sql.Read(main, "CALL DOLT_MERGE('--no-ff', '-m', 'M1 main schema catch-up', 'hubexpand')");
        var merged = Head(main);
        Assert.Equal(new object?[][] { [onMain], [schema] }, ReadParents(main, merged));
        Assert.Equal(new object?[][] { [common] }, ReadParents(feature, onFeature));
        Assert.Equal(new object?[][] { ["schema1"] }, _sql.Read(feature, "SELECT version FROM schema_history ORDER BY version").Single().ToArray());
        Assert.Equal(new object?[][] { ["schema1"], ["schema2"] }, _sql.Read(main, "SELECT version FROM schema_history ORDER BY version").Single().ToArray());

        var settled = Working(feature);
        Assert.Equal(settled, Committed(feature));
        _sql.Read(feature, "UPDATE todos SET title=@p0 WHERE id='TODO-007'", "compatible-title");
        var draft = Working(feature);
        Assert.NotEqual(settled, draft);
        Assert.Equal(onFeature, Head(feature));
        var error = Assert.Throws<MySqlException>(() =>
            _sql.Read(feature, "UPDATE todos SET added=@p0 WHERE id='TODO-007'", "domain-value"));
        Assert.Equal(1105, error.Number);
        Assert.Equal("HY000", error.SqlState);
        Assert.Contains("column \"added\" could not be found in any table in scope", error.Message, StringComparison.Ordinal);
        Assert.Equal(draft, Working(feature));
        Assert.Equal(onFeature, Head(feature));

        var writerId = feature.ServerThread;
        feature.Close();
        using var reopened = stores.OpenDolt(name);
        _sql.Read(reopened, "CALL DOLT_CHECKOUT('feature')");
        Assert.NotEqual(writerId, reopened.ServerThread);
        Assert.Equal(onFeature, Head(reopened));
        Assert.Equal(draft, Working(reopened));
        Assert.Equal(settled, Committed(reopened));
        Assert.Equal(new object?[][] {
            ["TODO-007", "base-title", 12.34m, MomentTicks, null],
            ["TODO-008", "feature-title", 56.78m, MomentTicks, "résumé"]
        }, _sql.Read(reopened, "SELECT id,title,amount,instant_ticks,note FROM todos AS OF 'HEAD' ORDER BY id").Single().ToArray());
        Assert.Equal(new object?[][] {
            ["TODO-007", "compatible-title", 12.34m, MomentTicks, null],
            ["TODO-008", "feature-title", 56.78m, MomentTicks, "résumé"]
        }, _sql.Read(reopened, "SELECT id,title,amount,instant_ticks,note FROM todos ORDER BY id").Single().ToArray());
        Assert.Equal(new object?[][] { [common] }, ReadParents(reopened, onFeature));
        Assert.Equal(merged, Head(main));
        Assert.Equal(schema, Head(hub));

        using (var clean = stores.OpenDolt(name))
        {
            _sql.Read(clean, "CALL DOLT_CHECKOUT('cleanfeature')");
            Assert.Equal(onFeature, Head(clean));
            Assert.Equal(Committed(clean), Working(clean));
            _sql.Read(clean, "CALL DOLT_MERGE('--no-ff', '-m', 'F2 clean feature schema catch-up', 'hubexpand')");
            var featureCatchUp = Head(clean);
            Assert.Equal(new object?[][] { [onFeature], [schema] }, ReadParents(clean, featureCatchUp));
            Assert.Equal(new object?[][] { ["schema1"], ["schema2"] }, _sql.Read(clean, "SELECT version FROM schema_history ORDER BY version").Single().ToArray());
            var committedAfterCatchUp = Committed(clean);
            Assert.Equal(committedAfterCatchUp, Working(clean));

            _sql.Read(clean, "UPDATE todos SET added=@p0 WHERE id='TODO-007'", "domain-value");
            Assert.Equal(featureCatchUp, Head(clean));
            Assert.NotEqual(committedAfterCatchUp, Working(clean));
            using var cleanObserver = stores.OpenDolt(name);
            _sql.Read(cleanObserver, "CALL DOLT_CHECKOUT('cleanfeature')");
            Assert.Equal(featureCatchUp, Head(cleanObserver));
            Assert.Equal(committedAfterCatchUp, Committed(cleanObserver));
            Assert.Equal(Working(clean), Working(cleanObserver));
            Assert.Equal(new object?[][] {
                ["TODO-007", "base-title", 12.34m, MomentTicks, null, "expanded"],
                ["TODO-008", "feature-title", 56.78m, MomentTicks, "résumé", "expanded"]
            }, _sql.Read(cleanObserver, "SELECT id,title,amount,instant_ticks,note,added FROM todos AS OF 'HEAD' ORDER BY id").Single().ToArray());
            Assert.Equal(new object?[][] {
                ["TODO-007", "base-title", 12.34m, MomentTicks, null, "domain-value"],
                ["TODO-008", "feature-title", 56.78m, MomentTicks, "résumé", "expanded"]
            }, _sql.Read(cleanObserver, "SELECT id,title,amount,instant_ticks,note,added FROM todos ORDER BY id").Single().ToArray());
        }

        Assert.Equal(draft, Working(reopened));
        Assert.Equal(onFeature, Head(reopened));
        Assert.Equal("compatible-title", _sql.Cell(reopened, "SELECT title FROM todos WHERE id='TODO-007'"));
        Assert.Equal(merged, Head(main));
    }

    /// <summary>Creates the exact two-row input with lossless decimal, ticks, Unicode and nullable values.</summary>
    private void CreateRows(MySqlConnection connection)
    {
        _sql.Read(connection, "CREATE TABLE todos (id varchar(32) PRIMARY KEY, title varchar(80) NOT NULL, amount decimal(10,4) NOT NULL, instant_ticks BIGINT NOT NULL, note varchar(80) NULL)");
        _sql.Read(connection, "CREATE TABLE schema_history (version varchar(32) PRIMARY KEY)");
        _sql.Read(connection, "INSERT INTO schema_history VALUES ('schema1')");
        _sql.Read(connection, "INSERT INTO todos VALUES ('TODO-007', 'base-title', 12.34, @p0, NULL), ('TODO-008', 'legacy-feature', 56.78, @p0, 'résumé')", MomentTicks);
    }

    /// <summary>Reads the selected connection's actual native branch ref.</summary>
    private string Head(MySqlConnection connection) => _sql.Cell(connection, "SELECT HASHOF('HEAD')");

    /// <summary>Reads the selected branch's native working root.</summary>
    private string Working(MySqlConnection connection) => _sql.Cell(connection, "SELECT DOLT_HASHOF_DB('WORKING')");

    /// <summary>Reads the selected branch's committed native root.</summary>
    private string Committed(MySqlConnection connection) => _sql.Cell(connection, "SELECT DOLT_HASHOF_DB('HEAD')");

    /// <summary>Reads the complete actual Dolt table definition on the selected branch.</summary>
    private string Definition(MySqlConnection connection) =>
        Assert.IsType<string>(_sql.Read(connection, "SHOW CREATE TABLE todos").Single().Single()[1]);

    /// <summary>Reads native commit parents in engine order.</summary>
    private object?[][] ReadParents(MySqlConnection connection, string head) =>
        _sql.Read(connection, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_index", head).Single().ToArray();
}