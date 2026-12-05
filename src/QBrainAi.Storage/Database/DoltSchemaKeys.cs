using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Compares relational key definitions with the current Dolt catalog before relevant persistence operations.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// A pending insert or key change needs evidence for each applicable key. An unrelated column update
/// remains compatible when its other stored effects agree.</remarks>
internal static class DoltSchemaKeys
{
    /// <summary>Checks all installed primary, unique and foreign keys before applying any pending migration.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade and ac-UnsupportedSchemaRejected;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234. Both supported stages share the same enforced key shapes.</remarks>
    internal static async Task VerifyInstalledAsync(
        DbConnection connection, IReadOnlyList<ITable> tables, CancellationToken cancellationToken)
    {
        var noChanges = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            await VerifyUniqueAsync(connection, null, table, noChanges, allKeys: true, cancellationToken)
                .ConfigureAwait(false);
            await VerifyReferencesAsync(connection, null, table, noChanges, allOutgoing: true, allIncoming: true,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>Verifies enforced primary and unique column sequences, including unmapped unique indexes.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
    /// Include observed collation in the comparison of every applicable key column.</remarks>
    internal static async Task VerifyUniqueAsync(
        DbConnection connection, DbTransaction? transaction, ITable table, ISet<string> changes,
        bool allKeys, CancellationToken cancellationToken)
    {
        await using var query = TableQuery(connection, transaction, table.Name, """
            SELECT i.INDEX_NAME, i.COLUMN_NAME, i.SUB_PART, c.COLLATION_NAME
            FROM information_schema.STATISTICS i
            LEFT JOIN information_schema.COLUMNS c ON c.TABLE_SCHEMA = i.TABLE_SCHEMA AND c.TABLE_NAME = i.TABLE_NAME
                AND c.COLUMN_NAME = i.COLUMN_NAME
            WHERE i.TABLE_SCHEMA = DATABASE() AND i.TABLE_NAME = @table AND i.NON_UNIQUE = 0
            ORDER BY i.INDEX_NAME, i.SEQ_IN_INDEX
            """);

        var expected = table.UniqueConstraints.Select(key => (
                Name: ReferenceEquals(key, table.PrimaryKey) ? "PRIMARY" : key.Name,
                Columns: key.Columns))
            .Concat(table.Indexes.Where(index => index.IsUnique).Select(index => (index.Name, index.Columns)))
            .Where(key => Includes(key.Name, key.Columns.Select(column => column.Name)))
            .ToDictionary(key => key.Name, key => key.Columns, StringComparer.Ordinal);

        var physical = new List<(string Name, string? Column, bool Prefix, string? Collation)>();
        await using var rows = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            physical.Add((rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetString(1),
                !rows.IsDBNull(2), rows.IsDBNull(3) ? null : rows.GetString(3)));
        }

        foreach (var key in physical.GroupBy(row => row.Name, StringComparer.Ordinal))
        {
            var columns = key.Select(row => row.Column).ToArray();
            if (!Includes(key.Key, columns))
                continue;

            if (!expected.Remove(key.Key, out var mapping) || key.Any(row => row.Prefix)
                || !mapping.Select(column => column.Name).SequenceEqual(columns, StringComparer.Ordinal))
            {
                throw new DoltIncompatibleSchemaException($"Unique key {table.Name}.{key.Key} does not match the write mapping.");
            }

            foreach (var (column, observed) in mapping.Zip(key))
            {
                if (!string.Equals(ExpectedCollation(column), observed.Collation, StringComparison.OrdinalIgnoreCase))
                    throw new DoltIncompatibleSchemaException($"Collation for Dolt key column {table.Name}.{column.Name} does not match the write mapping.");
            }
        }

        if (expected.Count != 0)
            throw new DoltIncompatibleSchemaException($"A mapped unique key is missing from {table.Name}.");

        bool Includes(string name, IEnumerable<string?> columns)
            => name == "PRIMARY" || allKeys || columns.Any(column => column is null || changes.Contains(column));
    }

    /// <summary>Resolves the collation of the character storage used by the Dolt relational model.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
    /// Text stored by temporal converters inherits the same model collation as other varchar columns.</remarks>
    private static string? ExpectedCollation(IColumn column)
        => column.Collation ?? (column.StoreType.StartsWith("varchar(", StringComparison.OrdinalIgnoreCase)
            || column.StoreType.Equals("longtext", StringComparison.OrdinalIgnoreCase)
                ? column.Table.Model.Model.GetCollation()
                : null);

    /// <summary>Verifies ordered reference bindings and their actions on applicable outgoing and incoming keys.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
    /// Compare the reference effects independently of names assigned during historical catalog creation.</remarks>
    internal static async Task VerifyReferencesAsync(
        DbConnection connection, DbTransaction? transaction, ITable table, ISet<string> changes,
        bool allOutgoing, bool allIncoming, CancellationToken cancellationToken)
    {
        await using var query = TableQuery(connection, transaction, table.Name, """
            SELECT k.TABLE_SCHEMA, k.TABLE_NAME, k.CONSTRAINT_NAME, k.COLUMN_NAME, k.REFERENCED_TABLE_NAME,
                k.REFERENCED_COLUMN_NAME, k.TABLE_SCHEMA = DATABASE(), k.REFERENCED_TABLE_SCHEMA = DATABASE(),
                r.UPDATE_RULE, r.DELETE_RULE
            FROM information_schema.KEY_COLUMN_USAGE k
            LEFT JOIN information_schema.REFERENTIAL_CONSTRAINTS r
                ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.TABLE_NAME = k.TABLE_NAME
                AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME
            WHERE k.REFERENCED_TABLE_NAME IS NOT NULL
              AND ((k.TABLE_SCHEMA = DATABASE() AND k.TABLE_NAME = @table)
                OR (k.REFERENCED_TABLE_SCHEMA = DATABASE() AND k.REFERENCED_TABLE_NAME = @table))
            ORDER BY k.TABLE_SCHEMA, k.TABLE_NAME, k.CONSTRAINT_NAME, k.ORDINAL_POSITION
            """);

        var expected = table.ForeignKeyConstraints.Concat(table.ReferencingForeignKeyConstraints)
            .Distinct()
            .Where(key => Applies(key.Table.Name, key.Columns.Select(column => column.Name),
                key.PrincipalTable.Name, key.PrincipalColumns.Select(column => column.Name)))
            .ToList();

        var physical = new List<ObservedReference>();
        await using var rows = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            physical.Add(new ObservedReference(rows.GetString(0), rows.GetString(1), rows.GetString(2),
                rows.GetString(3), rows.GetString(4), rows.GetString(5),
                !rows.IsDBNull(6) && rows.GetBoolean(6), !rows.IsDBNull(7) && rows.GetBoolean(7),
                rows.IsDBNull(8) ? null : rows.GetString(8), rows.IsDBNull(9) ? null : rows.GetString(9)));
        }

        foreach (var group in physical.GroupBy(reference => (reference.Schema, reference.Table, reference.Name)))
        {
            var observed = group.First();
            var columns = group.Select(row => row.Column).ToArray();
            var principalColumns = group.Select(row => row.PrincipalColumn).ToArray();
            if (!Applies(observed.Table, columns, observed.PrincipalTable, principalColumns))
                continue;

            var match = expected.FindIndex(mapping => observed.Table == mapping.Table.Name
                && mapping.Columns.Select(column => column.Name).SequenceEqual(columns, StringComparer.Ordinal)
                && mapping.PrincipalColumns.Select(column => column.Name).SequenceEqual(principalColumns, StringComparer.Ordinal)
                && group.All(row => row.LocalDependent && row.LocalPrincipal && row.PrincipalTable == mapping.PrincipalTable.Name
                    && NormalizeAction(row.UpdateAction) == "RESTRICT"
                    && NormalizeAction(row.DeleteAction) == ExpectedAction(mapping.OnDeleteAction)));
            if (match < 0)
                throw new DoltIncompatibleSchemaException($"Foreign key {observed.Table}.{observed.Name} does not match the write mapping.");

            expected.RemoveAt(match);
        }

        if (expected.Count != 0)
            throw new DoltIncompatibleSchemaException($"A mapped foreign key is missing for {table.Name}.");

        bool Applies(string dependent, IEnumerable<string> dependentColumns, string principal, IEnumerable<string> principalColumns)
            => (table.Name == dependent && (allOutgoing || dependentColumns.Any(changes.Contains)))
                || (table.Name == principal && (allIncoming || principalColumns.Any(changes.Contains)));
    }

