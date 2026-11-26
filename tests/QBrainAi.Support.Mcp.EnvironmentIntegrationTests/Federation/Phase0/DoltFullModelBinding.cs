using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Links the full-model and scalar compatibility assertions to the isolated native stores.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public sealed partial class DoltProviderCompatibilityTests
{
    /// <summary>Checks the real candidate EF model and separately inspected persisted Dolt schema before and after reopen.</summary>
    [Fact]
    public void CreatesAndReopensTheFullStandaloneModel()
    {
        var desired = Phase0Task002SchemaFixture.Load();
        using var probe = new Phase0Task002FullModelProbe(desired, NativeOutput);
        Phase0DoltFullModelContract.AssertModels(probe, desired);
    }

    /// <summary>Checks all 15 mapping specimens after closing the original SQL connection.</summary>
    [Fact]
    public void ReopensAllPinnedScalarMappings()
    {
        using var probe = new Phase0Task002FullModelProbe(Phase0Task002SchemaFixture.Load(), NativeOutput);
        Phase0DoltFullModelContract.AssertScalars(probe);
    }
}

/// <summary>Loads the independent schema experiment specified by the approved Phase 0 design.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal static class Phase0Task002SchemaFixture
{
    /// <summary>Loads the new candidate expectations over the immutable original schema.</summary>
    internal static JsonObject Load() => Phase0Task002SchemaDecision.Apply(LoadOriginal());

    /// <summary>Loads the embedded historical desired schema before the indexed-identity decision.</summary>
    internal static JsonObject LoadOriginal()
    {
        using var input = typeof(Phase0Task002SchemaFixture).Assembly.GetManifestResourceStream(
            "Phase0Task002.DesiredDoltStandaloneSchema.json") ?? throw new InvalidOperationException("Missing Task002 schema pin.");
        return JsonNode.Parse(input)!.AsObject();
    }

    /// <summary>Enumerates the object entries in a required contract inventory.</summary>
    internal static IEnumerable<JsonObject> Objects(JsonObject value, string name)
        => value[name]!.AsArray().Select(node => node!.AsObject());

    /// <summary>Reads a required scalar string from a contract inventory item.</summary>
    internal static string Value(JsonObject value, string name) => value[name]!.GetValue<string>();

    /// <summary>Reads a required ordered column vector from a contract inventory item.</summary>
    internal static IEnumerable<string> Columns(JsonObject value, string name)
        => value[name]!.AsArray().Select(column => column!.GetValue<string>());

    /// <summary>Escapes SQL identifiers from the pinned model, preserving their exact names.</summary>
    internal static string Quote(string name) => "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`";

    /// <summary>Renders a full, ordered SQL column vector without trimming any column or adding any prefix.</summary>
    internal static string Vector(IEnumerable<string> columns) => "(" + string.Join(", ", columns.Select(Quote)) + ")";

    /// <summary>Canonicalizes the approved immediate referential actions for exact comparison.</summary>
    internal static string ReferentialAction(string value) => value.ToUpperInvariant() switch
    {
        "RESTRICT" or "NO ACTION" => "Restrict",
        "SET NULL" or "SETNULL" => "SetNull",
        "CASCADE" => "Cascade",
        "SET DEFAULT" or "SETDEFAULT" => "SetDefault",
        _ => value
    };
}

/// <summary>Creates the exact candidate DDL and independently introspects each persisted SQL object.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// The expected schema is a construction input. Observations use only real model metadata and physical SQL reads.</remarks>
internal sealed partial class Phase0Task002FullModelProbe(JsonObject desired, ITestOutputHelper output) : IPhase0DoltFullModelProbe, IDisposable
{
    private readonly Phase0Task002NativeStore store = new();
    private JsonObject SchemaSpecification { get; } = desired;
    private string? modelDatabase;

