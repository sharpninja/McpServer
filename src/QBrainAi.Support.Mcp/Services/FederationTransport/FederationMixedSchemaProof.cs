using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Proves that mixed-schema synchronization can preserve the exact destination schema and stored values.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and
/// ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008, TEST-MCP-229. All observations and any
/// projection are restricted to a disposable catalog containing exact immutable inputs.</remarks>
internal static partial class FederationMixedSchemaProof
{
    /// <summary>One changed table's reproducible destination projection at the reviewed input heads.</summary>
    internal sealed record TableProjection(string Table, string[] DestinationColumns, string[] PrimaryKey,
        string[] DropColumns, Dictionary<string, string?[]> ExpectedRows);

    /// <summary>Uses canonical native DDL and typed point-in-time cells to prove that a lossless merge is possible.</summary>
    /// <param name="connection">A private branch fixed at the destination head.</param>
    /// <param name="baseline">Exact common commit of the destination and source.</param>
    /// <param name="destination">The captured local destination head.</param>
    /// <param name="incoming">The pinned incoming head.</param>
    /// <param name="cancellationToken">Cancels the proof without advancing any live branch.</param>
    /// <param name="publication">The exact uploaded result and the allowed table set when verifying hub publication.</param>
    /// <returns>Expected rows and removable source-only columns for each table included in the proof.</returns>
    internal static async Task<IReadOnlyList<TableProjection>> CaptureAsync(MySqlConnection connection,
        string baseline, string destination, string incoming, CancellationToken cancellationToken,
        PublicationResult? publication = null)
    {
        var changes = new List<(string Table, string DestinationDdl, string IncomingDdl)>();
        await using (var schema = connection.CreateCommand())
        {
            schema.CommandText = """
                SELECT from_table_name, to_table_name, from_create_statement, to_create_statement
                FROM DOLT_SCHEMA_DIFF(@destination, @incoming)
                """;
            schema.Parameters.AddWithValue("@destination", destination);
            schema.Parameters.AddWithValue("@incoming", incoming);
            await using var reader = await schema.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3) ||
                    !Identifier().IsMatch(reader.GetString(0)) || reader.GetString(0) != reader.GetString(1))
                    throw Incompatible();

