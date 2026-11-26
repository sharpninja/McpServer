using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Measures exact local private review retention on an already owned Dolt engine.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, plus the approved schema and unique fixtures.</remarks>
[Trait("Category", "EnvironmentIntegration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task006NativeLocalRetentionTests(ITestOutputHelper output)
{
    /// <summary>Uses the canonical candidate retention review id and ordinary branch namespace.</summary>
    private const string Review = Phase0Task006NativeLocalRetentionFixture.Review;

    private readonly Phase0Task006NativeSql _sql = new(output);
    private readonly Phase0Task006NativeLocalRetentionFixture _fixture = new(output);

    /// <summary>Measures ordinary and experimental candidate persistence in independent case-owned repositories.</summary>
    /// <param name="kind">The exact source history from the candidate retention oracle.</param>
    /// <param name="force">Whether to observe the separately approved experimental private commit.</param>
    [Theory]
    [InlineData("cell", false)]
    [InlineData("delete", false)]
    [InlineData("schema", false)]
    [InlineData("constraint", false)]
    [InlineData("cell", true)]
    [InlineData("delete", true)]
    [InlineData("schema", true)]
    [InlineData("constraint", true)]
    public void LocalReviewRefsAndCandidateAreIndependentlyReadable(string kind, bool force)
    {
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        var (common, local, incoming) = _fixture.Seed(stores, kind);
        var before = _fixture.ReadProtected(stores);
        _fixture.CheckSources(stores, kind, common, local, incoming, local);

        bool merged;
        bool sqlCommitted = false;
        bool doltCommitted = false;
        bool exactWorking;
        string? originalSchema = null;
        using (var candidate = _fixture.Open(stores, "atlas", Review + "/candidate"))
        {
            _fixture.CheckSettings(candidate);
            _sql.Read(candidate, "SET SESSION dolt_allow_commit_conflicts=1");
            Assert.Equal("1", _sql.Cell(candidate, "SELECT @@SESSION.dolt_allow_commit_conflicts"));
            _sql.Read(candidate, "START TRANSACTION");
            merged = Try(candidate, "CALL DOLT_MERGE('--no-commit', '--no-ff', @p0)", Review + "/incoming");
            Assert.Equal(local, _sql.Cell(candidate, "SELECT HASHOF('HEAD')"));
            exactWorking = MatchCandidate(kind, local, _fixture.ReadObject(candidate, kind));
            if (kind == "schema" && merged)
            {
                originalSchema = ReadSchemaAlternatives(candidate);
            }

            if (merged && force)
            {
                doltCommitted = Try(candidate, "CALL DOLT_COMMIT('-a', '--force', '-m', 'K1 experiment')");
            }
            else if (merged)
            {
                sqlCommitted = Try(candidate, "COMMIT");
            }

            _sql.Read(candidate, "SELECT @@SESSION.dolt_transaction_commit,@@SESSION.dolt_allow_commit_conflicts,@@SESSION.dolt_force_transaction_commit");
            if (!doltCommitted && !sqlCommitted)
            {
                _sql.Read(candidate, "ROLLBACK");
            }
        }

        if (sqlCommitted)
        {
            using var candidate = _fixture.Open(stores, "atlas", Review + "/candidate");
            _fixture.CheckSettings(candidate);
            Assert.Equal(exactWorking, MatchCandidate(kind, local, _fixture.ReadObject(candidate, kind)));
            doltCommitted = Try(candidate, "CALL DOLT_COMMIT('-a', '-m', 'ordinary candidate')");
            Assert.False(doltCommitted, "An unresolved private working set unexpectedly passed ordinary DOLT_COMMIT.");
        }

        string afterHead;
        bool exactIndependentWorking;
        bool? exactImmutable = null;
        using (var observer = _fixture.Open(stores, "atlas", Review + "/candidate"))
        {
            _fixture.CheckSettings(observer);
            afterHead = _sql.Cell(observer, "SELECT HASHOF('HEAD')");
            exactIndependentWorking = MatchCandidate(kind, afterHead, _fixture.ReadObject(observer, kind));
            if (doltCommitted)
            {
                Assert.NotEqual(local, afterHead);
                // This new branch starts at the commit hash with no copy of the original working set.
                const string readback = "private-candidate-readback";
                _sql.Read(observer, "CALL DOLT_BRANCH(@p0, @p1)", readback, afterHead);
                using var immutable = _fixture.Open(stores, "atlas", readback);
                _fixture.CheckSettings(immutable);
                Assert.Equal(afterHead, _sql.Cell(immutable, "SELECT HASHOF('HEAD')"));
                var committedRoot = _sql.Cell(immutable, "SELECT DOLT_HASHOF_DB('HEAD')");
                Assert.Equal(committedRoot, _sql.Cell(immutable, "SELECT DOLT_HASHOF_DB('STAGED')"));
                Assert.Equal(committedRoot, _sql.Cell(immutable, "SELECT DOLT_HASHOF_DB('WORKING')"));
                exactImmutable = MatchCandidate(kind, afterHead, _fixture.ReadObject(immutable, kind));
            }
            else
            {
                Assert.Equal(local, afterHead);
                Assert.Equal(sqlCommitted && exactWorking, exactIndependentWorking);
            }
        }

        Assert.True(merged);
        Assert.True(exactWorking);
        Assert.Equal(force, doltCommitted);
        Assert.Equal(!force && kind != "constraint", sqlCommitted);
        Assert.Equal(sqlCommitted || (force && kind != "schema"), exactIndependentWorking);
        Assert.Equal(force ? (bool?)(kind != "schema") : null, exactImmutable);
        var schemaReconstructionSha256 = force && kind == "schema"
            ? ReconstructSchema(stores, kind, common, local, incoming, Assert.IsType<string>(originalSchema))
            : null;


        var after = _fixture.ReadProtected(stores);
        Assert.Equal(before, after);
        _fixture.CheckSources(stores, kind, common, local, incoming, afterHead);
        output.WriteLine(JsonSerializer.Serialize(new
        {
            kind, force, common, local, incoming, candidate = afterHead, merged, sqlCommitted, doltCommitted,
            exactWorking, exactIndependentWorking, exactImmutable, schemaReconstructionSha256, protectedStateEqual = before == after
        }));
    }

    /// <summary>Measures local schema reconstruction using only the independently pinned source refs.</summary>
    /// <param name="stores">The private disposable fixture.</param>
    /// <param name="kind">The exact schema conflict fixture.</param>
    /// <param name="common">The independently pinned C0.</param>
    /// <param name="local">The independently pinned B1.</param>
    /// <param name="incoming">The independently pinned A1.</param>
    /// <param name="original">Actual native alternatives recorded before the candidate commit.</param>
    /// <returns>The digest of the byte-equal SQL alternatives.</returns>
    private string ReconstructSchema(Phase0Task004NativeStateStore stores, string kind, string common, string local,
        string incoming, string original)
    {
        const string reconstruction = "private-source-reconstruction";
        var baseRef = Review + "/base";
        var localRef = Review + "/local";
        var incomingRef = Review + "/incoming";
        using (var refReader = _fixture.Open(stores, "atlas", "main"))
        {
            var refs = _sql.Read(refReader, "SELECT name,hash FROM dolt_branches ORDER BY name").Single()
                .ToDictionary(row => Phase0Task006NativeLocalRetentionFixture.Text(row[0])!, row => Phase0Task006NativeLocalRetentionFixture.Text(row[1]));
            Assert.Equal(common, refs[baseRef]);
            Assert.Equal(local, refs[localRef]);
            Assert.Equal(incoming, refs[incomingRef]);
            var mergeBase = Assert.Single(_sql.Read(refReader, "SELECT DOLT_MERGE_BASE(@p0,@p1)", localRef, incomingRef).Single());
            Assert.Equal(common, Phase0Task006NativeLocalRetentionFixture.Text(Assert.Single(mergeBase)));
            _sql.Read(refReader, "CALL DOLT_BRANCH(@p0, @p1)", reconstruction, localRef);
        }

        using var privateReader = _fixture.Open(stores, "atlas", reconstruction);
        _fixture.CheckSettings(privateReader);
        Assert.Equal(local, _sql.Cell(privateReader, "SELECT HASHOF('HEAD')"));
        Assert.Empty(_sql.Read(privateReader, "SELECT * FROM dolt_schema_conflicts").Single());
        _sql.Read(privateReader, "SET SESSION dolt_allow_commit_conflicts=1");
        _sql.Read(privateReader, "START TRANSACTION");
        _sql.Read(privateReader, "CALL DOLT_MERGE('--no-commit', '--no-ff', @p0)", incomingRef);
        Phase0CandidateRetentionContract.AssertObject(kind, "K1", local, _fixture.ReadObject(privateReader, kind));
        var rebuilt = ReadSchemaAlternatives(privateReader);
        Assert.Equal(original, rebuilt);
        _sql.Read(privateReader, "ROLLBACK");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rebuilt)));
    }

    /// <summary>Reads the full native DDL alternatives as ordered, credential-free UTF-8 evidence.</summary>
    /// <param name="connection">The private unresolved fixture connection.</param>
    /// <returns>Canonical serialization of all four diagnostic values.</returns>
    private string ReadSchemaAlternatives(MySqlConnection connection) =>
        JsonSerializer.Serialize(Assert.Single(_sql.Read(connection,
            "SELECT base_schema,our_schema,their_schema,description FROM dolt_schema_conflicts WHERE table_name='todos'").Single()));

    /// <summary>Records the exact oracle result and preserves a diagnosed mismatch as experimental evidence.</summary>
    /// <param name="kind">The fixture.</param><param name="head">The independently pinned read revision.</param>
    /// <param name="observed">The actual candidate or provisional working interpretation.</param><returns>Whether it matches the exact candidate payload.</returns>
    private bool MatchCandidate(string kind, string head, Phase0RetainedObject observed)
    {
        try
        {
            Phase0CandidateRetentionContract.AssertObject(kind, "K1", head, observed);
            return true;
        }
        catch (XunitException error)
        {
            output.WriteLine(JsonSerializer.Serialize(new { candidatePayloadMismatch = error.Message, observed }));
            return false;
        }
    }

    /// <summary>Measures an expected-to-vary native operation without hiding its result or error.</summary>
    /// <param name="connection">The private candidate connection.</param><param name="command">Fixture SQL.</param>
    /// <param name="parameters">The SQL parameters.</param><returns>Whether the statement completed without a server error.</returns>
    private bool Try(MySqlConnection connection, string command, params object?[] parameters) =>
        Record.Exception(() => _sql.Read(connection, command, parameters)) switch
        {
            null => true,
            MySqlException => false,
            var unexpected => throw unexpected
        };
}

