using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Projects stable typed observations from fresh online SQL or an explicitly leased offline stock session.</summary>
/// <remarks>
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// Shares the same native assertions through the platform owner.
/// 2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. All projections come from native reads.</remarks>
internal sealed class Phase0Task006RetentionReadback
{
    private readonly IPhase0Task006RetentionStore owner;
    private readonly Phase0Task006ReviewTransport runner;
    private readonly bool online;
    private readonly List<object> frames;

    /// <summary>Creates one readback bound to an exact owned store and lifecycle state.</summary>
    /// <param name="owner">Original store identity.</param><param name="runner">Pinned stock process adapter.</param>
    /// <param name="online">Whether this epoch is serving SQL.</param><param name="frames">Durable trace buffer.</param>
    internal Phase0Task006RetentionReadback(IPhase0Task006RetentionStore owner,
        Phase0Task006ReviewTransport runner, bool online, List<object> frames)
    {
        this.owner = owner;
        this.runner = runner;
        this.online = online;
        this.frames = frames;
    }

    /// <summary>Reads exact normal refs and their physical Dolt hashes independently of the review display.</summary>
    internal Dictionary<string, string> ReadRefs() => Query("main", "SELECT name,hash FROM dolt_branches ORDER BY name")
        .ToDictionary(row => "refs/heads/" + row[0]!, row => row[1]!, StringComparer.Ordinal);

    /// <summary>Reads the full per-object row/schema projection and actual native merge evidence.</summary>
    /// <param name="branch">Exact selected branch for the object.</param><param name="kind">Four-case oracle shape.</param>
    /// <returns>Repository observation retaining the actual physical commit hash.</returns>
    internal Phase0RetainedObject ReadObject(string branch, string kind)
    {
        var roots = Assert.Single(Query(branch, "SELECT HASHOF('HEAD') AS head,DOLT_HASHOF_DB('HEAD') AS root,"
            + "DOLT_HASHOF_DB('STAGED') AS staged,DOLT_HASHOF_DB('WORKING') AS working"));
        Assert.Equal(roots[1], roots[2]);
        Assert.Equal(roots[1], roots[3]);
        var columns = Query(branch, "SHOW COLUMNS FROM todos");
        var rows = Query(branch, "SELECT * FROM todos ORDER BY id");
        var conflicts = Query(branch, "SELECT * FROM dolt_conflicts");
        var schemas = ReadSchema(branch);
        var violations = Query(branch, "SELECT * FROM dolt_constraint_violations");
        var artifacts = new List<Phase0RetainedArtifact>();
        if (conflicts.Length > 0 && kind is "cell" or "delete")
        {
            var field = kind == "cell" ? "priority" : "title";
            foreach (var row in Query(branch,
                $"SELECT base_id,our_id,their_id,base_{field},our_{field},their_{field} FROM dolt_conflicts_todos ORDER BY base_id"))
            {
                artifacts.Add(new("Todo", row[0] + "." + field, kind == "cell" ? "cell" : "delete_update",
                    row[3], row[4], row[5], row[0] is null, row[1] is null, row[2] is null, null));
            }
        }

        if (schemas.Length > 0)
        {
            Assert.Equal("schema", kind);
            foreach (var row in schemas)
                artifacts.Add(ProjectSchema(row));
        }

        if (violations.Length > 0)
        {
            Assert.Equal("constraint", kind);
            var observed = Query(branch, "SELECT violation_type,id,code,violation_info FROM dolt_constraint_violations_todos ORDER BY id");
            Assert.NotEmpty(observed);
            Assert.All(observed, row =>
            {
                Assert.Equal("unique index", row[0]);
                Assert.Contains(row[1], new[] { "T2", "T3" });
                Assert.Equal("D", row[2]);
                Assert.Contains("UX_Code", row[3]!, StringComparison.OrdinalIgnoreCase);
            });
            var stored = rows.ToDictionary(row => row[0]!, row => row[1]!, StringComparer.Ordinal);
            artifacts.Add(new("Todo", "UX_Code:" + observed[0][2], "unique", null,
                "T2:" + stored["T2"], "T3:" + stored["T3"], false, false, false, "unique index UX_Code duplicated " + observed[0][2]));
        }

        var name = kind == "constraint" ? "code" : "title";
        var type = Assert.Single(columns, row => row[0] == name)[1]!.ToUpperInvariant();
        if (kind == "constraint")
        {
            var index = Assert.Single(Query(branch, "SHOW INDEX FROM todos"),
                row => string.Equals(row[2], "UX_Code", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("0", index[1]);
            Assert.Equal("code", index[4]);
            type += ":UNIQUE";
        }
        return new(roots[0]!, name + ":" + type, string.Join(';', rows.Select(row => string.Join(':', row))), artifacts.ToArray());
    }

    /// <summary>Reads exact schema alternatives and the native diagnostic in fixture column order.</summary>
    /// <param name="branch">Current private candidate or reconstruction branch.</param>
    internal string?[][] ReadSchema(string branch) =>
        Query(branch, "SELECT base_schema,our_schema,their_schema,description FROM dolt_schema_conflicts");

    /// <summary>Converts independently recovered exact schema strings to the canonical review artifact.</summary>
    /// <param name="row">Actual native raw three alternatives and diagnostic.</param>
    internal static Phase0RetainedArtifact ProjectSchema(string?[] row) => new("Todo", "title.type", "schema",
        TitleType(row[0]), TitleType(row[1]), TitleType(row[2]), false, false, false, null);

    /// <summary>Reads the actual query from the current verified server or under a complete offline store lease.</summary>
    /// <param name="branch">Exact selected database branch.</param><param name="sql">Fixed fixture query.</param>
    internal string?[][] Query(string branch, string sql)
    {
        string?[][] rows;
        if (online)
        {
            using var connection = owner.ReadSql(branch);
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var values = new List<string?[]>();
            while (reader.Read())
            {
                values.Add(Enumerable.Range(0, reader.FieldCount)
                    .Select(index => reader.IsDBNull(index) ? null : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture))
                    .ToArray());
            }
            rows = values.ToArray();
        }
        else
        {
            using var lease = owner.LeaseOffline();
            var database = Path.GetFileName(owner.Repository);
            // Stock JSON alphabetizes property names. CSV preserves native SQL projection order.
            var body = runner.LocalAsync(owner.Repository, "sql", "-r", "csv", "-q", $"USE `{database}/{branch}`; {sql}")
                .GetAwaiter().GetResult();
            using var csv = new TextFieldParser(new StringReader(body)) { TrimWhiteSpace = false };
            csv.SetDelimiters(",");
            var columns = csv.ReadFields();
            Assert.NotNull(columns);
            var values = new List<string?[]>();
            while (!csv.EndOfData)
            {
                var row = Assert.IsType<string[]>(csv.ReadFields());
                Assert.Equal(columns.Length, row.Length);
                values.Add(row.Select(value => value.Length == 0 ? null : value).ToArray());
            }
            frames.Add(new { stage = "stockCsv", owner.Repository, branch, sql, body });
            rows = values.ToArray();
        }

        frames.Add(new { owner.Repository, online, branch, sql, rows });
        return rows;
    }

    /// <summary>Extracts the real title type in a native conflict DDL alternative.</summary>
    /// <param name="ddl">Native base, local or incoming DDL text.</param>
    private static string TitleType(string? ddl)
    {
        var match = Regex.Match(Assert.IsType<string>(ddl), "[`\" ]?title[`\"]?\\s+(varchar\\([0-9]+\\)|int)(?=[\\s,])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        Assert.True(match.Success);
        return match.Groups[1].Value.ToUpperInvariant();
    }
}