                changes.Add((reader.GetString(0), reader.GetString(2), reader.GetString(3)));
            }
        }

        if (publication is not null)
        {
            var affected = await ReadPublicationTablesAsync(connection, baseline, destination, incoming, publication,
                cancellationToken).ConfigureAwait(false);
            var structurallyDifferent = changes.Select(change => change.Table).ToHashSet(StringComparer.Ordinal);
            if (!structurallyDifferent.IsSubsetOf(publication.ProjectTables))
                throw Incompatible();

            foreach (var table in affected.Except(structurallyDifferent, StringComparer.Ordinal))
            {
                await using var definition = connection.CreateCommand();
                definition.CommandText = "SHOW CREATE TABLE " + Quote(table);
                await using var reader = await definition.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw Incompatible();

                var ddl = reader.GetString(1);
                changes.Add((table, ddl, ddl));
            }
        }

        var result = new List<TableProjection>(changes.Count);
        foreach (var (table, destinationDdl, incomingDdl) in changes)
        {
            var (targetNames, targetDefinitions) = ReadDdl(destinationDdl);
            var (sourceNames, sourceDefinitions) = ReadDdl(incomingDdl);
            var targetOnly = targetNames.Except(sourceNames, StringComparer.Ordinal).ToArray();
            var sourceOnly = sourceNames.Except(targetNames, StringComparer.Ordinal).ToArray();
            if (!CanProject(targetOnly, targetDefinitions) || !CanProject(sourceOnly, sourceDefinitions) ||
                !OmitColumns(destinationDdl, targetOnly).SequenceEqual(OmitColumns(incomingDdl, sourceOnly), StringComparer.Ordinal))
                throw Incompatible();

            var primaryKey = await ReadPrimaryKeyAsync(connection, table, cancellationToken).ConfigureAwait(false);
            var common = targetNames.Intersect(sourceNames, StringComparer.Ordinal).ToArray();
            if (primaryKey.Length == 0 || primaryKey.Except(common, StringComparer.Ordinal).Any())
                throw Incompatible();

            var basis = await ReadRowsAsync(connection, table, baseline, primaryKey, cancellationToken).ConfigureAwait(false);
            var local = await ReadRowsAsync(connection, table, destination, primaryKey, cancellationToken).ConfigureAwait(false);
            var remote = await ReadRowsAsync(connection, table, incoming, primaryKey, cancellationToken).ConfigureAwait(false);
            var expected = new Dictionary<string, string?[]>(StringComparer.Ordinal);
            foreach (var key in basis.Keys.Union(local.Keys).Union(remote.Keys))
            {
                basis.TryGetValue(key, out var baselineRow);
                local.TryGetValue(key, out var localRow);
                remote.TryGetValue(key, out var remoteRow);

                // An unrepresentable source-only value matters when the source operation introduced or changed it.
                // Historical values still live in their original commits and need not be backfilled into this schema.
                if (remoteRow is not null && sourceOnly.Any(column =>
                        ReadCell(remoteRow, column) != ReadCell(baselineRow, column)))
                    throw Incompatible();

                if (baselineRow is not null && (localRow is null || remoteRow is null))
                {
                    var retained = localRow ?? remoteRow;
                    var comparedColumns = localRow is null ? common : targetNames;
                    if (retained is not null && comparedColumns.Any(column =>
                            ReadCell(retained, column) != ReadCell(baselineRow, column)))
                        throw new FederationHistoryException("needs_review");

                    continue;
                }

                var projected = targetNames.Select(column => targetOnly.Contains(column, StringComparer.Ordinal)
                    ? ReadCell(localRow, column)
                    : MergeCell(baselineRow, localRow, remoteRow, column)).ToArray();
                expected.Add(key, projected);
            }

            result.Add(new(table, targetNames, primaryKey, sourceOnly, expected));
        }

        return result;
    }

    /// <summary>Binds a hub proof to the uploaded result and the EF project table allowlist.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and TEST-MCP-229.</remarks>
    internal sealed record PublicationResult(string Head, IReadOnlySet<string> ProjectTables);

    /// <summary>Includes every table changed by the source, destination, or supplied merge, even with identical definitions.</summary>
    /// <remarks>2026-12-13: Prevents dropped source effects and extra or altered rows in a sender-reconciled publication.</remarks>
    private static async Task<HashSet<string>> ReadPublicationTablesAsync(MySqlConnection connection, string baseline,
        string destination, string source, PublicationResult publication, CancellationToken cancellationToken)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (from, to) in new[] { (baseline, destination), (baseline, source), (destination, publication.Head) })
        {
            await using var summary = connection.CreateCommand();
            summary.CommandText = "SELECT from_table_name, to_table_name FROM DOLT_DIFF_SUMMARY(@from, @to)";
            summary.Parameters.AddWithValue("@from", from);
            summary.Parameters.AddWithValue("@to", to);
            await using var reader = await summary.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.GetString(0) != reader.GetString(1) ||
                    !publication.ProjectTables.Contains(reader.GetString(0)))
                    throw Incompatible();

                tables.Add(reader.GetString(0));
            }
        }

        return tables;
    }

    /// <summary>Projects away only the source-only nullable columns whose changed values were proven representable.</summary>
    internal static async Task ProjectWorkingSchemaAsync(MySqlConnection connection, IReadOnlyList<TableProjection> projections,
        CancellationToken cancellationToken)
    {
        foreach (var table in projections)
        {
            if (table.DropColumns.Length == 0)
                continue;

            var currentColumns = await ReadWorkingColumnsAsync(connection, table.Table, cancellationToken).ConfigureAwait(false);
            foreach (var column in table.DropColumns)
            {
                if (!currentColumns.Contains(column))
                    continue;

                await using var command = connection.CreateCommand();
                command.CommandText = "ALTER TABLE " + Quote(table.Table) + " DROP COLUMN " + Quote(column);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Checks the private output schema and actual typed cells against the independently computed merge effect.</summary>
    internal static async Task VerifyResultAsync(MySqlConnection connection, string destination, string result,
        IReadOnlyList<TableProjection> projections, CancellationToken cancellationToken)
    {
        if (await HasSchemaDifferenceAsync(connection, destination, result, cancellationToken).ConfigureAwait(false))
            throw Incompatible();

        foreach (var table in projections)
        {
            var rows = await ReadRowsAsync(connection, table.Table, result, table.PrimaryKey, cancellationToken).ConfigureAwait(false);
            if (rows.Count != table.ExpectedRows.Count || table.ExpectedRows.Any(row =>
                    !rows.TryGetValue(row.Key, out var stored) ||
                    !row.Value.SequenceEqual(table.DestinationColumns.Select(column => stored[column]), StringComparer.Ordinal)))
                throw Incompatible();
        }
    }

    /// <summary>Proves that an exact schema transition preserves every pre-existing typed project value and key.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. Native diff selects affected tables; only the migration ledger is exempt.</remarks>
    internal static async Task VerifySchemaPreservesRowsAsync(MySqlConnection connection, string before, string after,
        CancellationToken cancellationToken)
    {
        var tables = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT from_table_name, to_table_name FROM DOLT_DIFF_SUMMARY(@before, @after)";
            command.Parameters.AddWithValue("@before", before);
            command.Parameters.AddWithValue("@after", after);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.GetString(0) != reader.GetString(1))
                    throw Incompatible();

                var table = reader.GetString(0);
                if (table != "__EFMigrationsHistory")
                    tables.Add(table);
            }
        }

        foreach (var table in tables)
        {
            var primary = await ReadPrimaryKeyAsync(connection, table, cancellationToken).ConfigureAwait(false);
            if (primary.Length == 0)
                throw Incompatible();

            var original = await ReadRowsAsync(connection, table, before, primary, cancellationToken).ConfigureAwait(false);
            var current = await ReadRowsAsync(connection, table, after, primary, cancellationToken).ConfigureAwait(false);
            if (original.Count != current.Count || original.Any(row =>
                    !current.TryGetValue(row.Key, out var values) || row.Value.Any(cell =>
                        !values.TryGetValue(cell.Key, out var value) || value != cell.Value)))
                throw Incompatible();
        }
    }

    /// <summary>Detects native physical schema differences at the exact immutable commits.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and TEST-MCP-229.</remarks>
    internal static async Task<bool> HasSchemaDifferenceAsync(MySqlConnection connection, string from, string to,
        CancellationToken cancellationToken)
    {
        await using var schema = connection.CreateCommand();
        schema.CommandText = "SELECT 1 FROM DOLT_SCHEMA_DIFF(@from, @to) LIMIT 1";
        schema.Parameters.AddWithValue("@from", from);
        schema.Parameters.AddWithValue("@to", to);
        return await schema.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>Accepts structural changes only for unindexed nullable scalars without persisted defaults.</summary>
    private static bool CanProject(IEnumerable<string> columns, IReadOnlyDictionary<string, string> definitions) =>
        columns.All(name => Identifier().IsMatch(name) && NullableScalar().IsMatch(definitions[name]));

    /// <summary>Reads column definitions from Dolt's canonical line-oriented CREATE TABLE result.</summary>
    private static (string[] Names, Dictionary<string, string> Definitions) ReadDdl(string ddl)
    {
        var definitions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Lines(ddl))
        {
            var declaration = ColumnDeclaration().Match(line);
            if (declaration.Success)
                definitions.Add(declaration.Groups[1].Value, declaration.Groups[2].Value);
            else if (line.StartsWith('`'))
                throw Incompatible();
        }

        if (definitions.Count == 0)
            throw Incompatible();

        return (definitions.Keys.ToArray(), definitions);
    }

    /// <summary>Removes only the independently verified added column declarations from the canonical comparison.</summary>
    private static IEnumerable<string> OmitColumns(string ddl, string[] columns) =>
        Lines(ddl).Where(line =>
        {
            var declaration = ColumnDeclaration().Match(line);
            return !declaration.Success || !columns.Contains(declaration.Groups[1].Value, StringComparer.Ordinal);
        });

    /// <summary>Normalizes Dolt's line endings and the punctuation of its last table definition.</summary>
    private static IEnumerable<string> Lines(string ddl) =>
        ddl.Split('\n').Select(line => line.Trim().TrimEnd(','));

    /// <summary>Reads the private working projection before removing unused source-only columns.</summary>
    private static async Task<HashSet<string>> ReadWorkingColumnsAsync(MySqlConnection connection, string table,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM " + Quote(table) + " LIMIT 0";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Reads the actual ordered primary key from the unchanged target schema in the private catalog.</summary>
    private static async Task<string[]> ReadPrimaryKeyAsync(MySqlConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SHOW KEYS FROM " + Quote(table);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var columns = new SortedDictionary<int, string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(reader.GetString("Key_name"), "PRIMARY", StringComparison.OrdinalIgnoreCase) &&
                !columns.TryAdd(reader.GetInt32("Seq_in_index"), reader.GetString("Column_name")))
                throw Incompatible();
        }

        return columns.Values.ToArray();
    }

    /// <summary>Reads native typed values and uses the full primary key to compare immutable rows exactly.</summary>
    private static async Task<Dictionary<string, Dictionary<string, string?>>> ReadRowsAsync(MySqlConnection connection,
        string table, string revision, string[] primaryKey, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, Dictionary<string, string?>>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM " + Quote(table) + " AS OF @revision";
        command.Parameters.AddWithValue("@revision", revision);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        if (primaryKey.Except(columns, StringComparer.Ordinal).Any())
            throw Incompatible();

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var index = 0; index < columns.Length; index++)
                row.Add(columns[index], reader.IsDBNull(index) ? null : JsonSerializer.Serialize(reader.GetValue(index)));

            var key = JsonSerializer.Serialize(primaryKey.Select(column => row[column]).ToArray());
            if (!result.TryAdd(key, row))
                throw Incompatible();
        }

        return result;
    }

    /// <summary>Computes a single three-way value merge and refuses concurrent conflicting cell edits.</summary>
    private static string? MergeCell(IReadOnlyDictionary<string, string?>? baseline,
        IReadOnlyDictionary<string, string?>? local, IReadOnlyDictionary<string, string?>? remote, string column)
    {
        var original = ReadCell(baseline, column);
        var retained = ReadCell(local, column);
        var incoming = ReadCell(remote, column);
        if (local is null || retained == original)
            return incoming;
        if (remote is null || incoming == original || retained == incoming)
            return retained;
        throw new FederationHistoryException("needs_review");
    }

    /// <summary>Returns the stored cell, treating an absent newly introduced nullable field as null.</summary>
    private static string? ReadCell(IReadOnlyDictionary<string, string?>? row, string column) =>
        row is not null && row.TryGetValue(column, out var value) ? value : null;

    /// <summary>Quotes a canonical native identifier without allowing SQL syntax in its contents.</summary>
    private static string Quote(string name) => "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`";

    /// <summary>Provides the stable operation-level refusal for unproved schema or effects.</summary>
    private static FederationHistoryException Incompatible() => new("incompatible_schema");

    /// <summary>Restricts structurally projected identifiers to unambiguous native names.</summary>
    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

    /// <summary>Matches physical column declarations in native DDL, excluding key and index entries.</summary>
    [GeneratedRegex(@"\A`([A-Za-z_][A-Za-z0-9_]*)` (.+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ColumnDeclaration();

    /// <summary>Recognizes exact nullable scalar declarations with no index, runtime expression or populated default.</summary>
    [GeneratedRegex(@"\A(?:tinyint|smallint|mediumint|int|bigint|decimal|float|double|varchar|varbinary|char|binary|text|blob|date|datetime|time)(?:\([0-9]+(?:,[0-9]+)?\))?(?: NULL)?(?: DEFAULT NULL)?\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NullableScalar();
}