/// <summary>Owns the exact B6 seed, ref observations, and independent native payload reads.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. The additional local persistence
/// configurations use the same four independently verified fixtures and protected-state observations.</remarks>
internal sealed class Phase0Task006NativeLocalRetentionFixture(ITestOutputHelper output)
{
    /// <summary>Uses the canonical review id with ordinary Dolt branch refs.</summary>
    internal const string Review = "review/35ce4ee2-297b-47e1-9df4-84555d8bc118";

    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Authors exact divergent sources and distinct protected local fixture roots.</summary>
    /// <param name="stores">Disposable databases on the verified owner.</param>
    /// <param name="kind">The exact retention fixture.</param>
    /// <returns>Independent hashes from the three source commits.</returns>
    internal (string Common, string Local, string Incoming) Seed(Phase0Task004NativeStateStore stores, string kind)
    {
        stores.CreateDoltDatabase("atlas");
        stores.CreateDoltDatabase("other");
        using var main = Open(stores, "atlas", "main");
        if (kind == "constraint")
        {
            _sql.Read(main, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, code varchar(8) NOT NULL, UNIQUE KEY UX_Code (code))");
            _sql.Read(main, "INSERT INTO todos VALUES ('T1', 'S')");
        }
        else
        {
            _sql.Read(main, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, title varchar(64) NOT NULL, priority varchar(16) NOT NULL)");
            _sql.Read(main, "INSERT INTO todos VALUES ('T1', 'original', 'low')");
        }

        var common = _sql.Commit(main, "C0");
        _sql.Read(main, "CALL DOLT_BRANCH(@p0, @p1)", Review + "/base", common);
        _sql.Read(main, "CALL DOLT_BRANCH(@p0, @p1)", Review + "/incoming", common);
        _sql.Read(main, "CALL DOLT_BRANCH('feature', @p0)", common);
        using (var feature = Open(stores, "atlas", "feature"))
        {
            _sql.Read(feature, "CREATE TABLE feature_notes (note varchar(64) NOT NULL PRIMARY KEY)");
            _sql.Read(feature, "INSERT INTO feature_notes VALUES ('protected feature commit')");
            _sql.Commit(feature, "F1");
            _sql.Read(feature, "INSERT INTO feature_notes VALUES ('protected feature draft')");
        }

        string incomingHash;
        using (var incoming = Open(stores, "atlas", Review + "/incoming"))
        {
            _sql.Read(incoming, kind switch
            {
                "cell" => "UPDATE todos SET priority='high' WHERE id='T1'",
                "delete" => "DELETE FROM todos WHERE id='T1'",
                "schema" => "UPDATE todos SET title='17' WHERE id='T1'",
                "constraint" => "INSERT INTO todos VALUES ('T3', 'D')",
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            });
            if (kind == "schema")
            {
                _sql.Read(incoming, "ALTER TABLE todos MODIFY COLUMN title int NOT NULL");
            }

            incomingHash = _sql.Commit(incoming, "A1");
        }

        _sql.Read(main, "CALL DOLT_BRANCH('public-view', @p0)", incomingHash);
        if (kind == "schema")
        {
            _sql.Read(main, "ALTER TABLE todos MODIFY COLUMN title varchar(128) NOT NULL");
        }

        _sql.Read(main, kind == "constraint"
            ? "INSERT INTO todos VALUES ('T2', 'D')"
            : "UPDATE todos SET title='edited', priority='medium' WHERE id='T1'");
        var local = _sql.Commit(main, "B1");
        _sql.Read(main, "CALL DOLT_BRANCH(@p0, @p1)", Review + "/local", local);
        _sql.Read(main, "CALL DOLT_BRANCH(@p0, @p1)", Review + "/candidate", local);
        Assert.Equal(3, new[] { common, local, incomingHash }.Distinct().Count());

        using var other = Open(stores, "other", "main");
        _sql.Read(other, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY)");
        _sql.Read(other, "INSERT INTO todos VALUES ('unrelated project')");
        _sql.Commit(other, "X0");
        return (common, local, incomingHash);
    }

