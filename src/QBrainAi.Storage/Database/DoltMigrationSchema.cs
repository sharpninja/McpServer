using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore.Metadata;
using static QBrainAi.Support.Mcp.Storage.Database.DoltSchemaWriteGuard;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Verifies the installed Dolt migration prefix and physical schema before standalone or control startup.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-UnsupportedSchemaRejected,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. A conflicting catalog fails before any migration writes.
/// 2026-12-05: Verify persisted defaults, generated behavior and CHECK clauses before startup
/// (FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234).</remarks>
internal static class DoltMigrationSchema
{
    private const string HistoryTable = "__EFMigrationsHistory";
    private const string SessionHistoryIndex = "IX_SessionLogs_WorkspaceId_LastUpdated";

    /// <summary>Reads the selected catalog and reports which owned migrations it still needs.</summary>
    /// <param name="context">A configured Dolt context for the catalog being initialized.</param>
    /// <param name="cancellationToken">Cancellation token for the metadata reads.</param>
    /// <returns>The ordered suffix of migrations that have not been installed.</returns>
    /// <exception cref="DoltIncompatibleSchemaException">The physical catalog or history does not match an owned stage.</exception>
    internal static async Task<string[]> ReadPendingAsync(McpDbContext context, CancellationToken cancellationToken)
    {
        var owned = context.GetService<IMigrationsAssembly>().Migrations.Keys.ToArray();
        if (owned.Length == 0)
            throw new DoltIncompatibleSchemaException("The configured Dolt migration assembly has no migrations.");

        var creator = context.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(cancellationToken).ConfigureAwait(false))
            return owned;

        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToArray();
            if (!owned.Take(applied.Length).SequenceEqual(applied, StringComparer.Ordinal))
                throw new DoltIncompatibleSchemaException("The Dolt migration history does not match an installed migration prefix.");

            var connection = context.Database.GetDbConnection();
            var physical = await ReadColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (applied.Length == 0)
            {
                if (physical.Keys.Any(table => table != HistoryTable))
                    throw new DoltIncompatibleSchemaException("The Dolt catalog contains tables without an owned migration history.");
                return owned;
            }

            var mapped = context.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables.ToArray();
            VerifyMappedTables(mapped, physical);
            await VerifyChecksAsync(connection, null, mapped, cancellationToken).ConfigureAwait(false);
            // 2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.
            // Verify the installed constraints independently of the specific additive schema2 index.
            await DoltSchemaKeys.VerifyInstalledAsync(connection, mapped, cancellationToken).ConfigureAwait(false);
            await VerifySessionHistoryIndexAsync(connection, applied, cancellationToken).ConfigureAwait(false);
            return owned[applied.Length..];
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Verifies the observed column inventory and CHECK expressions against the authored project model.</summary>
    /// <param name="connection">Open connection to the isolated project catalog.</param>
    /// <param name="mapped">The project's authored relational tables.</param>
    /// <param name="cancellationToken">Cancels the read-only schema inspection.</param>
    /// <exception cref="DoltIncompatibleSchemaException">Observed column shape or constraints differ from the mapping.</exception>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// Seed catalogs use an authored project model and have no standalone EF migration history.</remarks>
    internal static async Task VerifyProjectColumnsAsync(DbConnection connection, IReadOnlyList<ITable> mapped,
        CancellationToken cancellationToken)
    {
        var physical = await ReadColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
        VerifyMappedTables(mapped, physical);
        await VerifyChecksAsync(connection, null, mapped, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads real column types and nullability in the selected database.</summary>
    private static async Task<Dictionary<string, Dictionary<string, ObservedColumn>>> ReadColumnsAsync(
        DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.TABLE_NAME, c.COLUMN_NAME, c.COLUMN_TYPE, c.IS_NULLABLE,
                c.COLUMN_DEFAULT, c.GENERATION_EXPRESSION, c.EXTRA
            FROM information_schema.columns AS c
            INNER JOIN information_schema.tables AS t
                ON c.TABLE_SCHEMA = t.TABLE_SCHEMA AND c.TABLE_NAME = t.TABLE_NAME
            WHERE c.TABLE_SCHEMA = DATABASE() AND t.TABLE_TYPE = 'BASE TABLE'
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var tables = new Dictionary<string, Dictionary<string, ObservedColumn>>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var name = reader.GetString(0);
            if (!tables.TryGetValue(name, out var columns))
            {
                columns = new Dictionary<string, ObservedColumn>(StringComparer.Ordinal);
                tables.Add(name, columns);
            }

            var generated = reader.IsDBNull(5) ? null : reader.GetString(5);
            columns.Add(reader.GetString(1), new ObservedColumn(
                reader.GetString(2), reader.GetString(3) == "YES",
                reader.IsDBNull(4) ? null : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(generated) ? null : generated,
                !reader.IsDBNull(6) && reader.GetString(6).Contains("STORED GENERATED", StringComparison.OrdinalIgnoreCase)));
        }

        return tables;
    }

    /// <summary>Checks every application table at the two supported Dolt stages, which share the same columns.</summary>
    private static void VerifyMappedTables(
        IReadOnlyList<ITable> mapped, IReadOnlyDictionary<string, Dictionary<string, ObservedColumn>> actual)
    {
        foreach (var table in mapped)
        {
            if (!actual.TryGetValue(table.Name, out var columns) || columns.Count != table.Columns.Count())
                throw new DoltIncompatibleSchemaException($"The column inventory for Dolt table {table.Name} differs from the installed schema.");

            foreach (var column in table.Columns)
            {
                var defaultValue = column.TryGetDefaultValue(out var value) ? value : null;
                if (!columns.TryGetValue(column.Name, out var shape) || shape.Nullable != column.IsNullable
                    || !string.Equals(shape.Type, column.StoreType, StringComparison.OrdinalIgnoreCase))
                {
                    throw new DoltIncompatibleSchemaException($"Dolt column {table.Name}.{column.Name} differs from the installed schema.");
                }

                if (!DefaultAgrees(column.DefaultValueSql, defaultValue, column.StoreTypeMapping, shape))
                    throw new DoltIncompatibleSchemaException($"Default for Dolt column {table.Name}.{column.Name} differs from the installed schema.");

                if (!GenerationAgrees(column.ComputedColumnSql, column.IsStored == true, shape))
                {
                    throw new DoltIncompatibleSchemaException($"Generation for Dolt column {table.Name}.{column.Name} differs from the installed schema.");
                }
            }
        }
    }

    /// <summary>Verifies the exact schema2 index when present and requires it after schema2 is recorded.</summary>
    private static async Task VerifySessionHistoryIndexAsync(
        DbConnection connection, string[] applied, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COLUMN_NAME, NON_UNIQUE, SUB_PART
            FROM information_schema.statistics
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'SessionLogs' AND INDEX_NAME = @index
            ORDER BY SEQ_IN_INDEX
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@index";
        parameter.Value = SessionHistoryIndex;
        command.Parameters.Add(parameter);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var columns = new List<string>(2);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (reader.GetInt32(1) != 1 || !reader.IsDBNull(2))
                throw new DoltIncompatibleSchemaException($"Dolt index {SessionHistoryIndex} differs from its owned definition.");
            columns.Add(reader.GetString(0));
        }

        var schema2 = applied.Any(id => id.EndsWith("_Schema2", StringComparison.Ordinal));
        if ((schema2 || columns.Count > 0) && !columns.SequenceEqual(["WorkspaceId", "LastUpdated"], StringComparer.Ordinal))
            throw new DoltIncompatibleSchemaException($"Dolt index {SessionHistoryIndex} differs from its owned definition.");
    }


}