    /// <inheritdoc/>
    public Phase0DoltModelObservation ReadModels(string stage)
    {
        if (stage == "Created")
        {
            modelDatabase = store.Create();
            using var create = store.Native.OpenDolt(modelDatabase);
            var tables = Phase0Task002SchemaFixture.Objects(SchemaSpecification["physicalSchema"]!.AsObject(), "entities").ToArray();
            foreach (var table in tables)
                ApplyTable(create, table);
            foreach (var table in tables)
                ApplyForeignKeys(create, table);
        }
        else
        {
            Assert.Equal("Reopened", stage);
        }

        var database = modelDatabase ?? throw new InvalidOperationException("Full-model creation must precede reopen.");
        using var connection = store.Native.OpenDolt(database);
        using var context = OpenCandidateContext(database);
        var model = context.GetService<IDesignTimeModel>().Model;
        var entities = model.GetEntityTypes().ToArray();
        var known = entities.ToDictionary(entity => entity.GetTableName()!, entity => entity.ClrType.Name, StringComparer.Ordinal);
        var logical = Envelope("DoltCompatibilityEfModel", entities.Select(entity => DescribeEntity(entity, includeCandidateConversions: true)));
        var physical = Envelope("DoltCompatibilityPhysicalSchema", ReadPhysical(connection, known));
        output.WriteLine($"{stage}: EF entities={entities.Length}; physical tables={physical["entities"]!.AsArray().Count}");
        output.WriteLine($"{stage} logical metadata: {logical.ToJsonString()}");
        output.WriteLine($"{stage} physical metadata: {physical.ToJsonString()}");
        return new Phase0DoltModelObservation(logical, physical);
    }

    /// <summary>Opens the existing McpDbContext on the isolated candidate with the approved test-only mappings.</summary>
    private McpDbContext OpenCandidateContext(string database) => new(new DbContextOptionsBuilder<McpDbContext>()
        .UseMySql(store.ConnectionString(database), new MySqlServerVersion(new Version(8, 0, 33)))
        .ReplaceService<IModelCustomizer, Phase0Task002ModelCustomizer>().Options);

    /// <summary>Persists observed indexed mapping facts and native migration boundaries in the test output.</summary>
    private void ReportIndexedObservations<T>(T value) => output.WriteLine(JsonSerializer.Serialize(value));

    /// <summary>Renders all candidate column types, generated columns, primary keys and distinct indexes unchanged.</summary>
    private void ApplyTable(MySqlConnection connection, JsonObject table)
    {
        var definitions = Phase0Task002SchemaFixture.Objects(table, "properties").Select(ColumnDefinition).ToList();
        definitions.Add("PRIMARY KEY " + Phase0Task002SchemaFixture.Vector(Phase0Task002SchemaFixture.Columns(table, "primaryKey")));
        foreach (var index in Phase0Task002SchemaFixture.Objects(table, "indexes"))
        {
            var unique = index["unique"]!.GetValue<bool>() ? "UNIQUE " : "";
            var name = Phase0Task002SchemaFixture.Quote(Phase0Task002SchemaFixture.Value(index, "name"));
            definitions.Add(unique + "KEY " + name + " " + Phase0Task002SchemaFixture.Vector(Phase0Task002SchemaFixture.Columns(index, "properties")));
        }

        var sql = "CREATE TABLE " + Phase0Task002SchemaFixture.Quote(Phase0Task002SchemaFixture.Value(table, "table")) +
            " (\n  " + string.Join(",\n  ", definitions) + "\n) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin";
        ExecuteDdl(connection, sql);
    }

    /// <summary>Builds one exact physical candidate column definition from the independent contract.</summary>
    private static string ColumnDefinition(JsonObject column)
    {
        var type = Phase0Task002SchemaFixture.Value(column, "columnType");
        var definition = Phase0Task002SchemaFixture.Quote(Phase0Task002SchemaFixture.Value(column, "name")) + " " + type;
        if (column["collation"]?.GetValue<string>() is { } collation)
            definition += " COLLATE " + collation;
        if (column["generatedExpression"]?.GetValue<string>() is { } expression)
            return definition + " GENERATED ALWAYS AS (" + expression + ") " + Phase0Task002SchemaFixture.Value(column, "generationStorage");

        definition += column["nullable"]!.GetValue<bool>() ? " NULL" : " NOT NULL";
        if (column["autoIncrement"]!.GetValue<bool>())
            definition += " AUTO_INCREMENT";
        if (column["defaultValue"]?.GetValue<string>() is { } literal)
            definition += " DEFAULT " + (type.StartsWith("varchar(", StringComparison.Ordinal) || type == "longtext"
                ? "'" + literal.Replace("'", "''", StringComparison.Ordinal) + "'" : literal);
        return definition;
    }