    /// <summary>Reads ordinary refs and exact immutable source projections through fresh connections.</summary>
    /// <param name="stores">The case-owned local fixture.</param><param name="kind">The exact oracle case.</param>
    /// <param name="common">C0.</param><param name="local">B1.</param><param name="incoming">A1.</param>
    /// <param name="candidate">The actual independently observed candidate head.</param>
    internal void CheckSources(Phase0Task004NativeStateStore stores, string kind, string common, string local,
        string incoming, string candidate)
    {
        using var refReader = Open(stores, "atlas", "main");
        var selected = _sql.Read(refReader, "SELECT name,hash FROM dolt_branches ORDER BY name").Single()
            .Where(row => Text(row[0])!.StartsWith(Review + "/", StringComparison.Ordinal))
            .ToDictionary(row => Text(row[0])!, row => Text(row[1]));
        Assert.Equal(4, selected.Count);
        Assert.Equal(candidate, selected[Review + "/candidate"]);
        var mergeBase = Assert.Single(_sql.Read(refReader, "SELECT DOLT_MERGE_BASE(@p0,@p1)", local, incoming).Single());
        Assert.Equal(common, Text(Assert.Single(mergeBase)));
        foreach (var (name, label, hash) in new[] { ("base", "C0", common), ("local", "B1", local), ("incoming", "A1", incoming) })
        {
            Assert.Equal(hash, selected[Review + "/" + name]);
            using var observer = Open(stores, "atlas", Review + "/" + name);
            CheckSettings(observer);
            Assert.Equal(_sql.Cell(observer, "SELECT DOLT_HASHOF_DB('HEAD')"), _sql.Cell(observer, "SELECT DOLT_HASHOF_DB('WORKING')"));
            Assert.Empty(_sql.Read(observer, "SELECT * FROM dolt_status").Single());
            Phase0CandidateRetentionContract.AssertObject(kind, label, hash, ReadObject(observer, kind));
        }
    }

