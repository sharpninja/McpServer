using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Proves exact native project field coverage for the classified per-branch SQLite export.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187/TR-MCP-FEDERATION-014/TEST-MCP-235,
/// ac-FullProjectRecoveryPreservesAllDomains. Covers the fixed B2 ProjectVersioned property inventory.
/// Conditional session promotion, aliases, operational stores and archive restoration have separate evidence.</remarks>
[Trait("Category", "Integration")]
public sealed partial class Phase0Task006NativeClassifiedProjectionTests(ITestOutputHelper output)
{
    private const string ProjectDatabase = "classproject";
    private const string OriginalDatabase = "classoriginal";
    private const string MainExport = "classmain";
    private const string FeatureExport = "classfeature";
    private const string Feature = "feature/unpublished";
    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Writes the independently verified native seed receipt identity into the Nuke TRX.</summary>
    /// <param name="receipt">The absolute retained path and exact digest.</param>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-SeedPhaseRejectsJoin,
    /// TR-MCP-FEDERATION-014 and TEST-MCP-235. Captures seed verification and missing audit membership.</remarks>
    private void ReportSeed(string receipt) => output.WriteLine(receipt);

    /// <summary>Exports all selected native fields into independently reopened SQLite snapshots, including a draft.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClassifiedProjectFieldsSurviveBranchExport(bool omitMemory)
    {
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        var plan = ReadPlan();
        stores.CreateDoltDatabase(ProjectDatabase);
        string originalPath;
        using (var original = stores.OpenLocal(OriginalDatabase, create: true))
        {
            originalPath = original.DataSource;
            foreach (var table in plan.Tables)
            {
                CreateSqliteTable(original, table);
                Insert(original, table, table.Columns.Select(Specimen).ToArray());
            }
        }

        var originalHash = FileHash(originalPath);
        var originalRows = InspectSqlite(stores, OriginalDatabase, plan.Tables);
        Assert.Equal(281, originalRows.Values.Sum(row => row.Length));
        using (var writer = stores.OpenDolt(ProjectDatabase))
        {
            foreach (var table in plan.Tables)
            {
                CreateDoltTable(writer, table);
                Insert(writer, table, originalRows[table.Name]);
            }

            Assert.Equal(Projection(plan.Tables, originalRows), Projection(plan.Tables, InspectDolt(writer, plan, committed: false)));
            var common = _sql.Commit(writer, "C0 classified source project");
            _sql.Read(writer, "CALL DOLT_BRANCH('feature/unpublished', 'main')");
            _sql.Read(writer, "UPDATE TodoItems SET Title='new-κόσμος'");
            var main = _sql.Commit(writer, "A1 post-cutover TODO");
            Assert.NotEqual(common, main);
        }

        using (var author = OpenBranch(stores, Feature))
        {
            _sql.Read(author, "UPDATE TodoItems SET Title='unpublished-κ'");
            _sql.Commit(author, "F1 unpublished change");
            _sql.Read(author, "UPDATE TodoItems SET Title='draft-β'");
            // Empty text and SQL NULL stay distinct in two separately mapped portable fields.
            _sql.Read(author, "UPDATE Workspaces SET PlanPrompt=NULL, ImplementPrompt=''");
        }

        var initialMain = Export(stores, plan, "main", MainExport);
        var initialFeature = Export(stores, plan, Feature, FeatureExport);
        Assert.Equal(initialMain.CommittedRoot, initialMain.WorkingRoot);
        Assert.NotEqual(initialFeature.CommittedRoot, initialFeature.WorkingRoot);
        Assert.NotEqual(initialMain.Head, initialFeature.Head);
        Assert.Equal(initialMain.Parents, initialFeature.Parents);

        if (omitMemory)
        {
            using var damaged = stores.OpenLocal(FeatureExport);
            Phase0Task004NativeStateStore.Execute(damaged, "DELETE FROM Memories");
        }

        var reopenedMain = InspectSqlite(stores, MainExport, plan.Tables);
        var reopenedFeature = InspectSqlite(stores, FeatureExport, plan.Tables, allowMissingMemory: omitMemory);
        Assert.Equal(initialMain.Projection, Projection(plan.Tables, reopenedMain));
        Assert.Equal(omitMemory, initialFeature.Projection != Projection(plan.Tables, reopenedFeature));
        Assert.Equal("new-κόσμος", Field(plan, reopenedMain, "TodoItems", "Title"));
        Assert.Equal("draft-β", Field(plan, reopenedFeature, "TodoItems", "Title"));
        Assert.Null(Field(plan, reopenedFeature, "Workspaces", "PlanPrompt"));
        Assert.Equal("", Field(plan, reopenedFeature, "Workspaces", "ImplementPrompt"));
        if (omitMemory)
        {
            Assert.False(reopenedFeature.ContainsKey("Memories"));
        }
        else
        {
            Assert.Equal(281, reopenedFeature.Values.Sum(row => row.Length));
            using var observer = stores.OpenLocal(FeatureExport);
            AssertLinks(observer, plan);
        }

        Assert.Equal(initialMain, ObserveBranch(stores, plan, "main"));
        Assert.Equal(initialFeature, ObserveBranch(stores, plan, Feature));
        Assert.Equal(originalHash, FileHash(originalPath));
        output.WriteLine(JsonSerializer.Serialize(new { project = "Atlas", originalPath, originalHash, omitMemory,
            main = Evidence(stores, MainExport, initialMain), feature = Evidence(stores, FeatureExport, initialFeature) }));
    }

