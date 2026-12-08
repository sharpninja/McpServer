using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Files and verification evidence for the unversioned databases owned by a recovery boundary.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationRecoveryOperationalReceipt(string Boundary, string ControlAndAuditPath,
    string ControlAndAuditSha256, string IdentityPath, string IdentitySha256, long AuditRows, long OutboxRows);

/// <summary>Captures the SQLite control and SQL Server IdentityServer stores under the same project boundary.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.
/// The supported lab control store owns both the audit ledger and outbox. IdentityServer has its own native backup.</remarks>
internal static class FederationRecoveryOperationalBackup
{
    /// <summary>Holds write admission across the project, control and IdentityServer captures and verification.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    internal static async Task<FederationRecoveryOperationalReceipt> CaptureAsync(McpDbContext control,
        IConfiguration configuration, string directory, string boundary,
        Func<CancellationToken, Task> captureProject, CancellationToken cancellationToken)
    {
        if (control.ProjectRoute is not null || control.Database.GetDbConnection() is not SqliteConnection sqlite)
            throw new InvalidOperationException("migration_control_store_unavailable");

        var sqliteSettings = new SqliteConnectionStringBuilder(sqlite.ConnectionString)
        {
            Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        };
        await using var guard = new SqliteConnection(sqliteSettings.ConnectionString);
        await guard.OpenAsync(cancellationToken).ConfigureAwait(false);
        // BEGIN IMMEDIATE reserves the existing file's writer slot, including in WAL mode. Backup uses a different reader.
        await using var sqliteAdmission = guard.BeginTransaction(deferred: false);

        var identityOptions = configuration.GetSection(IdentityServerOptions.SectionName).Get<IdentityServerOptions>() ?? new();
        var identitySettings = IdentityServerExtensions.ResolveIdentityConnectionString(configuration, identityOptions);
        await using var identity = new SqlConnection(identitySettings);
        await identity.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var identityAdmission = (SqlTransaction)await identity
            .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        await LockIdentityTablesAsync(identity, identityAdmission, cancellationToken).ConfigureAwait(false);

        var controlPath = Path.Combine(directory, "control-audit.sqlite");
        var identityPath = Path.Combine(directory, "identity-server.bak");
        sqliteSettings.Mode = SqliteOpenMode.ReadOnly;
        await using var original = new SqliteConnection(sqliteSettings.ConnectionString);
        await original.OpenAsync(cancellationToken).ConfigureAwait(false);
        await WorkspacePathRekey.BackupAsync(original, controlPath, cancellationToken, string.Empty).ConfigureAwait(false);
        sqliteSettings.DataSource = controlPath;
        await using var copied = new SqliteConnection(sqliteSettings.ConnectionString);
        await copied.OpenAsync(cancellationToken).ConfigureAwait(false);
        await VerifyControlAsync(original, copied, cancellationToken).ConfigureAwait(false);

        await using var backupConnection = new SqlConnection(identitySettings);
        await backupConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await WorkspacePathRekey.BackupAsync(backupConnection, identityPath, cancellationToken, string.Empty).ConfigureAwait(false);

        await captureProject(cancellationToken).ConfigureAwait(false);
        return new(boundary, controlPath,
            await FederationMigrationAdministration.ReadFileHashAsync(controlPath, cancellationToken).ConfigureAwait(false),
            identityPath, await FederationMigrationAdministration.ReadFileHashAsync(identityPath, cancellationToken).ConfigureAwait(false),
            await ReadCountAsync(copied, "SELECT COUNT(*) FROM DataAuditLogs", cancellationToken).ConfigureAwait(false),
            await ReadCountAsync(copied, "SELECT COUNT(*) FROM FederationOutbox", cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Acquires shared table locks that keep SQL Server IdentityServer writes outside the capture.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task LockIdentityTablesAsync(SqlConnection connection, SqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string inventory = """
            SELECT QUOTENAME(s.name) + '.' + QUOTENAME(t.name)
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0
            ORDER BY s.name, t.name
            """;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = inventory;
        var tables = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                tables.Add(reader.GetString(0));
        }

        if (tables.Count == 0)
            throw new InvalidOperationException("migration_identity_store_unavailable");

        foreach (var table in tables)
        {
            // Both identifiers were quoted from the engine's catalog. HOLDLOCK keeps the table lock until disposal.
            command.CommandText = $"SELECT COUNT_BIG(*) FROM {table} WITH (TABLOCK, HOLDLOCK)";
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        command.CommandText = inventory;
        await using var actual = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        foreach (var table in tables)
        {
            if (!await actual.ReadAsync(cancellationToken).ConfigureAwait(false) || actual.GetString(0) != table)
                throw new InvalidOperationException("migration_source_changed");
        }

        if (await actual.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("migration_source_changed");
    }

    /// <summary>Reopens the control backup and verifies its relational integrity and every audit and outbox row.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task VerifyControlAsync(SqliteConnection original, SqliteConnection copied,
        CancellationToken cancellationToken)
    {
        await using var check = copied.CreateCommand();
        check.CommandText = "PRAGMA integrity_check";
        if (!Equals("ok", await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)))
            throw new InvalidOperationException("migration_verification_failed");

        check.CommandText = "PRAGMA foreign_key_check";
        if (await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
            throw new InvalidOperationException("migration_verification_failed");

        foreach (var query in new[]
        {
            "SELECT * FROM DataAuditLogs ORDER BY AuditId",
            "SELECT * FROM FederationOutbox ORDER BY Sequence",
            "SELECT * FROM TodoAuditHistory ORDER BY WorkspaceId, AuditId",
        })
        {
            if (!string.Equals(await ReadRowsHashAsync(original, query, cancellationToken).ConfigureAwait(false),
                    await ReadRowsHashAsync(copied, query, cancellationToken).ConfigureAwait(false), StringComparison.Ordinal))
                throw new InvalidOperationException("migration_verification_failed");
        }
    }

    /// <summary>Hashes byte-exact native SQLite row values, including compressed receipt payloads.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<string> ReadRowsHashAsync(DbConnection connection, string query, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = query;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<string>();
        var fields = new object[reader.FieldCount];
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            reader.GetValues(fields);
            rows.Add(FederationMigrationRowDigest.HashRow("phase3-operational-backup-row-v1",
                fields.Select(field => field is DBNull ? null : field)));
        }

        return FederationMigrationRowDigest.HashTable(rows);
    }

    /// <summary>Gets an independently observed row count from the reopened SQLite file.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<long> ReadCountAsync(SqliteConnection connection, string query, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = query;
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("migration_verification_failed"));
    }
}