    /// <summary>Translates the EF model's referential action using Dolt's immediate-enforcement semantics.</summary>
    private static string ExpectedAction(ReferentialAction action) => action switch
    {
        ReferentialAction.NoAction or ReferentialAction.Restrict => "RESTRICT",
        ReferentialAction.Cascade => "CASCADE",
        ReferentialAction.SetNull => "SET NULL",
        ReferentialAction.SetDefault => "SET DEFAULT",
        _ => throw new DoltIncompatibleSchemaException("The modeled foreign-key action is unsupported."),
    };

    /// <summary>Normalizes the two equivalent immediate refusal spellings.</summary>
    private static string? NormalizeAction(string? action) => action is "NO ACTION" ? "RESTRICT" : action;

    /// <summary>Creates a parameterized key metadata query for the selected connection and optional transaction.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade and ac-UnsupportedSchemaRejected;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234. Standalone startup and transaction-bound writes use the same reads.</remarks>
    private static DbCommand TableQuery(DbConnection connection, DbTransaction? transaction, string table, string sql)
    {
        var query = connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = sql;
        var parameter = query.CreateParameter();
        parameter.ParameterName = "@table";
        parameter.Value = table;
        query.Parameters.Add(parameter);
        return query;
    }

    /// <summary>Physical FK column, target, scope and action observed in ordinal order.</summary>
    private sealed record ObservedReference(string Schema, string Table, string Name, string Column,
        string PrincipalTable, string PrincipalColumn, bool LocalDependent, bool LocalPrincipal,
        string? UpdateAction, string? DeleteAction);
}
