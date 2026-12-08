using System.Collections.Immutable;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Exact physical identity of a table in one frozen provider snapshot.</summary>
/// <param name="Schema">Provider schema or empty for the main SQLite database.</param>
/// <param name="Table">Physical table name.</param>
/// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FED-BACKFILL-001;
/// TEST-MCP-FED-BACKFILL-001.</remarks>
internal readonly record struct FederationMigrationTableName(string Schema, string Table)
{
    /// <summary>Identifies the source table in ledger and classification records.</summary>
    internal string QualifiedName => string.IsNullOrEmpty(Schema) ? Table : $"{Schema}.{Table}";
}

/// <summary>Exact workspace key used to select the approved seed rows.</summary>
/// <param name="ProjectColumn">Physical column containing the owning workspace key.</param>
/// <param name="WorkspaceId">Exact workspace key with ordinal comparison.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationMigrationSourceScope(string ProjectColumn, string WorkspaceId);

/// <summary>Reviewed projection of an admitted physical source table.</summary>
/// <param name="SchemaIdentity">Canonical identity of the ordered logical column layout.</param>
/// <param name="Columns">Exact physical column names in canonical order.</param>
/// <param name="ProjectColumn">Physical column carrying the legacy owning workspace key.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and FR-MCP-FED-BACKFILL-001
/// review20261110-1; TR-MCP-FEDERATION-014, TR-MCP-FED-BACKFILL-001; TEST-MCP-235, TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record FederationMigrationProjection(
    string SchemaIdentity, ImmutableArray<FederationMigrationColumn> Columns, string? ProjectColumn)
{
    /// <summary>Approved relationship used to select rows from mixed-scope memory tables.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    public FederationMigrationRowScope RowScope { get; init; }
}

/// <summary>Ownership rules supported by the reviewed legacy source projections.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal enum FederationMigrationRowScope
{
    /// <summary>Direct owning workspace column, compared ordinally.</summary>
    Workspace,
    /// <summary>Portable, sanitized workspace memory in the project.</summary>
    Memory,
    /// <summary>A retained historical version of an admitted memory.</summary>
    MemoryVersion,
    /// <summary>Explicit or authored links with two admitted memory endpoints.</summary>
    MemoryEdge,
}

/// <summary>Physical provider column and the approved type of its canonical value.</summary>
/// <param name="Name">Exact physical column name in the legacy provider.</param>
/// <param name="ValueKind">Canonical type independent of physical provider storage.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationMigrationColumn(string Name, FederationMigrationValueKind ValueKind);

/// <summary>One bounded page over the exact physical source primary-key order.</summary>
/// <param name="Keys">Ordered and reviewed source key columns.</param>
/// <param name="After">Last key consumed, or an empty vector for the first page.</param>
/// <param name="Size">Maximum selected row count.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationMigrationKeyset(
    ImmutableArray<FederationMigrationColumn> Keys, ImmutableArray<object?> After, int Size);

/// <summary>Bounded parent identity restriction for one selected session family.</summary>
/// <param name="Column">Physical legacy foreign-key column.</param>
/// <param name="Ids">Stable original parent IDs.</param>
/// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
internal sealed record FederationMigrationParentKeys(string Column, long[] Ids);

