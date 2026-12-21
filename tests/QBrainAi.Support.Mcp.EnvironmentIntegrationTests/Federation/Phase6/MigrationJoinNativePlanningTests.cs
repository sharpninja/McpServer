using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase6;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

/// <summary>Binds the mock-validated divergence planning assertions to frozen SQLite and native Dolt history.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
[Trait("Category", "Integration")]
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class MigrationJoinNativePlanningTests
{
    private const string Workspace = "/phase6-native-join-legacy";
    private const string LegacyKey = "TODO-7";
    private const string CanonicalKey = "EXEC-TODO-LG-007";

    /// <summary>Proves mapped A and B are independently observed, require review and leave the seed head untouched.</summary>
    [Fact]
    public async Task FrozenDivergenceRequiresReviewBeforeWritingAnImport()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var fixture = new DoltNativeMigrationProbe();
        using var isolatedFixture = new DoltNativeMigrationProbe();
        var directory = Directory.CreateTempSubdirectory("qbrain-phase6-join-");
        try
        {
            var route = new FederationProjectRoute(Guid.NewGuid(), "LG", "owner", Workspace, "phase2", "main", fixture.ConnectionString);
            var seed = await CreateFrozenAsync(directory, route, "seed", "A", cancellation);
            var legacy = await CreateFrozenAsync(directory, route, "join", "B", cancellation);
            var seedPlan = await FederationSeedPlanningService.PlanAsync(seed.Provider, route, seed.Input, [], cancellation);
            await FederationSeedPlanningService.WithVerifiedProjectAsync(seed.Provider, route, seed.Input, [], seedPlan.ManifestHash,
                (manifest, reader, token) => FederationSeedExecutor.CopyAsync(route, manifest, reader, false, token), cancellation);
            var seedReceipt = await FederationSeedPlanningService.WithVerifiedProjectAsync(seed.Provider, route, seed.Input, [],
                seedPlan.ManifestHash, (manifest, reader, token) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, token), cancellation);
            var seedHead = Assert.IsType<string>(seedReceipt.TargetHead);

            await using (var native = new MySqlConnection(fixture.ConnectionString))
            {
                await native.OpenAsync(cancellation);
                await using var create = native.CreateCommand();
                create.CommandText = "CALL DOLT_BRANCH('planning-fixture', @seed)";
                create.Parameters.AddWithValue("@seed", seedHead);
                await create.ExecuteNonQueryAsync(cancellation);
            }

            var settings = new MySqlConnectionStringBuilder(fixture.ConnectionString);
            settings.Database += "/planning-fixture";
            await using var target = new MySqlConnection(settings.ConnectionString);
            await target.OpenAsync(cancellation);
            var before = await FederationHistorySql.ReadStateAsync(target, cancellation);
            var sourcePlan = await FederationSeedPlanningService.PlanAsync(legacy.Provider, route, legacy.Input, [], cancellation);
            var inventory = await FederationSeedPlanningService.WithVerifiedProjectAsync(legacy.Provider, route, legacy.Input, [],
                sourcePlan.ManifestHash, (_, reader, token) =>
                    FederationJoinInventory.ReadAsync(target, before.Head, seedHead, reader, token), cancellation);
            var todo = Assert.Single(inventory, row => row.Table == "TodoItems");
            Assert.NotEqual(todo.SourceHash, todo.SeedHash);

            await using var read = target.CreateCommand();
            read.CommandText = "SELECT Title FROM TodoItems AS OF @seed WHERE Id = @id";
            read.Parameters.AddWithValue("@seed", seedHead);
            read.Parameters.AddWithValue("@id", CanonicalKey);
            var seedTitle = Assert.IsType<string>(await read.ExecuteScalarAsync(cancellation));
            read.CommandText = "SELECT DOLT_MERGE_BASE(@seed, 'HEAD')";
            var common = Assert.IsType<string>(await read.ExecuteScalarAsync(cancellation));
            read.CommandText = "SELECT hash FROM dolt_branches WHERE name LIKE 'migration/%'";
            var imported = await read.ExecuteScalarAsync(cancellation);
            var baseline = new FederationJoinBase(route.ProjectId, "main", Guid.NewGuid(), seedHead, seedHead);
            var pendingPlan = FederationMigrationJoinPlan.Create(sourcePlan, baseline, inventory);
            Assert.True(pendingPlan.ReviewRequired);
            Assert.Null(todo.SelectedHash);
            var reviewId = Guid.NewGuid();
            var keep = new FederationJoinDecision(todo.Table, todo.KeyHash, todo.SourceHash,
                Assert.IsType<string>(todo.SeedHash), reviewId, "keep");
            var manual = ImmutableDictionary<string, JsonElement>.Empty.Add("Title",
                JsonSerializer.SerializeToElement("C", JsonSerializerOptions.Web));

            var keepResult = await ReviewAsync(keep);
            var takeResult = await ReviewAsync(keep with { Choice = "take" });
            var manualResult = await ReviewAsync(keep with { Choice = "manual", ManualValues = manual });
            Assert.Equal(todo.SeedHash, keepResult.Item.SelectedHash);
            Assert.Equal(todo.SourceHash, takeResult.Item.SelectedHash);
            Assert.Equal(reviewId, keepResult.Item.ReviewId);
            Assert.Equal(reviewId, takeResult.Item.ReviewId);
            Assert.Equal(reviewId, manualResult.Item.ReviewId);

            var expectedManualHash = await FederationSeedPlanningService.WithVerifiedProjectAsync(legacy.Provider, route, legacy.Input,
                [], sourcePlan.ManifestHash, async (_, reader, token) =>
                {
                    var table = Assert.Single(reader.Tables, table => table.Target.Name == "TodoItems");
                    var projection = Assert.IsType<FederationMigrationProjection>(table.Plan.Table.Projection);
                    var columns = projection.Columns.Select(column => column.Name).ToArray();
                    await foreach (var row in FederationSeedExecutor.ReadTargetRowsAsync(target, table, seedHead, token))
                    {
                        row[Array.IndexOf(columns, "Title")] = "C";
                        return FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, row);
                    }

                    return "";
                }, cancellation);
            Assert.Equal(expectedManualHash, manualResult.Item.SelectedHash);
            Assert.Equal(4, new[] { pendingPlan.ManifestHash, keepResult.Plan.ManifestHash, takeResult.Plan.ManifestHash,
                manualResult.Plan.ManifestHash }.Distinct(StringComparer.Ordinal).Count());
            var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ReviewAsync(keep with { SourceHash = new string('0', 64) }));
            Assert.Equal("migration_review_changed", stale.Message);
            var keyChange = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ReviewAsync(keep with { Choice = "manual", ManualValues = manual.Add("Id", JsonSerializer.SerializeToElement("OTHER", JsonSerializerOptions.Web)) }));
            Assert.Equal("invalid_migration_review", keyChange.Message);

            Assert.Equal(seedHead, before.Head);
            Assert.Equal(before, await FederationHistorySql.ReadStateAsync(target, cancellation));

            async Task<(FederationJoinRow Item, FederationMigrationJoinPlan Plan)> ReviewAsync(FederationJoinDecision decision)
            {
                var rows = await FederationSeedPlanningService.WithVerifiedProjectAsync(legacy.Provider, route, legacy.Input, [],
                    sourcePlan.ManifestHash, (_, reader, token) =>
                        FederationJoinInventory.ReadAsync(target, before.Head, seedHead, reader, token, [decision]), cancellation);
                return (Assert.Single(rows, row => row.Table == "TodoItems"),
                    FederationMigrationJoinPlan.Create(sourcePlan, baseline, rows));
            }
            var branch = $"migration/LG/{legacy.Input.MigrationId:D}";
            await using var published = new MySqlConnection(fixture.ConnectionString);
            await published.OpenAsync(cancellation);
            await using var isolated = new MySqlConnection(isolatedFixture.ConnectionString);
            await isolated.OpenAsync(cancellation);
            await FederationMigrationAdministration.PrepareJoinBranchAsync(isolated, published, directory, route.ProjectId,
                branch, baseline, cancellation);

            var controlPath = Path.Combine(directory.FullName, "control.sqlite");
            var services = new ServiceCollection().AddSingleton<FederationAuditLedger>();
            services.AddDbContext<McpDbContext>(options =>
                options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = controlPath, Pooling = false }.ConnectionString));
            await using var control = services.BuildServiceProvider();
            await using (var initialize = control.CreateAsyncScope())
                await initialize.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(cancellation);

            var ledger = control.GetRequiredService<FederationAuditLedger>();
            await ledger.VerifyPreparationStoreAsync(legacy.Provider, legacy.Path, legacy.Input.SourceFingerprint, cancellation);
            await FederationSeedPlanningService.WithVerifiedProjectAsync(legacy.Provider, route, legacy.Input, [],
                sourcePlan.ManifestHash, async (manifest, reader, token) =>
                {
                    var preparation = await FederationJoinInventory.PrepareAsync(isolated, seedHead, reader,
                        [keep with { Choice = "manual", ManualValues = manual }], true, token);
                    var approved = FederationMigrationJoinPlan.Create(manifest, baseline, preparation.Inventory);
                    Assert.Equal(manualResult.Plan.ManifestHash, approved.ManifestHash);
                    var identity = FederationSeedAttemptIdentity.FromManifest(manifest) with { ManifestHash = approved.ManifestHash };
                    var interrupt = true;
                    async Task RecordAsync(CancellationToken recordToken)
                    {
                        await FederationJoinReviewAudit.AppendAsync(ledger, route, approved, "owner", recordToken);
                        if (interrupt)
                        {
                            interrupt = false;
                            Assert.Equal(seedHead, (await FederationHistorySql.ReadStateAsync(isolated, recordToken)).Head);
                            throw new IOException("Interrupted after persisting the decision");
                        }

                        var record = Assert.Single(await ledger.ReadHistoricalAsync(route.ProjectId, route.NodeId, recordToken));
                        Assert.Equal("join_review_recorded", record.Action);
                        Assert.Contains(approved.ManifestHash, record.Payload, StringComparison.Ordinal);
                        Assert.Contains(reviewId.ToString("D"), record.Payload, StringComparison.Ordinal);
                    }
                    await Assert.ThrowsAsync<IOException>(() => FederationJoinExecutor.ExecuteAsync(isolated, branch,
                        seedHead, identity, reader, preparation, RecordAsync, token));
                    Assert.Equal(seedHead, (await FederationHistorySql.ReadStateAsync(isolated, token)).Head);
                    var premature = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        FederationJoinExecutor.VerifyAsync(isolated, branch, seedHead, identity, reader, preparation, token));
                    Assert.Equal("migration_verification_failed", premature.Message);
                    Assert.Equal(seedHead, (await FederationHistorySql.ReadStateAsync(isolated, token)).Head);
                    var head = await FederationJoinExecutor.ExecuteAsync(isolated, branch, seedHead, identity, reader,
                        preparation, RecordAsync, token);
                    Assert.NotEqual(seedHead, head);
                    await using var verification = new MySqlConnection(isolatedFixture.ConnectionString);
                    await verification.OpenAsync(token);
                    await using (var select = verification.CreateCommand())
                    {
                        select.CommandText = "CALL DOLT_CHECKOUT(@branch)";
                        select.Parameters.AddWithValue("@branch", branch);
                        await select.ExecuteNonQueryAsync(token);
                    }

                    Assert.Equal(head, await FederationJoinExecutor.VerifyAsync(verification, branch, seedHead,
                        identity, reader, preparation, token));
                    await FederationJoinReviewAudit.VerifyAsync(ledger, route, approved, token);
                    Assert.Equal(head, await FederationJoinExecutor.ExecuteAsync(isolated, branch, seedHead, identity,
                        reader, preparation, RecordAsync, token));
                    await using var importedRow = isolated.CreateCommand();
                    importedRow.CommandText = "SELECT Title FROM TodoItems AS OF @head WHERE Id = @id";
                    importedRow.Parameters.AddWithValue("@head", head);
                    importedRow.Parameters.AddWithValue("@id", CanonicalKey);
                    Assert.Equal("C", await importedRow.ExecuteScalarAsync(token));
                    var isolatedRoute = route.ForIsolatedSeed(isolatedFixture.ConnectionString);
                    Assert.Null(await FederationJoinReviewedMain.ReadAsync(isolatedRoute, baseline, head, token));
                    var scopes = control.GetRequiredService<IServiceScopeFactory>();
                    var leases = new FederationBranchEditLeaseStore(scopes, TimeProvider.System,
                        directory.CreateSubdirectory("edit-admission").FullName);
                    var intents = new FederationCommitIntentStore(scopes, TimeProvider.System);
                    var observations = new FederationPublishedObservationStore(scopes, TimeProvider.System);
                    var history = new FederationLocalHistoryService(leases, intents, observations, value => value,
                        static () => true, TimeProvider.System);
                    var lifecycle = new FederationBranchLifecycleService(leases, new FederationBranchSelection(), history);
                    var recovery = new FederationPublicationRecovery(history, intents, leases);
                    var integration = new FederationJoinIntegration(leases, lifecycle, intents, recovery);
                    var imported = new FederationJoinExecutionReceipt(route.ProjectId, manifest.MigrationId,
                        manifest.SourceFingerprint, approved.ManifestHash, branch, seedHead, head);
                    var transport = new InterruptAfterPublication();
                    await Assert.ThrowsAsync<IOException>(() =>
                        integration.CompleteAsync(isolatedRoute, imported, baseline, "owner", transport, token));
                    Assert.Null(await FederationJoinReviewedMain.ReadAsync(isolatedRoute, baseline, head, token));
                    var accepted = Assert.IsType<FederationPublicationReceipt>(
                        await integration.RecoverPendingAsync(isolatedRoute, transport, token));
                    Assert.Null(await integration.RecoverPendingAsync(isolatedRoute, transport, token));
                    Assert.Equal(accepted, await integration.CompleteAsync(isolatedRoute, imported,
                        baseline with { PublishedHead = accepted.Head }, "owner", transport, token));
                    Assert.Equal(accepted.Head, await FederationJoinReviewedMain.ReadAsync(isolatedRoute,
                        baseline with { PublishedHead = accepted.Head }, head, token));
                    Assert.Equal(3, transport.Attempts);
                    Assert.Equal(seedHead, (await FederationHistorySql.ReadStateAsync(published, token)).Head);
                    Assert.Equal(before, await FederationHistorySql.ReadStateAsync(target, token));
                    return head;
                }, cancellation);
            string legacyTitle;
            var readOnly = new SqliteConnectionStringBuilder(legacy.Provider.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
            await using (var original = new SqliteConnection(readOnly.ConnectionString))
            {
                await original.OpenAsync(cancellation);
                await using var legacyTitleCommand = original.CreateCommand();
                legacyTitleCommand.CommandText = "SELECT Title FROM TodoItems WHERE Id = @id";
                legacyTitleCommand.Parameters.AddWithValue("@id", LegacyKey);
                legacyTitle = Assert.IsType<string>(await legacyTitleCommand.ExecuteScalarAsync(cancellation));
            }

            var expected = new MigrationJoinContract.DivergentRow(CanonicalKey, "A", "B");
            var observed = new MigrationJoinContract.DivergentRow(CanonicalKey, seedTitle, legacyTitle);
            MigrationJoinContract.VerifyPendingDivergence(expected,
                new(observed, todo.RequiresReview, common == seedHead, imported as string));
            Assert.Equal(legacy.Input.SourceFingerprint, await ReadFingerprintAsync(legacy.Path, cancellation));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Offers the same acknowledgement on retry after losing the first response to the exact merge intent.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain and FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit;
    /// TR-MCP-FEDERATION-008/014; TEST-MCP-229/235. Native merge and local receipts are observed outside this test transport.</remarks>
    private sealed class InterruptAfterPublication : IFederationPublicationTransport
    {
        private FederationPublicationReceipt? _accepted;

        /// <inheritdoc />
        public bool IsAvailable => true;

        /// <summary>Counts deliveries to demonstrate unmodified intent reuse after the interruption.</summary>
        internal int Attempts { get; private set; }

        /// <inheritdoc />
        public Task<FederationPublicationReceipt> PublishAsync(FederationPublicationIntent intent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Attempts++;
            var receipt = new FederationPublicationReceipt(intent.Scope, intent.Head, intent.RequestId, "accepted-main");
            if (_accepted is null)
            {
                _accepted = receipt;
                throw new IOException("Lost acknowledgement after accepting main");
            }

            Assert.Equal(_accepted, receipt);
            return Task.FromResult(receipt);
        }
    }
    /// <summary>Inventories the existing database in a refused clone target and verifies its bytes remain intact.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-176 ac-CloneRefusesNonemptyTarget,
    /// FR-MCP-187 ac-ChangedSnapshotRejected, TR-MCP-FEDERATION-003/014, TEST-MCP-224/235.</remarks>
    internal static async Task<(string Manifest, string Fingerprint, string Refusal)> VerifyPhase8ExistingSourceAsync(
        FederationProjectRoute route, Func<Task<string>> refuseClone, CancellationToken cancellation)
    {
        var directory = new DirectoryInfo(route.LocalPath);
        var source = await CreateFrozenAsync(directory, route, "pre-enrollment", "Unmigrated Atlas item", cancellation);
        var refusal = await refuseClone();
        Assert.Equal("target_not_empty", refusal);
        var sanitizer = new QBrainAi.Support.Mcp.Services.SessionLogSanitizer(
            Microsoft.Extensions.Options.Options.Create(new QBrainAi.Support.Mcp.Options.SessionLogSanitizationOptions { Enabled = true }));
        var input = source.Input with
        {
            SanitizePortableText = sanitizer.SanitizeString,
            SanitizePortableJson = sanitizer.SanitizeStoredJson,
        };
        var inspection = await FederationSeedPlanningService.InspectAsync(source.Provider, route, input, [], cancellation);
        Assert.Equal(route.ProjectId, inspection.Manifest.ProjectId);
        Assert.Equal(source.Input.SourceFingerprint, inspection.Manifest.SourceFingerprint);
        Assert.Single(inspection.SourceTodos);
        var actualFingerprint = await ReadFingerprintAsync(source.Path, cancellation);
        Assert.Equal(source.Input.SourceFingerprint, actualFingerprint);
        return (inspection.Manifest.ManifestHash, actualFingerprint, refusal);
    }

    /// <summary>Creates a distinct frozen source with the same explicit canonical identity mapping.</summary>
    private static async Task<FrozenFixture> CreateFrozenAsync(DirectoryInfo directory, FederationProjectRoute route,
        string name, string title, CancellationToken cancellation)
    {
        var path = Path.Combine(directory.FullName, name + ".sqlite");
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
        var provider = McpDatabaseProviderFactory.CreateOptions("sqlite", connection);
        var options = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(options, provider);
        await Phase3SeedPlanningServiceTests.CreateSourceAsync(options.Options, Workspace, LegacyKey, title, cancellation);
        var hash = await ReadFingerprintAsync(path, cancellation);
        var input = new FederationMigrationPlanInput(Guid.NewGuid(), route.ProjectId, WorkspaceIdentity.GetStorageKey(Workspace),
            provider.ProviderKind, "", route.SchemaVersion, hash, "phase6-native-review", [], [],
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
            [new("LG", "EXEC-TODO", LegacyKey, CanonicalKey, "phase6-native-review")], [])
        {
            SourceOriginNodeId = "LG",
            IsPortableMemoryValue = static (_, _) => true,
        };
        return new(path, provider, input);
    }

    /// <summary>Reads the original source fingerprint without mutating the persisted database.</summary>
    private static async Task<string> ReadFingerprintAsync(string path, CancellationToken cancellation)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellation));
    }

    /// <summary>Separates the test-owned source path from its provider and policy input.</summary>
    private sealed record FrozenFixture(string Path, McpDatabaseProviderOptions Provider, FederationMigrationPlanInput Input);
}