    /// <summary>Resolves each approved classifier property against actual provider and candidate physical names.</summary>
    private ProjectionPlan ReadPlan()
    {
        var classification = ReadEmbedded("Federation.Phase0.proposed-storage-classification.json");
        var sqlite = ReadEmbedded("Federation.Phase0.relational-mcp-sqlite-model-r2.json");
        var candidate = Phase0Task002SchemaFixture.Load()["physicalSchema"]!.AsObject();
        var source = Objects(sqlite, "entities").ToDictionary(item => Value(item, "name"), StringComparer.Ordinal);
        var target = Objects(candidate, "entities").ToDictionary(item => Value(item, "name"), StringComparer.Ordinal);
        var tables = new List<ProjectionTable>();
        foreach (var entity in Objects(classification, "entities"))
        {
            var selected = Objects(entity, "properties").Where(property => Value(property, "destination") == "ProjectVersioned").ToArray();
            if (selected.Length == 0)
            {
                continue;
            }

            var entityName = Value(entity, "name");
            var sourceTable = source[entityName];
            var targetTable = target[entityName];
            var tableName = Value(sourceTable, "table");
            Assert.Equal(tableName, Value(targetTable, "table"));
            var sourceColumns = Objects(sourceTable, "properties").ToDictionary(column => Value(column, "name"), StringComparer.Ordinal);
            var nativeColumns = Objects(targetTable, "properties").ToDictionary(column => Value(column, "name"), StringComparer.Ordinal);
            var fields = selected.Select(property =>
            {
                var logicalName = Value(property, "name");
                var sourceColumn = sourceColumns[logicalName];
                var column = Value(sourceColumn, "column");
                var native = nativeColumns[column];
                var nullable = sourceColumn["nullable"]!.GetValue<bool>();
                Assert.Equal(nullable, native["nullable"]!.GetValue<bool>());
                return new ProjectionColumn(logicalName, column, Value(sourceColumn, "columnType"),
                    Value(native, "columnType"), Value(property, "clrType"), nullable);
            }).OrderBy(column => column.Name, StringComparer.Ordinal).ToArray();
            var keys = Phase0Task002SchemaFixture.Columns(sourceTable, "primaryKey").Select(key => Value(sourceColumns[key], "column")).ToArray();
            Assert.Equal(keys, Phase0Task002SchemaFixture.Columns(targetTable, "primaryKey"));
            var excludedKey = keys.Where(key => fields.All(field => field.Name != key)).ToArray();
            if (tableName == "Workspaces")
            {
                Assert.Equal(new[] { "WorkspaceId" }, excludedKey);
                Assert.Equal("LocalOperational", Value(Objects(entity, "properties").Single(property => Value(property, "name") == "WorkspaceId"), "destination"));
                // The one portable configuration row belongs to the run's Atlas project. Its host key stays outside this projection.
                keys = [];
            }
            else
            {
                Assert.Empty(excludedKey);
            }
            tables.Add(new ProjectionTable(entityName, tableName, fields, keys));
        }

        var byEntity = tables.ToDictionary(table => table.Entity, StringComparer.Ordinal);
        var links = tables.SelectMany(dependent => Objects(source[dependent.Entity], "foreignKeys")
            .Where(link => byEntity.ContainsKey(Value(link, "principal")))
            .Select(link => new ProjectionLink(dependent, byEntity[Value(link, "principal")],
                Phase0Task002SchemaFixture.Columns(link, "dependentProperties").ToArray(),
                Phase0Task002SchemaFixture.Columns(link, "principalProperties").ToArray()))
            .Where(link => link.LeftFields.All(field => link.Left.Columns.Any(column => column.LogicalName == field))
                && link.RightFields.All(field => link.Right.Columns.Any(column => column.LogicalName == field)))).ToArray();
        Assert.Equal(25, tables.Count);
        Assert.Equal(281, tables.Sum(table => table.Columns.Length));
        Assert.Equal(20, links.Length);
        output.WriteLine(JsonSerializer.Serialize(new { tables, links = links.Select(link => new { left = link.Left.Name, link.LeftFields, right = link.Right.Name, link.RightFields }) }));
        return new(tables.OrderBy(table => table.Name, StringComparer.Ordinal).ToArray(), links);
    }

