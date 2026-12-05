using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Refuses a Dolt domain write when its storage contract cannot be verified.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public sealed class DoltIncompatibleSchemaException : InvalidOperationException
{
    /// <summary>Stable error code returned for a domain operation that cannot safely mutate the schema.</summary>
    public const string ErrorCode = "incompatible_schema";

    /// <summary>Initializes a refusal with a diagnostic containing no connection credentials or data values.</summary>
    /// <param name="reason">Reason the schema could not be verified.</param>
    internal DoltIncompatibleSchemaException(string reason)
        : base($"{ErrorCode}: {reason}")
    {
    }
}

/// <summary>Checks the physical Dolt schema for column effects and constraints that affect an EF write.</summary>
/// <remarks>
/// 2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Verify and save in the same relational transaction. A partial update does not require unrelated
/// columns. Inserts also verify the behavior of columns the operation can leave to database defaults.
/// 2026-12-04: Verify generated storage and applicable check constraints before issuing insert or update
/// statements (FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234).
/// 2026-12-05: Verify applicable unique keys and foreign-key effects in the same write transaction
/// (FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234).
/// </remarks>
internal static class DoltSchemaWriteGuard
{
    /// <summary>Verifies tracked write requirements and saves only while their observations are current.</summary>
    /// <param name="context">Dolt-bound context that owns the pending tracked writes.</param>
    /// <param name="save">EF save operation, with control of when accepted change state is recorded.</param>
    /// <param name="acceptAllChangesOnSuccess">Whether successful local commits accept tracked entity state.</param>
    /// <param name="cancellationToken">Cancellation token for the schema reads and write.</param>
    /// <returns>Number of persisted entities.</returns>
    internal static async Task<int> SaveAsync(
        DbContext context,
        Func<bool, CancellationToken, Task<int>> save,
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken)
    {
        var writes = context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToArray();
        if (writes.Length == 0)
            return await save(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);

        await using var ownedTransaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;
        var transaction = context.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new DoltIncompatibleSchemaException("The write has no Dolt transaction.");
        var connection = context.Database.GetDbConnection();
        var revision = await ReadRevisionAsync(context, cancellationToken).ConfigureAwait(false);

        foreach (var table in writes.GroupBy(TableFor))
        {
            var actual = await ReadColumnsAsync(connection, transaction, table.Key, cancellationToken)
                .ConfigureAwait(false);
            foreach (var entry in table)
                VerifyColumns(entry, table.Key, actual);

            var writer = table.First();
            var schema = writer.Metadata.GetSchema();
            var model = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
            var mapping = model.FindTable(table.Key, schema)
                ?? throw new DoltIncompatibleSchemaException($"No relational mapping for {table.Key}.");
            var identifier = StoreObjectIdentifier.Table(table.Key, schema);
            var changes = table.SelectMany(entry => entry.Properties)
                .Where(property => property.IsModified)
                .Select(property => property.Metadata.GetColumnName(identifier))
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            IncludeAffectedGeneratedColumns(mapping, changes);
            var inserts = table.Any(entry => entry.State == EntityState.Added);
            var deletes = table.Any(entry => entry.State == EntityState.Deleted);
            await DoltSchemaKeys.VerifyUniqueAsync(connection, transaction, mapping, changes, inserts, cancellationToken)
                .ConfigureAwait(false);
            if (inserts || deletes || changes.Count != 0)
            {
                await DoltSchemaKeys.VerifyReferencesAsync(connection, transaction, mapping, changes, inserts, deletes, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (table.Any(entry => entry.State is EntityState.Added or EntityState.Modified))
            {
                await VerifyChecksAsync(connection, transaction, [mapping], cancellationToken).ConfigureAwait(false);
            }
        }

        if (!string.Equals(revision, await ReadRevisionAsync(context, cancellationToken)
                .ConfigureAwait(false), StringComparison.Ordinal))
        {
            throw new DoltIncompatibleSchemaException("The Dolt revision changed during schema verification.");
        }

        var result = await save(ownedTransaction is null && acceptAllChangesOnSuccess, cancellationToken)
            .ConfigureAwait(false);
        if (ownedTransaction is not null)
        {
            await ownedTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            if (acceptAllChangesOnSuccess)
                context.ChangeTracker.AcceptAllChanges();
        }

        return result;
    }

    /// <summary>Includes stored generated values when the pending changes can affect them.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
    /// Dolt enforces indexes on the generated role and product keys even when EF writes only their inputs.</remarks>
    private static void IncludeAffectedGeneratedColumns(ITable table, HashSet<string> changes)
    {
        if (changes.Count == 0)
            return;

        foreach (var column in table.Columns)
        {
            var affected = column.ComputedColumnSql switch
            {
                null => false,
                DoltMcpModelCustomizer.EnabledRoleExpression => changes.Overlaps(["Enabled", "IsDeleted", "Role"]),
                DoltMcpModelCustomizer.ActiveProductKeyExpression => changes.Overlaps(["IsDeleted", "Key"]),
                _ => true,
            };
            if (affected)
                changes.Add(column.Name);
        }
    }

    /// <summary>Resolves the one physical table owned by an entity write.</summary>
    private static string TableFor(EntityEntry entry)
        => entry.Metadata.GetTableName()
            ?? throw new DoltIncompatibleSchemaException($"No table mapping for {entry.Metadata.Name}.");

    /// <summary>Requires the mapped columns necessary for the write and verifies implicit insert values.</summary>
    private static void VerifyColumns(
        EntityEntry entry, string table, IReadOnlyDictionary<string, ObservedColumn> actual)
    {
        var store = StoreObjectIdentifier.Table(table, entry.Metadata.GetSchema());
        var inserting = entry.State == EntityState.Added;
        var canGenerate = entry.State is EntityState.Added or EntityState.Modified;
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in entry.Properties)
        {
            var metadata = property.Metadata;
            var column = metadata.GetColumnName(store);
            if (column is null)
                continue;

            mapped.Add(column);
            actual.TryGetValue(column, out var stored);
            var computed = metadata.GetComputedColumnSql(store);
            var generated = canGenerate && (computed is not null || stored?.Generated is not null || stored?.StoredGenerated == true);
            if (!inserting && !property.IsModified && !metadata.IsPrimaryKey() && !metadata.IsConcurrencyToken && !generated)
                continue;

            if (stored is null
                || !string.Equals(metadata.GetColumnType(store), stored.Type, StringComparison.OrdinalIgnoreCase)
                || metadata.IsColumnNullable(store) != stored.Nullable)
            {
                throw new DoltIncompatibleSchemaException($"Column {table}.{column} does not match the write mapping.");
            }

            if (generated && !GenerationAgrees(computed, metadata.GetIsStored(store) == true, stored))
            {
                throw new DoltIncompatibleSchemaException($"Generation for {table}.{column} does not match the write mapping.");
            }

            if (inserting && !DefaultAgrees(metadata, store, stored))
                throw new DoltIncompatibleSchemaException($"Default for {table}.{column} does not match the write mapping.");
        }

        if (canGenerate && actual.Any(column =>
            !mapped.Contains(column.Key) && (column.Value.StoredGenerated
                || (inserting && (!column.Value.Nullable || column.Value.Default is not null)))))
        {
            throw new DoltIncompatibleSchemaException($"An unmapped column may supply an unverified value in {table}.");
        }
    }

    /// <summary>Checks declared EF defaults without interpreting a value as executable SQL.</summary>
    private static bool DefaultAgrees(IProperty property, StoreObjectIdentifier store, ObservedColumn actual)
    {
        var hasDefault = property.TryGetDefaultValue(store, out var value);
        return DefaultAgrees(property.GetDefaultValueSql(store), hasDefault ? value : null,
            property.GetRelationalTypeMapping(), actual);
    }

    /// <summary>Checks default semantics against both the migration model and tracked-write mappings.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade and ac-UnsupportedSchemaRejected;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    internal static bool DefaultAgrees(string? expectedSql, object? expectedValue,
        RelationalTypeMapping mapping, ObservedColumn actual)
    {
        if (expectedSql is not null)
            return string.Equals(NormalizeLiteral(expectedSql), NormalizeLiteral(actual.Default), StringComparison.Ordinal);
        if (expectedValue is null)
            return actual.Default is null || (actual.Nullable && actual.Default == "NULL");

        // 2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.
        // Dolt reports a Boolean default as the value of its tinyint(1) storage column.
        if (expectedValue is bool boolean && actual.Type.Equals("tinyint(1)", StringComparison.OrdinalIgnoreCase))
        {
            var observed = NormalizeLiteral(actual.Default);
            return string.Equals(observed, boolean ? "1" : "0", StringComparison.Ordinal)
                || string.Equals(observed, boolean ? "true" : "false", StringComparison.OrdinalIgnoreCase);
        }

        var expected = mapping.GenerateSqlLiteral(expectedValue);
        return string.Equals(NormalizeLiteral(expected), NormalizeLiteral(actual.Default), StringComparison.Ordinal);
    }

