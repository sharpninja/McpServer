using System.Collections.Immutable;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using Microsoft.Extensions.Logging.Abstractions;
using OptionsFactory = Microsoft.Extensions.Options.Options;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Ingestion;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase3;
using TodoStorageOptions = QBrainAi.Support.Mcp.Options.TodoStorageOptions;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Binds both cutover boundaries to native storage, the domain service and a disposable route.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover and ac-SourceRetainedAfterCutover;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. The route store belongs to this fixture.</remarks>
[Trait("Category", "Integration")]
// 2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, ac-FailedVerifyCannotCutover; TEST-MCP-235.
// Shared fixture catalog creation and deletion must not interrupt another case's metadata reads.
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class Phase3DisposableCutoverTests
{
    private const string StageVariable = "QBRAIN_PHASE3_CUTOVER_STAGE";
    private const string DirectoryVariable = "QBRAIN_PHASE3_CUTOVER_DIRECTORY";
    private const string Workspace = "/phase3-disposable-cutover";
    private const string Project = "atlas";
    private const string Neighbor = "unrelated-project";
    private const string RequestedThirdTodo = "ISSUE-3";
    private const string ProjectionName = "cutover-derived-view.yaml";

    /// <summary>Runs both faults after independent native verification and preserves the original source.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SourceRetainedAfterCutover; TEST-MCP-235.</remarks>
    [Fact]
    public async Task ProviderSwitchRecoversBothProcessDeaths()
    {
        var token = TestContext.Current.CancellationToken;
        if (Environment.GetEnvironmentVariable(StageVariable) is { } stage)
        {
            var root = Environment.GetEnvironmentVariable(DirectoryVariable);
            Assert.NotNull(root);
            Assert.True(Path.IsPathFullyQualified(root));
            Assert.StartsWith("qbrain-phase3-cutover-", Path.GetFileName(root), StringComparison.Ordinal);
            Assert.Contains(stage, new[] { "before", "after" });
            await using var control = await OpenRouteAsync(root, token);
            await TransitionAsync(control, "sqlite", true, "sqlite", false, token);
            if (stage == "after")
                await TransitionAsync(control, "sqlite", false, "dolt", false, token);

            await Phase3NativeChild.AwaitTerminationAsync(token);
            return;
        }

        await RunCheckpointAsync(DisposableCutoverCheckpoint.BeforeRouteSwitch, token);
        await RunCheckpointAsync(DisposableCutoverCheckpoint.AfterRouteSwitch, token);
    }

    /// <summary>Creates the isolated data, control and neighbor state for one boundary.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SourceRetainedAfterCutover; TEST-MCP-235.</remarks>
    private static async Task RunCheckpointAsync(DisposableCutoverCheckpoint checkpoint, CancellationToken token)
    {
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-cutover-");
        using var dolt = new DoltNativeMigrationProbe();
        try
        {
            var sourcePath = Path.Combine(directory.FullName, "source.sqlite");
            var sourceBuilder = new DbContextOptionsBuilder<McpDbContext>();
            var source = McpDatabaseProviderFactory.CreateOptions("sqlite", SqliteConnectionFor(sourcePath));
            McpDatabaseProviderFactory.Configure(sourceBuilder, source);
            await Phase3SeedPlanningServiceTests.CreateSourceAsync(sourceBuilder.Options, Workspace, "ISSUE-1", "First TODO", token);
            await using (var original = new McpDbContext(sourceBuilder.Options))
            {
                original.TodoItems.Add(new TodoItemEntity
                {
                    WorkspaceId = WorkspaceIdentity.GetStorageKey(Workspace), Id = "ISSUE-2",
                    Title = "Second TODO", Section = "fixture", Priority = "medium",
                });
                original.FederationProxies.Add(new FederationProxyEntity
                {
                    ProxyId = "fixture-legacy-proxy", CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
                });
                original.FederationOperations.Add(new FederationOperationEntity
                {
                    OperationId = "legacy-federation-op", ProxyId = "fixture-legacy-proxy", Domain = "todo", ResourceId = "ISSUE-2",
                    CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
                });
                await original.SaveChangesAsync(token);
            }

            await using (var frozen = new SqliteConnection(SqliteConnectionFor(sourcePath, SqliteOpenMode.ReadWrite)))
            {
                await frozen.OpenAsync(token);
                await using var check = frozen.CreateCommand();
                check.CommandText = "PRAGMA journal_mode=DELETE";
                Assert.Equal("delete", await check.ExecuteScalarAsync(token));
            }

            var fingerprint = await FingerprintAsync(sourcePath, token);
            var route = new FederationProjectRoute(Guid.NewGuid(),
                "LG", "fixture-owner", Workspace, "phase2", "main", dolt.ConnectionString);
            var planInput = new FederationMigrationPlanInput(Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"),
                route.ProjectId, WorkspaceIdentity.GetStorageKey(Workspace), source.ProviderKind, "", route.SchemaVersion,
                fingerprint, "cutover-fixture-v1", [], [], ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty, [], [])
            {
                SourceOriginNodeId = "LG",
                IsPortableMemoryValue = static (_, _) => true,
            };
            var plan = await FederationSeedPlanningService.PlanAsync(source, route, planInput, [], token);
            await FederationSeedPlanningService.WithVerifiedProjectAsync(source, route, planInput, [], plan.ManifestHash,
                (manifest, reader, ct) => FederationSeedExecutor.CopyAsync(route, manifest, reader, false, ct), token);
            var receipt = await FederationSeedPlanningService.WithVerifiedProjectAsync(source, route, planInput, [],
                plan.ManifestHash, (manifest, reader, ct) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, ct), token);
            Assert.Equal("verified", receipt.State);
            Assert.Matches("^[0-9a-v]{32}$", receipt.TargetHead!);

            await using (var control = new SqliteConnection(SqliteConnectionFor(Path.Combine(directory.FullName, "route.sqlite"))))
            {
                await control.OpenAsync(token);
                await using var setup = control.CreateCommand();
                setup.CommandText = """
                    CREATE TABLE fixture_routes (project TEXT PRIMARY KEY, provider TEXT NOT NULL, writable INTEGER NOT NULL,
                        generation INTEGER NOT NULL, target_head TEXT, source_fingerprint TEXT);
                    INSERT INTO fixture_routes VALUES ('atlas', 'sqlite', 1, 1, $head, $fingerprint),
                        ('unrelated-project', 'sqlite', 1, 7, NULL, NULL);
                    """;
                setup.Parameters.AddWithValue("$head", receipt.TargetHead!);
                setup.Parameters.AddWithValue("$fingerprint", fingerprint);
                await setup.ExecuteNonQueryAsync(token);
            }

            await DisposableCutoverContract.AssertRecoveryAsync(checkpoint,
                new NativeProbe(directory.FullName, sourcePath, source, route, planInput, plan, receipt, token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Observes the real databases and rebuilds the service's derived TODO projection before reopening.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SourceRetainedAfterCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private sealed class NativeProbe(string root, string sourcePath, McpDatabaseProviderOptions source, FederationProjectRoute route,
        FederationMigrationPlanInput planInput, FederationMigrationManifest manifest, FederationSeedExecutionReceipt receipt,
        CancellationToken token) : IDisposableCutoverProbe
    {
        private string? _postCutoverTodoId;

        /// <inheritdoc />
        public Task KillDuringCutoverAsync(DisposableCutoverCheckpoint checkpoint) =>
            Phase3NativeChild.KillAtCheckpointAsync(typeof(Phase3DisposableCutoverTests), nameof(ProviderSwitchRecoversBothProcessDeaths),
                root, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [StageVariable] = checkpoint == DisposableCutoverCheckpoint.BeforeRouteSwitch ? "before" : "after",
                    [DirectoryVariable] = root,
                }, token);

        /// <inheritdoc />
        public async Task RecoverCutoverAsync()
        {
            await using var control = await OpenRouteAsync(root, token);
            var state = await ReadRouteAsync(control, Project, token);
            Assert.False(state.Writable);
            var verified = await FederationSeedExecutor.StatusAsync(route, FederationSeedAttemptIdentity.FromManifest(manifest), token);
            Assert.Equal(("verified", state.Head, receipt.VerificationHash),
                (verified.State, verified.TargetHead, verified.VerificationHash));
            Assert.Equal(manifest.SourceFingerprint, state.Fingerprint);
            var confirmed = await FederationSeedPlanningService.WithVerifiedProjectAsync(source, route, planInput, [],
                manifest.ManifestHash, (plan, reader, ct) => FederationSeedExecutor.VerifyAsync(route, plan, reader, ct), token);
            Assert.Equal(receipt.TargetHead, confirmed.TargetHead);
            Assert.Equal(receipt.VerificationHash, confirmed.VerificationHash);
            if (state.Provider == "sqlite")
                await TransitionAsync(control, "sqlite", false, "dolt", false, token);

            await using var services = BuildServices(root);
            await InitializeControlAsync(services);
            using var todos = OpenTodoService(services);
            var repair = await todos.RepairProjectionAsync(token);
            Assert.True(repair.Success, repair.Error);
            Assert.True(repair.Status.ProjectionConsistent, repair.Status.Message);
            Assert.Equal("First TODO", (await todos.GetByIdAsync("ISSUE-1", token))?.Title);
            Assert.Equal("Second TODO", (await todos.GetByIdAsync("ISSUE-2", token))?.Title);
            await TransitionAsync(control, "dolt", false, "dolt", true, token);
        }

        /// <inheritdoc />
        /// <remarks>2026-12-11, FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and FR-MCP-182
        /// ac-OfflineHumanIdPublicationDenied; TR-MCP-FEDERATION-009/014 and TEST-MCP-230/235.
        /// Retain the locally assigned TODO identity across restart and export.</remarks>
        public async Task WriteTodoAndRestartAsync()
        {
            await using var control = await OpenRouteAsync(root, token);
            var state = await ReadRouteAsync(control, Project, token);
            Assert.Equal(("dolt", true), (state.Provider, state.Writable));
            string postCutoverTodoId;
            await using (var services = BuildServices(root))
            {
                await using var project = services.CreateAsyncScope();
                project.ServiceProvider.GetRequiredService<WorkspaceContext>().BindProject(route);
                var leaseStore = services.GetRequiredService<FederationBranchEditLeaseStore>();
                var lease = await leaseStore.RequestAsync(project.ServiceProvider.GetRequiredService<McpDbContext>(),
                    "fixture-agent", TimeSpan.FromMinutes(5), cancellationToken: token);
                using var request = new FederationProjectRequest(route,
                    new FederationBranchEditToken(lease.OwnerSessionId, lease.Fence), "fixture-agent").Enter();
                using var todos = OpenTodoService(services);
                var created = await todos.CreateAsync(new TodoCreateRequest
                {
                    Id = RequestedThirdTodo, Title = "After cutover", Section = "fixture", Priority = "medium",
                    Description = ["A durable post-cutover write"],
                }, token);
                Assert.True(created.Success, created.Error);
                Assert.NotNull(created.Item);
                postCutoverTodoId = created.Item.Id;
            }

            _postCutoverTodoId = postCutoverTodoId;

            await using var restarted = BuildServices(root);
            using var after = OpenTodoService(restarted);
            Assert.Equal("After cutover", (await after.GetByIdAsync(postCutoverTodoId, token))?.Title);
            Assert.True((await after.GetProjectionStatusAsync(token)).ProjectionConsistent);
            await VerifyTodoExportAsync(restarted, postCutoverTodoId);
        }

        /// <summary>Reopens the new SQLite TODO export and measures the same post-cutover write, child and alias.</summary>
        /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
        private async Task VerifyTodoExportAsync(ServiceProvider services, string postCutoverTodoId)
        {
            var identity = services.GetRequiredService<FederationIdentityStore>();
            await identity.AddAliasAsync(route.ProjectId, "LB", "ISSUE", "older-3", postCutoverTodoId, token);
            await identity.AddAliasAsync(route.ProjectId, "LB", "FR-MCP", "older-requirement", "FR-NOT-EXPORTED", token);
            var workspaceId = route.ProjectId.ToString("D");
            var output = Path.Combine(root, "recovered-todos");
            var path = Path.Combine(output, "branch-0001.sqlite");
            var before = await FingerprintAsync(sourcePath, token);
            const string registration = "Mcp:Federation:Migration:Sources:legacy:";
            using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [registration + "ProjectId"] = workspaceId,
                    [registration + "WorkspaceId"] = WorkspaceIdentity.GetStorageKey(route.LocalPath),
                    [registration + "OriginNodeId"] = route.NodeId,
                    [registration + "Provider"] = "sqlite",
                    [registration + "BackupPath"] = sourcePath,
                    [registration + "BackupFingerprint"] = before,
                }).Build();
            var leases = services.GetRequiredService<FederationBranchEditLeaseStore>();
            var scopes = services.GetRequiredService<IServiceScopeFactory>();
            var request = new FederationRecoveryExportRequest(route.ProjectId, output);
            Assert.False(Directory.Exists(output));
            var manifest = await FederationMigrationAdministration.ExportAsync(request, route, true, configuration, scopes, leases, token);
            Assert.Equal("todos", manifest.Mode);
            Assert.Equal(before, manifest.RetainedSourceSha256);
            Assert.Null(manifest.Archive);
            Assert.Null(manifest.Operational);
            var exported = Assert.Single(manifest.Branches);
            Assert.True(File.Exists(Path.Combine(output, "manifest.json")));
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationMigrationAdministration.ExportAsync(request, route, true, configuration, scopes, leases, token));
            Assert.Equal("export_destination_exists", refusal.Message);
            Assert.Equal(receipt.TargetHead, exported.Head);
            Assert.Contains(exported.Tables, table => table.Table == "TodoItems" && table.Rows == 3);
            Assert.Contains(exported.Tables, table => table.Table == "TodoItemListItems" && table.Rows > 0);
            Assert.DoesNotContain(exported.Tables, table => table.Table == "Memories");

            var sqlite = McpDatabaseProviderFactory.CreateOptions("sqlite", SqliteConnectionFor(path, SqliteOpenMode.ReadOnly));
            var registrations = new ServiceCollection();
            registrations.AddDbContext<McpDbContext>(options => McpDatabaseProviderFactory.Configure(options, sqlite));
            registrations.AddSingleton<FederationIdentityStore>();
            await using var restored = registrations.BuildServiceProvider();
            await using var restoredScope = restored.CreateAsyncScope();
            var db = restoredScope.ServiceProvider.GetRequiredService<McpDbContext>();
            db.OverrideWorkspaceId(workspaceId);
            var todo = await db.TodoItems.AsNoTracking().SingleAsync(row => row.Id == postCutoverTodoId, token);
            Assert.Equal("After cutover", todo.Title);
            var child = await db.TodoItemListItems.AsNoTracking()
                .SingleAsync(row => row.TodoId == postCutoverTodoId && row.Value == "A durable post-cutover write", token);
            var resolved = await restored.GetRequiredService<FederationIdentityStore>()
                .ResolveAliasAsync(route.ProjectId, "ISSUE", "older-3", "LB", token);
            Assert.Null(await restored.GetRequiredService<FederationIdentityStore>()
                .ResolveAliasAsync(route.ProjectId, "FR-MCP", "older-requirement", "LB", token));
            var afterSource = await FingerprintAsync(sourcePath, token);
            await using var original = new SqliteConnection(SqliteConnectionFor(sourcePath, SqliteOpenMode.ReadOnly));
            await original.OpenAsync(token);
            await using var write = original.CreateCommand();
            write.CommandText = "UPDATE TodoItems SET Title = Title WHERE Id = 'ISSUE-1'";
            var refused = await Assert.ThrowsAsync<SqliteException>(() => write.ExecuteNonQueryAsync(token));
            TodoRecoveryExportContract.AssertExport(new(todo.Id, child.TodoId, resolved ?? "", before, afterSource,
                refused.SqliteErrorCode == 8, path == exported.SqlitePath, exported.SqliteSha256 == await FingerprintAsync(path, token)),
                postCutoverTodoId);
        }

        /// <inheritdoc />
        public async Task<DisposableCutoverState> ReadStateAsync()
        {
            await using var control = await OpenRouteAsync(root, token);
            var atlas = await ReadRouteAsync(control, Project, token);
            var neighbor = await ReadRouteAsync(control, Neighbor, token);
            await using var original = new SqliteConnection(SqliteConnectionFor(sourcePath, SqliteOpenMode.ReadOnly));
            await original.OpenAsync(token);
            await using var protectedWrite = original.CreateCommand();
            protectedWrite.CommandText = "UPDATE TodoItems SET Title = Title WHERE Id = 'ISSUE-1'";
            var refused = await Assert.ThrowsAsync<SqliteException>(() => protectedWrite.ExecuteNonQueryAsync(token));
            await using var services = BuildServices(root);
            await using var targetScope = services.CreateAsyncScope();
            targetScope.ServiceProvider.GetRequiredService<WorkspaceContext>().BindProject(route);
            var targetModel = targetScope.ServiceProvider.GetRequiredService<McpDbContext>();
            await targetModel.Database.OpenConnectionAsync(token);
            var target = targetModel.Database.GetDbConnection();
            await using var actualHead = target.CreateCommand();
            actualHead.CommandText = "SELECT DOLT_HASHOF('HEAD')";
            var observedHead = Assert.IsType<string>(await actualHead.ExecuteScalarAsync(token));
            var originalIds = await ReadIdsAsync(original, "SELECT Id FROM TodoItems ORDER BY Id", token);
            var targetIds = await ReadIdsAsync(target, "SELECT Id FROM TodoItems ORDER BY Id", token, _postCutoverTodoId);
            var pending = await ReadIdsAsync(original, "SELECT OperationId FROM FederationOperations WHERE Status = 'queued'", token);
            Assert.Equal("legacy-federation-op", Assert.Single(pending));
            var activated = await ReadIdsAsync(target, """
                SELECT table_name FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'FederationOperations'
                """, token);
            await using (var frozen = new SqliteConnection(SqliteConnectionFor(sourcePath, SqliteOpenMode.ReadWrite)))
            {
                await frozen.OpenAsync(token);
                await using var check = frozen.CreateCommand();
                check.CommandText = "PRAGMA journal_mode=DELETE";
                Assert.Equal("delete", await check.ExecuteScalarAsync(token));
            }

            var fingerprint = await FingerprintAsync(sourcePath, token);
            string[] derived = [];
            if (atlas.Writable && atlas.Provider == "dolt")
            {
                await using var service = BuildServices(root);
                using var todos = OpenTodoService(service);
                var projection = await todos.GetProjectionStatusAsync(token);
                Assert.True(projection.ProjectionConsistent, projection.Message);
                derived = targetIds;
            }

            return new(atlas.Provider, FormattableString.Invariant($"{neighbor.Provider}:{Neighbor}:generation-{neighbor.Generation}"),
                atlas.Writable ? [atlas.Provider] : [], fingerprint == manifest.SourceFingerprint ? "S0" : fingerprint,
                refused.SqliteErrorCode == 8, observedHead == receipt.TargetHead && observedHead == atlas.Head ? "C0" : observedHead,
                originalIds, targetIds, derived, activated);
        }

        /// <summary>Creates scoped services whose project and control contexts use separate disposable catalogs.</summary>
        private static ServiceProvider BuildServices(string root)
        {
            var control = McpDatabaseProviderFactory.CreateOptions("sqlite", SqliteConnectionFor(Path.Combine(root, "control.sqlite")));
            var services = new ServiceCollection().AddScoped<WorkspaceContext>().AddSingleton<FederationAuditLedger>()
                .AddSingleton<FederationIdentityStore>().AddSingleton<FederationProjectWriteJournal>();
            services.AddSingleton(provider => new FederationBranchEditLeaseStore(provider.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, Path.Combine(root, "leases")));
            services.AddDbContext<McpDbContext>((provider, options) =>
            {
                if (provider.GetRequiredService<WorkspaceContext>().ProjectRoute is { } project)
                    project.ConfigureDatabase(options);
                else
                    McpDatabaseProviderFactory.Configure(options, control);
            });
            return services.BuildServiceProvider();
        }

        /// <summary>Creates the fixture's operational store outside the authored project database.</summary>
        private async Task InitializeControlAsync(ServiceProvider services)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
        }

        /// <summary>Uses the existing TODO service with the explicitly selected fixture provider.</summary>
        private EfTodoService OpenTodoService(ServiceProvider services) =>
            new(services.GetRequiredService<IServiceScopeFactory>(),
                OptionsFactory.Create(new IngestionOptions { RepoRoot = root, TodoFilePath = ProjectionName }),
                OptionsFactory.Create(new TodoStorageOptions()), new WriteAuditLog(), NullLogger<EfTodoService>.Instance, project: route);
    }

    /// <summary>Persists a single-workspace transition, committing it before the process can acknowledge.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SourceRetainedAfterCutover; TEST-MCP-235.</remarks>
    private static async Task TransitionAsync(SqliteConnection connection, string provider, bool writable,
        string nextProvider, bool nextWritable, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var change = connection.CreateCommand();
        change.Transaction = (SqliteTransaction)transaction;
        change.CommandText = """
            UPDATE fixture_routes SET provider = $nextProvider, writable = $nextWritable, generation = generation + 1
            WHERE project = $project AND provider = $provider AND writable = $writable
            """;
        change.Parameters.AddWithValue("$project", Project);
        change.Parameters.AddWithValue("$provider", provider);
        change.Parameters.AddWithValue("$writable", writable);
        change.Parameters.AddWithValue("$nextProvider", nextProvider);
        change.Parameters.AddWithValue("$nextWritable", nextWritable);
        Assert.Equal(1, await change.ExecuteNonQueryAsync(token));
        await transaction.CommitAsync(token);
    }

    /// <summary>Reads the route and verified receipt binding from the independently reopened control catalog.</summary>
    private static async Task<(string Provider, bool Writable, long Generation, string? Head, string? Fingerprint)> ReadRouteAsync(
        SqliteConnection database, string project, CancellationToken token)
    {
        await using var command = database.CreateCommand();
        command.CommandText = "SELECT provider, writable, generation, target_head, source_fingerprint FROM fixture_routes WHERE project = $project";
        command.Parameters.AddWithValue("$project", project);
        await using var row = await command.ExecuteReaderAsync(token);
        Assert.True(await row.ReadAsync(token));
        return (row.GetString(0), row.GetBoolean(1), row.GetInt64(2), row.IsDBNull(3) ? null : row.GetString(3),
            row.IsDBNull(4) ? null : row.GetString(4));
    }

    /// <summary>Returns the fixture's independently observed route database.</summary>
    private static async Task<SqliteConnection> OpenRouteAsync(string root, CancellationToken token)
    {
        var connection = new SqliteConnection(SqliteConnectionFor(Path.Combine(root, "route.sqlite"), SqliteOpenMode.ReadWrite));
        try
        {
            await connection.OpenAsync(token);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Reads native row identities and returns the ordered logical labels used by the recovery contract.</summary>
    private static async Task<string[]> ReadIdsAsync(System.Data.Common.DbConnection database, string sql, CancellationToken token,
        string? postCutoverTodoId = null)
    {
        await using var command = database.CreateCommand();
        command.CommandText = sql;
        await using var row = await command.ExecuteReaderAsync(token);
        var values = new List<string>();
        while (await row.ReadAsync(token))
            values.Add(row.GetString(0) switch
            {
                "ISSUE-1" => "T1",
                "ISSUE-2" => "T2",
                var value when value == postCutoverTodoId => "T3",
                var value => value,
            });
        return [.. values.Order(StringComparer.Ordinal)];
    }

    /// <summary>Hashes the preserved original source bytes.</summary>
    private static async Task<string> FingerprintAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }

    /// <summary>Opens test-created SQLite databases without pooled handles across faults.</summary>
    private static string SqliteConnectionFor(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate) =>
        new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = mode }.ConnectionString;
}