    /// <summary>Writes the actual uncommitted branch image into a fresh SQLite database.</summary>
    private BranchCapture Export(Phase0Task004NativeStateStore stores, ProjectionPlan plan, string branch, string target)
    {
        using var source = OpenBranch(stores, branch);
        var rows = InspectDolt(source, plan, committed: false);
        var capture = Capture(source, plan, rows);
        using var destination = stores.OpenLocal(target, create: true);
        foreach (var table in plan.Tables)
        {
            CreateSqliteTable(destination, table);
            Insert(destination, table, rows[table.Name]);
        }

        return capture;
    }

    /// <summary>Rereads the original native branch and complete selected projection independently.</summary>
    private BranchCapture ObserveBranch(Phase0Task004NativeStateStore stores, ProjectionPlan plan, string branch)
    {
        using var source = OpenBranch(stores, branch);
        return Capture(source, plan, InspectDolt(source, plan, committed: false));
    }

    /// <summary>Captures actual branch identity, roots, ancestry and independent committed and working rows.</summary>
    private BranchCapture Capture(MySqlConnection source, ProjectionPlan plan, Dictionary<string, object?[]> rows)
    {
        var head = _sql.Cell(source, "SELECT HASHOF('HEAD')");
        var parents = JsonSerializer.Serialize(_sql.Read(source,
            "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_index", head).Single());
        var committed = Projection(plan.Tables, InspectDolt(source, plan, committed: true));
        AssertLinks(source, plan);
        return new(head, parents, _sql.Cell(source, "SELECT DOLT_HASHOF_DB('HEAD')"), _sql.Cell(source, "SELECT DOLT_HASHOF_DB('WORKING')"),
            committed, Projection(plan.Tables, rows));
    }

    /// <summary>Reads physical native metadata and actual typed values for every planned column.</summary>
    private Dictionary<string, object?[]> InspectDolt(MySqlConnection connection, ProjectionPlan plan, bool committed)
    {
        var rows = new Dictionary<string, object?[]>(StringComparer.Ordinal);
        var revision = committed ? " AS OF 'HEAD'" : "";
        foreach (var table in plan.Tables)
        {
            var fields = _sql.Read(connection, """
                SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@p0 ORDER BY COLUMN_NAME
                """, table.Name).Single().OrderBy(field => Assert.IsType<string>(field[0]), StringComparer.Ordinal);
            Assert.Equal(table.Columns.Select(column => new object?[] { column.Name, column.DoltType, column.Nullable ? "YES" : "NO" }), fields);
            var keys = _sql.Read(connection, """
                SELECT COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE
                WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@p0 AND CONSTRAINT_NAME='PRIMARY' ORDER BY ORDINAL_POSITION
                """, table.Name).Single().Select(key => Assert.IsType<string>(Assert.Single(key)));
            Assert.Equal(table.Keys, keys);
            var native = _sql.Read(connection, $"SELECT {Columns(table)} FROM {Quote(table.Name)}{revision}").Single();
            rows.Add(table.Name, Normalize(table, Assert.Single(native)));
        }

        return rows;
    }

