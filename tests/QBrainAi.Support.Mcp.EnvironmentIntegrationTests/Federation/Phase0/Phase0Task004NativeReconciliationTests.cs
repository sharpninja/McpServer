using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using static QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0.Phase0Task004NativeStateStore;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Proves the two shared B4 reconciliation contracts against separately reopened native stores.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4, FR-MCP-182 ac-LegacyCollisionPreservesReferences and
/// ac-DifferentIdsSameTodoDetected, TR-MCP-FEDERATION-009, TEST-MCP-230. This disposable feasibility
/// fixture uses two SQLite origins and a Dolt destination. The reviewed map is supplied by the contract.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeReconciliationTests(ITestOutputHelper output)
{
    /// <summary>Applies the reviewed map and reads the full destination graph, aliases and history after reopen.</summary>
    [Fact]
    public void ReviewedCollisionPreservesReferences()
    {
        var stores = OpenStores();
        using var probe = new Phase0Task004NativeReconciliationProbe(stores);
        Phase0IdentityReconciliationContract.AssertReviewedCollision(probe);
        output.WriteLine("Reopened native Dolt: 6 rows, 6 scoped aliases, 5 references and 6 byte-preserved historical records.");
        output.WriteLine("Retained two SQLite origins at " + stores.ControlRoot);
    }

    /// <summary>Observes the normalized candidate again after reopen and checks for any Dolt write.</summary>
    [Fact]
    public void DuplicatePlanningPreservesBothOriginals()
    {
        var stores = OpenStores();
        using var probe = new Phase0Task004NativeReconciliationProbe(stores);
        Phase0IdentityReconciliationContract.AssertDuplicatePlanning(probe);
        probe.AssertReopenedPlan();
        output.WriteLine("Reopened native Dolt: both authored rows, one independently recomputed candidate and zero planning writes.");
        output.WriteLine("Retained two SQLite origins at " + stores.ControlRoot);
    }

    /// <summary>Requires the Nuke ownership record before opening a native database.</summary>
    /// <returns>Verified run-owned native store factory.</returns>
    private static Phase0Task004NativeStateStore OpenStores()
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt fixture first.");
        return new Phase0Task004NativeStateStore(ownership);
    }
}

