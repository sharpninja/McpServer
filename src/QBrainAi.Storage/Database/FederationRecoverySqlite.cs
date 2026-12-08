using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Verified portable materialization of one quiesced Dolt working set.</summary>
/// <param name="Branch">Exact local Dolt branch.</param>
/// <param name="Head">Committed branch head before and after capture.</param>
/// <param name="WorkingRoot">Dolt root including uncommitted rows.</param>
/// <param name="SqlitePath">Fresh SQLite artifact.</param>
/// <param name="SqliteSha256">SHA-256 of the independently reopened artifact.</param>
/// <param name="Tables">Per-table counts and typed hashes verified on both providers.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationRecoveryBranchReceipt(string Branch, string Head, string WorkingRoot, string SqlitePath,
    string SqliteSha256, ImmutableArray<FederationSeedTableVerification> Tables);

/// <summary>Writes and verifies the compatible SQLite view of a captured Dolt branch.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. The owning caller holds branch write admission through archive and backup capture.</remarks>
internal static class FederationRecoverySqlite
{
    /// <summary>Exports the branch's actual working rows and verifies the closed SQLite artifact.</summary>
    /// <param name="route">Existing route pinned to the quiesced branch.</param>
    /// <param name="path">Output SQLite path that must be absent.</param>
    /// <param name="todosOnly">Whether to materialize only TODO tables and their relational dependencies.</param>
    /// <param name="aliases">Existing permanent alias receipts captured at the same boundary.</param>
    /// <param name="cancellationToken">Cancels capture without issuing a verified receipt.</param>
    /// <returns>Branch identity and exact, verified content receipts.</returns>
    internal static async Task<FederationRecoveryBranchReceipt> ExportAsync(FederationProjectRoute route, string path, bool todosOnly,
        IReadOnlyList<DataAuditLogEntity> aliases, CancellationToken cancellationToken)
    {
        if (!todosOnly && route.SchemaVersion != FederationProjectRoute.SeedRecoverySchema)
            throw new InvalidOperationException("incompatible_schema");

        await using var source = route.CreateUntrackedContext();
        var mapped = source.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables.ToArray();
        await source.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var dolt = (MySqlConnection)source.Database.GetDbConnection();
        var physical = await FederationSeedExecutor.ReadCatalogAsync(dolt, cancellationToken).ConfigureAwait(false);
        physical.ExceptWith(["qbrain_seed_attempt", "qbrain_seed_batch"]);
        if (!physical.SetEquals(mapped.Select(table => table.Name)))
            throw new InvalidOperationException("incompatible_schema");

        await DoltMigrationSchema.VerifyProjectColumnsAsync(dolt, mapped, cancellationToken).ConfigureAwait(false);
        await DoltSchemaKeys.VerifyInstalledAsync(dolt, mapped, cancellationToken).ConfigureAwait(false);
        var (head, root) = await ReadBoundaryAsync(dolt, cancellationToken).ConfigureAwait(false);
        var selected = mapped.Where(table => !todosOnly || table.Name.StartsWith("Todo", StringComparison.Ordinal))
            .Select(table => table.Name).ToHashSet(StringComparer.Ordinal);
        if (todosOnly)
        {
            // A compatible subset includes the principal tables needed to validate the selected links.
            foreach (var table in mapped.Where(table => selected.Contains(table.Name)).ToArray())
                SelectParents(table);
        }

        var tables = mapped.Where(table => selected.Contains(table.Name)).OrderBy(table => table.Name, StringComparer.Ordinal)
            .Select(table => (table.Name, Columns: table.Columns.Select(column => column.Name).Order(StringComparer.Ordinal)
                .Select(name => FederationSeedModelCatalog.BindColumn(table, name)).ToImmutableArray())).ToArray();
        await using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            // Reserve the artifact before SQLite opens it and never reuse an existing path.
        }