/// <summary>Read-only relational inspection session over an explicitly frozen migration source.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-ThreeSourceProviderRoundTrip;
/// FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FEDERATION-014, TR-MCP-FED-BACKFILL-001;
/// TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed class FederationFrozenMigrationSource : IAsyncDisposable
{
    private readonly McpDatabaseProviderKind _provider;
    private readonly DbConnection _connection;
    private readonly DbTransaction _transaction;

    private FederationFrozenMigrationSource(McpDatabaseProviderKind provider, DbConnection connection, DbTransaction transaction)
    {
        _provider = provider;
        _connection = connection;
        _transaction = transaction;
    }

    /// <summary>Opens SQLite in read-only mode, PostgreSQL in a read-only transaction or a read-only SQL Server snapshot.</summary>
    /// <param name="options">Server-resolved configuration for the already frozen source.</param>
    /// <param name="cancellationToken">Cancels before returning an inspection session.</param>
    /// <returns>A scoped session owning its connection and consistent read transaction.</returns>
    /// <exception cref="InvalidOperationException">The selected legacy provider or read-only snapshot is unavailable.</exception>
    internal static async Task<FederationFrozenMigrationSource> OpenAsync(
        McpDatabaseProviderOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var provider = options.ProviderKind;
        var connection = CreateReadConnection(options);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await VerifyReadOnlyDatabaseAsync(provider, connection, cancellationToken).ConfigureAwait(false);
            var isolation = provider == McpDatabaseProviderKind.Sqlite
                ? IsolationLevel.Serializable
                : IsolationLevel.RepeatableRead;
            var transaction = connection is SqliteConnection sqlite
                ? sqlite.BeginTransaction(isolation, deferred: true)
                : await connection.BeginTransactionAsync(isolation, cancellationToken).ConfigureAwait(false);
            try
            {
                if (provider == McpDatabaseProviderKind.PostgreSql)
                {
                    await using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "SET TRANSACTION READ ONLY";
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                return new(provider, connection, transaction);
            }
            catch
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Gets the provider of the actual inspected snapshot.</summary>
    internal McpDatabaseProviderKind Provider => _provider;

    /// <summary>Verifies the retained SQLite backup bytes independently of the project row hashes.</summary>
    /// <param name="expectedFingerprint">SHA-256 digest recorded when the source snapshot was frozen.</param>
    /// <param name="cancellationToken">Cancels physical snapshot inspection.</param>
    /// <exception cref="InvalidOperationException">The source is a different file image or has unresolved journal data.</exception>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal async Task VerifySqliteFingerprintAsync(string expectedFingerprint, CancellationToken cancellationToken)
    {
        if (_provider != McpDatabaseProviderKind.Sqlite)
            throw new InvalidOperationException("SQLite snapshot inspection requires the SQLite provider.");

        await using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = "PRAGMA database_list";
        string? path = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(1), "main", StringComparison.Ordinal))
                {
                    path = reader.GetString(2);
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("SQLite did not resolve the frozen backup file.");

        VerifyStandaloneSqliteFile(path);
        await using var file = File.OpenRead(path);
        var digest = await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false);
        if (!Convert.ToHexString(digest).Equals(expectedFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("migration_source_changed");
    }

    /// <summary>Reads the complete physical base table roster, including unmatched application tables.</summary>
    /// <param name="cancellationToken">Cancels catalog inspection.</param>
    /// <returns>Exact physical identities present in the frozen database.</returns>
    internal async Task<ImmutableArray<FederationMigrationTableName>> ReadTablesAsync(CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = _provider switch
        {
            McpDatabaseProviderKind.Sqlite => """
                SELECT '', name
                FROM main.sqlite_schema
                WHERE type = 'table' AND name NOT GLOB 'sqlite_*'
                """,
            McpDatabaseProviderKind.PostgreSql => """
                SELECT namespaces.nspname, tables.relname
                FROM pg_catalog.pg_class AS tables
                INNER JOIN pg_catalog.pg_namespace AS namespaces ON namespaces.oid = tables.relnamespace
                WHERE tables.relkind IN ('r', 'p')
                  AND namespaces.nspname <> 'information_schema'
                  AND substr(namespaces.nspname, 1, 3) <> 'pg_'
                """,
            McpDatabaseProviderKind.SqlServer => """
                SELECT schema_names.name, source_tables.name
                FROM sys.tables AS source_tables
                INNER JOIN sys.schemas AS schema_names ON source_tables.schema_id = schema_names.schema_id
                WHERE source_tables.is_ms_shipped = 0
                """,
            _ => throw new InvalidOperationException("unsupported_provider"),
        };

        var tables = ImmutableArray.CreateBuilder<FederationMigrationTableName>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            tables.Add(new(reader.GetString(0), reader.GetString(1)));

        return [.. tables.OrderBy(table => table.Schema, StringComparer.Ordinal).ThenBy(table => table.Table, StringComparer.Ordinal)];
    }

    /// <summary>Compares the observed physical column roster against the approved source schema.</summary>
    /// <param name="table">Table independently observed in the frozen database.</param>
    /// <param name="expected">Ordered exact column names from the selected provider model.</param>
    /// <param name="cancellationToken">Cancels metadata validation.</param>
    /// <exception cref="InvalidOperationException">A column is missing or has no reviewed disposition.</exception>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
    internal async Task VerifyColumnRosterAsync(
        FederationMigrationTableName table, ImmutableArray<string> expected, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = $"SELECT * FROM {Qualify(table)} WHERE 1 = 0";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var actual = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).Order(StringComparer.Ordinal);
        if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidOperationException($"Unclassified or missing migration columns in '{table.QualifiedName}'.");
    }

    /// <summary>Lists user-defined physical writers that cannot be inferred from the application model.</summary>
    /// <param name="cancellationToken">Cancels physical writer inventory.</param>
    /// <returns>Stable identifiers for database triggers in the frozen source.</returns>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
    internal async Task<ImmutableArray<string>> ReadTriggerWritersAsync(CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = _provider switch
        {
            McpDatabaseProviderKind.Sqlite => """
                SELECT tbl_name, name
                FROM main.sqlite_schema
                WHERE type = 'trigger'
                """,
            McpDatabaseProviderKind.PostgreSql => """
                SELECT namespaces.nspname || '.' || tables.relname, writers.tgname
                FROM pg_catalog.pg_trigger AS writers
                INNER JOIN pg_catalog.pg_class AS tables ON tables.oid = writers.tgrelid
                INNER JOIN pg_catalog.pg_namespace AS namespaces ON namespaces.oid = tables.relnamespace
                WHERE NOT writers.tgisinternal
                  AND namespaces.nspname <> 'information_schema'
                  AND substr(namespaces.nspname, 1, 3) <> 'pg_'
                """,
            McpDatabaseProviderKind.SqlServer => """
                SELECT COALESCE(OBJECT_SCHEMA_NAME(parent_id) + '.' + OBJECT_NAME(parent_id), ''), name
                FROM sys.triggers
                WHERE is_ms_shipped = 0
                """,
            _ => throw new InvalidOperationException("unsupported_provider"),
        };
        var writers = ImmutableArray.CreateBuilder<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            writers.Add($"trigger:{reader.GetString(0)}:{reader.GetString(1)}");

        return writers.ToImmutable();
    }

    /// <summary>Hashes every observed physical table and value under the same source transaction.</summary>
    /// <param name="tables">The independently observed tables and verified physical column rosters.</param>
    /// <param name="cancellationToken">Cancels the scanned snapshot.</param>
    /// <returns>A provider-qualified snapshot digest, independent of the project export filters.</returns>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// Used for database-server snapshots, whose restored content is distinct from the backup file format.</remarks>
    internal async Task<string> ReadContentFingerprintAsync(
        IEnumerable<(FederationMigrationTableName Table, ImmutableArray<string> Columns)> tables,
        CancellationToken cancellationToken)
    {
        var tableHashes = new List<string>();
        foreach (var (table, columns) in tables)
        {
            await using var command = _connection.CreateCommand();
            command.Transaction = _transaction;
            var fields = string.Join(", ", columns.Select(QuoteIdentifier));
            command.CommandText = $"SELECT {fields} FROM {Qualify(table)}";

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var layout = new List<object?> { _provider.ToString(), table.Schema, table.Table };
            for (var index = 0; index < columns.Length; index++)
            {
                layout.Add(columns[index]);
                layout.Add(reader.GetDataTypeName(index));
            }

            var tableIdentity = FederationMigrationRowDigest.HashRow("legacy-source-table-layout-v1", layout);
            var rows = new List<string>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var values = new object[columns.Length];
                if (reader.GetValues(values) != columns.Length)
                    throw new InvalidOperationException($"Could not read the frozen source row in '{table.QualifiedName}'.");

                // The restored snapshot preserves the physical offset even though the project digest normalizes to UTC.
                for (var index = 0; index < values.Length; index++)
                {
                    if (values[index] is DateTimeOffset instant)
                        values[index] = instant.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                }

                rows.Add(FederationMigrationRowDigest.HashRow(tableIdentity, values));
            }

            tableHashes.Add(FederationMigrationRowDigest.HashRow("legacy-source-table-v1",
                [tableIdentity, FederationMigrationRowDigest.HashTable(rows)]));
        }

        return FederationMigrationRowDigest.HashTable(tableHashes);
    }

    /// <summary>Counts frozen source rows before applying an independent project mapping.</summary>
    /// <param name="table">Exact source name returned via catalog inspection.</param>
    /// <param name="cancellationToken">Cancels the provider query.</param>
    /// <returns>The independently observed physical row count.</returns>
    internal async Task<long> CountRowsAsync(
        FederationMigrationTableName table, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        var aggregate = _provider == McpDatabaseProviderKind.SqlServer ? "COUNT_BIG(*)" : "COUNT(*)";
        command.CommandText = $"SELECT {aggregate} FROM {Qualify(table)}";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is long count
            ? count
            : throw new InvalidOperationException("The provider did not return an exact 64-bit row count.");
    }

    /// <summary>Hashes an approved ordered projection from independently read native values.</summary>
    /// <param name="table">Exact source table observed in the frozen catalog.</param>
    /// <param name="schemaIdentity">Versioned identity of this logical projection.</param>
    /// <param name="columns">Column names in the approved logical order.</param>
    /// <param name="scope">Optional approved filter for a project column with exact expected identity.</param>
    /// <param name="cancellationToken">Cancels before the whole table has been inspected.</param>
    /// <returns>The actual row count and canonical typed digest of the physical projection.</returns>
    internal async Task<(long Rows, string Digest)> ReadProjectionAsync(
        FederationMigrationTableName table, string schemaIdentity, ImmutableArray<FederationMigrationColumn> columns,
        FederationMigrationSourceScope? scope, CancellationToken cancellationToken)
    {
        var hashes = new List<string>();
        await foreach (var row in ReadRowsAsync(table, columns, scope, cancellationToken).ConfigureAwait(false))
            hashes.Add(FederationMigrationRowDigest.HashRow(schemaIdentity, row));

        return (hashes.Count, FederationMigrationRowDigest.HashTable(hashes));
    }

    /// <summary>Streams exactly the admitted rows through the provider-specific value projection.</summary>
    /// <param name="table">Exact physical source table.</param>
    /// <param name="columns">Reviewed columns in logical order.</param>
    /// <param name="scope">Optional exact workspace restriction.</param>
    /// <param name="cancellationToken">Cancels the current read-only enumeration.</param>
    /// <param name="keyset">Optional stable primary-key seek and page size.</param>
    /// <param name="parents">Optional bounded foreign-key membership for a selected session graph.</param>
    /// <returns>A separate array of typed values for each admitted row.</returns>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and FR-MCP-182 ac-DifferentIdsSameTodoDetected;
    /// TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
    internal async IAsyncEnumerable<object?[]> ReadRowsAsync(
        FederationMigrationTableName table, ImmutableArray<FederationMigrationColumn> columns,
        FederationMigrationSourceScope? scope, [EnumeratorCancellation] CancellationToken cancellationToken,
        FederationMigrationKeyset? keyset = null, FederationMigrationParentKeys? parents = null)
    {
        if (columns.IsDefaultOrEmpty || columns.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != columns.Length)
            throw new ArgumentException("A distinct, ordered migration projection is required.", nameof(columns));

        await using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        var projection = string.Join(", ", columns.Select(column => $"source_rows.{QuoteIdentifier(column.Name)}"));
        var conditions = new List<string>();
        var selection = projection;
        if (scope is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(scope.WorkspaceId);
            var projectColumn = $"source_rows.{QuoteIdentifier(scope.ProjectColumn)}";
            selection += $", {projectColumn}";
            conditions.Add(keyset is null
                ? $"{projectColumn} = @project_scope"
                : $"{OrdinalText(projectColumn)} = {OrdinalText("@project_scope")}");
            AddParameter(command, "@project_scope", scope.WorkspaceId);
        }

        if (parents is not null)
        {
            if (parents.Ids.Length is < 1 or > 128 || !columns.Any(column => column.Name == parents.Column))
                throw new ArgumentException("A bounded reviewed parent key projection is required.", nameof(parents));

            var parameters = new string[parents.Ids.Length];
            for (var index = 0; index < parameters.Length; index++)
            {
                var parameter = "@parent" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                AddParameter(command, parameter, parents.Ids[index]);
                parameters[index] = parameter;
            }
            conditions.Add($"source_rows.{QuoteIdentifier(parents.Column)} IN ({string.Join(", ", parameters)})");
        }

        var ordering = keyset is null ? "" : BuildKeyset(command, columns, keyset, conditions);
        var predicate = conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions);
        command.CommandText = $"SELECT {selection} FROM {Qualify(table)} AS source_rows{predicate}{ordering}";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // Provider collations can admit keys that differ by case, normalization or trailing spaces.
            if (scope is not null && !string.Equals(reader.GetString(columns.Length), scope.WorkspaceId, StringComparison.Ordinal))
                continue;

            var row = new object?[columns.Length];
            for (var column = 0; column < row.Length; column++)
                row[column] = FederationMigrationRowDigest.ReadProviderValue(reader.GetValue(column), columns[column], _provider);

            yield return row;
        }
    }

    /// <summary>Builds the lexicographic seek predicate and provider-specific row limit.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private string BuildKeyset(DbCommand command, ImmutableArray<FederationMigrationColumn> projection,
        FederationMigrationKeyset page, List<string> conditions)
    {
        if (page.Size <= 0 || page.Keys.IsDefaultOrEmpty || page.Keys.Any(key => !projection.Contains(key)) ||
            page.After.IsDefault || (!page.After.IsEmpty && page.After.Length != page.Keys.Length) ||
            page.After.Any(value => value is null))
            throw new ArgumentException("A source page requires a positive limit and a complete physical key.", nameof(page));

        var ordered = new string[page.Keys.Length];
        var terms = new List<string>();
        var equalities = new List<string>();
        for (var index = 0; index < page.Keys.Length; index++)
        {
            var key = page.Keys[index];
            var column = $"source_rows.{QuoteIdentifier(key.Name)}";
            var parameter = "@seek" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var text = key.ValueKind == FederationMigrationValueKind.Text;
            ordered[index] = text ? OrdinalText(column) : column;
            if (!page.After.IsEmpty)
            {
                var comparison = text ? OrdinalText(parameter) : parameter;
                AddParameter(command, parameter, page.After[index]!);
                var greater = $"{ordered[index]} > {comparison}";
                terms.Add("(" + string.Join(" AND ", equalities.Append(greater)) + ")");
                equalities.Add($"{ordered[index]} = {comparison}");
            }
        }

        if (terms.Count != 0)
            conditions.Add("(" + string.Join(" OR ", terms) + ")");

        AddParameter(command, "@page_size", page.Size);
        var limit = _provider == McpDatabaseProviderKind.SqlServer
            ? " OFFSET 0 ROWS FETCH NEXT @page_size ROWS ONLY"
            : " LIMIT @page_size";
        return " ORDER BY " + string.Join(", ", ordered) + limit;
    }

    /// <summary>Orders exact text keys independently of the default source database collation.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ThreeSourceProviderRoundTrip;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private string OrdinalText(string expression) => _provider switch
    {
        McpDatabaseProviderKind.PostgreSql => $"{expression} COLLATE \"C\"",
        McpDatabaseProviderKind.SqlServer => $"CONVERT(varbinary(max), CONVERT(nvarchar(max), {expression}))",
        _ => $"{expression} COLLATE BINARY",
    };

    /// <summary>Binds key data and page limits independently of SQL identifiers.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private string Qualify(FederationMigrationTableName table) =>
        string.IsNullOrEmpty(table.Schema)
            ? QuoteIdentifier(table.Table)
            : $"{QuoteIdentifier(table.Schema)}.{QuoteIdentifier(table.Table)}";

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await _transaction.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static DbConnection CreateReadConnection(McpDatabaseProviderOptions options) =>
        options.ProviderKind switch
        {
            McpDatabaseProviderKind.Sqlite => OpenFrozenSqlite(options.ConnectionString),
            McpDatabaseProviderKind.PostgreSql => new NpgsqlConnection(new NpgsqlConnectionStringBuilder(options.ConnectionString)
            {
                Pooling = false,
            }.ConnectionString),
            McpDatabaseProviderKind.SqlServer => new SqlConnection(new SqlConnectionStringBuilder(options.ConnectionString)
            {
                Pooling = false,
            }.ConnectionString),
            _ => throw new InvalidOperationException("unsupported_provider"),
        };

    /// <summary>Configures a frozen, standalone SQLite file without opening WAL or shared-memory files.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// The caller supplies a quiesced backup, and the planner checks its physical SHA-256 before and after inspection.</remarks>
    private static SqliteConnection OpenFrozenSqlite(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var fileName = Path.GetFullPath(builder.DataSource);
        VerifyStandaloneSqliteFile(fileName);
        var uri = new Uri(fileName);
        builder.DataSource = uri.AbsoluteUri + "?immutable=1";
        builder.Mode = SqliteOpenMode.ReadOnly;
        builder.Pooling = false;
        return new SqliteConnection(builder.ConnectionString);
    }

    private static void VerifyStandaloneSqliteFile(string path)
    {
        if (!File.Exists(path) || File.Exists(path + "-wal") ||
            File.Exists(path + "-shm") || File.Exists(path + "-journal"))
            throw new InvalidOperationException("SQLite migration requires a complete standalone frozen backup file.");
    }

    private static async Task VerifyReadOnlyDatabaseAsync(
        McpDatabaseProviderKind provider, DbConnection connection, CancellationToken cancellationToken)
    {
        if (provider != McpDatabaseProviderKind.SqlServer)
            return;

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONVERT(nvarchar(32), DATABASEPROPERTYEX(DB_NAME(), 'Updateability'))";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is not string state || !state.Equals("READ_ONLY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("SQL Server migration requires a read-only frozen source database.");
    }

    private string QuoteIdentifier(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _provider == McpDatabaseProviderKind.SqlServer
            ? "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]"
            : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
