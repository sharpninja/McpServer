using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Storage;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Binds verified operational backups and audit reconciliation to native independent stores.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
[Trait("Category", "Integration")]
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class Phase3RecoveryOperationalBackupTests
{
    /// <summary>Restores SQLite and SQL Server backups and verifies exact audit receipts and replay behavior.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.
    /// The hub receiver and SQL Server restore database belong to this fixture.</remarks>
    [Fact]
    public Task RecoveryKeepsOperationalStoresAtTheSameQuiescedBoundary() =>
        Phase3FrozenServerSourceTests.WithSqlServerFixtureAsync(
            (identity, open, _, token) => CheckOperationalBackupAsync(identity, open, token),
            TestContext.Current.CancellationToken);

    /// <summary>Arranges independent native witnesses and checks them after production capture and restore.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task CheckOperationalBackupAsync(McpDatabaseProviderOptions identity, Func<DbConnection> openIdentity,
        CancellationToken token)
    {
        var root = Directory.CreateTempSubdirectory("qbrain-phase3-operational-");
        try
        {
            var controlPath = Path.Combine(root.FullName, "control.sqlite");
            var hubPath = Path.Combine(root.FullName, "hub.sqlite");
            var boundary = Guid.NewGuid().ToString("N");
            await using var origin = BuildControl(controlPath);
            await using var hub = BuildControl(hubPath);
            await using var controlScope = origin.CreateAsyncScope();
            var control = controlScope.ServiceProvider.GetRequiredService<McpDbContext>();
            await control.Database.MigrateAsync(token);
            await using (var hubScope = hub.CreateAsyncScope())
                await hubScope.ServiceProvider.GetRequiredService<McpDbContext>().Database.MigrateAsync(token);

            await using (var store = openIdentity())
            {
                await store.OpenAsync(token);
                await ReadAsync(store, """
                    CREATE TABLE dbo.IdentityRecoveryFixture (Id int PRIMARY KEY, Name nvarchar(60), Reserved nvarchar(60) NULL);
                    INSERT INTO dbo.IdentityRecoveryFixture VALUES (1, N'Identité', NULL);
                    """, token);
            }

            var project = Guid.NewGuid();
            var sourceLedger = origin.GetRequiredService<FederationAuditLedger>();
            var hubLedger = hub.GetRequiredService<FederationAuditLedger>();
            var delivered = await WriteAuditAsync(sourceLedger, project, "T1", token);
            var pending = await WriteAuditAsync(sourceLedger, project, "T2", token);
            var deliveredReceipt = await hubLedger.ReceiveAsync(delivered, token);
            await sourceLedger.AcknowledgeAsync(delivered, deliveredReceipt, token);
            Assert.Equal(pending, Assert.Single(await sourceLedger.ReadOutboxAsync(project, "LG", token)));

            var output = Directory.CreateDirectory(Path.Combine(root.FullName, "recovery"));
            using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Mcp:IdentityServer:ConnectionString"] = identity.ConnectionString }).Build();
            var observedBoundary = false;
            var captured = await FederationRecoveryOperationalBackup.CaptureAsync(control, configuration, output.FullName,
                boundary, async ct =>
                {
                    var writerSettings = new SqliteConnectionStringBuilder
                    {
                        DataSource = controlPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 1,
                    };
                    await using var sqliteWriter = new SqliteConnection(writerSettings.ConnectionString);
                    await sqliteWriter.OpenAsync(ct);
                    var sqliteBlocked = await Assert.ThrowsAsync<SqliteException>(() =>
                        ReadAsync(sqliteWriter, "UPDATE DataAuditLogs SET Action = 'unexpected'", ct));
                    Assert.Equal(5, sqliteBlocked.SqliteErrorCode);

                    await using var sqlWriter = openIdentity();
                    await sqlWriter.OpenAsync(ct);
                    var sqlBlocked = await Assert.ThrowsAsync<SqlException>(() => ReadAsync(sqlWriter,
                        "SET LOCK_TIMEOUT 1000; UPDATE dbo.IdentityRecoveryFixture SET Name = 'unexpected'", ct));
                    Assert.Equal(1222, sqlBlocked.Number);
                    observedBoundary = true;
                }, token);
            Assert.True(observedBoundary);
            Assert.Equal(boundary, captured.Boundary);
            // Two intents, two committed origin records, one acknowledgement and the implicit workspace registration audit.
            Assert.Equal(6L, captured.AuditRows);
            Assert.Equal(0L, captured.OutboxRows);
            Assert.Equal(captured.ControlAndAuditSha256,
                await FederationMigrationAdministration.ReadFileHashAsync(captured.ControlAndAuditPath, token));

            // Reconcile against a writable copy so the checksum-verified backup stays immutable.
            var restoredControl = Path.Combine(root.FullName, "restored-control.sqlite");
            File.Copy(captured.ControlAndAuditPath, restoredControl);
            await using var restore = BuildControl(restoredControl);
            await using (var restoredScope = restore.CreateAsyncScope())
            {
                var restoredContext = restoredScope.ServiceProvider.GetRequiredService<McpDbContext>();
                var restoredAuditTypes = await restoredContext.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
                    .Select(row => row.SourceType).ToArrayAsync(token);
                Assert.Equal(new[]
                {
                    "FederationAuditIntent", "FederationAuditIntent", "FederationAuditLedger", "FederationAuditLedger",
                    "FederationAuditReceipt", "McpDbContext",
                }, restoredAuditTypes.Order(StringComparer.Ordinal));
            }

            var restoredLedger = restore.GetRequiredService<FederationAuditLedger>();
            Assert.Equal(new[] { delivered, pending }, await restoredLedger.ReadAsync(project, "LG", token));
            var resend = Assert.Single(await restoredLedger.ReadOutboxAsync(project, "LG", token));
            Assert.Equal(pending, resend);
            var acknowledgement = await hubLedger.ReceiveAsync(resend, token);
            Assert.Equal(acknowledgement, await hubLedger.ReceiveAsync(resend, token));
            await restoredLedger.AcknowledgeAsync(resend, acknowledgement, token);
            Assert.Empty(await restoredLedger.ReadOutboxAsync(project, "LG", token));
            Assert.Equal(new[] { delivered, pending }, await hubLedger.ReadAsync(project, "LG", token));
            Assert.Equal(pending, Assert.Single(await sourceLedger.ReadOutboxAsync(project, "LG", token)));

            Assert.Equal(captured.IdentitySha256,
                await FederationMigrationAdministration.ReadFileHashAsync(captured.IdentityPath, token));
            await AssertIdentityRestoreAsync(identity.ConnectionString, captured.IdentityPath, output.FullName, token);
            Assert.Equal(captured.ControlAndAuditSha256,
                await FederationMigrationAdministration.ReadFileHashAsync(captured.ControlAndAuditPath, token));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Creates a control DI provider for standard SQLite ledger reads and writes.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    /// <remarks>2026-12-21: TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains. Reused for a manifest's restored working copy.</remarks>
    internal static ServiceProvider BuildControl(string path)
    {
        var services = new ServiceCollection();
        var sqlite = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
        services.AddDbContext<McpDbContext>(options => McpDatabaseProviderFactory.Configure(options,
            McpDatabaseProviderFactory.CreateOptions("sqlite", sqlite.ConnectionString)));
        services.AddSingleton<FederationAuditLedger>();
        services.AddSingleton<FederationIdentityStore>();
        return services.BuildServiceProvider();
    }

    /// <summary>Records an exact durable origin intent and its committed receipt.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    /// <remarks>2026-12-21: TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains. Reused by the complete manifest fixture.</remarks>
    internal static async Task<FederationAuditRecord> WriteAuditAsync(FederationAuditLedger ledger, Guid project, string entity,
        CancellationToken token)
    {
        const string payload = """{"fixture":"retained exact payload"}""";
        var record = new FederationAuditRecord("LG", Guid.NewGuid(), project, "todo", entity, 0, DateTimeOffset.UnixEpoch,
            "fixture-owner", "update", 1, FederationAuditRecord.HashPayload(payload), payload);
        var intent = await ledger.PrepareAsync(record, "main", "initial", "changed", token);
        await ledger.ConfirmAsync(intent, token);
        return intent.Record;
    }

    /// <summary>Restores the native IdentityServer backup to a unique disposable catalog and reads typed rows.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task AssertIdentityRestoreAsync(string original, string path, string directory, CancellationToken token)
    {
        var value = await ReadRestoredIdentityAsync(original, path, directory,
            "dbo.IdentityRecoveryFixture WHERE Id = 1 AND Reserved IS NULL", "Name", token);
        Assert.Equal("Identité", value);
    }

    /// <summary>Restores a fixture-owned identity backup and returns the selected independently authored witness.</summary>
    /// <remarks>2026-12-21: TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains. Reuse the native restore for the complete manifest.</remarks>
    internal static async Task<object?> ReadRestoredIdentityAsync(string original, string path, string directory,
        string tableAndCondition, string field, CancellationToken token)
    {
        var settings = new SqlConnectionStringBuilder(original) { InitialCatalog = "master", Pooling = false };
        await using var sql = new SqlConnection(settings.ConnectionString);
        await sql.OpenAsync(token);
        await using var command = sql.CreateCommand();
        command.CommandText = "RESTORE FILELISTONLY FROM DISK = @path";
        command.Parameters.AddWithValue("@path", path);
        var files = new List<(string LogicalName, string Type)>();
        await using (var rows = await command.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
                files.Add((rows.GetString(rows.GetOrdinal("LogicalName")), rows.GetString(rows.GetOrdinal("Type"))));
        }

        Assert.Equal(2, files.Count);
        var name = "qbrain_phase3_restored_" + Guid.NewGuid().ToString("N");
        var destination = files.Select(file => $"MOVE {SqlText(file.LogicalName)} TO {SqlText(Path.Combine(directory, name + file.Type))}");
        command.CommandText = $"RESTORE DATABASE [{name}] FROM DISK = @path WITH CHECKSUM, {string.Join(", ", destination)}";
        await command.ExecuteNonQueryAsync(token);
        try
        {
            return await ReadAsync(sql, $"SELECT {field} FROM [{name}].{tableAndCondition}", token);
        }
        finally
        {
            await ReadAsync(sql, $"DROP DATABASE [{name}]", CancellationToken.None);
        }

        static string SqlText(string value) => "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    /// <summary>Executes fixed SQL against a fixture-owned disposable store.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<object?> ReadAsync(DbConnection connection, string statement, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = statement;
        return await command.ExecuteScalarAsync(token);
    }
}