using System.Data.Common;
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
    /// <summary>The ready ownership receipt of the calling Nuke run.</summary>
    private const string OwnershipVariable = "QBRAIN_PHASE0_TASK006_DOLT_OWNERSHIP";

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
        var ownership = Environment.GetEnvironmentVariable(OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), $"Supply the ready Nuke ownership receipt with {OwnershipVariable}.");
        var stores = new Phase0Task004NativeStateStore(ownership);

        stores.CreateDoltDatabase("atlas");
        using var live = stores.OpenDolt("atlas");
        Read(live, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, priority varchar(16) NOT NULL)");
        Read(live, "INSERT INTO todos VALUES ('T1', 'low')");
        var common = Commit(live, "C0");

        Read(live, "CALL DOLT_BRANCH('incoming')");
        using (var incoming = stores.OpenDolt("atlas"))
        {
            Read(incoming, "CALL DOLT_CHECKOUT('incoming')");
            Read(incoming, "UPDATE todos SET priority='high' WHERE id='T1'");
            Commit(incoming, "A1");
        }

        Read(live, "UPDATE todos SET priority='medium' WHERE id='T1'");
        var local = Commit(live, "B1");
        Read(live, "CALL DOLT_BRANCH('integration', 'main')");
        Read(live, "SELECT name, hash FROM dolt_branches ORDER BY name");
        CheckSafeSettings(live, "GLOBAL", 0);
        CheckSafeSettings(live, "SESSION", 0);
        Assert.NotEqual(common, local);

        using (var integration = stores.OpenDolt("atlas"))
        {
            Read(integration, "CALL DOLT_CHECKOUT('integration')");
            if (allowConflicts)
            {
                Read(integration, "SET SESSION dolt_allow_commit_conflicts = 1");
            }

            CheckSafeSettings(integration, "SESSION", allowConflicts ? 1 : 0);
            CheckSafeSettings(live, "SESSION", 0);
            if (explicitTransaction)
            {
                Read(integration, "START TRANSACTION");
            }

            const string merge = "CALL DOLT_MERGE('--no-commit', '--no-ff', 'incoming')";
            if (!explicitTransaction && !allowConflicts)
            {
                CheckConflictError(Assert.Throws<MySqlException>(() => Read(integration, merge)));
            }
            else
            {
                Read(integration, merge);
                Assert.Equal("1", Cell(integration, "SELECT num_conflicts FROM dolt_conflicts WHERE `table`='todos'"));
                CheckConflict(integration);
                Read(integration, "SELECT * FROM dolt_constraint_violations");
                Read(integration, "SELECT * FROM dolt_schema_conflicts");
                if (explicitTransaction && allowConflicts)
                {
                    Read(integration, "COMMIT");
                }
                else if (explicitTransaction)
                {
                    CheckConflictError(Assert.Throws<MySqlException>(() => Read(integration, "COMMIT")));
                    Read(integration, "ROLLBACK");
                }
            }
        }

        using var reopened = stores.OpenDolt("atlas");
        CheckSafeSettings(reopened, "SESSION", 0);
        CheckSafeSettings(reopened, "GLOBAL", 0);
        Read(reopened, "CALL DOLT_CHECKOUT('integration')");
        Assert.Equal(local, Cell(reopened, "SELECT HASHOF('HEAD')"));
        Read(reopened, "SELECT commit_hash, message FROM dolt_log ORDER BY date DESC");
        if (allowConflicts)
        {
            CheckConflict(reopened);
            const string invalidCommit = "CALL DOLT_COMMIT('-a', '-m', 'unresolved')";
            CheckConflictError(Assert.Throws<MySqlException>(() => Read(reopened, invalidCommit)));
            Read(reopened, "SET SESSION dolt_allow_commit_conflicts = 1");
            CheckConflictError(Assert.Throws<MySqlException>(() => Read(reopened, invalidCommit)));
            Assert.Equal(local, Cell(reopened, "SELECT HASHOF('HEAD')"));
            CheckConflict(reopened);
        }
        else
        {
            Assert.Empty(Read(reopened, "SELECT * FROM dolt_conflicts").Single());
            Assert.Equal("medium", Cell(reopened, "SELECT priority FROM todos WHERE id='T1'"));
        }

        Assert.Equal("medium", Cell(live, "SELECT priority FROM todos WHERE id='T1'"));
        Assert.Equal(local, Cell(live, "SELECT HASHOF('HEAD')"));
        Assert.Empty(Read(live, "SELECT * FROM dolt_conflicts").Single());
        Read(live, "SELECT name, hash FROM dolt_branches ORDER BY name");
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
        var ownership = Environment.GetEnvironmentVariable(OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), $"Supply the ready Nuke ownership receipt with {OwnershipVariable}.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        stores.CreateDoltDatabase("constraints");
        var fixture = Constraint(kind);
        using var main = stores.OpenDolt("constraints");
        foreach (var command in fixture.Seed)
        {
            Read(main, command);
        }

        var common = Commit(main, "C0");
        Read(main, "CALL DOLT_BRANCH('incoming')");
        using (var incoming = stores.OpenDolt("constraints"))
        {
            Read(incoming, "CALL DOLT_CHECKOUT('incoming')");
            Read(incoming, fixture.Incoming);
            var incomingHash = Commit(incoming, "A1");
            Assert.NotEqual(common, incomingHash);
        }

        Read(main, fixture.Local);
        var localHash = Commit(main, "B1");
        Assert.NotEqual(common, localHash);
        Read(main, "CALL DOLT_BRANCH('integration')");
        var beforeRows = Read(main, $"SELECT * FROM {fixture.Table} ORDER BY id").Single();
        var beforeSchema = Read(main, $"SHOW CREATE TABLE {fixture.Table}").Single();

        using (var integration = stores.OpenDolt("constraints"))
        {
            Read(integration, "CALL DOLT_CHECKOUT('integration')");
            if (allowConflicts)
            {
                Read(integration, "SET SESSION dolt_allow_commit_conflicts = 1");
            }

            CheckSafeSettings(integration, "SESSION", allowConflicts ? 1 : 0);
            Read(integration, "START TRANSACTION");
            var mergeError = Record.Exception(() => Read(integration, "CALL DOLT_MERGE('--no-commit', '--no-ff', 'incoming')"));
            if (mergeError is null)
            {
                var violationRows = Read(integration, $"SELECT * FROM dolt_constraint_violations_{fixture.Table}").Single();
                Assert.NotEmpty(violationRows);
                var violationTypes = Read(integration, $"SELECT violation_type FROM dolt_constraint_violations_{fixture.Table}").Single();
                Assert.Equal(violationRows.Count, violationTypes.Count);
                Assert.All(violationTypes, row => Assert.Equal(fixture.RecordKind, Assert.Single(row)?.ToString()));
                Assert.Contains("constraint", Assert.Throws<MySqlException>(() => Read(integration, "COMMIT")).Message,
                    StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                var error = Assert.IsType<MySqlException>(mergeError);
                Assert.Contains(fixture.RecordKind, error.Message, StringComparison.OrdinalIgnoreCase);
            }

            Read(integration, "ROLLBACK");
        }

        using var reopened = stores.OpenDolt("constraints");
        CheckSafeSettings(reopened, "SESSION", 0);
        Read(reopened, "CALL DOLT_CHECKOUT('integration')");
        Assert.Equal(localHash, Cell(reopened, "SELECT HASHOF('HEAD')"));
        Assert.Equal(JsonSerializer.Serialize(beforeRows), JsonSerializer.Serialize(Read(reopened, $"SELECT * FROM {fixture.Table} ORDER BY id").Single()));
        Assert.Equal(JsonSerializer.Serialize(beforeSchema), JsonSerializer.Serialize(Read(reopened, $"SHOW CREATE TABLE {fixture.Table}").Single()));
        Assert.Empty(Read(reopened, "SELECT * FROM dolt_constraint_violations").Single());
        Assert.Equal(localHash, Cell(main, "SELECT HASHOF('HEAD')"));
        Read(main, "SELECT name, hash FROM dolt_branches ORDER BY name");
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
        var ownership = Environment.GetEnvironmentVariable(OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), $"Supply the ready Nuke ownership receipt with {OwnershipVariable}.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        stores.CreateDoltDatabase("local");
        using var local = stores.OpenDolt("local");
        Read(local, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, priority varchar(16) NOT NULL)");
        Read(local, "INSERT INTO todos VALUES ('T1', 'medium')");
        var localHead = Commit(local, "B1");

        stores.CreateDoltDatabase("independent");
        using var independent = stores.OpenDolt("independent");
        Read(independent, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, priority varchar(16) NOT NULL)");
        Read(independent, "INSERT INTO todos VALUES ('T1', 'high')");
        var unrelatedHead = Commit(independent, "U1");
        var remoteDirectory = Directory.CreateDirectory(Path.Combine(stores.ControlRoot, "unrelated-remote"));
        var remoteUrl = new Uri(remoteDirectory.FullName).AbsoluteUri;
        Read(independent, "CALL DOLT_REMOTE('add', 'unrelated_source', @p0)", remoteUrl);
        Read(independent, "CALL DOLT_PUSH('unrelated_source', 'main')");
        Read(local, "CALL DOLT_REMOTE('add', 'unrelated_source', @p0)", remoteUrl);
        Read(local, "CALL DOLT_FETCH('unrelated_source')");
        Read(local, "CALL DOLT_BRANCH('incoming', 'unrelated_source/main')");
        Read(local, "CALL DOLT_BRANCH('integration', 'main')");

        const string log = "SELECT commit_hash, message FROM dolt_log ORDER BY commit_hash";
        var localHistory = Read(local, log).Single();
        using (var incomingReader = stores.OpenDolt("local"))
        {
            Read(incomingReader, "CALL DOLT_CHECKOUT('incoming')");
            Assert.Equal(unrelatedHead, Cell(incomingReader, "SELECT HASHOF('HEAD')"));
            var incomingHistory = Read(incomingReader, log).Single();
            Assert.Equal(2, localHistory.Count);
            Assert.Equal(2, incomingHistory.Count);
            Assert.Empty(localHistory.Select(row => row[0]).Intersect(incomingHistory.Select(row => row[0])));
            Assert.Equal(JsonSerializer.Serialize(Read(independent, log).Single()), JsonSerializer.Serialize(incomingHistory));
        }

        const string refs = "SELECT name, hash FROM dolt_branches ORDER BY name";
        var beforeRefs = Read(local, refs).Single();
        var beforeWorking = Cell(local, "SELECT DOLT_HASHOF_DB('WORKING')");
        using (var integration = stores.OpenDolt("local"))
        {
            Read(integration, "CALL DOLT_CHECKOUT('integration')");
            Read(integration, "START TRANSACTION");
            var error = Assert.Throws<MySqlException>(() => Read(integration, "CALL DOLT_MERGE('--no-commit', '--no-ff', 'incoming')"));
            Assert.Contains("common ancestor", error.Message, StringComparison.OrdinalIgnoreCase);
            Read(integration, "ROLLBACK");
        }

        using var freshReader = stores.OpenDolt("local");
        Read(freshReader, "CALL DOLT_CHECKOUT('integration')");
        Assert.Equal(localHead, Cell(freshReader, "SELECT HASHOF('HEAD')"));
        Assert.Equal(beforeWorking, Cell(freshReader, "SELECT DOLT_HASHOF_DB('WORKING')"));
        Assert.Equal("medium", Cell(freshReader, "SELECT priority FROM todos WHERE id='T1'"));
        Assert.Equal(JsonSerializer.Serialize(beforeRefs), JsonSerializer.Serialize(Read(freshReader, refs).Single()));
        Assert.Equal(unrelatedHead, Cell(independent, "SELECT HASHOF('HEAD')"));
    }


    /// <summary>Checks the actual conflict rejection while retaining the full native diagnostic.</summary>
    /// <param name="error">The native SQL exception.</param>
    private static void CheckConflictError(MySqlException error) =>
        Assert.Contains("conflict", error.Message, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the exact base, local and incoming conflict cells from the engine.</summary>
    /// <param name="connection">The independent or private integration connection.</param>
    private void CheckConflict(MySqlConnection connection)
    {
        var row = Assert.Single(Read(connection,
            "SELECT base_priority, our_priority, their_priority FROM dolt_conflicts_todos WHERE base_id='T1'").Single());
        Assert.Equal(new object?[] { "low", "medium", "high" }, row);
    }

    /// <summary>Checks the three conflict-related settings without changing them.</summary>
    /// <param name="connection">The connection that owns the observed settings.</param>
    /// <param name="scope">The fixed GLOBAL or SESSION SQL scope.</param>
    /// <param name="allowConflicts">The expected value of the private override.</param>
    private void CheckSafeSettings(MySqlConnection connection, string scope, int allowConflicts)
    {
        var row = Assert.Single(Read(connection,
            $"SELECT @@{scope}.dolt_transaction_commit, @@{scope}.dolt_allow_commit_conflicts, @@{scope}.dolt_force_transaction_commit").Single());
        Assert.Equal(new[] { 0, allowConflicts, 0 }, row.Select(value => Convert.ToInt32(value, CultureInfo.InvariantCulture)));
    }

    /// <summary>Creates the named fixture commit and reads the resulting native head.</summary>
    /// <param name="connection">The fixture writer connection.</param>
    /// <param name="message">The fixed fixture revision label.</param>
    /// <returns>The current Dolt commit hash.</returns>
    private string Commit(MySqlConnection connection, string message)
    {
        Read(connection, "CALL DOLT_ADD('-A')");
        Read(connection, $"CALL DOLT_COMMIT('-m', '{message}')");
        return Cell(connection, "SELECT HASHOF('HEAD')");
    }

    /// <summary>Returns one scalar cell from the recorded SQL result.</summary>
    /// <param name="connection">The connection on which to query.</param>
    /// <param name="sql">The fixed single-cell observation command.</param>
    /// <returns>The cell value under invariant conversion.</returns>
    private string Cell(MySqlConnection connection, string sql) =>
        Convert.ToString(Assert.Single(Assert.Single(Read(connection, sql).Single())),
            CultureInfo.InvariantCulture) ?? throw new InvalidOperationException("Expected a populated SQL result.");

    /// <summary>Executes a fixed fixture SQL statement and records all result sets or the native failure.</summary>
    /// <param name="connection">The connection on which to execute the statement.</param>
    /// <param name="sql">The fixed fixture SQL statement.</param>
    /// <param name="values">Native command parameters in SQL identifier order.</param>
    /// <returns>The ordered native result sets.</returns>
    private IReadOnlyList<List<object?[]>> Read(MySqlConnection connection, string sql, params object?[] values)
    {
        try
        {
            using var command = Phase0Task004NativeStateStore.Command(connection, sql, values);
            using var reader = command.ExecuteReader();
            var sets = new List<List<object?[]>>();
            var columns = new List<string[]>();
            do
            {
                columns.Add(Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray());
                var rows = new List<object?[]>();
                while (reader.Read())
                {
                    rows.Add(ReadRow(reader));
                }

                sets.Add(rows);
            } while (reader.NextResult());

            output.WriteLine(JsonSerializer.Serialize(new { sql, values, columns, sets }));
            return sets;
        }
        catch (MySqlException error)
        {
            output.WriteLine(JsonSerializer.Serialize(new { sql, values, error.Number, error.SqlState, error.Message }));
            throw;
        }
    }

    /// <summary>Reads native values and preserves SQL null as JSON null in the receipt.</summary>
    /// <param name="reader">A reader positioned on an observed row.</param>
    /// <returns>The values in native column order.</returns>
    private static object?[] ReadRow(DbDataReader reader) =>
        Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? null : reader.GetValue(index)).ToArray();
}
