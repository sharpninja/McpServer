using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase6;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Builds an owned, non-pooled SQLite connection for a recovery ledger.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
    private static string CreateRecoveryAuditConnection(string path) =>
        new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;

    /// <summary>Binds the audit recovery contract to retained origin data, a genuine older hub backup and a new hub epoch.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
    private sealed class RecoveryAuditFixture(ServiceProvider origin, FederationProjectRoute route, string secret,
        Guid oldEpoch, FederationAuditRecord present, FederationAuditRecord missing, FederationAuditRecord imported)
        : IAsyncDisposable
    {
        /// <summary>Authors two durable node events and backs up the hub between their acknowledgements.</summary>
        internal static async Task<RecoveryAuditFixture> PrepareAsync(HttpClient originalHub, FederationAuditLedger hubLedger,
            string secret, string directory, string hubFile, string backupFile, string nativeConnection,
            Guid epoch, CancellationToken cancellationToken)
        {
            var origin = new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite(CreateRecoveryAuditConnection(Path.Combine(directory, "origin-audit.db"))))
                .AddSingleton<FederationAuditLedger>()
                .AddSingleton(services => new FederationBranchEditLeaseStore(
                    services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, Path.Combine(directory, "origin-gates")))
                .AddSingleton<FederationProjectWriteJournal>()
                .AddSingleton<FederationAuditDispatcher>()
                .BuildServiceProvider();
            try
            {
                await using (var scope = origin.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(cancellationToken);

                var ledger = origin.GetRequiredService<FederationAuditLedger>();
                var route = new FederationProjectRoute(Atlas, Node, Owner, directory,
                    FederationProjectRoute.SeedRecoverySchema, "main", nativeConnection, "AA");
                var transport = OpenTransport(originalHub, secret);
                async Task<FederationAuditRecord> AuthorAndAcknowledgeAsync(FederationAuditRecord record)
                {
                    var intent = await ledger.PrepareAsync(record, "main", "before-root", "after-root", cancellationToken);
                    await ledger.ConfirmAsync(intent, cancellationToken);
                    var receipt = await transport.DeliverAsync(intent.Record, cancellationToken);
                    await ledger.AcknowledgeAsync(intent.Record, receipt, cancellationToken);
                    return intent.Record;
                }

                var present = await AuthorAndAcknowledgeAsync(CreateRecord("old", 1));
                await using (var source = new SqliteConnection(CreateRecoveryAuditConnection(hubFile)))
                await using (var backup = new SqliteConnection(CreateRecoveryAuditConnection(backupFile)))
                {
                    await source.OpenAsync(cancellationToken);
                    await backup.OpenAsync(cancellationToken);
                    source.BackupDatabase(backup);
                }

                var missing = await AuthorAndAcknowledgeAsync(CreateRecord("signed", 2));
                var imported = CreateRecord("other", 3);
                await ledger.ReceiveAsync(imported, cancellationToken);
                Assert.Empty(await ledger.ReadOutboxAsync(Atlas, Node, cancellationToken));
                Assert.Equal([present, missing], await hubLedger.ReadAsync(Atlas, Node, cancellationToken));
                return new(origin, route, secret, epoch, present, missing, imported);
            }
            catch
            {
                await origin.DisposeAsync();
                throw;
            }
        }

        /// <summary>Reads the old backup, resends the exact missing record and verifies independent ledger state.</summary>
        /// <remarks>2026-12-21: TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory. Return the actual inventory for the combined restore.</remarks>
        internal async Task<FederationRecoveryAuditContract.Observation> VerifyAsync(HttpClient restoredHub,
            FederationAuditLedger restoredLedger, Guid epoch, CancellationToken cancellationToken)
        {
            Assert.NotEqual(oldEpoch, epoch);
            var original = origin.GetRequiredService<FederationAuditLedger>();
            Assert.Equal([present, missing, imported], await original.ReadAsync(Atlas, Node, cancellationToken));
            Assert.Equal(present, Assert.Single(await restoredLedger.ReadAsync(Atlas, Node, cancellationToken)));
            var offer = new List<FederationAuditRecordKey>();
            var request = new List<FederationAuditRecordKey>();
            var transport = OpenTransport(restoredHub, secret, epoch);
            var recording = new RecordingAuditTransport(transport);
            var presentKey = FederationAuditRecordKey.FromRecord(present);
            var stale = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                OpenTransport(restoredHub, secret, oldEpoch).RequestMissingAsync(Atlas, [presentKey], cancellationToken));
            Assert.Equal("hub_epoch_changed", stale.Code);

            var changedKey = presentKey with { PayloadHash = FederationAuditRecord.HashPayload("changed") };
            using var offerConflict = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/audit/inventory")
            {
                Content = JsonContent.Create(new FederationAuditInventoryRequest(Atlas, epoch, [changedKey]),
                    FederationAuditJsonContext.Default.FederationAuditInventoryRequest),
            };
            offerConflict.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                await IssueAsync(restoredHub, $"fed.project.{Atlas:D}.audit", secret, cancellationToken));
            using var rejected = await restoredHub.SendAsync(offerConflict, cancellationToken);
            var conflict = Assert.IsType<FederationEnrollmentError>(await rejected.Content.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken));
            Assert.Equal(present, Assert.Single(await restoredLedger.ReadAsync(Atlas, Node, cancellationToken)));

            var dispatcher = origin.GetRequiredService<FederationAuditDispatcher>();
            await dispatcher.ReconcileRestoredLedgerAsync(route, recording, async (offered, token) =>
            {
                offer.AddRange(offered);
                var requested = await transport.RequestMissingAsync(Atlas, offered, token);
                request.AddRange(requested);
                return requested;
            }, cancellationToken);
            Assert.Empty(await transport.RequestMissingAsync(Atlas, offer, cancellationToken));
            Assert.Empty(await original.ReadOutboxAsync(Atlas, Node, cancellationToken));
            var hubRecords = await restoredLedger.ReadAsync(Atlas, Node, cancellationToken);
            var originRecords = await original.ReadAsync(Atlas, Node, cancellationToken);
            Assert.Equal([present, missing], hubRecords);
            Assert.Equal([present, missing, imported], originRecords);
            var audit = new FederationRecoveryAuditContract.Observation(
                offer.Select(LabelKey).ToArray(), request.Select(LabelKey).ToArray(),
                recording.Delivered.Select(LabelRecord).ToArray(), hubRecords.Select(LabelRecord).ToArray(),
                originRecords.Select(LabelRecord).ToArray(), (int)rejected.StatusCode, conflict.Code);
            FederationRecoveryAuditContract.Verify(audit);
            return audit;
        }

        /// <summary>Closes the disposable origin ledger.</summary>
        public ValueTask DisposeAsync() => origin.DisposeAsync();

        /// <summary>Creates a scoped audit transport over the fixture's pinned TLS and actual reference grants.</summary>
        private static FederationAuditHttpTransport OpenTransport(HttpClient client, string secret, Guid? epoch = null) =>
            new(client, (project, token) => new(IssueAsync(client, $"fed.project.{project:D}.audit", secret, token)),
                () => true, epoch);

        /// <summary>Creates deterministic payload content before the real ledger allocates the origin sequence.</summary>
        private static FederationAuditRecord CreateRecord(string payload, long sequence) =>
            new(Node, Guid.NewGuid(), Atlas, "Todo", "T1", sequence, DateTimeOffset.UnixEpoch.AddDays(sequence),
                Owner, "update", 1, FederationAuditRecord.HashPayload(payload), payload);

        /// <summary>Projects a fixture label only when the observed key still matches the original hash.</summary>
        private string LabelKey(FederationAuditRecordKey key) =>
            key == FederationAuditRecordKey.FromRecord(present) ? "present" :
            key == FederationAuditRecordKey.FromRecord(missing) ? "missing" :
            key == FederationAuditRecordKey.FromRecord(imported) ? "imported" : "unexpected:" + key.RecordId;

        /// <summary>Preserves the actual payload in the shared recovery oracle.</summary>
        private string LabelRecord(FederationAuditRecord record) =>
            LabelKey(FederationAuditRecordKey.FromRecord(record)) + ":" + record.Payload;

        /// <summary>Records only deliveries acknowledged by the real authenticated recovery host.</summary>
        private sealed class RecordingAuditTransport(FederationAuditHttpTransport inner) : IFederationAuditTransport
        {
            internal List<FederationAuditRecord> Delivered { get; } = [];
            public bool IsAvailable => inner.IsAvailable;
            /// <summary>Records a delivery only after the exact hub receipt returns.</summary>
            public async Task<FederationAuditReceipt> DeliverAsync(FederationAuditRecord record, CancellationToken cancellationToken)
            {
                var receipt = await inner.DeliverAsync(record, cancellationToken);
                Delivered.Add(record);
                return receipt;
            }
        }
    }
}
