using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the mock-proven approved indexed-identity mapping and lossless migration checks on Windows Dolt.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public sealed partial class DoltProviderCompatibilityTests
{
    /// <summary>Reads all 25 affected index occurrences and proves there is no key prefix in any full vector.</summary>
    [Fact]
    public void PreservesApprovedIndexedIdentityMappings()
    {
        var original = Phase0Task002SchemaFixture.LoadOriginal();
        using var probe = new Phase0Task002FullModelProbe(Phase0Task002SchemaFixture.Load(), NativeOutput);
        Phase0IndexedIdentityContract.AssertMappings(probe, original);
    }

    /// <summary>Attempts a real row import and verifies independently stored source and target state.</summary>
    [Theory]
    [InlineData("within")]
    [InlineData("workspace-over")]
    [InlineData("agent-over")]
    [InlineData("both-over")]
    public void MigratesIndexedIdentitiesOnlyWhenLossless(string scenario)
    {
        using var probe = new Phase0Task002FullModelProbe(Phase0Task002SchemaFixture.Load(), NativeOutput);
        Phase0IndexedIdentityContract.AssertMigration(probe, scenario);
    }
}

/// <summary>Applies the approved change to the immutable historical schema expectation without mutating that fixture.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// The distinct-column list is independently derived from the original indexed-text columns, before any adaptation.</remarks>
internal static class Phase0Task002SchemaDecision
{
    /// <summary>Overlays approved column capacities and the existing effective workspace-key converter inventory.</summary>
    internal static JsonObject Apply(JsonObject original)
    {
        var decisions = Phase0IndexedIdentityContract.ExpectedMappings(original)
            .DistinctBy(item => (item.Table, item.Column)).ToArray();
        var result = original.DeepClone().AsObject();
        foreach (var model in new[] { "logicalModel", "physicalSchema" })
        {
            var tables = Phase0Task002SchemaFixture.Objects(result[model]!.AsObject(), "entities")
                .ToDictionary(table => Phase0Task002SchemaFixture.Value(table, "table"), StringComparer.Ordinal);
            var columnKey = model == "logicalModel" ? "column" : "name";
            foreach (var decision in decisions)
            {
                var column = Phase0Task002SchemaFixture.Objects(tables[decision.Table], "properties")
                    .Single(property => Phase0Task002SchemaFixture.Value(property, columnKey) == decision.Column);
                Assert.Equal("longtext", Phase0Task002SchemaFixture.Value(column, "columnType"));
                column["columnType"] = $"varchar({decision.Capacity})";
            }
        }
        var entities = Phase0Task002SchemaFixture.Objects(result["logicalModel"]!.AsObject(), "entities")
            .ToDictionary(entity => Phase0Task002SchemaFixture.Value(entity, "name"), StringComparer.Ordinal);
        foreach (var key in Phase0WorkspaceKeyConversionContract.ExpectedProperties(original))
        {
            var property = Phase0Task002SchemaFixture.Objects(entities[key.Entity], "properties")
                .Single(item => Phase0Task002SchemaFixture.Value(item, "name") == key.Property);
            Assert.Equal("Identity", Phase0Task002SchemaFixture.Value(property, "conversion"));
            property["conversion"] = Phase0WorkspaceKeyConversionContract.ConversionName;
        }
        return result;
    }
}