    /// <summary>Rereads exact SQLite schema and values through a distinct nonpooled observer.</summary>
    private Dictionary<string, object?[]> InspectSqlite(Phase0Task004NativeStateStore stores,
        string database, ProjectionTable[] tables, bool allowMissingMemory = false)
    {
        using var connection = stores.OpenLocal(database);
        var result = new Dictionary<string, object?[]>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            using var schema = Phase0Task004NativeStateStore.Command(connection, $"PRAGMA table_info({Quote(table.Name)})");
            using (var fields = schema.ExecuteReader())
            {
                foreach (var column in table.Columns)
                {
                    Assert.True(fields.Read());
                    Assert.Equal(column.Name, fields.GetString(1));
                    Assert.Equal(column.SqliteType, fields.GetString(2));
                    Assert.Equal(column.Nullable ? 0 : 1, fields.GetInt32(3));
                    Assert.Equal(Array.IndexOf(table.Keys, column.Name) + 1, fields.GetInt32(5));
                }

                Assert.False(fields.Read());
            }

            using var command = Phase0Task004NativeStateStore.Command(connection, $"SELECT {Columns(table)} FROM {Quote(table.Name)}");
            using var reader = command.ExecuteReader();
            if (allowMissingMemory && table.Name == "Memories" && !reader.HasRows)
            {
                continue;
            }

            Assert.True(reader.Read());
            result.Add(table.Name, Normalize(table, Enumerable.Range(0, reader.FieldCount)
                .Select(index => reader.IsDBNull(index) ? null : reader.GetValue(index)).ToArray()));
            Assert.False(reader.Read());
        }

