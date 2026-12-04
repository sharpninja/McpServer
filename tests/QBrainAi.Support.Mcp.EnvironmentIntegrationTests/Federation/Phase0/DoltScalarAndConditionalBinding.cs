using System.Globalization;
using System.Text.Json.Nodes;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the eleven approved conditional-uniqueness cases against the actual generated columns and native indexes.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public sealed partial class DoltProviderCompatibilityTests
{
    /// <summary>Checks complete pre/post-reopen rows and the exact native diagnostic for one conditional key scenario.</summary>
    [Theory]
    [InlineData("Product.ActiveDuplicate")]
    [InlineData("Product.DeletedDuplicate")]
    [InlineData("Product.DeletedThenActive")]
    [InlineData("Product.CaseDistinct")]
    [InlineData("Brain.EnabledDuplicate")]
    [InlineData("Brain.DisabledDuplicate")]
    [InlineData("Brain.DeletedDuplicate")]
    [InlineData("Brain.OtherWorkspace")]
    [InlineData("Triage.NonNullDuplicate")]
    [InlineData("Triage.NullDuplicate")]
    [InlineData("Triage.OtherWorkspace")]
    public void EnforcesConditionalUniqueKey(string scenario)
    {
        using var probe = new Phase0Task002FullModelProbe(Phase0Task002SchemaFixture.Load(), NativeOutput);
        Phase0DoltFullModelContract.AssertConditional(probe, scenario);
    }
}