/// <summary>Transfers native source observations and plans duplicate candidates over persisted Dolt rows.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4, FR-MCP-182 ac-LegacyCollisionPreservesReferences and
/// ac-DifferentIdsSameTodoDetected, TR-MCP-FEDERATION-009, TEST-MCP-230. The table schema, review map
/// application and duplicate calculation belong to the Phase 0 fixture.</remarks>
internal sealed class Phase0Task004NativeReconciliationProbe(Phase0Task004NativeStateStore stores)
    : IPhase0IdentityReconciliationProbe, IDisposable
{
    private const string DestinationName = "reconciliation";
    private const string Project = "Atlas";
    private static readonly string[] Origins = ["LA", "LG"];
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private DbConnection? _destination;
    private IReadOnlyList<Phase0DuplicateEvidence>? _firstPlan;
    private string? _duplicateBaselineHead;

    /// <summary>Gets the current nonpooled Dolt observation connection.</summary>
    private DbConnection Destination => _destination ?? throw new InvalidOperationException("Prepare the native fixture first.");

    /// <inheritdoc />
    public void PrepareCollision()
    {
        PrepareStores();
        foreach (var origin in Origins)
        {
            using var source = OpenSource(origin);
            Execute(source, "INSERT INTO authored_row VALUES (@p0, 'Todo', 'TODO-7', @p1, '', '')", Project, origin + " distinct TODO");
            Execute(source, "INSERT INTO authored_row VALUES (@p0, 'task', '7', @p1, '', '')", Project, origin + " task");
            Execute(source, "INSERT INTO authored_row VALUES (@p0, 'list', '7', @p1, '', '')", Project, origin == "LA" ? "DependsOn" : "Description");
            foreach (var kind in new[] { "task", "list" })
            {
                Execute(source, "INSERT INTO authored_edge VALUES (@p0, @p1, @p2, '7', 'TodoId', @p3, 'Todo', 'TODO-7')",
                    Project, origin + ":" + kind, kind, origin);
            }

            var historyKinds = origin == "LA" ? new[] { "commit", "pr", "session" } : new[] { "memory", "document", "todo-reference" };
            foreach (var kind in historyKinds)
            {
                Execute(source, "INSERT INTO history VALUES (@p0, @p1)", kind, Utf8.GetBytes(kind + ": TODO-7 -> TODO-7\r\nUnicode: café 雪\n"));
            }
        }

        using var left = OpenSource("LA");
        Execute(left, "INSERT INTO authored_edge VALUES (@p0, 'cross-origin', 'list', '7', 'Value', 'LG', 'Todo', 'TODO-7')", Project);
    }

    /// <inheritdoc />
    public void ApplyReviewedMapping(IReadOnlyDictionary<Phase0ReconciliationKey, string> mapping)
    {
        var rows = ReadAuthoredRows();
        if (mapping.Count != rows.Length)
        {
            throw new InvalidOperationException("The reviewed map must cover every authored row.");
        }

        using (var transaction = Destination.BeginTransaction())
        {
            foreach (var row in rows)
            {
                var key = row.Key;
                var id = mapping[key];
                Write(transaction, "INSERT INTO target_row VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6)",
                    id, key.Project, key.Origin, key.Kind, row.Title, row.Description, row.Dependencies);
                Write(transaction, "INSERT INTO legacy_alias VALUES (@p0, @p1, @p2, @p3, @p4)",
                    Utf8.GetBytes(key.Project), Utf8.GetBytes(key.Origin), Utf8.GetBytes(key.Kind), Utf8.GetBytes(key.LegacyId), id);
            }

            foreach (var origin in Origins)
            {
                using var source = OpenSource(origin);
                var edges = Read(source, "SELECT project_id, id, child_kind, child_id, ref_field, target_origin, target_kind, target_id FROM authored_edge",
                    edge => (Id: edge.GetString(1), Child: new Phase0ReconciliationKey(edge.GetString(0), origin, edge.GetString(2), edge.GetString(3)),
                        Field: edge.GetString(4), Parent: new Phase0ReconciliationKey(edge.GetString(0), edge.GetString(5), edge.GetString(6), edge.GetString(7))));
                foreach (var edge in edges)
                {
                    Write(transaction, "INSERT INTO target_edge VALUES (@p0, @p1, @p2, @p3)",
                        edge.Id, mapping[edge.Child], edge.Field, mapping[edge.Parent]);
                }

                foreach (var (kind, bytes) in ReadHistory(source))
                {
                    Write(transaction, "INSERT INTO history VALUES (@p0, @p1)", kind, bytes);
                }
            }

            transaction.Commit();
        }

        Execute(Destination, "CALL DOLT_COMMIT('-A', '-m', 'Apply supplied Task004 fixture review')");
    }

    /// <inheritdoc />
    public Phase0ReconciliationState ReadState() => new(
        Read(Destination, "SELECT id, title FROM target_row", row => new Phase0ReconciliationRow(row.GetString(0), row.GetString(1))),
        Read(Destination, "SELECT project_id, origin_tag, entity_kind, legacy_id, target_id FROM legacy_alias",
            row => new KeyValuePair<Phase0ReconciliationKey, string>(
                new(ReadUtf8(row, 0), ReadUtf8(row, 1), ReadUtf8(row, 2), ReadUtf8(row, 3)), row.GetString(4))).ToDictionary(),
        Read(Destination, "SELECT id, child_id, ref_field, parent_id FROM target_edge",
            row => new Phase0ReconciliationEdge(row.GetString(0), row.GetString(1), row.GetString(2), row.IsDBNull(3) ? null : row.GetString(3))),
        ReadHistory(Destination).ToDictionary(item => item.Kind, item => Utf8.GetString(item.Bytes), StringComparer.Ordinal),
        SourceFingerprint());

    /// <inheritdoc />
    public void Reopen()
    {
        Destination.Dispose();
        _destination = stores.OpenDolt(DestinationName);
    }

    /// <inheritdoc />
    public Phase0ReconciliationRow? Resolve(Phase0ReconciliationKey key) =>
        Read(Destination, """
            SELECT r.id, r.title FROM legacy_alias a JOIN target_row r ON r.id = a.target_id
            WHERE a.project_id = @p0 AND a.origin_tag = @p1 AND a.entity_kind = @p2 AND a.legacy_id = @p3
            """, row => new Phase0ReconciliationRow(row.GetString(0), row.GetString(1)),
            Utf8.GetBytes(key.Project), Utf8.GetBytes(key.Origin), Utf8.GetBytes(key.Kind), Utf8.GetBytes(key.LegacyId)).SingleOrDefault();

    /// <inheritdoc />
    public (int Status, string? Code) ResolveAmbiguous()
    {
        var targets = Read(Destination, """
            SELECT target_id FROM legacy_alias WHERE project_id = @p0 AND entity_kind = @p1 AND legacy_id = @p2
            """, row => row.GetString(0), Utf8.GetBytes(Project), Utf8.GetBytes("Todo"), Utf8.GetBytes("TODO-7"));
        return targets.Count switch
        {
            0 => (404, null),
            1 => (200, null),
            _ => (409, "ambiguous_legacy_id")
        };
    }

    /// <inheritdoc />
    public void PrepareDuplicates()
    {
        PrepareStores();
        using (var left = OpenSource("LA"))
        {
            Execute(left, "INSERT INTO authored_row VALUES (@p0, 'Todo', 'TODO-7', 'Fix login', @p1, @p2)",
                Project, "  Repair authentication. café  雪 ", "DEP-B\nDEP-A\nDEP-B");
            Execute(left, "INSERT INTO history VALUES ('source', @p0)", Utf8.GetBytes("TODO-7 / TODO-91\r\n"));
        }
        using (var right = OpenSource("LG"))
        {
            Execute(right, "INSERT INTO authored_row VALUES (@p0, 'Todo', 'TODO-91', 'Fix login', @p1, @p2)",
                Project, "Repair authentication.\tcafe\u0301 雪", " DEP-A \nDEP-B");
        }

        foreach (var row in ReadAuthoredRows())
        {
            var key = row.Key;
            Execute(Destination, "INSERT INTO target_row VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6)",
                key.LegacyId, key.Project, key.Origin, key.Kind, row.Title, row.Description, row.Dependencies);
        }

        using var source = OpenSource("LA");
        foreach (var (kind, bytes) in ReadHistory(source))
        {
            Execute(Destination, "INSERT INTO history VALUES (@p0, @p1)", kind, bytes);
        }

        Execute(Destination, "CALL DOLT_COMMIT('-A', '-m', 'Prepare Task004 duplicate baseline')");
        _duplicateBaselineHead = ReadHead();
    }

    /// <inheritdoc />
    public IReadOnlyList<Phase0DuplicateEvidence> PlanDuplicates()
    {
        var rows = Read(Destination, """
            SELECT project_id, origin_tag, entity_kind, id, title, description, dependencies
            FROM target_row WHERE entity_kind = 'Todo' ORDER BY id
            """, row => (Key: new Phase0ReconciliationKey(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3)),
                Title: Normalize(row.GetString(4)), Description: Normalize(row.GetString(5)), Dependencies: NormalizeDependencies(row.GetString(6))));
        var candidates = new List<Phase0DuplicateEvidence>();
        for (var first = 0; first < rows.Count; first++)
        {
            for (var second = first + 1; second < rows.Count; second++)
            {
                var left = rows[first];
                var right = rows[second];
                if (left.Key.Project != right.Key.Project || left.Key.Origin == right.Key.Origin)
                {
                    continue;
                }

                var matchingFeatures = new[] { left.Title == right.Title, left.Description == right.Description,
                    left.Dependencies.SequenceEqual(right.Dependencies, StringComparer.Ordinal) };
                if (matchingFeatures.All(match => match))
                {
                    candidates.Add(new(left.Key, right.Key, matchingFeatures.Count(match => match) / (double)matchingFeatures.Length,
                        left.Title, left.Description, left.Dependencies));
                }
            }
        }

        _firstPlan ??= candidates;
        return candidates;
    }

    /// <summary>Checks duplicate planner repeatability on the reopened store and its unchanged working set.</summary>
    internal void AssertReopenedPlan()
    {
        var initial = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<Phase0DuplicateEvidence>>(_firstPlan));
        var reopened = Assert.Single(PlanDuplicates());
        Assert.Equal(initial with { Dependencies = null }, reopened with { Dependencies = null });
        Assert.Equal<string>(initial.Dependencies!, reopened.Dependencies!);
        Assert.Equal(_duplicateBaselineHead, ReadHead());
        using var status = Command(Destination, "SELECT COUNT(*) FROM dolt_status");
        Assert.Equal(0L, Convert.ToInt64(status.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    /// <inheritdoc />
    public void Dispose() => _destination?.Dispose();

    /// <summary>Creates the two authored SQLite stores and the independently writable native Dolt schema.</summary>
    private void PrepareStores()
    {
        stores.CreateDoltDatabase(DestinationName);
        _destination = stores.OpenDolt(DestinationName);
        Execute(Destination, """
            CREATE TABLE target_row (id VARCHAR(128) PRIMARY KEY, project_id VARCHAR(64) NOT NULL, origin_tag VARCHAR(2) NOT NULL,
                entity_kind VARCHAR(16) NOT NULL, title VARCHAR(256) NOT NULL, description TEXT NOT NULL, dependencies TEXT NOT NULL)
            """);
        Execute(Destination, """
            CREATE TABLE legacy_alias (project_id VARBINARY(64) NOT NULL, origin_tag VARBINARY(2) NOT NULL,
                entity_kind VARBINARY(16) NOT NULL, legacy_id VARBINARY(64) NOT NULL, target_id VARCHAR(128) NOT NULL,
                PRIMARY KEY (project_id, origin_tag, entity_kind, legacy_id), FOREIGN KEY (target_id) REFERENCES target_row(id))
            """);
        Execute(Destination, """
            CREATE TABLE target_edge (id VARCHAR(64) PRIMARY KEY, child_id VARCHAR(128) NOT NULL,
                ref_field VARCHAR(16) NOT NULL, parent_id VARCHAR(128),
                FOREIGN KEY (child_id) REFERENCES target_row(id), FOREIGN KEY (parent_id) REFERENCES target_row(id))
            """);
        Execute(Destination, "CREATE TABLE history (id VARCHAR(64) PRIMARY KEY, payload BLOB NOT NULL)");
        Execute(Destination, "CALL DOLT_COMMIT('-A', '-m', 'Prepare Task004 reconciliation schema')");
        foreach (var origin in Origins)
        {
            using var source = OpenSource(origin, create: true);
            Execute(source, """
                CREATE TABLE authored_row (project_id TEXT NOT NULL, entity_kind TEXT NOT NULL, legacy_id TEXT NOT NULL,
                    title TEXT NOT NULL, description TEXT NOT NULL, dependencies TEXT NOT NULL, PRIMARY KEY (project_id, entity_kind, legacy_id))
                """);
            Execute(source, """
                CREATE TABLE authored_edge (project_id TEXT NOT NULL, id TEXT PRIMARY KEY, child_kind TEXT NOT NULL, child_id TEXT NOT NULL,
                    ref_field TEXT NOT NULL, target_origin TEXT NOT NULL, target_kind TEXT NOT NULL, target_id TEXT NOT NULL)
                """);
            Execute(source, "CREATE TABLE history (id TEXT PRIMARY KEY, payload BLOB NOT NULL)");
        }
    }

    /// <summary>Opens an origin's SQLite file using the factory's lowercase suffix convention.</summary>
    /// <param name="origin">Original uppercase node tag, preserved in authored identities.</param>
    /// <param name="create">Whether initial fixture provisioning may create the file.</param>
    /// <returns>A fresh SQLite connection owned by the caller.</returns>
    private DbConnection OpenSource(string origin, bool create = false) => stores.OpenLocal(origin.ToLowerInvariant(), create);

    /// <summary>Reads raw authored rows from both fresh SQLite connections.</summary>
    /// <returns>The persisted scoped identities and original fields.</returns>
    private (Phase0ReconciliationKey Key, string Title, string Description, string Dependencies)[] ReadAuthoredRows() =>
        Origins.SelectMany(origin =>
        {
            using var source = OpenSource(origin);
            return Read(source, "SELECT project_id, entity_kind, legacy_id, title, description, dependencies FROM authored_row",
                row => (new Phase0ReconciliationKey(row.GetString(0), origin, row.GetString(1), row.GetString(2)),
                    row.GetString(3), row.GetString(4), row.GetString(5)));
        }).ToArray();

    /// <summary>Fingerprints original database bytes after an independent reopen of each source.</summary>
    /// <returns>Ordered SHA-256 digests identifying both unchanged SQLite files.</returns>
    private string SourceFingerprint() => string.Join(":", Origins.Select(origin =>
    {
        using var source = OpenSource(origin);
        using var stream = File.Open(source.DataSource, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(stream));
    }));

    /// <summary>Reads the current native Dolt commit hash.</summary>
    /// <returns>The actual committed HEAD.</returns>
    private string ReadHead()
    {
        using var head = Command(Destination, "SELECT HASHOF('HEAD')");
        return Assert.IsType<string>(head.ExecuteScalar());
    }

    /// <summary>Reads original history as bytes from the supplied native connection.</summary>
    /// <param name="connection">SQLite origin or Dolt destination.</param>
    /// <returns>Historical IDs and raw BLOBs.</returns>
    private static List<(string Kind, byte[] Bytes)> ReadHistory(DbConnection connection) =>
        Read(connection, "SELECT id, payload FROM history", row => (row.GetString(0), row.GetFieldValue<byte[]>(1)));

    /// <summary>Reads an ordinal identity value from a native VARBINARY column.</summary>
    /// <param name="row">Current Dolt query row.</param>
    /// <param name="index">Binary column ordinal.</param>
    /// <returns>The exact original UTF-8 identity.</returns>
    private static string ReadUtf8(DbDataReader row, int index) => Utf8.GetString(row.GetFieldValue<byte[]>(index));

    /// <summary>Canonicalizes Unicode and whitespace for duplicate evidence.</summary>
    /// <param name="value">Persisted text.</param>
    /// <returns>Normalized comparison text.</returns>
    private static string Normalize(string value) =>
        string.Join(" ", value.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Normalizes, deduplicates and orders dependency IDs as a set.</summary>
    /// <param name="value">Authored newline-separated dependency IDs.</param>
    /// <returns>Ordinal sorted normalized IDs.</returns>
    private static string[] NormalizeDependencies(string value) =>
        value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Normalize).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Executes a parameterized write inside the supplied target transaction.</summary>
    /// <param name="transaction">Owned transaction.</param>
    /// <param name="sql">Fixed fixture SQL.</param>
    /// <param name="values">Command values in positional order.</param>
    private void Write(DbTransaction transaction, string sql, params object?[] values)
    {
        using var command = Command(Destination, sql, values);
        command.Transaction = transaction;
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    /// <summary>Materializes native rows and disposes the reader before returning.</summary>
    /// <typeparam name="T">Projected row type.</typeparam>
    /// <param name="connection">Open SQLite or Dolt connection.</param>
    /// <param name="sql">Fixed fixture query.</param>
    /// <param name="project">Maps one native observation.</param>
    /// <param name="values">Optional command values.</param>
    /// <returns>All observed rows.</returns>
    private static List<T> Read<T>(DbConnection connection, string sql, Func<DbDataReader, T> project, params object?[] values)
    {
        using var command = Command(connection, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(project(reader));
        }
        return rows;
    }
}