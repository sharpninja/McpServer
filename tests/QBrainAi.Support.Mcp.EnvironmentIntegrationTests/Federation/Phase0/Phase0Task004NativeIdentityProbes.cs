using System.Data.Common;
using System.Globalization;
using System.Text;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using static QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0.Phase0Task004NativeStateStore;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Creates and rereads a TODO on each independent native project and control pair.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4, FR-MCP-182 ac-TwoNodesCreateDistinctIds,
/// TR-MCP-FEDERATION-009 and TEST-MCP-230. Uses the accepted disposable grammar and ingests both
/// independently observed rows into a third versioned database for the existing reconciliation oracle.
/// 2026-11-24: The same allocation and reopen checks run on all four native control providers.</remarks>
internal sealed class Phase0Task004NativeDistinctCreators(
    Phase0Task004NativeStateStore stores, Phase0Task004AllocatorControl control) : IPhase0IdentityProbe
{
    private const string Destination = "reconciled";
    private readonly Phase0Task004NativeGrammar _grammar = new(["EXEC-TODO"]);
    private readonly Dictionary<string, string> _sourceHeads = new(StringComparer.Ordinal);

    /// <summary>Gets the runtime version through an independently reopened control connection.</summary>
    internal string ControlVersion => control.ReadVersion("controlleft");

    /// <inheritdoc />
    public void Prepare()
    {
        PrepareProject("nodeleft");
        PrepareProject("noderight");
        PrepareProject(Destination);
        foreach (var name in new[] { "controlleft", "controlright" })
        {
            control.Create(name);
            using var connection = control.Open(name);
            Execute(connection, "CREATE TABLE todo_allocator (allocation_scope VARCHAR(16) PRIMARY KEY, high_water BIGINT NOT NULL)");
            Execute(connection, "INSERT INTO todo_allocator VALUES ('TODO', 0)");
        }
    }

    /// <inheritdoc />
    public Phase0IdentityRow? CreateTodo(string origin, string title)
    {
        var (project, controlName) = origin switch
        {
            "LA" => ("nodeleft", "controlleft"),
            "LG" => ("noderight", "controlright"),
            _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, "Expected a configured fixture node.")
        };

        long sequence;
        using (var connection = control.Open(controlName))
        using (var transaction = connection.BeginTransaction())
        {
            using var draw = Command(connection, "UPDATE todo_allocator SET high_water = high_water + 1 WHERE allocation_scope = 'TODO'");
            draw.Transaction = transaction;
            Assert.Equal(1, draw.ExecuteNonQuery());

            using var read = Command(connection, "SELECT high_water FROM todo_allocator WHERE allocation_scope = 'TODO'");
            read.Transaction = transaction;
            sequence = read.ExecuteScalar() is long allocated
                ? allocated : throw new InvalidOperationException("The durable node allocator returned no sequence.");
            transaction.Commit();
        }

        var id = _grammar.Format("EXEC-TODO", origin, sequence)
            ?? throw new InvalidOperationException("The durable allocation cannot be formatted.");
        using (var connection = stores.OpenDolt(project))
        {
            using (var insert = Command(connection, "INSERT INTO project_todo VALUES (@p0, @p1, @p2, @p3)", id, origin, sequence, title))
            {
                insert.ExecuteNonQuery();
            }
            Execute(connection, "CALL DOLT_COMMIT('-A', '-m', 'Create independent Task004 TODO')");
        }

        using var reader = stores.OpenDolt(project);
        _sourceHeads.Add(project, ReadHead(reader));
        return ReadRows(reader).Single();
    }

    /// <inheritdoc />
    public void Reconcile()
    {
        using var left = stores.OpenDolt("nodeleft");
        using var right = stores.OpenDolt("noderight");
        using var writer = stores.OpenDolt(Destination);
        using (var transaction = writer.BeginTransaction())
        {
            foreach (var row in ReadRows(left).Concat(ReadRows(right)))
            {
                using var insert = Command(writer, "INSERT INTO project_todo VALUES (@p0, @p1, @p2, @p3)",
                    row.Id, row.Origin, row.Sequence, row.Title);
                insert.Transaction = transaction;
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        Execute(writer, "CALL DOLT_COMMIT('-A', '-m', 'Ingest both observed Task004 rows')");
    }

    /// <inheritdoc />
    public IReadOnlyList<Phase0IdentityRow> ReadTodos()
    {
        foreach (var (project, expectedHead) in _sourceHeads)
        {
            using var source = stores.OpenDolt(project);
            Assert.Equal(expectedHead, ReadHead(source));
            using var status = Command(source, "SELECT COUNT(*) FROM dolt_status");
            Assert.Equal(0, Convert.ToInt32(status.ExecuteScalar(), CultureInfo.InvariantCulture));
        }

        using var destination = stores.OpenDolt(Destination);
        return ReadRows(destination);
    }

    /// <summary>Confirms two separate control databases retain their high-water marks after independent reopen.</summary>
    internal void AssertIndependentControls()
    {
        using var left = control.Open("controlleft");
        using var right = control.Open("controlright");
        Assert.NotEqual((left.DataSource, left.Database), (right.DataSource, right.Database));
        foreach (var connection in new[] { left, right })
        {
            using var command = Command(connection, "SELECT high_water FROM todo_allocator WHERE allocation_scope = 'TODO'");
            Assert.Equal(1L, command.ExecuteScalar());
        }
    }

    /// <summary>Creates and commits the initial empty schema in one owned project repository.</summary>
    private void PrepareProject(string name)
    {
        stores.CreateDoltDatabase(name);
        using var connection = stores.OpenDolt(name);
        Execute(connection, """
            CREATE TABLE project_todo (
                id VARCHAR(128) PRIMARY KEY,
                origin_tag CHAR(2) NOT NULL,
                issued_sequence BIGINT NOT NULL,
                title VARCHAR(256) NOT NULL,
                UNIQUE (origin_tag, issued_sequence))
            """);
        Execute(connection, "CALL DOLT_COMMIT('-A', '-m', 'Prepare Task004 project')");
    }

    /// <summary>Reads the committed head observed by the supplied native connection.</summary>
    private static string ReadHead(DbConnection connection)
    {
        using var command = Command(connection, "SELECT HASHOF('HEAD')");
        return command.ExecuteScalar() as string
            ?? throw new InvalidOperationException("Expected a committed head in the owned project.");
    }

    /// <summary>Reads complete persisted rows through the caller's independently opened store.</summary>
    private static List<Phase0IdentityRow> ReadRows(DbConnection connection)
    {
        using var command = Command(connection, "SELECT id, origin_tag, issued_sequence, title FROM project_todo");
        using var reader = command.ExecuteReader();
        var rows = new List<Phase0IdentityRow>();
        while (reader.Read())
        {
            rows.Add(new Phase0IdentityRow(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3)));
        }
        return rows;
    }
}