    /// <summary>Reads actual projection, schema, and native artifact rows for an individual SQL revision.</summary>
    /// <param name="connection">A connection selecting an independently observed branch, commit or working set.</param>
    /// <param name="kind">The exact oracle fixture.</param><returns>The native-preserved evidence projection.</returns>
    internal Phase0RetainedObject ReadObject(MySqlConnection connection, string kind)
    {
        _sql.Read(connection, "SELECT HASHOF('HEAD'),DOLT_HASHOF_DB('HEAD'),DOLT_HASHOF_DB('STAGED'),DOLT_HASHOF_DB('WORKING')");
        var columns = _sql.Read(connection, "SHOW COLUMNS FROM todos").Single();
        var rows = _sql.Read(connection, "SELECT * FROM todos ORDER BY id").Single();
        var conflicts = _sql.Read(connection, "SELECT * FROM dolt_conflicts").Single();
        var schemas = _sql.Read(connection, "SELECT * FROM dolt_schema_conflicts").Single();
        var violations = _sql.Read(connection, "SELECT * FROM dolt_constraint_violations").Single();
        var artifacts = new List<Phase0RetainedArtifact>();
        if (conflicts.Count != 0 && kind is "cell" or "delete")
        {
            var fields = kind == "cell" ? "priority" : "title";
            _sql.Read(connection, "SELECT * FROM dolt_conflicts_todos");
            foreach (var conflict in _sql.Read(connection,
                $"SELECT base_id,our_id,their_id,base_{fields},our_{fields},their_{fields} FROM dolt_conflicts_todos ORDER BY base_id").Single())
            {
                artifacts.Add(new("Todo", $"{Text(conflict[0])}.{fields}", kind == "cell" ? "cell" : "delete_update",
                    Text(conflict[3]), Text(conflict[4]), Text(conflict[5]), conflict[0] is null, conflict[1] is null, conflict[2] is null, null));
            }
        }

        if (schemas.Count != 0 && kind == "schema")
        {
            foreach (var schema in schemas)
            {
                Assert.Equal("todos", Text(schema[0]));
                artifacts.Add(new("Todo", "title.type", "schema", TitleType(schema[1]), TitleType(schema[2]), TitleType(schema[3]), false, false, false, null));
            }
        }

        if (violations.Count != 0 && kind == "constraint")
        {
            _sql.Read(connection, "SELECT * FROM dolt_constraint_violations_todos ORDER BY id");
            var found = _sql.Read(connection, "SELECT violation_type,id,code,violation_info FROM dolt_constraint_violations_todos ORDER BY id").Single();
            Assert.NotEmpty(found);
            Assert.All(found, row =>
            {
                Assert.Equal("unique index", Text(row[0]));
                Assert.Contains(Text(row[1]), new[] { "T2", "T3" });
                Assert.Equal("D", Text(row[2]));
                Assert.Contains("UX_Code", Text(row[3])!, StringComparison.OrdinalIgnoreCase);
            });
            var projected = rows.ToDictionary(row => Text(row[0])!, row => Text(row[1]));
            artifacts.Add(new("Todo", "UX_Code:" + Text(found[0][2]), "unique", null, $"T2:{projected["T2"]}",
                $"T3:{projected["T3"]}", false, false, false, $"unique index UX_Code duplicated {Text(found[0][2])}"));
        }

        var field = kind == "constraint" ? "code" : "title";
        var type = Text(Assert.Single(columns, row => Text(row[0]) == field)[1])!.ToUpperInvariant();
        if (kind == "constraint")
        {
            var index = Assert.Single(_sql.Read(connection, "SHOW INDEX FROM todos").Single(),
                row => string.Equals(Text(row[2]), "UX_Code", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0, Convert.ToInt32(index[1], CultureInfo.InvariantCulture));
            Assert.Equal("code", Text(index[4]));
            type += ":UNIQUE";
        }

        return new(_sql.Cell(connection, "SELECT HASHOF('HEAD')"), $"{field}:{type}",
            string.Join(';', rows.Select(row => string.Join(':', row.Select(Text)))), artifacts.ToArray());
    }

    /// <summary>Independently observes all protected local roots, history, rows and no conflict leakage.</summary>
    /// <param name="stores">The case-owned local fixture.</param><returns>Canonical SQL snapshot.</returns>
    internal string ReadProtected(Phase0Task004NativeStateStore stores)
    {
        var snapshots = new List<object>();
        foreach (var (repository, branch) in new[] { ("atlas", "main"), ("atlas", "public-view"), ("atlas", "feature"), ("other", "main") })
        {
            using var reader = Open(stores, repository, branch);
            CheckSettings(reader);
            var roots = _sql.Read(reader, "SELECT HASHOF('HEAD'),DOLT_HASHOF_DB('HEAD'),DOLT_HASHOF_DB('STAGED'),DOLT_HASHOF_DB('WORKING')").Single();
            var log = _sql.Read(reader, "SELECT commit_hash,message FROM dolt_log ORDER BY commit_hash").Single();
            var rows = _sql.Read(reader, "SELECT * FROM todos ORDER BY id").Single();
            var definitions = _sql.Read(reader, "SHOW CREATE TABLE todos").Single();
            var status = _sql.Read(reader, "SELECT * FROM dolt_status ORDER BY table_name").Single();
            var notes = branch == "feature" ? _sql.Read(reader, "SELECT * FROM feature_notes ORDER BY note").Single() : [];
            Assert.Empty(_sql.Read(reader, "SELECT * FROM dolt_conflicts").Single());
            Assert.Empty(_sql.Read(reader, "SELECT * FROM dolt_schema_conflicts").Single());
            Assert.Empty(_sql.Read(reader, "SELECT * FROM dolt_constraint_violations").Single());
            snapshots.Add(new { repository, branch, roots, log, rows, definitions, status, notes });
        }

        return JsonSerializer.Serialize(snapshots);
    }

    /// <summary>Opens a nonpooled connection and confirms the selected ordinary local branch.</summary>
    /// <param name="stores">Owner-scoped factory.</param><param name="repository">Case-owned logical repository.</param>
    /// <param name="branch">The exact branch.</param><returns>The caller-owned connection.</returns>
    internal MySqlConnection Open(Phase0Task004NativeStateStore stores, string repository, string branch)
    {
        var connection = stores.OpenDolt(repository);
        try
        {
            _sql.Read(connection, "CALL DOLT_CHECKOUT(@p0)", branch);
            Assert.Equal(branch, _sql.Cell(connection, "SELECT ACTIVE_BRANCH()"));
            _sql.Read(connection, "SELECT DATABASE(), CONNECTION_ID()");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Checks that global and independently opened connection settings are always safe.</summary>
    /// <param name="connection">Fresh reader or private candidate before a local override.</param>
    internal void CheckSettings(MySqlConnection connection)
    {
        foreach (var scope in new[] { "GLOBAL", "SESSION" })
        {
            var row = Assert.Single(_sql.Read(connection,
                $"SELECT @@{scope}.dolt_transaction_commit,@@{scope}.dolt_allow_commit_conflicts,@@{scope}.dolt_force_transaction_commit").Single());
            Assert.Equal(new[] { 0, 0, 0 }, row.Select(value => Convert.ToInt32(value, CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>Extracts the actual title type from one independently recorded native schema alternative.</summary>
    /// <param name="value">Native schema DDL.</param><returns>Canonical type spelling.</returns>
    private static string TitleType(object? value)
    {
        var match = Regex.Match(Text(value) ?? "", @"`?title`?\s+(varchar\(\d+\)|int)(?=\s|,|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Groups[1].Value.ToUpperInvariant();
    }

    /// <summary>Preserves SQL null while normalizing typed values for the review payload.</summary>
    /// <param name="value">Actual SQL column value.</param><returns>Invariant representation or null.</returns>
    internal static string? Text(object? value) => value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
}