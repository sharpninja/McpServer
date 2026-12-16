using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase3;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Exercises exact local audit preparation with an actual frozen source and independent ledger readback.</summary>
/// <remarks>2026-12-08: FR-MCP-AUDIT-001, FR-MCP-FED-BACKFILL-001 review20261110-2 and review20261110-3;
/// TR-MCP-AUDIT-004 and TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
[Trait("Category", "Integration")]
// 2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, ac-FailedVerifyCannotCutover; TEST-MCP-235.
// Shared fixture catalog creation and deletion must not interrupt another case's metadata reads.
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class Phase3HistoricalAuditPreparationTests
{
    private const string TodoTable = FederationSeedHistoricalAudit.TodoTable;
    private const string GenericTable = FederationSeedHistoricalAudit.GenericTable;
    private const string Origin = "LA";
    private const string Workspace = "/phase3-audit-source";
    private static readonly DateTimeOffset s_occurred = new(2026, 9, 12, 4, 30, 5, TimeSpan.Zero);

    /// <summary>Proves exact audit parity, retry, original preservation, zero outbound work and no project-history audit tables.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.</remarks>
    [Fact]
    public async Task PreparesAndRereadsEveryOriginalAuditRecord()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("qbrain-phase3-audit-");
        using var fixture = new DoltNativeMigrationProbe();
        try
        {
            var sourcePath = Path.Combine(root.FullName, "source.sqlite");
            var originalConnection = new SqliteConnectionStringBuilder { DataSource = sourcePath, Pooling = false };
            var source = McpDatabaseProviderFactory.CreateOptions("sqlite", originalConnection.ConnectionString);
            await CreateSourceAsync(source, token);
            await using (var frozen = new SqliteConnection(originalConnection.ConnectionString))
            {
                await frozen.OpenAsync(token);
                await using var command = frozen.CreateCommand();
                command.CommandText = "PRAGMA journal_mode=DELETE";
                Assert.Equal("delete", await command.ExecuteScalarAsync(token));
            }

            var fingerprint = await FingerprintAsync(sourcePath, token);
            originalConnection.Mode = SqliteOpenMode.ReadOnly;
            var sourceRows = await ReadOriginalAsync(originalConnection.ConnectionString, token);
            var controlPath = Path.Combine(root.FullName, "control.sqlite");
            var services = new ServiceCollection().AddSingleton<FederationAuditLedger>();
            services.AddDbContext<McpDbContext>(options =>
                options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = controlPath, Pooling = false }.ConnectionString));
            await using var control = services.BuildServiceProvider();
            await using (var initialize = control.CreateAsyncScope())
                await initialize.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);

            var project = Guid.NewGuid();
            var route = new FederationProjectRoute(project, "LG", "owner", Workspace, "phase2", "main", fixture.ConnectionString);
            var input = new FederationMigrationPlanInput(Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"),
                project, WorkspaceIdentity.GetStorageKey(Workspace), source.ProviderKind, "", route.SchemaVersion, fingerprint,
                "native-audit-v1", [], [], ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty, [], [])
            {
                SourceOriginNodeId = Origin,
                IsPortableMemoryValue = static (_, _) => true,
            };
            var manifest = await FederationSeedPlanningService.PlanAsync(source, route, input, [], token);
            var ledger = control.GetRequiredService<FederationAuditLedger>();
            var first = await PrepareAsync(ledger);
            Assert.Equal((100L, 20L, 120L, 0L), (first.TodoRows, first.GenericRows, first.Prepared, first.AlreadyPrepared));
            var prepared = await ledger.ReadHistoricalAsync(project, Origin, token);
            await using var restarted = services.BuildServiceProvider();
            var reopenedLedger = restarted.GetRequiredService<FederationAuditLedger>();
            var retry = await PrepareAsync(reopenedLedger);
            Assert.Equal((0L, 120L, first.ReceiptHash), (retry.Prepared, retry.AlreadyPrepared, retry.ReceiptHash));
            var retried = await reopenedLedger.ReadHistoricalAsync(project, Origin, token);
            Assert.Equal(Enumerable.Range(1, 120).Select(number => (long)number), retried.Select(record => record.OriginSequence));
            Assert.All(retried, record =>
            {
                Assert.Equal(s_occurred, record.OccurredUtc);
                Assert.Equal(FederationAuditRecord.HashPayload(record.Payload), record.PayloadHash);
            });

            var existing = retried[0];
            var changed = existing with { OriginSequence = 0, Action = "different" };
            var refusal = await Assert.ThrowsAsync<InvalidDataException>(() => reopenedLedger.PrepareHistoricalAsync(changed, token));
            Assert.Equal("audit_id_conflict", refusal.Message);
            Assert.Equal(retried, await reopenedLedger.ReadHistoricalAsync(project, Origin, token));
            Assert.Empty(await reopenedLedger.ReadAsync(project, Origin, token));
            var outbound = await reopenedLedger.ReadOutboxAsync(project, Origin, token);

            await FederationSeedPlanningService.WithVerifiedProjectAsync(source, route, input, [], manifest.ManifestHash,
                (plan, reader, ct) => FederationSeedExecutor.CopyAsync(route, plan, reader, false, ct), token);
            var result = await FederationSeedPlanningService.WithVerifiedProjectAsync(source, route, input, [], manifest.ManifestHash,
                (plan, reader, ct) => FederationSeedExecutor.VerifyAsync(route, plan, reader, ct), token);
            Assert.Equal("verified", result.State);
            await using var dolt = new MySqlConnection(fixture.ConnectionString);
            await dolt.OpenAsync(token);
            await using var query = dolt.CreateCommand();
            query.CommandText = """
                SELECT COUNT(*) FROM information_schema.tables
                WHERE table_schema = DATABASE() AND table_name IN ('TodoAuditHistory', 'DataAuditLogs')
                """;
            var projectAuditTables = Convert.ToInt32(await query.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
            var current = await FingerprintAsync(sourcePath, token);
            AuditPreparationContract.AssertPrepared(new(sourceRows, ToObservations(prepared), ToObservations(retried),
                checked((int)retry.AlreadyPrepared), "S0", current == fingerprint ? "S0" : current, projectAuditTables, outbound.Count));

            Task<FederationHistoricalAuditPreparation> PrepareAsync(FederationAuditLedger target) =>
                FederationSeedPlanningService.WithVerifiedProjectAsync(source, route, input, [], manifest.ManifestHash,
                    (_, reader, ct) => reader.PrepareHistoricalAuditAsync(target, ct), token);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Writes the approved 100 TODO and 20 generic legacy records and an independent foreign-workspace control.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.</remarks>
    /// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.
    /// The join fixture shares this exact audit roster without extra application-generated seed events.</remarks>
    internal static async Task CreateSourceAsync(McpDatabaseProviderOptions source, CancellationToken token,
        string path = Workspace, string todoId = "TODO-7", string title = "Original title")
    {
        var builder = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(builder, source);
        await using var database = new McpDbContext(builder.Options);
        await database.Database.MigrateAsync(token);
        var workspace = WorkspaceIdentity.GetStorageKey(path);
        // The legacy fixture already contains both audit families. Import fixture-only baseline rows without firing a new app audit.
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Workspaces (WorkspaceId, WorkspacePath, Name, TodoPath, IsPrimary, IsEnabled,
                CurrentRequirementLayerKey, DateTimeCreated, DateTimeModified)
            VALUES ({workspace}, {path}, 'Atlas', 'docs/roadmap.yaml', 1, 1, 'layer-1', {s_occurred}, {s_occurred}),
                ('other-workspace', 'other-workspace', 'Foreign', 'docs/roadmap.yaml', 0, 1, 'layer-1', {s_occurred}, {s_occurred});
            INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
            VALUES ({workspace}, {todoId}, {title}, 'fixture', 'medium', 0, 'standard', 0, 0);
            """, token);
        await AppendAuditFixtureAsync(database, workspace, todoId, token);
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO DataAuditLogs (AuditId, WorkspaceId, EntityKind, EntityKey, Action, Actor, SourceType, OccurredAtUtc,
                PayloadEncodingVersion, CurrentSnapshotJson)
            VALUES ('foreign', 'other-workspace', 'todo', 'TODO-7', 'updated', 'foreign', 'legacy', {s_occurred.ToString("O", CultureInfo.InvariantCulture)}, NULL, 'other workspace')
            """, token);
    }

    /// <summary>Appends the original 100 TODO and 20 generic fixture records to an existing project.</summary>
    /// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified, TR-MCP-FEDERATION-011 and TEST-MCP-232.</remarks>
    private static async Task AppendAuditFixtureAsync(McpDbContext database, string workspace, string todoId, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var occurred = s_occurred.ToString("O", CultureInfo.InvariantCulture);
        foreach (var number in Enumerable.Range(1, 100))
        {
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO TodoAuditHistory (AuditId, WorkspaceId, TodoId, Version, RecordedAtUtc, Action, Source, SnapshotJson)
                VALUES ({number}, {workspace}, {todoId}, {number}, {occurred}, 'updated', 'legacy-cli', {Payload(TodoTable, number)})
                """, token);
        }

        foreach (var number in Enumerable.Range(1, 20))
        {
            var key = number.ToString(CultureInfo.InvariantCulture);
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO DataAuditLogs (AuditId, WorkspaceId, EntityKind, EntityKey, Action, Actor, SourceType, OccurredAtUtc,
                    PayloadEncodingVersion, CurrentSnapshotJson)
                VALUES ({key}, {workspace}, 'todo', {todoId}, 'updated', 'legacy-operator', 'legacy', {occurred},
                    NULL, {Payload(GenericTable, number)})
                """, token);
        }

        await transaction.CommitAsync(token);
    }

    /// <summary>Observes the actual original SQL values using a separate read-only connection.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.</remarks>
    internal static async Task<HistoricalAuditRow[]> ReadOriginalAsync(string connectionString, CancellationToken token,
        string workspacePath = Workspace, string origin = Origin)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(token);
        await using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT 'TodoAuditHistory', CAST(AuditId AS TEXT), SnapshotJson FROM TodoAuditHistory WHERE WorkspaceId = $workspace
            UNION ALL
            SELECT 'DataAuditLogs', AuditId, CurrentSnapshotJson FROM DataAuditLogs WHERE WorkspaceId = $workspace
            """;
        query.Parameters.AddWithValue("$workspace", WorkspaceIdentity.GetStorageKey(workspacePath));
        await using var rows = await query.ExecuteReaderAsync(token);
        var observed = new List<HistoricalAuditRow>();
        while (await rows.ReadAsync(token))
        {
            var payload = rows.GetString(2);
            observed.Add(new(origin, rows.GetString(0), rows.GetString(1), payload, FederationAuditRecord.HashPayload(payload)));
        }

        return [.. observed];
    }

    /// <summary>Extracts the exact original text and identity from a separately reopened local ledger.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.</remarks>
    internal static HistoricalAuditRow[] ToObservations(IReadOnlyList<FederationAuditRecord> records, string expectedTodoId = "TODO-7") =>
        [.. records.Select(record =>
        {
            using var envelope = JsonDocument.Parse(record.Payload);
            var root = envelope.RootElement;
            var table = root.GetProperty("sourceTable").GetString()!;
            var key = root.GetProperty("originalKey").GetString()!;
            var fields = root.GetProperty("fields");
            var payload = fields.GetProperty(table == TodoTable ? "SnapshotJson" : "CurrentSnapshotJson").GetString()!;
            Assert.Equal(expectedTodoId, record.EntityId);
            Assert.Equal("updated", record.Action);
            Assert.Equal(table == TodoTable ? "legacy-cli" : "legacy-operator", record.Actor);
            return new HistoricalAuditRow(record.OriginNodeId, table, key, payload, FederationAuditRecord.HashPayload(payload));
        })];

    private static string Payload(string table, int id) =>
        FormattableString.Invariant($"{table}/{id} historical TODO-7: résumé κόσμος");

    private static async Task<string> FingerprintAsync(string path, CancellationToken token)
    {
        await using var source = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(source, token));
    }
}