    /// <summary>Installs all original relationships after every referenced table has been created.</summary>
    private void ApplyForeignKeys(MySqlConnection connection, JsonObject table)
    {
        var name = Phase0Task002SchemaFixture.Quote(Phase0Task002SchemaFixture.Value(table, "table"));
        foreach (var relationship in Phase0Task002SchemaFixture.Objects(table, "foreignKeys"))
        {
            var principal = Phase0Task002SchemaFixture.Quote(Phase0Task002SchemaFixture.Value(relationship, "principal"));
            var dependentColumns = Phase0Task002SchemaFixture.Vector(Phase0Task002SchemaFixture.Columns(relationship, "dependentProperties"));
            var principalColumns = Phase0Task002SchemaFixture.Vector(Phase0Task002SchemaFixture.Columns(relationship, "principalProperties"));
            var delete = Phase0Task002SchemaFixture.Value(relationship, "deleteBehavior") == "SetNull" ? "SET NULL" : "RESTRICT";
            Assert.Equal("Restrict", Phase0Task002SchemaFixture.Value(relationship, "updateBehavior"));
            ExecuteDdl(connection, $"ALTER TABLE {name} ADD FOREIGN KEY {dependentColumns} REFERENCES {principal} {principalColumns} ON DELETE {delete} ON UPDATE RESTRICT");
        }
    }

    /// <summary>Preserves a rejected native candidate statement and its exact server diagnostic in the TRX.</summary>
    private void ExecuteDdl(MySqlConnection connection, string sql)
    {
        try
        {
            Phase0Task004NativeStateStore.Execute(connection, sql);
        }
        catch (MySqlException failure)
        {
            output.WriteLine($"Dolt rejected candidate DDL with code {failure.Number}: {failure.Message}\n{sql}");
            throw;
        }
    }

    /// <summary>Projects actual EF model metadata using the independent model envelope's field inventory.</summary>
    internal static JsonObject DescribeEntity(IEntityType entity, bool includeCandidateConversions)
    {
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        var properties = entity.GetProperties().Select(property =>
        {
            var conversion = property.GetValueConverter();
            var clrType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            return new
            {
                name = property.Name, clrType = property.ClrType.FullName, shadow = property.IsShadowProperty(),
                nullable = property.IsNullable, concurrencyToken = property.IsConcurrencyToken,
                valueGenerated = property.ValueGenerated.ToString(), column = property.GetColumnName(table),
                columnType = property.GetColumnType(),
                annotations = property.GetAnnotations()
                    .Where(annotation => annotation.Name is "MaxLength" or "Relational:ColumnName" or "Relational:DefaultValue"
                        or "Npgsql:ValueGenerationStrategy" or "SqlServer:ValueGenerationStrategy")
                    .Select(annotation => new { name = annotation.Name, value = Convert.ToString(annotation.Value, CultureInfo.InvariantCulture) }),
                providerClrType = (conversion?.ProviderClrType ?? clrType).FullName,
                conversion = conversion switch
                {
                    Phase0Task002DateTimeConverter => "RoundtripOInvariantPreserveTicksAndKind",
                    Phase0Task002DateTimeOffsetConverter => "RoundtripOInvariantPreserveTicksAndOffset",
                    ValueConverter<string, string> workspaceKey
                        when (string?)workspaceKey.ConvertToProvider(@"Q:\Phase0\Atlas") == "Q:/Phase0/Atlas"
                            && (string?)workspaceKey.ConvertFromProvider(@"Q:\Phase0\Atlas") == @"Q:\Phase0\Atlas"
                        => Phase0WorkspaceKeyConversionContract.ConversionName,
                    null => "Identity",
                    _ => conversion.GetType().FullName
                }
            };
        });
        var observed = JsonSerializer.SerializeToNode(new
        {
            name = entity.ClrType.Name, clrFullName = entity.ClrType.FullName, table = entity.GetTableName(), schema = entity.GetSchema(),
            properties, primaryKey = entity.FindPrimaryKey()?.Properties.Select(property => property.Name),
            indexes = entity.GetIndexes().Select(index => new
            {
                properties = index.Properties.Select(property => property.Name), unique = index.IsUnique,
                filter = index.GetFilter(), name = index.GetDatabaseName(table)
            }),
            foreignKeys = entity.GetForeignKeys().Select(key => new
            {
                principal = key.PrincipalEntityType.ClrType.Name, required = key.IsRequired, unique = key.IsUnique,
                deleteBehavior = key.DeleteBehavior.ToString(), principalProperties = key.PrincipalKey.Properties.Select(property => property.Name),
                dependentProperties = key.Properties.Select(property => property.Name)
            })
        })!.AsObject();
        if (!includeCandidateConversions)
        {
            foreach (var property in observed["properties"]!.AsArray())
            {
                property!.AsObject().Remove("providerClrType");
                property.AsObject().Remove("conversion");
            }
        }
        return observed;
    }