/// <summary>Resolves permanent native Dolt aliases while reopening original history bytes in a separate local store.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4, FR-MCP-182 ac-LegacyIdsRemainValid, TR-MCP-FEDERATION-009
/// and TEST-MCP-230. Native foreign keys stop at each store boundary. The application resolves the historical
/// locators with their exact project, origin, kind and original string bytes.
/// 2026-11-24: Preserves identical history bytes and scoped locators across all four native control providers.</remarks>
internal sealed class Phase0Task004NativeLegacyAliases(
    Phase0Task004NativeStateStore stores,
    Phase0Task004AllocatorControl control,
    Phase0Task004AllocatorProvider provider) : IPhase0LegacyAliasProbe
{
    private const string Aliases = "legacyaliases";
    private const string History = "legacyhistory";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Gets the runtime version through an independently reopened history connection.</summary>
    internal string ControlVersion => control.ReadVersion(History);

    /// <summary>Gets the number of native persisted locators checked during the latest history read.</summary>
    internal int ValidatedHistoryLocators { get; private set; }

    /// <inheritdoc />
    public void Import(IReadOnlyList<Phase0LegacyAlias> aliases, IReadOnlyDictionary<string, string> history)
    {
        stores.CreateDoltDatabase(Aliases);
        using (var project = stores.OpenDolt(Aliases))
        {
            Execute(project, """
                CREATE TABLE canonical_target (
                    project_id VARBINARY(64) NOT NULL,
                    entity_kind VARBINARY(64) NOT NULL,
                    canonical_id VARCHAR(128) NOT NULL,
                    origin_tag CHAR(2) NOT NULL,
                    issued_sequence BIGINT NOT NULL,
                    title VARCHAR(256) NOT NULL,
                    PRIMARY KEY (project_id, entity_kind, canonical_id))
                """);
            Execute(project, """
                CREATE TABLE legacy_alias (
                    project_id VARBINARY(64) NOT NULL,
                    origin_tag VARBINARY(64) NOT NULL,
                    entity_kind VARBINARY(64) NOT NULL,
                    legacy_type VARBINARY(16) NOT NULL,
                    legacy_id VARBINARY(256) NOT NULL,
                    canonical_id VARCHAR(128) NOT NULL,
                    PRIMARY KEY (project_id, origin_tag, entity_kind, legacy_type, legacy_id),
                    FOREIGN KEY (project_id, entity_kind, canonical_id)
                        REFERENCES canonical_target (project_id, entity_kind, canonical_id))
                """);
            using (var transaction = project.BeginTransaction())
            {
                foreach (var alias in aliases)
                {
                    var target = alias.Target;
                    using var targetInsert = Command(project, "INSERT INTO canonical_target VALUES (@p0, @p1, @p2, @p3, @p4, @p5)",
                        Utf8.GetBytes(alias.Project), Utf8.GetBytes(alias.Kind), target.Id, target.Origin, target.Sequence, target.Title);
                    targetInsert.Transaction = transaction;
                    targetInsert.ExecuteNonQuery();
                    using var aliasInsert = Command(project, "INSERT INTO legacy_alias VALUES (@p0, @p1, @p2, @p3, @p4, @p5)",
                        Utf8.GetBytes(alias.Project), Utf8.GetBytes(alias.Origin), Utf8.GetBytes(alias.Kind), Utf8.GetBytes("string"),
                        Utf8.GetBytes(alias.LegacyId), target.Id);
                    aliasInsert.Transaction = transaction;
                    aliasInsert.ExecuteNonQuery();
                }
                transaction.Commit();
            }
            Execute(project, "CALL DOLT_COMMIT('-A', '-m', 'Import scoped Task004 aliases')");
        }

        var (bodyType, keyType) = provider switch
        {
            Phase0Task004AllocatorProvider.Sqlite => ("BLOB", "BLOB"),
            Phase0Task004AllocatorProvider.Dolt => ("LONGBLOB", "VARBINARY(256)"),
            Phase0Task004AllocatorProvider.PostgreSql => ("BYTEA", "BYTEA"),
            Phase0Task004AllocatorProvider.SqlServer => ("VARBINARY(MAX)", "VARBINARY(256)"),
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        control.Create(History);
        using var local = control.Open(History);
        Execute(local, $"CREATE TABLE history (history_kind VARCHAR(32) PRIMARY KEY, body {bodyType} NOT NULL)");
        Execute(local, $"""
            CREATE TABLE locator (
                history_kind VARCHAR(32) NOT NULL,
                project_id VARCHAR(64) NOT NULL,
                origin_tag VARCHAR(64) NOT NULL,
                entity_kind VARCHAR(64) NOT NULL,
                legacy_id {keyType} NOT NULL,
                PRIMARY KEY (history_kind, project_id, origin_tag, entity_kind, legacy_id),
                FOREIGN KEY (history_kind) REFERENCES history(history_kind))
            """);
        using var historyTransaction = local.BeginTransaction();
        foreach (var (kind, body) in history)
        {
            using var record = Command(local, "INSERT INTO history VALUES (@p0, @p1)", kind, Utf8.GetBytes(body));
            record.Transaction = historyTransaction;
            record.ExecuteNonQuery();
            foreach (var alias in aliases.Where(alias => body.Contains(alias.LegacyId, StringComparison.Ordinal)))
            {
                Assert.Equal(alias.Target, Resolve(alias.Project, alias.Origin, alias.Kind, alias.LegacyId));
                using var locator = Command(local, "INSERT INTO locator VALUES (@p0, @p1, @p2, @p3, @p4)",
                    kind, alias.Project, alias.Origin, alias.Kind, Utf8.GetBytes(alias.LegacyId));
                locator.Transaction = historyTransaction;
                locator.ExecuteNonQuery();
            }
        }
        historyTransaction.Commit();
    }

    /// <inheritdoc />
    public Phase0IdentityRow? Resolve(string project, string origin, string kind, string legacyId)
    {
        using var connection = stores.OpenDolt(Aliases);
        using var query = Command(connection, """
            SELECT target.canonical_id, target.origin_tag, target.issued_sequence, target.title
            FROM legacy_alias AS alias
            INNER JOIN canonical_target AS target ON alias.project_id = target.project_id
                AND alias.entity_kind = target.entity_kind AND alias.canonical_id = target.canonical_id
            WHERE alias.project_id = @p0 AND alias.origin_tag = @p1 AND alias.entity_kind = @p2
                AND alias.legacy_type = @p3 AND alias.legacy_id = @p4
            """, Utf8.GetBytes(project), Utf8.GetBytes(origin), Utf8.GetBytes(kind), Utf8.GetBytes("string"), Utf8.GetBytes(legacyId));
        using var reader = query.ExecuteReader();
        return reader.Read()
            ? new Phase0IdentityRow(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3))
            : null;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> ReadHistory()
    {
        using var local = control.Open(History);
        var history = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var query = Command(local, "SELECT history_kind, body FROM history"))
        using (var reader = query.ExecuteReader())
        {
            while (reader.Read())
            {
                var bytes = reader.GetFieldValue<byte[]>(1);
                var body = Utf8.GetString(bytes);
                Assert.Equal(bytes, Utf8.GetBytes(body));
                history.Add(reader.GetString(0), body);
            }
        }

        ValidatedHistoryLocators = 0;
        using var locator = Command(local, "SELECT history_kind, project_id, origin_tag, entity_kind, legacy_id FROM locator");
        using var locatorReader = locator.ExecuteReader();
        while (locatorReader.Read())
        {
            var legacyId = Utf8.GetString(locatorReader.GetFieldValue<byte[]>(4));
            Assert.Contains(legacyId, history[locatorReader.GetString(0)], StringComparison.Ordinal);
            Assert.NotNull(Resolve(locatorReader.GetString(1), locatorReader.GetString(2), locatorReader.GetString(3), legacyId));
            ValidatedHistoryLocators++;
        }

        return history;
    }

    /// <inheritdoc />
    public void Reopen()
    {
        using var project = stores.OpenDolt(Aliases);
        using var local = control.Open(History);
        using var aliases = Command(project, "SELECT COUNT(*) FROM legacy_alias");
        using var history = Command(local, "SELECT COUNT(*) FROM history");
        Assert.Equal(2, Convert.ToInt32(aliases.ExecuteScalar(), CultureInfo.InvariantCulture));
        Assert.Equal(6, Convert.ToInt32(history.ExecuteScalar(), CultureInfo.InvariantCulture));
    }
}
