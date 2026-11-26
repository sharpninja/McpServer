using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Measures native schema history propagation from one author to separate existing branches.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B7, FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade
/// and ac-FeatureBranchSchemaCatchUp, TR-MCP-FEDERATION-013 and TEST-MCP-234. This measures engine
/// ancestry and schema/row behavior. Application readiness, worker negotiation and write admission
/// are covered by the separate shared assertions and require a distinct native binding.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeSchemaHistoryTests(ITestOutputHelper output)
{
    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Propagates one hub history commit into existing main and feature branches independently.</summary>
    /// <param name="featureConflict">Whether to exercise the approved same-cell title conflict on the feature only.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HubAuthoredSchemaCatchesUpWithoutRewritingBranchHistory(bool featureConflict)
    {
        const string database = "schemahistory";
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        stores.CreateDoltDatabase(database);

        using var main = stores.OpenDolt(database);
        _sql.Read(main, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, title varchar(256) NOT NULL)");
        _sql.Read(main, "INSERT INTO todos VALUES ('TODO-007', 'legacy-main'), ('TODO-008', 'legacy-feature')");
        var common = _sql.Commit(main, "C0");
        _sql.Read(main, "CALL DOLT_BRANCH('maintenance/schema-2', 'main')");
        _sql.Read(main, "CALL DOLT_BRANCH('feature/unpublished', 'main')");

        _sql.Read(main, "UPDATE todos SET title='offline-main' WHERE id='TODO-007'");
        var offlineMain = _sql.Commit(main, "B1 offline main");
        string unpublished;
        using (var featureWriter = stores.OpenDolt(database))
        {
            _sql.Read(featureWriter, "CALL DOLT_CHECKOUT('feature/unpublished')");
            _sql.Read(featureWriter, "UPDATE todos SET title='feature-title' WHERE id='TODO-008'");
            unpublished = _sql.Commit(featureWriter, "F1 unpublished feature");
        }

        string expand;
        using (var maintenance = stores.OpenDolt(database))
        {
            _sql.Read(maintenance, "CALL DOLT_CHECKOUT('maintenance/schema-2')");
            Assert.Equal(common, _sql.Cell(maintenance, "SELECT HASHOF('HEAD')"));
            _sql.Read(maintenance, "ALTER TABLE todos ADD COLUMN schema_state varchar(32) NOT NULL DEFAULT 'pending'");
            if (featureConflict)
            {
                _sql.Read(maintenance, "UPDATE todos SET title='hub-title' WHERE id='TODO-008'");
            }

            _sql.Read(maintenance, "CALL DOLT_COMMIT('-Am', 'S1 hub expand', '--author=Hub Maintenance <fixture@example.invalid>')");
            expand = _sql.Cell(maintenance, "SELECT HASHOF('HEAD')");
            AssertParents(maintenance, expand, common);
            AssertHubAuthor(maintenance, expand);
        }

        Assert.DoesNotContain("schema_state", Assert.IsType<string>(_sql.Read(main, "SHOW CREATE TABLE todos").Single().Single()[1]), StringComparison.OrdinalIgnoreCase);
        _sql.Read(main, "CALL DOLT_MERGE('--no-ff', '-m', 'M1 main catch-up', 'maintenance/schema-2')");
        var mainCatchUp = _sql.Cell(main, "SELECT HASHOF('HEAD')");
        AssertParents(main, mainCatchUp, offlineMain, expand);
        AssertHubAuthor(main, expand);
        AssertRows(main,
            ["TODO-007", "offline-main", "pending"],
            ["TODO-008", featureConflict ? "hub-title" : "legacy-feature", "pending"]);

        string featureHead;
        using (var feature = stores.OpenDolt(database))
        {
            _sql.Read(feature, "CALL DOLT_CHECKOUT('feature/unpublished')");
            Assert.Equal(unpublished, _sql.Cell(feature, "SELECT HASHOF('HEAD')"));
            Assert.DoesNotContain("schema_state", Assert.IsType<string>(_sql.Read(feature, "SHOW CREATE TABLE todos").Single().Single()[1]), StringComparison.OrdinalIgnoreCase);
            if (featureConflict)
            {
                _sql.Read(feature, "START TRANSACTION");
                _sql.Read(feature, "CALL DOLT_MERGE('--no-commit', '--no-ff', 'maintenance/schema-2')");
                var conflict = Assert.Single(_sql.Read(feature,
                    "SELECT base_title, our_title, their_title FROM dolt_conflicts_todos WHERE base_id='TODO-008'").Single());
                Assert.Equal(new object?[] { "legacy-feature", "feature-title", "hub-title" }, conflict);
                _sql.Read(feature, "ROLLBACK");
                featureHead = unpublished;
            }
            else
            {
                _sql.Read(feature, "CALL DOLT_MERGE('--no-ff', '-m', 'F2 feature catch-up', 'maintenance/schema-2')");
                featureHead = _sql.Cell(feature, "SELECT HASHOF('HEAD')");
                AssertParents(feature, featureHead, unpublished, expand);
                AssertHubAuthor(feature, expand);
            }
        }

        using var freshFeature = stores.OpenDolt(database);
        _sql.Read(freshFeature, "CALL DOLT_CHECKOUT('feature/unpublished')");
        Assert.Equal(featureHead, _sql.Cell(freshFeature, "SELECT HASHOF('HEAD')"));
        if (featureConflict)
        {
            Assert.DoesNotContain("schema_state", Assert.IsType<string>(_sql.Read(freshFeature, "SHOW CREATE TABLE todos").Single().Single()[1]), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("feature-title", _sql.Cell(freshFeature, "SELECT title FROM todos WHERE id='TODO-008'"));
            AssertParents(freshFeature, featureHead, common);
        }
        else
        {
            AssertRows(freshFeature, ["TODO-007", "legacy-main", "pending"], ["TODO-008", "feature-title", "pending"]);
        }

        using var freshMain = stores.OpenDolt(database);
        Assert.Equal(mainCatchUp, _sql.Cell(freshMain, "SELECT HASHOF('HEAD')"));
        _sql.Read(freshMain, "SELECT name, hash FROM dolt_branches ORDER BY name");
        AssertRows(freshMain,
            ["TODO-007", "offline-main", "pending"],
            ["TODO-008", featureConflict ? "hub-title" : "legacy-feature", "pending"]);
    }

    /// <summary>Checks the direct edge list from native history in its actual parent order.</summary>
    /// <param name="connection">The branch-aware native reader.</param>
    /// <param name="child">The previously observed native commit hash.</param>
    /// <param name="parents">The independently bound expected native parents.</param>
    private void AssertParents(MySqlConnection connection, string child, params string[] parents)
    {
        var rows = _sql.Read(connection, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_index", child).Single();
        Assert.Equal(parents, rows.Select(row => Assert.IsType<string>(Assert.Single(row))));
    }

    /// <summary>Checks that a reader observes the same single hub-authored schema commit.</summary>
    /// <param name="connection">The independent branch-aware observer.</param>
    /// <param name="expectedHash">The actual hash already bound to the maintenance author.</param>
    private void AssertHubAuthor(MySqlConnection connection, string expectedHash)
    {
        var author = Assert.Single(_sql.Read(connection,
            "SELECT commit_hash, committer FROM dolt_log WHERE message='S1 hub expand'").Single());
        Assert.Equal(new object?[] { expectedHash, "Hub Maintenance" }, author);
    }

    /// <summary>Checks exact rows and the independently defined default after a native merge.</summary>
    /// <param name="connection">The native reader.</param>
    /// <param name="expected">The predeclared fixture rows and default values.</param>
    private void AssertRows(MySqlConnection connection, params object?[][] expected)
    {
        var rows = _sql.Read(connection, "SELECT id, title, schema_state FROM todos ORDER BY id").Single();
        Assert.Equal(expected.Length, rows.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index], rows[index]);
        }
    }
}