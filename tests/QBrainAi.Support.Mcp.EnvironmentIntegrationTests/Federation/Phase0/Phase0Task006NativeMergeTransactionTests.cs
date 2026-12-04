using System.Globalization;
using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Measures the native same-cell conflict transaction on a disposable Nuke-owned Dolt instance.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B6, FR-MCP-180 ac-SameCellConflictNeedsReview,
/// TR-MCP-FEDERATION-007 and TEST-MCP-228. Distinguishes SQL transaction persistence from
/// Dolt history and checks that the private session setting leaves protected connections unchanged.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeMergeTransactionTests(ITestOutputHelper output)
{
    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Creates the three distinct approved fixture priority values and exercises the native SQL commit boundary.</summary>
    /// <param name="allowConflicts">Whether to opt only the private integration connection into conflict persistence.</param>
    /// <param name="explicitTransaction">Whether to separate the SQL merge from its transaction commit.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PrivateSqlConflictTransactionDoesNotCommitDoltHistory(bool allowConflicts, bool explicitTransaction)
    {
        var stores = Phase0Task006NativeSql.OpenOwnedStores();

        stores.CreateDoltDatabase("atlas");
        using var live = stores.OpenDolt("atlas");
        _sql.Read(live, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, priority varchar(16) NOT NULL)");
        _sql.Read(live, "INSERT INTO todos VALUES ('T1', 'low')");
        var common = _sql.Commit(live, "C0");

        _sql.Read(live, "CALL DOLT_BRANCH('incoming')");
        using (var incoming = stores.OpenDolt("atlas"))
        {
            _sql.Read(incoming, "CALL DOLT_CHECKOUT('incoming')");
            _sql.Read(incoming, "UPDATE todos SET priority='high' WHERE id='T1'");
            _sql.Commit(incoming, "A1");
        }

        _sql.Read(live, "UPDATE todos SET priority='medium' WHERE id='T1'");
        var local = _sql.Commit(live, "B1");
        _sql.Read(live, "CALL DOLT_BRANCH('integration', 'main')");
        _sql.Read(live, "SELECT name, hash FROM dolt_branches ORDER BY name");
        CheckSafeSettings(live, "GLOBAL", 0);
        CheckSafeSettings(live, "SESSION", 0);
        Assert.NotEqual(common, local);

        using (var integration = stores.OpenDolt("atlas"))
        {
            _sql.Read(integration, "CALL DOLT_CHECKOUT('integration')");
            if (allowConflicts)
            {
                _sql.Read(integration, "SET SESSION dolt_allow_commit_conflicts = 1");
            }

            CheckSafeSettings(integration, "SESSION", allowConflicts ? 1 : 0);
            CheckSafeSettings(live, "SESSION", 0);
            if (explicitTransaction)
            {
                _sql.Read(integration, "START TRANSACTION");
            }

            const string merge = "CALL DOLT_MERGE('--no-commit', '--no-ff', 'incoming')";
            if (!explicitTransaction && !allowConflicts)
            {
                CheckConflictError(Assert.Throws<MySqlException>(() => _sql.Read(integration, merge)));
            }
            else
            {
                _sql.Read(integration, merge);
                Assert.Equal("1", _sql.Cell(integration, "SELECT num_conflicts FROM dolt_conflicts WHERE `table`='todos'"));
                CheckConflict(integration);
                _sql.Read(integration, "SELECT * FROM dolt_constraint_violations");
                _sql.Read(integration, "SELECT * FROM dolt_schema_conflicts");
                if (explicitTransaction && allowConflicts)
                {
                    _sql.Read(integration, "COMMIT");
                }
                else if (explicitTransaction)
                {
                    CheckConflictError(Assert.Throws<MySqlException>(() => _sql.Read(integration, "COMMIT")));
                    _sql.Read(integration, "ROLLBACK");
                }
            }
        }

        using var reopened = stores.OpenDolt("atlas");
        CheckSafeSettings(reopened, "SESSION", 0);
        CheckSafeSettings(reopened, "GLOBAL", 0);
        _sql.Read(reopened, "CALL DOLT_CHECKOUT('integration')");
        Assert.Equal(local, _sql.Cell(reopened, "SELECT HASHOF('HEAD')"));
        _sql.Read(reopened, "SELECT commit_hash, message FROM dolt_log ORDER BY date DESC");
        if (allowConflicts)
        {
            CheckConflict(reopened);
            const string invalidCommit = "CALL DOLT_COMMIT('-a', '-m', 'unresolved')";
            CheckConflictError(Assert.Throws<MySqlException>(() => _sql.Read(reopened, invalidCommit)));
            _sql.Read(reopened, "SET SESSION dolt_allow_commit_conflicts = 1");
            CheckConflictError(Assert.Throws<MySqlException>(() => _sql.Read(reopened, invalidCommit)));
            Assert.Equal(local, _sql.Cell(reopened, "SELECT HASHOF('HEAD')"));
            CheckConflict(reopened);
        }
        else
        {
            Assert.Empty(_sql.Read(reopened, "SELECT * FROM dolt_conflicts").Single());
            Assert.Equal("medium", _sql.Cell(reopened, "SELECT priority FROM todos WHERE id='T1'"));
        }

        Assert.Equal("medium", _sql.Cell(live, "SELECT priority FROM todos WHERE id='T1'"));
        Assert.Equal(local, _sql.Cell(live, "SELECT HASHOF('HEAD')"));
        Assert.Empty(_sql.Read(live, "SELECT * FROM dolt_conflicts").Single());
        _sql.Read(live, "SELECT name, hash FROM dolt_branches ORDER BY name");
    }

    /// <summary>Measures the rejection or SQL commit boundary for each independently authored violation.</summary>
    /// <param name="kind">The distinct approved constraint class.</param>
    /// <param name="allowConflicts">The session-only allowance for merge conflicts, never constraint violations.</param>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B6, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// Both source branches are valid before the merge; the independent reader verifies the rollback explicitly.</remarks>
    [Theory]
    [InlineData("unique", false)]
    [InlineData("unique", true)]
    [InlineData("foreign-key", false)]
    [InlineData("foreign-key", true)]
    [InlineData("not-null", false)]
    [InlineData("not-null", true)]
    [InlineData("check", false)]
    [InlineData("check", true)]
    public void ConstraintViolationsCannotPersistThroughSqlCommit(string kind, bool allowConflicts)
    {
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        stores.CreateDoltDatabase("constraints");
        var fixture = Constraint(kind);
        using var main = stores.OpenDolt("constraints");
        foreach (var command in fixture.Seed)
        {
            _sql.Read(main, command);
        }

        var common = _sql.Commit(main, "C0");
        _sql.Read(main, "CALL DOLT_BRANCH('incoming')");
        using (var incoming = stores.OpenDolt("constraints"))
        {
            _sql.Read(incoming, "CALL DOLT_CHECKOUT('incoming')");
            _sql.Read(incoming, fixture.Incoming);
            var incomingHash = _sql.Commit(incoming, "A1");
            Assert.NotEqual(common, incomingHash);
        }

        _sql.Read(main, fixture.Local);
        var localHash = _sql.Commit(main, "B1");
        Assert.NotEqual(common, localHash);
        _sql.Read(main, "CALL DOLT_BRANCH('integration')");
        var beforeRows = _sql.Read(main, $"SELECT * FROM {fixture.Table} ORDER BY id").Single();
        var beforeSchema = _sql.Read(main, $"SHOW CREATE TABLE {fixture.Table}").Single();

        using (var integration = stores.OpenDolt("constraints"))
        {
            _sql.Read(integration, "CALL DOLT_CHECKOUT('integration')");
            if (allowConflicts)
            {
                _sql.Read(integration, "SET SESSION dolt_allow_commit_conflicts = 1");
            }

            CheckSafeSettings(integration, "SESSION", allowConflicts ? 1 : 0);
            _sql.Read(integration, "START TRANSACTION");
            var mergeError = Record.Exception(() => _sql.Read(integration, "CALL DOLT_MERGE('--no-commit', '--no-ff', 'incoming')"));
            if (mergeError is null)
            {
                var violationRows = _sql.Read(integration, $"SELECT * FROM dolt_constraint_violations_{fixture.Table}").Single();
                Assert.NotEmpty(violationRows);
                var violationTypes = _sql.Read(integration, $"SELECT violation_type FROM dolt_constraint_violations_{fixture.Table}").Single();
                Assert.Equal(violationRows.Count, violationTypes.Count);
                Assert.All(violationTypes, row => Assert.Equal(fixture.RecordKind, Assert.Single(row)?.ToString()));
                Assert.Contains("constraint", Assert.Throws<MySqlException>(() => _sql.Read(integration, "COMMIT")).Message,
                    StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                var error = Assert.IsType<MySqlException>(mergeError);
                Assert.Contains(fixture.RecordKind, error.Message, StringComparison.OrdinalIgnoreCase);
            }

            _sql.Read(integration, "ROLLBACK");
        }

        using var reopened = stores.OpenDolt("constraints");
        CheckSafeSettings(reopened, "SESSION", 0);
        _sql.Read(reopened, "CALL DOLT_CHECKOUT('integration')");
        Assert.Equal(localHash, _sql.Cell(reopened, "SELECT HASHOF('HEAD')"));
        Assert.Equal(JsonSerializer.Serialize(beforeRows), JsonSerializer.Serialize(_sql.Read(reopened, $"SELECT * FROM {fixture.Table} ORDER BY id").Single()));
        Assert.Equal(JsonSerializer.Serialize(beforeSchema), JsonSerializer.Serialize(_sql.Read(reopened, $"SHOW CREATE TABLE {fixture.Table}").Single()));
        Assert.Empty(_sql.Read(reopened, "SELECT * FROM dolt_constraint_violations").Single());
        Assert.Equal(localHash, _sql.Cell(main, "SELECT HASHOF('HEAD')"));
        _sql.Read(main, "SELECT name, hash FROM dolt_branches ORDER BY name");
    }

    /// <summary>Defines valid divergent source edits that can produce invalid rows together.</summary>
    /// <param name="kind">One fixed constraint fixture name.</param>
    /// <returns>The schema, source edits and independent result discriminator.</returns>
    private static ConstraintFixture Constraint(string kind) => kind switch
    {
        "unique" => new("todos", [
            "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE)"
        ], "INSERT INTO todos VALUES ('T1', 7)", "INSERT INTO todos VALUES ('T2', 7)", "unique index"),
        "foreign-key" => new("children", [
            "CREATE TABLE parents (id varchar(64) NOT NULL PRIMARY KEY)",
            "CREATE TABLE children (id varchar(64) NOT NULL PRIMARY KEY, parent_id varchar(64) NOT NULL, CONSTRAINT existing_parent FOREIGN KEY (parent_id) REFERENCES parents(id))",
            "INSERT INTO parents VALUES ('P1')"
        ], "DELETE FROM parents WHERE id='P1'", "INSERT INTO children VALUES ('T1', 'P1')", "foreign key"),
        "not-null" => new("todos", [
            "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, note varchar(64) NULL)",
            "INSERT INTO todos VALUES ('T1', 'base')"
        ], "ALTER TABLE todos MODIFY COLUMN note varchar(64) NOT NULL", "UPDATE todos SET note=NULL WHERE id='T1'", "not null"),
        "check" => new("bounds", [
            "CREATE TABLE bounds (id varchar(64) NOT NULL PRIMARY KEY, lower_bound int NOT NULL, upper_bound int NOT NULL, CONSTRAINT ordered_bounds CHECK (lower_bound <= upper_bound))",
            "INSERT INTO bounds VALUES ('T1', 0, 10)"
        ], "UPDATE bounds SET lower_bound=7 WHERE id='T1'", "UPDATE bounds SET upper_bound=5 WHERE id='T1'", "check constraint"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown fixture constraint.")
    };

    /// <summary>Names the observed table and the DDL/DML for two independently valid versions.</summary>
    /// <param name="Table">The table exposing the conflict or violation.</param>
    /// <param name="Seed">Ordered SQL statements at the common ancestor.</param>
    /// <param name="Local">The valid local edit.</param>
    /// <param name="Incoming">The valid incoming edit.</param>
    /// <param name="RecordKind">The expected engine constraint category.</param>
    private sealed record ConstraintFixture(string Table, string[] Seed, string Local, string Incoming, string RecordKind);
    /// <summary>Attempting to merge independent histories retains both real roots and never changes the target.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B6, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// The fixture file remote transfers an independent commit object. It does not exercise gateway authentication.</remarks>
    [Fact]
    public void UnrelatedHistoryDoesNotInventACommonAncestor()
    {
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        stores.CreateDoltDatabase("local");
        using var local = stores.OpenDolt("local");
        _sql.Read(local, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, priority varchar(16) NOT NULL)");
        _sql.Read(local, "INSERT INTO todos VALUES ('T1', 'medium')");
        var localHead = _sql.Commit(local, "B1");

        stores.CreateDoltDatabase("independent");
        using var independent = stores.OpenDolt("independent");
        _sql.Read(independent, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, priority varchar(16) NOT NULL)");
        _sql.Read(independent, "INSERT INTO todos VALUES ('T1', 'high')");
        var unrelatedHead = _sql.Commit(independent, "U1");
        var remoteDirectory = Directory.CreateDirectory(Path.Combine(stores.ControlRoot, "unrelated-remote"));
        var remoteUrl = new Uri(remoteDirectory.FullName).AbsoluteUri;
        _sql.Read(independent, "CALL DOLT_REMOTE('add', 'unrelated_source', @p0)", remoteUrl);
        _sql.Read(independent, "CALL DOLT_PUSH('unrelated_source', 'main')");
        _sql.Read(local, "CALL DOLT_REMOTE('add', 'unrelated_source', @p0)", remoteUrl);
        _sql.Read(local, "CALL DOLT_FETCH('unrelated_source')");
        _sql.Read(local, "CALL DOLT_BRANCH('incoming', 'unrelated_source/main')");
        _sql.Read(local, "CALL DOLT_BRANCH('integration', 'main')");

        const string log = "SELECT commit_hash, message FROM dolt_log ORDER BY commit_hash";
        var localHistory = _sql.Read(local, log).Single();
        using (var incomingReader = stores.OpenDolt("local"))
        {
            _sql.Read(incomingReader, "CALL DOLT_CHECKOUT('incoming')");
            Assert.Equal(unrelatedHead, _sql.Cell(incomingReader, "SELECT HASHOF('HEAD')"));
            var incomingHistory = _sql.Read(incomingReader, log).Single();
            Assert.Equal(2, localHistory.Count);
            Assert.Equal(2, incomingHistory.Count);
            Assert.Empty(localHistory.Select(row => row[0]).Intersect(incomingHistory.Select(row => row[0])));
            Assert.Equal(JsonSerializer.Serialize(_sql.Read(independent, log).Single()), JsonSerializer.Serialize(incomingHistory));
        }

        const string refs = "SELECT name, hash FROM dolt_branches ORDER BY name";
        var beforeRefs = _sql.Read(local, refs).Single();
        var beforeWorking = _sql.Cell(local, "SELECT DOLT_HASHOF_DB('WORKING')");
        using (var integration = stores.OpenDolt("local"))
        {
            _sql.Read(integration, "CALL DOLT_CHECKOUT('integration')");
            _sql.Read(integration, "START TRANSACTION");
            var error = Assert.Throws<MySqlException>(() => _sql.Read(integration, "CALL DOLT_MERGE('--no-commit', '--no-ff', 'incoming')"));
            Assert.Contains("common ancestor", error.Message, StringComparison.OrdinalIgnoreCase);
            _sql.Read(integration, "ROLLBACK");
        }

        using var freshReader = stores.OpenDolt("local");
        _sql.Read(freshReader, "CALL DOLT_CHECKOUT('integration')");
        Assert.Equal(localHead, _sql.Cell(freshReader, "SELECT HASHOF('HEAD')"));
        Assert.Equal(beforeWorking, _sql.Cell(freshReader, "SELECT DOLT_HASHOF_DB('WORKING')"));
        Assert.Equal("medium", _sql.Cell(freshReader, "SELECT priority FROM todos WHERE id='T1'"));
        Assert.Equal(JsonSerializer.Serialize(beforeRefs), JsonSerializer.Serialize(_sql.Read(freshReader, refs).Single()));
        Assert.Equal(unrelatedHead, _sql.Cell(independent, "SELECT HASHOF('HEAD')"));
    }


    /// <summary>Checks the actual conflict rejection while retaining the full native diagnostic.</summary>
    /// <param name="error">The native SQL exception.</param>
    private static void CheckConflictError(MySqlException error) =>
        Assert.Contains("conflict", error.Message, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the exact base, local and incoming conflict cells from the engine.</summary>
    /// <param name="connection">The independent or private integration connection.</param>
    private void CheckConflict(MySqlConnection connection)
    {
        var row = Assert.Single(_sql.Read(connection,
            "SELECT base_priority, our_priority, their_priority FROM dolt_conflicts_todos WHERE base_id='T1'").Single());
        Assert.Equal(new object?[] { "low", "medium", "high" }, row);
    }

    /// <summary>Checks the three conflict-related settings without changing them.</summary>
    /// <param name="connection">The connection that owns the observed settings.</param>
    /// <param name="scope">The fixed GLOBAL or SESSION SQL scope.</param>
    /// <param name="allowConflicts">The expected value of the private override.</param>
    private void CheckSafeSettings(MySqlConnection connection, string scope, int allowConflicts)
    {
        var row = Assert.Single(_sql.Read(connection,
            $"SELECT @@{scope}.dolt_transaction_commit, @@{scope}.dolt_allow_commit_conflicts, @@{scope}.dolt_force_transaction_commit").Single());
        Assert.Equal(new[] { 0, allowConflicts, 0 }, row.Select(value => Convert.ToInt32(value, CultureInfo.InvariantCulture)));
    }
}