        var sqlite = new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, ForeignKeys = true, Pooling = false,
        };
        var expected = ImmutableArray.CreateBuilder<FederationSeedTableVerification>(tables.Length);
        await using (var output = OpenSqlite(sqlite, route.ProjectId))
        {
            await output.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            await output.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var target = (SqliteConnection)output.Database.GetDbConnection();
            // 2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites, ac-FullProjectRecoveryPreservesAllDomains;
            // TEST-MCP-235. SQLite restores its workspace foreign keys with a disabled local registration.
            // The authored portable values, when included, are filled from the branch below.
            var projectId = route.ProjectId.ToString("D");
            var defaults = new WorkspaceEntity();
            await output.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Workspaces (WorkspaceId, WorkspacePath, Name, TodoPath, IsPrimary, IsEnabled,
                    CurrentRequirementLayerKey, DateTimeCreated, DateTimeModified, IsDeleted)
                VALUES ({projectId}, {projectId}, {defaults.Name}, {defaults.TodoPath}, 0, 0,
                    {defaults.CurrentRequirementLayerKey}, {DateTimeOffset.UnixEpoch}, {DateTimeOffset.UnixEpoch}, 0)
                """, cancellationToken).ConfigureAwait(false);
            if (selected.Contains(FederationPromotedSession.TableName))
            {
                await output.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE PromotedSessionSnapshots (
                        WorkspaceId TEXT NOT NULL, OriginNodeId TEXT NOT NULL, SourceType TEXT NOT NULL,
                        SessionId TEXT NOT NULL, `Rows` INTEGER NOT NULL, PayloadHash TEXT NOT NULL, Payload BLOB NOT NULL,
                        PRIMARY KEY (WorkspaceId, OriginNodeId, SourceType, SessionId)
                    )
                    """, cancellationToken).ConfigureAwait(false);
            }

            await using (var transaction = target.BeginTransaction())
            {
                await using var setup = target.CreateCommand();
                setup.Transaction = transaction;
                setup.CommandText = "PRAGMA defer_foreign_keys=ON";
                await setup.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                foreach (var table in tables)
                {
                    await using var insert = target.CreateCommand();
                    insert.Transaction = transaction;
                    var names = string.Join(", ", table.Columns.Select(column => FederationSeedBatchStore.Quote(column.Name)));
                    var parameters = Enumerable.Range(0, table.Columns.Length)
                        .Select(index => "@v" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
                    foreach (var parameter in parameters)
                        insert.Parameters.AddWithValue(parameter, DBNull.Value);
                    var tableName = FederationSeedBatchStore.Quote(table.Name);
                    if (table.Name == FederationPortableWorkspace.TableName)
                    {
                        var assignments = table.Columns.Zip(parameters)
                            .Select(pair => $"{FederationSeedBatchStore.Quote(pair.First.Name)} = {pair.Second}");
                        insert.CommandText = $"UPDATE {tableName} SET {string.Join(", ", assignments)} WHERE WorkspaceId = @project";
                        insert.Parameters.AddWithValue("@project", projectId);
                    }
                    else
                    {
                        insert.CommandText = $"INSERT INTO {tableName} ({names}) VALUES ({string.Join(", ", parameters)})";
                    }
                    expected.Add(await MeasureAsync(dolt, McpDatabaseProviderKind.Dolt, route.ProjectId, table.Name, table.Columns,
                        insert, cancellationToken).ConfigureAwait(false));
                }

                await VerifyForeignKeysAsync(target, transaction, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            output.DataAuditLogs.AddRange(aliases);
            await output.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await using var finish = target.CreateCommand();
            finish.CommandText = "PRAGMA journal_mode=DELETE";
            if (!Equals("delete", await finish.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)))
                throw new InvalidOperationException("migration_verification_failed");
        }

        sqlite.Mode = SqliteOpenMode.ReadOnly;
        await using (var reopened = OpenSqlite(sqlite, route.ProjectId))
        {
            await reopened.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var target = reopened.Database.GetDbConnection();
            foreach (var (table, columns) in tables)
            {
                var actual = await MeasureAsync(target, McpDatabaseProviderKind.Sqlite, route.ProjectId, table, columns,
                    null, cancellationToken).ConfigureAwait(false);
                if (actual != expected.Single(item => item.Table == table))
                    throw new InvalidOperationException("migration_verification_failed");
            }

            await VerifySqliteAsync(reopened, aliases, cancellationToken).ConfigureAwait(false);
        }

        if ((head, root) != await ReadBoundaryAsync(dolt, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("migration_source_changed");

        await using var bytes = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(bytes, cancellationToken).ConfigureAwait(false));
        return new(route.Branch, head, root, path, hash, expected.MoveToImmutable());

        void SelectParents(ITable table)
        {
            foreach (var parent in table.ForeignKeyConstraints.Select(key => key.PrincipalTable))
            {
                if (selected.Add(parent.Name))
                    SelectParents(parent);
            }
        }
    }

    /// <summary>Opens the branch export using the standard application SQLite schema and retained project key.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static McpDbContext OpenSqlite(SqliteConnectionStringBuilder sqlite, Guid projectId)
    {
        var options = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(options, McpDatabaseProviderFactory.CreateOptions("sqlite", sqlite.ConnectionString));
        var context = new McpDbContext(options.Options);
        context.OverrideWorkspaceId(projectId.ToString("D"));
        return context;
    }

    /// <summary>Captures the immutable head and separate working root through the exact branch connection.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    internal static async Task<(string Head, string WorkingRoot)> ReadBoundaryAsync(
        MySqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DOLT_HASHOF('HEAD'), DOLT_HASHOF_DB('WORKING')";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("migration_verification_failed");

        return (reader.GetString(0), reader.GetString(1));
    }

    /// <summary>Measures actual provider values and optionally inserts the original canonical values into SQLite.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task<FederationSeedTableVerification> MeasureAsync(DbConnection connection, McpDatabaseProviderKind provider,
        Guid projectId, string table, ImmutableArray<FederationMigrationColumn> columns, SqliteCommand? insert,
        CancellationToken cancellationToken)
    {
        var fields = string.Join(", ", columns.Select(column =>
        {
            var name = FederationSeedBatchStore.Quote(column.Name);
            return provider == McpDatabaseProviderKind.Dolt && column.ValueKind == FederationMigrationValueKind.Boolean
                ? $"CAST({name} AS SIGNED)" : name;
        }));
        await using var command = connection.CreateCommand();
        // The SQLite migrations seed a blank-key global workspace registration for the legacy model.
        // Only the exact project registration is authored. Other nonblank keys still fail scope verification.
        var authoredScope = provider == McpDatabaseProviderKind.Sqlite && table == FederationPortableWorkspace.TableName
            ? " WHERE WorkspaceId <> ''"
            : "";
        command.CommandText = $"SELECT {fields} FROM {FederationSeedBatchStore.Quote(table)}{authoredScope}";
        var workspaceIndex = Array.FindIndex(columns.ToArray(), column => column.Name == nameof(WorkspaceEntity.WorkspaceId));
        var project = projectId.ToString("D");
        var typed = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var row = new object?[columns.Length];
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            for (var index = 0; index < columns.Length; index++)
                row[index] = FederationMigrationRowDigest.ReadProviderValue(reader.GetValue(index), columns[index], provider);

            if (workspaceIndex >= 0 && !Equals(project, row[workspaceIndex]))
                throw new InvalidOperationException("invalid_migration_scope");

            typed.Add(FederationMigrationRowDigest.HashRow($"phase3-recovery:{table}:1", row));
            if (insert is null)
                continue;

            for (var index = 0; index < columns.Length; index++)
                insert.Parameters[index].Value = row[index] ?? DBNull.Value;

            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return new(table, typed.Count, FederationMigrationRowDigest.HashTable(typed));
    }

    /// <summary>Rejects a broken dependency and identifies its table pair without printing row data.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task VerifyForeignKeysAsync(DbConnection connection, DbTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = "PRAGMA foreign_key_check";
        await using var violations = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await violations.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("migration_verification_failed",
                new InvalidOperationException($"Recovery foreign key mismatch: {violations.GetString(0)} -> {violations.GetString(2)}."));
        }
    }

    /// <summary>Checks physical integrity, foreign keys, retained alias identities and normal SQLite application reads.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task VerifySqliteAsync(
        McpDbContext context, IReadOnlyList<DataAuditLogEntity> aliases, CancellationToken cancellationToken)
    {
        await using var check = context.Database.GetDbConnection().CreateCommand();
        check.CommandText = "PRAGMA integrity_check";
        if (!Equals("ok", await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)))
            throw new InvalidOperationException("migration_verification_failed");

        await VerifyForeignKeysAsync(context.Database.GetDbConnection(), null, cancellationToken).ConfigureAwait(false);

        var actual = await context.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Select(row => new { row.AuditId, row.WorkspaceId, row.SourceType, row.EntityKind, row.EntityKey, row.Actor,
                row.Action, row.RequestId, row.OccurredAtUtc })
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var expected = aliases.Select(row => new { row.AuditId, row.WorkspaceId, row.SourceType, row.EntityKind, row.EntityKey,
            row.Actor, row.Action, row.RequestId, row.OccurredAtUtc });
        if (!actual.OrderBy(row => row.AuditId, StringComparer.Ordinal)
            .SequenceEqual(expected.OrderBy(row => row.AuditId, StringComparer.Ordinal)))
            throw new InvalidOperationException("migration_verification_failed");

        await context.TodoItems.AsNoTracking().OrderBy(row => row.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        await context.Requirements.AsNoTracking().OrderBy(row => row.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        await context.UseCases.AsNoTracking().OrderBy(row => row.UseCaseId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        await context.Memories.AsNoTracking().OrderBy(row => row.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        await context.Workspaces.AsNoTracking().OrderBy(row => row.WorkspaceId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }
}