/// <summary>Persists real CLR mapping values and conditional rows on the exact requested native column definitions.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed partial class Phase0Task002FullModelProbe
{
    private string? conditionalDatabase;
    private MySqlConnection? conditionalConnection;

    /// <inheritdoc/>
    public IReadOnlyList<Phase0DoltScalar> Roundtrip(IReadOnlyList<Phase0DoltScalar> specimens)
    {
        var database = store.Create();
        using (var write = store.Native.OpenDolt(database))
        {
            Phase0Task004NativeStateStore.Execute(write, """
                CREATE TABLE compat_scalars (
                    Id varchar(33) NOT NULL PRIMARY KEY, TextValue longtext NULL, BytesValue longblob NULL,
                    BoolValue tinyint(1) NULL, IntValue int NULL, LongValue bigint NULL, DoubleValue double NULL,
                    DateValue varchar(33) NULL, OffsetValue varchar(33) NULL
                ) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin
                """);
            foreach (var item in specimens)
            {
                var specimen = BindScalar(item);
                Phase0Task004NativeStateStore.Execute(write, $"INSERT INTO compat_scalars (Id,{specimen.Column}) VALUES (@p0,@p1)",
                    item.Id, specimen.Value);
            }
        }

        using var reopened = store.Native.OpenDolt(database);
        return specimens.Select(item =>
        {
            var (column, _) = BindScalar(item);
            return Read(reopened, $"SELECT Id, {column} FROM compat_scalars WHERE Id = @p0", reader => ObserveScalar(column, reader), item.Id).Single();
        }).ToArray();
    }

    /// <summary>Parses the test fixture specification into values sent to the correct native wire type.</summary>
    private static (string Column, object? Value) BindScalar(Phase0DoltScalar item)
    {
        var culture = CultureInfo.InvariantCulture;
        return item.Type switch
        {
            "System.String" => ("TextValue", item.Value),
            "System.Byte[]" => ("BytesValue", Convert.FromHexString(item.Value!)),
            "System.Boolean" => ("BoolValue", bool.Parse(item.Value!)),
            "System.Int32" => ("IntValue", int.Parse(item.Value!, culture)),
            "System.Int64" => ("LongValue", long.Parse(item.Value!, culture)),
            "System.Double.Bits" => ("DoubleValue", BitConverter.Int64BitsToDouble(long.Parse(item.Value!, NumberStyles.HexNumber, culture))),
            "System.DateTimeOffset" => ("OffsetValue", DateTimeOffset.ParseExact(item.Value!, "O", culture).ToString("O", culture)),
            "System.DateTime.Utc" or "System.DateTime.Unspecified" => ("DateValue",
                DateTime.ParseExact(item.Value!, "O", culture, DateTimeStyles.RoundtripKind).ToString("O", culture)),
            _ => throw new ArgumentOutOfRangeException(nameof(item), item.Type, "Unknown scalar specimen type.")
        };
    }

    /// <summary>Reads and canonicalizes the actual returned database value and CLR representation.</summary>
    private static Phase0DoltScalar ObserveScalar(string column, MySqlDataReader reader)
    {
        var id = reader.GetString(0);
        var culture = CultureInfo.InvariantCulture;
        return column switch
        {
            "TextValue" => new(id, typeof(string).FullName!, OptionalString(reader, 1)),
            "BytesValue" => new(id, typeof(byte[]).FullName!, Convert.ToHexString(reader.GetFieldValue<byte[]>(1))),
            "BoolValue" => new(id, typeof(bool).FullName!, reader.GetBoolean(1).ToString()),
            "IntValue" => new(id, typeof(int).FullName!, reader.GetInt32(1).ToString(culture)),
            "LongValue" => new(id, typeof(long).FullName!, reader.GetInt64(1).ToString(culture)),
            "DoubleValue" => new(id, "System.Double.Bits", BitConverter.DoubleToInt64Bits(reader.GetDouble(1)).ToString("X16", culture)),
            "OffsetValue" => new(id, typeof(DateTimeOffset).FullName!,
                DateTimeOffset.ParseExact(reader.GetString(1), "O", culture).ToString("O", culture)),
            "DateValue" => ObserveDate(id, reader.GetString(1)),
            _ => throw new ArgumentOutOfRangeException(nameof(column), column, "Unknown scalar column.")
        };
    }

    /// <summary>Includes the CLR DateTime Kind actually recreated from the stored bytes.</summary>
    private static Phase0DoltScalar ObserveDate(string id, string raw)
    {
        var date = DateTime.ParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return new(id, "System.DateTime." + date.Kind, date.ToString("O", CultureInfo.InvariantCulture));
    }

    /// <inheritdoc/>
    public Phase0ConditionalOutcome InsertConditional(string scenario, Phase0ConditionalRow seed, Phase0ConditionalRow attempt)
    {
        conditionalDatabase = store.Create();
        var shape = Shape(scenario);
        var table = DesiredTable(shape.Table);
        var workspaces = DesiredTable("Workspaces");
        var connection = conditionalConnection = store.Native.OpenDolt(conditionalDatabase);
        ApplyTable(connection, workspaces);
        var groups = shape.Table == "TriageReports" ? DesiredTable("TriageGroups") : null;
        if (groups is not null)
        {
            ApplyTable(connection, groups);
            ApplyForeignKeys(connection, groups);
        }

        ApplyTable(connection, table);
        ApplyForeignKeys(connection, table);
        foreach (var workspace in new[] { "Atlas", "Other" })
            InsertCandidateRow(connection, workspaces, new()
            {
                ["WorkspaceId"] = workspace, ["WorkspacePath"] = "fixture/" + workspace
            });

        if (groups is not null)
        {
            InsertCandidateRow(connection, groups, new() { ["GroupId"] = "group-1", ["WorkspaceId"] = seed.Workspace, ["GroupKey"] = "group-1" });
            InsertCandidateRow(connection, groups, new() { ["GroupId"] = "group-2", ["WorkspaceId"] = attempt.Workspace, ["GroupKey"] = "group-2" });
        }

        InsertConditionalRow(connection, table, shape, seed);
        try
        {
            InsertConditionalRow(connection, table, shape, attempt);
            return new Phase0ConditionalOutcome(true, null);
        }
        catch (MySqlException failure)
        {
            return new Phase0ConditionalOutcome(false, failure.Number);
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<Phase0ConditionalRow> ReadConditional(string scenario, bool reopen)
    {
        var shape = Shape(scenario);
        var database = conditionalDatabase ?? throw new InvalidOperationException("No conditional scenario is active.");
        if (reopen)
        {
            conditionalConnection?.Dispose();
            conditionalConnection = null;
        }
        using var reopened = reopen ? store.Native.OpenDolt(database) : null;
        var connection = reopened ?? conditionalConnection ?? throw new InvalidOperationException("No live conditional fixture connection.");
        var quote = Phase0Task002SchemaFixture.Quote;
        var enabled = shape.EnabledColumn is null ? "TRUE" : quote(shape.EnabledColumn);
        return Read(connection, $"SELECT CAST({quote(shape.Id)} AS CHAR), {quote(shape.Workspace)}, {quote(shape.Key)}, {enabled}, IsDeleted " +
            $"FROM {quote(shape.Table)} ORDER BY {quote(shape.Id)}",
            reader => new Phase0ConditionalRow(reader.GetString(0), reader.GetString(1), OptionalString(reader, 2),
                reader.GetBoolean(3), reader.GetBoolean(4)));
    }

    /// <inheritdoc/>
    public void Dispose() => conditionalConnection?.Dispose();

    /// <summary>Returns the original exact physical table definition for one candidate SQL fixture.</summary>
    private JsonObject DesiredTable(string name)
        => Phase0Task002SchemaFixture.Objects(SchemaSpecification["physicalSchema"]!.AsObject(), "entities")
            .Single(table => Phase0Task002SchemaFixture.Value(table, "table") == name);

    /// <summary>Maps only the original predicate/key values for this fixture row and leaves all other fields deterministic.</summary>
    private static void InsertConditionalRow(MySqlConnection connection, JsonObject table, ConditionalShape shape, Phase0ConditionalRow row)
    {
        var values = new Dictionary<string, object?>
        {
            [shape.Id] = shape.Table == "Products" ? long.Parse(row.Id, CultureInfo.InvariantCulture) : row.Id,
            [shape.Workspace] = row.Workspace,
            [shape.Key] = row.Key,
            ["IsDeleted"] = row.Deleted
        };
        if (shape.EnabledColumn is { } enabled)
            values.Add(enabled, row.Enabled);
        if (shape.Table == "TriageReports")
            values.Add("GroupId", "group-" + row.Id);
        InsertCandidateRow(connection, table, values);
    }

    /// <summary>Uses bound parameters and valid deterministic values for every required fixture field.</summary>
    private static void InsertCandidateRow(MySqlConnection connection, JsonObject table, Dictionary<string, object?> values)
    {
        foreach (var column in Phase0Task002SchemaFixture.Objects(table, "properties"))
        {
            var name = Phase0Task002SchemaFixture.Value(column, "name");
            if (values.ContainsKey(name) || column["generatedExpression"] is not null || column["autoIncrement"]!.GetValue<bool>())
                continue;

            values.Add(name, column["nullable"]!.GetValue<bool>() ? null : Phase0Task002SchemaFixture.Value(column, "columnType") switch
            {
                "varchar(33)" => "2026-11-17T01:02:03.1234567Z",
                "longblob" => Array.Empty<byte>(),
                "tinyint(1)" => false,
                "int" => 0,
                "bigint" => 0L,
                "double" => 0.0,
                _ => ""
            });
        }
        var nameSql = Phase0Task002SchemaFixture.Quote(Phase0Task002SchemaFixture.Value(table, "table"));
        var placeholders = string.Join(",", values.Keys.Select((_, index) => $"@p{index}"));
        Phase0Task004NativeStateStore.Execute(connection, $"INSERT INTO {nameSql} {Phase0Task002SchemaFixture.Vector(values.Keys)} VALUES ({placeholders})",
            values.Values.ToArray());
    }

    /// <summary>Gets the exact physical identifier roles for the requested conditional test family.</summary>
    private static ConditionalShape Shape(string scenario) => scenario.Split('.')[0] switch
    {
        "Product" => new("Products", "ProductId", "OwnerWorkspaceId", "Key", null),
        "Brain" => new("BrainSlotDefinitions", "SlotId", "WorkspaceId", "Role", "Enabled"),
        "Triage" => new("TriageReports", "ReportId", "WorkspaceId", "IdempotencyKey", null),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown conditional unique-key fixture.")
    };

    /// <summary>Names the table and original columns inspected for one conditional unique-key family.</summary>
    private sealed record ConditionalShape(string Table, string Id, string Workspace, string Key, string? EnabledColumn);
}