/// <summary>Reads native remediated keys and validates a complete source inventory before issuing target mutations.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed partial class Phase0Task002FullModelProbe : IPhase0IndexedIdentityProbe
{
    private static readonly UTF8Encoding ExactUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private const string IndexImportTable = "compat_indexed_ids";

    /// <inheritdoc/>
    public IReadOnlyList<Phase0IndexedIdentityMapping> InspectMappings()
    {
        var original = Phase0Task002SchemaFixture.LoadOriginal();
        var affected = Phase0IndexedIdentityContract.ExpectedMappings(original).Select(item => (item.Table, item.Column)).ToHashSet();
        var database = store.Create();
        using (var create = store.Native.OpenDolt(database))
        {
            foreach (var table in affected.Select(row => row.Table).Distinct(StringComparer.Ordinal))
                ApplyTable(create, DesiredTable(table));
        }
        using var connection = store.Native.OpenDolt(database);
        var rows = Read(connection, """
            SELECT c.table_name,c.column_name,c.data_type,c.character_maximum_length,c.collation_name,
                   s.index_name,s.non_unique,v.column_name,v.sub_part
            FROM information_schema.columns c
            JOIN information_schema.statistics s ON s.table_schema=c.table_schema AND s.table_name=c.table_name
                AND s.column_name=c.column_name
            JOIN information_schema.statistics v ON v.table_schema=s.table_schema AND v.table_name=s.table_name
                AND v.index_name=s.index_name
            WHERE c.table_schema=DATABASE() ORDER BY c.table_name,c.column_name,s.index_name,v.seq_in_index
            """, reader => (
                Table: reader.GetString(0), Column: reader.GetString(1), Type: reader.GetString(2),
                Capacity: reader.IsDBNull(3) ? 0 : reader.GetInt32(3), Collation: OptionalString(reader, 4),
                IndexName: reader.GetString(5), Unique: reader.GetInt32(6) == 0, Part: reader.GetString(7),
                Prefix: reader.IsDBNull(8) ? (int?)null : reader.GetInt32(8)));
        var observed = rows.Where(row => affected.Contains((row.Table, row.Column)))
            .GroupBy(row => (row.Table, row.Column, row.Type, row.Capacity, row.Collation, row.IndexName, row.Unique))
            .Select(group =>
            {
                Assert.Equal("varchar", group.Key.Type, ignoreCase: true);
                return new Phase0IndexedIdentityMapping(group.Key.Table, group.Key.Column, group.Key.Capacity, group.Key.Collation!,
                    group.Key.IndexName, group.Key.Unique, group.Select(row => row.Part).ToArray(), group.Select(row => row.Prefix).ToArray());
            }).ToArray();
        ReportIndexedObservations(observed);
        return observed;
    }

    /// <inheritdoc/>
    public Phase0IndexedIdentityMigrationResult Migrate(IReadOnlyList<Phase0IndexedIdentityRow> source,
        IReadOnlyList<Phase0IndexedIdentityRow> existingTarget)
    {
        var sourceDatabase = store.Create();
        var targetDatabase = store.Create();
        using (var setup = store.Native.OpenDolt(sourceDatabase))
        {
            Phase0Task004NativeStateStore.Execute(setup, """
                CREATE TABLE compat_indexed_ids (
                    Id varchar(64) PRIMARY KEY, WorkspaceId longtext NOT NULL, AgentDefinitionId longtext NOT NULL
                ) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin
                """);
            foreach (var row in source)
                InsertIndexedRow(setup, row);
            Phase0Task002BranchProbe.Commit(setup, "Seed original indexed values");
        }

        using (var setup = store.Native.OpenDolt(targetDatabase))
        {
            Phase0Task004NativeStateStore.Execute(setup, """
                CREATE TABLE compat_indexed_ids (
                    Id varchar(64) PRIMARY KEY, WorkspaceId varchar(1024) NOT NULL, AgentDefinitionId varchar(64) NOT NULL,
                    KEY ix_workspace (WorkspaceId), KEY ix_definition (AgentDefinitionId)
                ) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin
                """);
            foreach (var row in existingTarget)
                InsertIndexedRow(setup, row);
            Phase0Task002BranchProbe.Commit(setup, "Seed target baseline");
        }

        var sourceBefore = ReadIndexedRows(sourceDatabase);
        var targetBefore = ReadIndexedRows(targetDatabase);
        var sourceHead = IndexedHead(sourceDatabase);
        var targetHead = IndexedHead(targetDatabase);
        var targetSchema = IndexedSchema(targetDatabase);
        var mutations = new List<string>();
        Phase0IndexedIdentityRefusal[] refusals;
        using (var original = store.Native.OpenDolt(sourceDatabase))
        using (var snapshot = original.BeginTransaction())
        {
            var copiedRows = ReadIndexedRows(original, snapshot);
            refusals = ReadOverCapacity(original, snapshot).ToArray();
            if (refusals.Length == 0)
            {
                using var target = store.Native.OpenDolt(targetDatabase);
                using var transaction = target.BeginTransaction();
                foreach (var row in copiedRows)
                {
                    mutations.Add($"insert:{row.Id}");
                    InsertIndexedRow(target, row, transaction);
                }
                transaction.Commit();
                mutations.Add("sql-commit");
            }
            snapshot.Rollback();
        }

        var result = new Phase0IndexedIdentityMigrationResult(refusals.Length == 0,
            sourceBefore, ReadIndexedRows(sourceDatabase), targetBefore, ReadIndexedRows(targetDatabase),
            refusals, mutations, targetSchema, IndexedSchema(targetDatabase), sourceHead, IndexedHead(sourceDatabase),
            targetHead, IndexedHead(targetDatabase));
        ReportIndexedObservations(new
        {
            result.Accepted, result.Refusals, result.ExecutedTargetMutations, result.SourceHeadBefore,
            result.SourceHeadAfter, result.TargetHeadBefore, result.TargetHeadAfter, result.TargetSchemaBefore, result.TargetSchemaAfter
        });
        return result;
    }

    /// <summary>Checks each stored original identity in the same snapshot using its exact utf8mb4 character capacity.</summary>
    private static IEnumerable<Phase0IndexedIdentityRefusal> ReadOverCapacity(MySqlConnection original, MySqlTransaction snapshot)
    {
        using var command = new MySqlCommand("""
            SELECT Id, CHAR_LENGTH(WorkspaceId), CHAR_LENGTH(AgentDefinitionId)
            FROM compat_indexed_ids ORDER BY Id
            """, original, snapshot);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var workspaceLength = reader.GetInt32(1);
            var definitionLength = reader.GetInt32(2);
            if (workspaceLength > 1024)
                yield return new Phase0IndexedIdentityRefusal(reader.GetString(0), "WorkspaceId", 1024, workspaceLength);
            if (definitionLength > 64)
                yield return new Phase0IndexedIdentityRefusal(reader.GetString(0), "AgentDefinitionId", 64, definitionLength);
        }
    }

    /// <summary>Registers exactly one bound, non-normalizing SQL insert for an explicit indexed identity source row.</summary>
    private static void InsertIndexedRow(MySqlConnection connection, Phase0IndexedIdentityRow row, MySqlTransaction? transaction = null)
    {
        using var command = new MySqlCommand("""
            INSERT INTO compat_indexed_ids (Id,WorkspaceId,AgentDefinitionId) VALUES (@rowId,@workspace,@agent)
            """, connection, transaction);
        command.Parameters.AddWithValue("@rowId", row.Id);
        command.Parameters.AddWithValue("@workspace", row.WorkspaceId);
        command.Parameters.AddWithValue("@agent", row.AgentDefinitionId);
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    /// <summary>Independently reopens the specified database and compares returned text to the exact stored bytes.</summary>
    private Phase0IndexedIdentityRow[] ReadIndexedRows(string database)
    {
        using var connection = store.Native.OpenDolt(database);
        return ReadIndexedRows(connection);
    }

    /// <summary>Reads every row with the bytes stored by the SQL engine and verifies the connector has preserved them.</summary>
    private static Phase0IndexedIdentityRow[] ReadIndexedRows(MySqlConnection connection, MySqlTransaction? transaction = null)
    {
        using var command = new MySqlCommand("""
            SELECT Id,WorkspaceId,AgentDefinitionId,HEX(WorkspaceId),HEX(AgentDefinitionId)
            FROM compat_indexed_ids ORDER BY Id
            """, connection, transaction);
        using var reader = command.ExecuteReader();
        var rows = new List<Phase0IndexedIdentityRow>();
        while (reader.Read())
        {
            var row = new Phase0IndexedIdentityRow(reader.GetString(0), reader.GetString(1), reader.GetString(2));
            Assert.Equal(reader.GetString(3), Convert.ToHexString(ExactUtf8.GetBytes(row.WorkspaceId)), ignoreCase: true);
            Assert.Equal(reader.GetString(4), Convert.ToHexString(ExactUtf8.GetBytes(row.AgentDefinitionId)), ignoreCase: true);
            rows.Add(row);
        }
        return rows.ToArray();
    }

    /// <summary>Reads the native history head of a separate source or target repository.</summary>
    private string IndexedHead(string database)
    {
        using var connection = store.Native.OpenDolt(database);
        return (string?)Phase0Task002NativeStore.Scalar(connection, "SELECT DOLT_HASHOF('main')")
            ?? throw new InvalidOperationException("Missing fixture history head.");
    }

    /// <summary>Reads the target DDL after opening a separate physical connection.</summary>
    private string IndexedSchema(string database)
    {
        using var connection = store.Native.OpenDolt(database);
        return Read(connection, "SHOW CREATE TABLE " + IndexImportTable, reader => reader.GetString(1)).Single();
    }
}