    /// <summary>Compares generation mode and recognizes Dolt's catalog rendering of the two owned CASE expressions.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade and ac-UnsupportedSchemaRejected;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234. Other expressions require exact textual agreement.</remarks>
    internal static bool GenerationAgrees(string? expectedSql, bool expectedStored, ObservedColumn actual)
    {
        if (expectedStored != actual.StoredGenerated)
            return false;

        var expected = expectedSql?.Trim();
        var observed = actual.Generated?.Trim();
        if (string.Equals(expected, observed, StringComparison.Ordinal))
            return true;

        return expected switch
        {
            DoltMcpModelCustomizer.EnabledRoleExpression =>
                string.Equals(observed, "CASE  WHEN ((`Enabled` = 1) AND (`IsDeleted` = 0)) THEN `Role` ELSE NULL END", StringComparison.Ordinal),
            DoltMcpModelCustomizer.ActiveProductKeyExpression =>
                string.Equals(observed, "CASE  WHEN (`IsDeleted` = 0) THEN `Key` ELSE NULL END", StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>Normalizes SQL quoting on a scalar default reported by Dolt.</summary>
    private static string? NormalizeLiteral(string? value)
        => value is { Length: > 1 } && value[0] == '\'' && value[^1] == '\''
            ? value[1..^1].Replace("''", "'", StringComparison.Ordinal)
            : value;

    /// <summary>Requires physical and modeled CHECK constraints to agree in the selected tables.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Unknown, unenforced, missing, and changed clauses prevent verification.
    /// 2026-12-05: Compare the complete mapped catalog for migration preflight in one metadata query.
    /// FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    internal static async Task VerifyChecksAsync(DbConnection connection, DbTransaction? transaction,
        IReadOnlyList<ITable> tables, CancellationToken cancellationToken)
    {
        await using var query = connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = """
            SELECT tc.TABLE_NAME, tc.CONSTRAINT_NAME, tc.ENFORCED, cc.CHECK_CLAUSE
            FROM information_schema.TABLE_CONSTRAINTS tc
            LEFT JOIN information_schema.CHECK_CONSTRAINTS cc
              ON cc.CONSTRAINT_SCHEMA = tc.CONSTRAINT_SCHEMA AND cc.CONSTRAINT_NAME = tc.CONSTRAINT_NAME
            WHERE tc.CONSTRAINT_SCHEMA = DATABASE() AND tc.CONSTRAINT_TYPE = 'CHECK'
            """;
        if (tables.Count == 1)
        {
            query.CommandText += " AND tc.TABLE_NAME = @table";
            AddTableParameter(query, tables[0].Name);
        }

        var mappedTables = tables.Select(table => table.Name).ToHashSet(StringComparer.Ordinal);
        var expected = tables.SelectMany(table => table.CheckConstraints.Select(check => (
                Table: table.Name,
                Name: check.Name ?? throw new DoltIncompatibleSchemaException($"A check constraint has no name in {table.Name}."),
                check.Sql)))
            .ToDictionary(check => (check.Table, check.Name), check => check.Sql);
        await using var rows = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var table = rows.GetString(0);
            if (!mappedTables.Contains(table))
                continue;

            var name = rows.GetString(1);
            if (!expected.Remove((table, name), out var sql) || rows.IsDBNull(2) || rows.GetString(2) != "YES" || rows.IsDBNull(3)
                || !string.Equals(NormalizeCheck(sql), NormalizeCheck(rows.GetString(3)), StringComparison.Ordinal))
            {
                throw new DoltIncompatibleSchemaException($"Check constraint {table}.{name} does not match the write mapping.");
            }
        }

        if (expected.Count != 0)
        {
            var missing = expected.Keys.OrderBy(key => key.Table, StringComparer.Ordinal)
                .ThenBy(key => key.Name, StringComparer.Ordinal).First();
            throw new DoltIncompatibleSchemaException($"Mapped check constraint {missing.Table}.{missing.Name} is missing.");
        }
    }

    /// <summary>Canonicalizes Dolt's quoting and outer parentheses on simple identifier-to-integer checks.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Keep literal strings and compound expressions intact so formatting cannot erase a semantic difference.</remarks>
    private static string NormalizeCheck(string sql)
    {
        var trimmed = sql.Trim();
        var predicate = trimmed.StartsWith('(') && trimmed.EndsWith(')') ? trimmed[1..^1].Trim() : trimmed;
        var match = Regex.Match(predicate,
            """\A(?:`([A-Za-z_][A-Za-z_0-9]*)`|([A-Za-z_][A-Za-z_0-9]*))[ \t]*(<=|>=|<>|!=|=|<|>)[ \t]*(-?[0-9]+)\z""",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
        if (!match.Success)
            return trimmed;

        var column = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return $"{column} {match.Groups[3].Value} {match.Groups[4].Value}";
    }

    /// <summary>Reads the current branch, committed head, and working snapshot on the write transaction.</summary>
    private static async Task<string> ReadRevisionAsync(DbContext context, CancellationToken cancellationToken)
    {
        var revision = await context.Database.SqlQueryRaw<string>(
                "SELECT CONCAT(ACTIVE_BRANCH(), ':', DOLT_HASHOF('HEAD'), ':', DOLT_HASHOF_DB('WORKING')) AS Value")
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return !string.IsNullOrWhiteSpace(revision)
            ? revision
            : throw new DoltIncompatibleSchemaException("The active Dolt revision could not be verified.");
    }

    /// <summary>Observes real columns in the selected catalog using the same database transaction.</summary>
    private static async Task<Dictionary<string, ObservedColumn>> ReadColumnsAsync(
        DbConnection connection, DbTransaction transaction, string table, CancellationToken cancellationToken)
    {
        await using var query = connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = """
            SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT, GENERATION_EXPRESSION, EXTRA
            FROM information_schema.columns
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table
            """;
        AddTableParameter(query, table);

        var result = new Dictionary<string, ObservedColumn>(StringComparer.Ordinal);
        await using var rows = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var generated = rows.IsDBNull(4) ? null : rows.GetString(4);
            result.Add(rows.GetString(0), new ObservedColumn(
                rows.GetString(1), rows.GetString(2) == "YES",
                rows.IsDBNull(3) ? null : Convert.ToString(rows.GetValue(3), CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(generated) ? null : generated,
                !rows.IsDBNull(5) && rows.GetString(5).Contains("STORED GENERATED", StringComparison.OrdinalIgnoreCase)));
        }

        if (result.Count == 0)
            throw new DoltIncompatibleSchemaException($"No physical schema was observed for {table}.");

        return result;
    }

    /// <summary>Scopes a catalog query to the bound table without interpreting its name as SQL.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    private static void AddTableParameter(DbCommand query, string table)
    {
        var name = query.CreateParameter();
        name.ParameterName = "@table";
        name.Value = table;
        query.Parameters.Add(name);
    }

    /// <summary>Physical column characteristics read from the current catalog.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    internal sealed record ObservedColumn(string Type, bool Nullable, string? Default, string? Generated, bool StoredGenerated);
}