    /// <summary>Builds an observation envelope whose entity entries come exclusively from native reads.</summary>
    private static JsonObject Envelope(string kind, IEnumerable<JsonObject> entities) => new()
    {
        ["modelKind"] = kind, ["contextType"] = typeof(McpDbContext).FullName, ["provider"] = "dolt",
        ["entities"] = new JsonArray(entities.Cast<JsonNode>().ToArray())
    };

    /// <summary>Reads all actual schema tables using metadata instead of construction input.</summary>
    private IEnumerable<JsonObject> ReadPhysical(MySqlConnection connection, IReadOnlyDictionary<string, string> entityNames)
    {
        var tables = Read(connection, """
            SELECT table_name FROM information_schema.tables
            WHERE table_schema = DATABASE() AND table_type = 'BASE TABLE'
            ORDER BY table_name
            """, reader => reader.GetString(0));
        foreach (var table in tables.Where(table => table != "__EFMigrationsHistory"))
        {
            var definition = Read(connection, "SHOW CREATE TABLE " + Phase0Task002SchemaFixture.Quote(table), reader => reader.GetString(1)).Single();
            var columns = Read(connection, """
                SELECT column_name, column_type, is_nullable, collation_name, column_default, extra, generation_expression
                FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = @p0
                ORDER BY ordinal_position
                """, reader =>
            {
                var type = reader.GetString(1).ToLowerInvariant();
                var extra = reader.GetString(5);
                var generated = OptionalString(reader, 6);
                return new
                {
                    name = reader.GetString(0), columnType = Regex.Replace(type, "^(?:(tinyint)\\((?!1\\))|(int|bigint)\\()\\d+\\)$", "$1$2"),
                    nullable = reader.GetString(2) == "YES", collation = OptionalString(reader, 3),
                    defaultValue = OptionalString(reader, 4)?.Trim('\''),
                    autoIncrement = extra.Contains("auto_increment", StringComparison.OrdinalIgnoreCase),
                    generatedExpression = generated is null or "" ? null : NormalizeGenerated(generated),
                    generationStorage = extra.Contains("STORED", StringComparison.OrdinalIgnoreCase) ? "STORED"
                        : extra.Contains("VIRTUAL", StringComparison.OrdinalIgnoreCase) ? "VIRTUAL" : null
                };
            }, table);
            var indexes = Read(connection, """
                SELECT index_name, column_name, non_unique, sub_part FROM information_schema.statistics
                WHERE table_schema = DATABASE() AND table_name = @p0 ORDER BY index_name, seq_in_index
                """, reader => (Name: reader.GetString(0), Column: reader.GetString(1), Unique: reader.GetInt32(2) == 0,
                    Prefix: reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3)), table);
            var relationships = Read(connection, """
                SELECT k.constraint_name, k.referenced_table_name, k.column_name, k.referenced_column_name, r.delete_rule, r.update_rule
                FROM information_schema.key_column_usage k
                JOIN information_schema.referential_constraints r ON r.constraint_schema = k.constraint_schema
                    AND r.table_name = k.table_name AND r.constraint_name = k.constraint_name
                WHERE k.table_schema = DATABASE() AND k.table_name = @p0 ORDER BY k.constraint_name, k.ordinal_position
                """, reader => (Name: reader.GetString(0), Principal: reader.GetString(1), DependentColumn: reader.GetString(2),
                    PrincipalColumn: reader.GetString(3), Delete: Phase0Task002SchemaFixture.ReferentialAction(reader.GetString(4)),
                    Update: Phase0Task002SchemaFixture.ReferentialAction(reader.GetString(5))), table);

            if (columns.Any(column => column.generatedExpression is not null))
                output.WriteLine(definition);
            yield return JsonSerializer.SerializeToNode(new
            {
                name = entityNames.GetValueOrDefault(table) ?? table, table,
                primaryKey = indexes.Where(index => index.Name == "PRIMARY").Select(index => index.Column),
                properties = columns,
                indexes = indexes.Where(index => index.Name != "PRIMARY").GroupBy(index => (index.Name, index.Unique)).Select(index => new
                {
                    name = index.Key.Name, unique = index.Key.Unique, properties = index.Select(column => column.Column),
                    prefixLengths = index.Select(column => column.Prefix)
                }),
                foreignKeys = relationships.GroupBy(key => (key.Name, key.Principal, key.Delete, key.Update)).Select(key => new
                {
                    principal = key.Key.Principal, dependentProperties = key.Select(column => column.DependentColumn),
                    principalProperties = key.Select(column => column.PrincipalColumn),
                    deleteBehavior = key.Key.Delete, updateBehavior = key.Key.Update
                })
            })!.AsObject();
        }
    }

    /// <summary>Normalizes only spacing, equivalent identifier quotations and redundant generated-expression parentheses.</summary>
    private static string NormalizeGenerated(string expression)
    {
        var text = Regex.Replace(expression.Trim().TrimStart('(').TrimEnd(')'), "\\s+", " ");
        text = Regex.Replace(text, "\\x60(Enabled|IsDeleted|Role)\\x60", "$1", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "(?<![\\w\\x60])Key(?![\\w\\x60])", "`Key`");
        text = Regex.Replace(text, "\\b(case|when|and|then|else|null|end)\\b",
            match => match.Value.ToUpperInvariant(), RegexOptions.IgnoreCase);
        return text.Replace("WHEN ((Enabled = 1) AND (IsDeleted = 0)) THEN",
            "WHEN Enabled = 1 AND IsDeleted = 0 THEN", StringComparison.Ordinal)
            .Replace("WHEN (IsDeleted = 0) THEN", "WHEN IsDeleted = 0 THEN", StringComparison.Ordinal);
    }

    /// <summary>Materializes native result rows before closing the command and disposing its data reader.</summary>
    private static List<T> Read<T>(MySqlConnection connection, string sql, Func<MySqlDataReader, T> row, params object?[] values)
    {
        using var command = (MySqlCommand)Phase0Task004NativeStateStore.Command(connection, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(row(reader));
        return rows;
    }

    /// <summary>Reads a nullable native metadata field without turning a SQL NULL into a textual value.</summary>
    private static string? OptionalString(MySqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
}

/// <summary>Adapts canonical McpDbContext mappings only inside the test-owned provider configuration.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Original product model and all three original provider configurations remain untouched.</remarks>
internal sealed class Phase0Task002ModelCustomizer(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
{
    /// <inheritdoc/>
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        modelBuilder.Model.SetMaxIdentifierLength(128);
        base.Customize(modelBuilder, context);
        modelBuilder.HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_bin");
        RenameLongIndexes(modelBuilder.Model);
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties()))
        {
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            var storeType = Type.GetTypeCode(type) switch
            {
                TypeCode.String => MapText(property),
                TypeCode.Boolean => "tinyint(1)",
                TypeCode.Int32 => "int",
                TypeCode.Int64 => "bigint",
                TypeCode.Double => "double",
                TypeCode.DateTime => "varchar(33)",
                _ when type == typeof(DateTimeOffset) => "varchar(33)",
                _ when type == typeof(byte[]) => "longblob",
                _ => throw new InvalidOperationException($"No approved candidate mapping for {property.DeclaringType.Name}.{property.Name} ({type}).")
            };
            property.SetColumnType(storeType);
            if (type == typeof(DateTime))
                property.SetValueConverter(new Phase0Task002DateTimeConverter());
            if (type == typeof(DateTimeOffset))
                property.SetValueConverter(new Phase0Task002DateTimeOffsetConverter());
        }
    }

    /// <summary>Applies the approved 64-character identifier rule to the candidate's actual long index names.</summary>
    /// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    private static void RenameLongIndexes(IMutableModel model)
    {
        foreach (var index in model.GetEntityTypes().SelectMany(entity => entity.GetDeclaredIndexes()))
        {
            var name = index.GetDatabaseName();
            if (name is null || name.Length <= 64)
                continue;

            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
            index.SetDatabaseName(name[..47] + "_" + digest[..16]);
        }
    }

    /// <summary>Applies the indexed-identity capacities using the actual EF property and its original index membership.</summary>
    private static string MapText(IMutableProperty property)
    {
        if (property.GetMaxLength() is { } limit)
            return $"varchar({limit})";
        if (property.DeclaringType is not IMutableEntityType entity ||
            !entity.GetIndexes().Any(index => index.Properties.Contains(property)))
            return "longtext";

        return (entity.GetTableName(), property.GetColumnName()) switch
        {
            (_, "WorkspaceId") => "varchar(1024)",
            ("AgentDefinitionModels", "AgentDefinitionId") => "varchar(64)",
            _ => "longtext"
        };
    }
}

/// <summary>Retains all seven fractional digits and DateTime Kind in the candidate text column.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class Phase0Task002DateTimeConverter() : ValueConverter<DateTime, string>(
    value => value.ToString("O", CultureInfo.InvariantCulture),
    value => DateTime.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

/// <summary>Retains all seven fractional digits and the original offset in the candidate text column.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class Phase0Task002DateTimeOffsetConverter() : ValueConverter<DateTimeOffset, string>(
    value => value.ToString("O", CultureInfo.InvariantCulture),
    value => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None));
