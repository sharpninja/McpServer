using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Exercises automatic seed audit backfill from an exact registered source through the normal migration entry.</summary>
/// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class SeedHistoricalAuditDeliveryTests
{
    /// <summary>Verifies persistent audit delivery after seed verification, exact readback and retry without an extra migration call.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task VerifiedSeedQueuesExactOriginalAuditForNormalDelivery()
    {
        const string origin = "node-seed";
        const string originalTodo = "LEGACY-7";
        const string source = "Mcp:Federation:Migration:Sources:archive:";
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("fed-seed-audit-");
        using var target = new DoltNativeMigrationProbe();
        using var active = new DoltNativeMigrationProbe();
        try
        {
            var workspace = Path.Combine(root.FullName, "atlas");
            var sourcePath = Path.Combine(root.FullName, "frozen.sqlite");
            var connection = Sqlite(sourcePath);
            var provider = McpDatabaseProviderFactory.CreateOptions("sqlite", connection);
            await Phase3HistoricalAuditPreparationTests.CreateSourceAsync(provider, cancellationToken, workspace, originalTodo);
            await using (var frozen = new SqliteConnection(connection))
            {
                await frozen.OpenAsync(cancellationToken);
                await using var checkpoint = frozen.CreateCommand();
                checkpoint.CommandText = "PRAGMA journal_mode=DELETE";
                Assert.Equal("delete", await checkpoint.ExecuteScalarAsync(cancellationToken));
            }

            var sourceRead = new SqliteConnectionStringBuilder(connection) { Mode = SqliteOpenMode.ReadOnly };
            var original = await Phase3HistoricalAuditPreparationTests.ReadOriginalAsync(sourceRead.ConnectionString,
                cancellationToken, workspace, origin);
            Assert.Equal(120, original.Length);
            var fingerprint = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(sourcePath, cancellationToken)));
            var project = Guid.NewGuid();
            var route = new FederationProjectRoute(project, origin, "owner", workspace, FederationProjectRoute.SeedRecoverySchema,
                "main", active.ConnectionString, "AA");
            await using var activeConnection = new MySqlConnection(active.ConnectionString);
            await activeConnection.OpenAsync(cancellationToken);
            var activeHead = await FederationSeedExecutor.ScalarAsync(activeConnection, "SELECT HASHOF('HEAD')", cancellationToken);
            var migration = Guid.NewGuid();
            var configured = new Dictionary<string, string?>
            {
                ["Mcp:Federation:Enabled"] = "true",
                ["Mcp:Federation:Role"] = "LocalProxy",
                ["Mcp:Federation:HubGatewayOrigin"] = "https://localhost/",
                ["Mcp:Federation:HubGatewayCertificateSha256"] = new string('A', 64),
                [$"Mcp:Federation:Migration:Targets:{project:D}:ConnectionName"] = "Target",
                ["ConnectionStrings:Target"] = target.ConnectionString,
                ["ConnectionStrings:Source"] = connection,
                [$"{source}ProjectId"] = project.ToString("D"),
                [$"{source}WorkspaceId"] = WorkspaceIdentity.GetStorageKey(workspace),
                [$"{source}Provider"] = "sqlite",
                [$"{source}OriginNodeId"] = origin,
                [$"{source}ConnectionName"] = "Source",
                [$"{source}BackupPath"] = sourcePath,
                [$"{source}BackupFingerprint"] = fingerprint,
                [$"{source}TransformationRevision"] = "seed-audit-native-v1",
                [$"{source}WriterInventory:0"] = "McpDbContext.SaveChanges",
                [$"{source}WriterPolicies:0:Writer"] = "McpDbContext.SaveChanges",
                [$"{source}WriterPolicies:0:Disposition"] = "Operational",
                [$"{source}WriterPolicies:0:Reason"] = "The frozen writer stays on the original source",
            };
            using var settings = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(configured).Build();
            var localServices = AuditServices(Path.Combine(root.FullName, "origin.sqlite"));
            await using var local = localServices.BuildServiceProvider();
            await using var hub = AuditServices(Path.Combine(root.FullName, "hub.sqlite")).BuildServiceProvider();
            var ledger = await InitializeAsync(local, cancellationToken);
            var receiver = await InitializeAsync(hub, cancellationToken);
            var plan = new FederationMigrationPlanRequest(migration, project, "archive");
            var manifest = await FederationMigrationAdministration.PlanAsync(plan, route, settings, cancellationToken);
            var request = new FederationMigrationExecutionRequest(migration, project, "archive", manifest.ManifestHash, fingerprint);

            var copied = await FederationMigrationAdministration.ExecuteAsync("run", request, route, settings, ledger, cancellationToken);
            Assert.Equal("copied", copied.State);
            Assert.Empty(await ledger.ReadOutboxAsync(project, origin, cancellationToken));

            var verified = await FederationMigrationAdministration.ExecuteAsync("verify", request, route, settings, ledger, cancellationToken);
            Assert.Equal("verified", verified.State);
            Assert.NotEqual(copied.TargetHead, verified.TargetHead);
            var preparation = Assert.IsType<FederationHistoricalAuditPreparation>(verified.HistoricalAudit);
            Assert.Equal((100L, 20L), (preparation.TodoRows, preparation.GenericRows));

            await using var restarted = localServices.BuildServiceProvider();
            var restoredLedger = restarted.GetRequiredService<FederationAuditLedger>();
            var outbound = await restoredLedger.ReadOutboxAsync(project, origin, cancellationToken);
            Assert.Equal(120, outbound.Count);

            var scopes = restarted.GetRequiredService<IServiceScopeFactory>();
            var leases = new FederationBranchEditLeaseStore(scopes, TimeProvider.System, root.CreateSubdirectory("gates").FullName);
            var dispatcher = new FederationAuditDispatcher(restoredLedger, scopes, new FederationProjectWriteJournal(restoredLedger, leases));
            var transport = new HubLedgerTransport(receiver);
            await dispatcher.ReconcileRestoredLedgerAsync(route, transport,
                (keys, token) => receiver.FindMissingRecordsAsync(project, origin, keys, token), cancellationToken);
            await dispatcher.ReconcileRestoredLedgerAsync(route, transport,
                (keys, token) => receiver.FindMissingRecordsAsync(project, origin, keys, token), cancellationToken);
            Assert.Equal(120, transport.Deliveries);
            Assert.Empty(await restoredLedger.ReadOutboxAsync(project, origin, cancellationToken));
            var observed = await receiver.ReadAsync(project, origin, cancellationToken);
            Assert.Equal(outbound, observed);
            Assert.Equal(original.OrderBy(row => (row.Table, row.Id)),
                Phase3HistoricalAuditPreparationTests.ToObservations(observed, originalTodo).OrderBy(row => (row.Table, row.Id)));
            Assert.Empty(await receiver.FindMissingRecordsAsync(project, origin,
                outbound.Select(FederationAuditRecordKey.FromRecord).ToArray(), cancellationToken));

            var retry = await FederationMigrationAdministration.ExecuteAsync("verify", request, route, settings, restoredLedger, cancellationToken);
            Assert.Equal(verified.TargetHead, retry.TargetHead);
            Assert.Equal(preparation.ReceiptHash, retry.HistoricalAudit?.ReceiptHash);
            Assert.Empty(await restoredLedger.ReadOutboxAsync(project, origin, cancellationToken));
            Assert.Equal(fingerprint, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(sourcePath, cancellationToken))));
            Assert.Equal(activeHead,
                await FederationSeedExecutor.ScalarAsync(activeConnection, "SELECT HASHOF('HEAD')", cancellationToken));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Creates an unpooled connection for an owned disposable database.</summary>
    private static string Sqlite(string path) =>
        new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;

    /// <summary>Creates the exact unversioned audit ledger behind the fixture's request scope.</summary>
    private static IServiceCollection AuditServices(string path) =>
        new ServiceCollection().AddSingleton<FederationAuditLedger>()
            .AddDbContext<McpDbContext>(options => options.UseSqlite(Sqlite(path)));

    /// <summary>Initializes an independent durable ledger for the test.</summary>
    private static async Task<FederationAuditLedger> InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(cancellationToken);
        return services.GetRequiredService<FederationAuditLedger>();
    }

    /// <summary>Exposes the real durable receiving ledger at the same boundary as the authenticated HTTP adapter.</summary>
    private sealed class HubLedgerTransport(FederationAuditLedger receiver) : IFederationAuditTransport
    {
        /// <inheritdoc />
        public bool IsAvailable => true;

        /// <summary>Number of records delivered to the independent hub ledger.</summary>
        internal int Deliveries { get; private set; }

        /// <inheritdoc />
        public async Task<FederationAuditReceipt> DeliverAsync(FederationAuditRecord record, CancellationToken cancellationToken)
        {
            Deliveries++;
            var receipts = await receiver.ReceiveBatchAsync(record.ProjectId, record.OriginNodeId, record.RecordId, [record],
                DateTimeOffset.UtcNow, cancellationToken);
            var receipt = Assert.Single(receipts);
            return new(receipt.OriginNodeId, receipt.RecordId, receipt.PayloadHash);
        }
    }
}