        return result;
    }

    /// <summary>Independently identifies in-scope relationships that would otherwise be lost during export.</summary>
    private void AssertLinks(DbConnection connection, ProjectionPlan plan)
    {
        foreach (var link in plan.Links)
        {
            var equality = link.LeftFields.Zip(link.RightFields, (left, right) =>
                $"d.{Quote(link.Left.Columns.Single(column => column.LogicalName == left).Name)}=p.{Quote(link.Right.Columns.Single(column => column.LogicalName == right).Name)}");
            var sql = $"SELECT COUNT(*) FROM {Quote(link.Left.Name)} d JOIN {Quote(link.Right.Name)} p ON {string.Join(" AND ", equality)}";
            using var command = Phase0Task004NativeStateStore.Command(connection, sql);
            Assert.Equal(1, Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture));
            output.WriteLine("relationship observed: {0}", sql);
        }
    }

    /// <summary>Creates a physical native table using only the selected fields and their pinned primary key.</summary>
    private void CreateDoltTable(MySqlConnection connection, ProjectionTable table)
    {
        var definitions = table.Columns.Select(column => ColumnDefinition(column.Name, column.DoltType, column.Nullable));
        _sql.Read(connection, $"CREATE TABLE {Quote(table.Name)} ({string.Join(", ", definitions)}{Key(table)}) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin");
    }

    /// <summary>Creates a physical SQLite export table with the original provider's declared column types.</summary>
    private static void CreateSqliteTable(SqliteConnection connection, ProjectionTable table)
    {
        var definitions = table.Columns.Select(column => ColumnDefinition(column.Name, column.SqliteType, column.Nullable));
        Phase0Task004NativeStateStore.Execute(connection, $"CREATE TABLE {Quote(table.Name)} ({string.Join(", ", definitions)}{Key(table)})");
    }

    /// <summary>Inserts the selected exact columns into an actual native database.</summary>
    private static void Insert(DbConnection connection, ProjectionTable table, object?[] values)
    {
        var parameters = string.Join(",", Enumerable.Range(0, table.Columns.Length).Select(index => "@p" + index));
        Phase0Task004NativeStateStore.Execute(connection, $"INSERT INTO {Quote(table.Name)} ({Columns(table)}) VALUES ({parameters})", values);
    }

    /// <summary>Returns a deterministic fixture value preserving string, integer, Boolean, double and time precision.</summary>
    private static object Specimen(ProjectionColumn column) => Kind(column) switch
    {
        "System.Boolean" or "System.Int32" or "System.Int64" => 1L,
        "System.Double" => 0.987654321098765D,
        "System.DateTimeOffset" => "2026-01-02T03:04:05.1234567+00:00",
        "System.String" => "Atlas-π",
        _ => throw new InvalidOperationException("Unexpected classified property type: " + column.ClrType)
    };

    /// <summary>Canonicalizes provider-native numeric representations without losing source field meaning.</summary>
    private static object?[] Normalize(ProjectionTable table, object?[] row)
    {
        Assert.Equal(table.Columns.Length, row.Length);
        return row.Select<object?, object?>((value, index) => value is null ? null : Kind(table.Columns[index]) switch
        {
            "System.Boolean" or "System.Int32" or "System.Int64" => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            "System.Double" => Convert.ToDouble(value, CultureInfo.InvariantCulture),
            "System.DateTimeOffset" or "System.String" => Assert.IsType<string>(value),
            _ => throw new InvalidOperationException("Unexpected classified property")
        }).ToArray();
    }

    /// <summary>Reads the fixed CLR type identity after removing the catalog's nullable metadata wrapper.</summary>
    private static string Kind(ProjectionColumn column) =>
        column.ClrType.StartsWith("System.Nullable", StringComparison.Ordinal)
            ? column.ClrType.Split(["[[", ","], StringSplitOptions.None)[1]
            : column.ClrType;

    /// <summary>Uses ordered table, column and canonical typed value bytes to verify exact projection equality.</summary>
    private static string Projection(ProjectionTable[] tables, Dictionary<string, object?[]> rows)
    {
        var text = JsonSerializer.Serialize(tables.Where(table => rows.ContainsKey(table.Name)).Select(table =>
            new { table.Name, Fields = table.Columns.Select((column, index) => new { column.Name, column.ClrType, Value = rows[table.Name][index] }) }));
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Reads one named field from the reopened fixture by its physical identity.</summary>
    private static object? Field(ProjectionPlan plan, Dictionary<string, object?[]> rows, string table, string column) =>
        rows[table][Array.FindIndex(plan.Tables.Single(item => item.Name == table).Columns, item => item.Name == column)];

    /// <summary>Returns the preserved export file path, bytes and branch roots for this fixture run.</summary>
    private static object Evidence(Phase0Task004NativeStateStore stores, string name, BranchCapture capture)
    {
        using var read = stores.OpenLocal(name);
        var path = read.DataSource;
        read.Close();
        return new { Path = path, Sha256 = FileHash(path), capture };
    }

    /// <summary>Opens a branch-specific nonpooled native connection and logs its actual checkout.</summary>
    private MySqlConnection OpenBranch(Phase0Task004NativeStateStore stores, string branch)
    {
        var connection = stores.OpenDolt(ProjectDatabase);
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

    /// <summary>Reads the embedded exact classification or provider model artifact.</summary>
    private static JsonObject ReadEmbedded(string name)
    {
        using var stream = typeof(Phase0Task006NativeClassifiedProjectionTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        return JsonNode.Parse(stream)!.AsObject();
    }

    /// <summary>Reads objects from the pinned provider model or classification list.</summary>
    private static IEnumerable<JsonObject> Objects(JsonObject source, string key) => Phase0Task002SchemaFixture.Objects(source, key);

    /// <summary>Reads an exact string property from the compiled manifest.</summary>
    private static string Value(JsonObject source, string key) => Phase0Task002SchemaFixture.Value(source, key);

    /// <summary>Quotes an exact identifier from the source catalog.</summary>
    private static string Quote(string name) => Phase0Task002SchemaFixture.Quote(name);

    /// <summary>Renders the exact selected column names.</summary>
    private static string Columns(ProjectionTable table) => string.Join(",", table.Columns.Select(column => Quote(column.Name)));

    /// <summary>Renders the original primary-key shape in the database fixture.</summary>
    private static string Key(ProjectionTable table) => table.Keys.Length == 0 ? "" : ", PRIMARY KEY " + Phase0Task002SchemaFixture.Vector(table.Keys);

    /// <summary>Renders one selected physical column and its nullability.</summary>
    private static string ColumnDefinition(string name, string storeType, bool nullable) => $"{Quote(name)} {storeType} {(nullable ? "NULL" : "NOT NULL")}";

    /// <summary>Hashes the exact retained database file without rewriting it.</summary>
    private static string FileHash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    /// <summary>Joins one classified field to its independently pinned physical definitions.</summary>
    private sealed record ProjectionColumn(string LogicalName, string Name, string SqliteType, string DoltType, string ClrType, bool Nullable);

    /// <summary>Captures the complete selected fields and stable primary key for one table.</summary>
    private sealed record ProjectionTable(string Entity, string Name, ProjectionColumn[] Columns, string[] Keys);

    /// <summary>Captures one active relationship whose complete key is in the projection.</summary>
    private sealed record ProjectionLink(ProjectionTable Left, ProjectionTable Right, string[] LeftFields, string[] RightFields);

    /// <summary>Captures the exact catalog-derived table and relationship inventory.</summary>
    private sealed record ProjectionPlan(ProjectionTable[] Tables, ProjectionLink[] Links);

    /// <summary>Captures immutable and working snapshots independently from the export operation.</summary>
    private sealed record BranchCapture(string Head, string Parents, string CommittedRoot, string WorkingRoot, string CommittedProjection, string Projection);
}