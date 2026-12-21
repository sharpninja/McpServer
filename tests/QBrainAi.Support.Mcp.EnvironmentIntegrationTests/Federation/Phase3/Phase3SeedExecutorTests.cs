using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Client;
using QBrainAi.Repl.Core;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase3;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Exercises production seed copy and verification using native engines and the authored target model.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, ac-FailedVerifyCannotCutover and ac-ResumeAfterBatchCommit;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
[Trait("Category", "Integration")]
// 2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, ac-FailedVerifyCannotCutover; TEST-MCP-235.
// Shared fixture catalog creation and deletion must not interrupt another case's metadata reads.
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class Phase3SeedExecutorTests
{
    /// <summary>Migrates test-authored SQLite rows and independently reads their expected values at the immutable Dolt commit.</summary>
    /// <remarks>
    /// 2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-FailedVerifyCannotCutover; TEST-MCP-235.
    /// 2026-12-20: Define source rows and expected destination rows in the test and verify the remapped child link.
    /// </remarks>
    [Fact]
    public async Task VerifiesExactMappedSqliteProjectAtDoltSeedCommit()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var fixture = new DoltNativeMigrationProbe();
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-executor-");
        try
        {
            var sourcePath = Path.Combine(directory.FullName, "source.sqlite");
            var connectionString = new SqliteConnectionStringBuilder { DataSource = sourcePath, Pooling = false }.ConnectionString;
            var provider = McpDatabaseProviderFactory.CreateOptions("sqlite", connectionString);
            var options = new DbContextOptionsBuilder<McpDbContext>();
            McpDatabaseProviderFactory.Configure(options, provider);
            const string workspace = "/phase3-native-migration-source";
            var workspaceId = WorkspaceIdentity.GetStorageKey(workspace);
            var sourceTodo = new TodoItemEntity
            {
                WorkspaceId = workspaceId, Id = "TODO-7", Title = "Native migration", Section = "fixture", Priority = "medium",
            };
            var sourceDescription = new TodoItemListItemEntity
            {
                WorkspaceId = workspaceId, TodoId = "TODO-7", ListType = "Description", Ordinal = 0,
                Value = "Preserve the approved scope for TODO-7",
            };
            var expectedTodo = (Id: "EXEC-TODO-LG-007", Title: "Native migration", Section: "fixture", Priority: "medium");
            var expectedDescription = (TodoId: "EXEC-TODO-LG-007", ListType: "Description", Ordinal: 0,
                Value: "Preserve the approved scope for TODO-7");

            await using (var source = new McpDbContext(options.Options))
            {
                await source.Database.MigrateAsync(cancellationToken);
                source.Workspaces.Add(new WorkspaceEntity { WorkspaceId = workspaceId, WorkspacePath = workspace, Name = "Atlas" });
                await source.SaveChangesAsync(cancellationToken);
                source.TodoItems.Add(sourceTodo);
                await source.SaveChangesAsync(cancellationToken);
                source.TodoItemListItems.Add(sourceDescription);
                await source.SaveChangesAsync(cancellationToken);
            }
            var fingerprint = await ReadFingerprintAsync(sourcePath, cancellationToken);
            var projectId = Guid.NewGuid();
            var route = new FederationProjectRoute(projectId, "LG", "owner", workspace, "phase2", "main", fixture.ConnectionString);
            var input = new FederationMigrationPlanInput(
                Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"), projectId, WorkspaceIdentity.GetStorageKey(workspace),
                provider.ProviderKind, "", route.SchemaVersion, fingerprint, "native-v1", [], [],
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                [new("LG", "EXEC-TODO", "TODO-7", "EXEC-TODO-LG-007", "native-review")], [])
            {
                SourceOriginNodeId = "LG",
                IsPortableMemoryValue = static (_, _) => true,
            };

            var plan = await FederationSeedPlanningService.PlanAsync(provider, route, input, [], cancellationToken);
            var copied = await FederationSeedPlanningService.WithVerifiedProjectAsync(provider, route, input, [],
                plan.ManifestHash, (manifest, reader, token) => FederationSeedExecutor.CopyAsync(route, manifest, reader, false, token),
                cancellationToken);
            Assert.Equal(("copied", 2L, 0L, 2L), (copied.State, copied.AppliedBatches, copied.RecognizedBatches, copied.Rows));
            var resumed = await FederationSeedPlanningService.WithVerifiedProjectAsync(provider, route, input, [],
                plan.ManifestHash, (manifest, reader, token) => FederationSeedExecutor.CopyAsync(route, manifest, reader, true, token),
                cancellationToken);
            Assert.Equal((0L, 2L), (resumed.AppliedBatches, resumed.RecognizedBatches));
            // 2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.
            await using (var altered = new MySqlConnection(fixture.ConnectionString))
            {
                await altered.OpenAsync(cancellationToken);
                await using var ddl = altered.CreateCommand();
                ddl.CommandText = "SELECT DOLT_HASHOF('HEAD')";
                var initialHead = Assert.IsType<string>(await ddl.ExecuteScalarAsync(cancellationToken));
                var changes = new (string Change, string Restore)[]
                {
                    ("ADD COLUMN OutsideContract INT NULL", "DROP COLUMN OutsideContract"),
                    ("DROP COLUMN Note", "ADD COLUMN Note VARCHAR(4096) NULL"),
                    ("MODIFY COLUMN Note VARCHAR(32) NULL", "MODIFY COLUMN Note VARCHAR(4096) NULL"),
                    ("MODIFY COLUMN ItemKind VARCHAR(32) NULL", "MODIFY COLUMN ItemKind VARCHAR(32) NOT NULL"),
                };
                foreach (var (change, restore) in changes)
                {
                    ddl.CommandText = "ALTER TABLE TodoItems " + change;
                    await ddl.ExecuteNonQueryAsync(cancellationToken);
                    var refused = await Record.ExceptionAsync(() =>
                        FederationSeedPlanningService.WithVerifiedProjectAsync(provider, route, input, [], plan.ManifestHash,
                            (manifest, reader, token) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, token),
                            cancellationToken));
                    Assert.NotNull(refused);
                    var stillCopied = await FederationSeedExecutor.StatusAsync(route,
                        FederationSeedAttemptIdentity.FromManifest(plan), cancellationToken);
                    ddl.CommandText = "SELECT DOLT_HASHOF('HEAD')";
                    var headAfter = Assert.IsType<string>(await ddl.ExecuteScalarAsync(cancellationToken));
                    ddl.CommandText = "SELECT COUNT(*) FROM TodoItems";
                    var copiedRows = Convert.ToInt32(await ddl.ExecuteScalarAsync(cancellationToken),
                        System.Globalization.CultureInfo.InvariantCulture);
                    SeedSchemaGuardContract.AssertRefused(new(FederationMigrationAdministration.GetFailureCode(refused),
                        initialHead, headAfter, stillCopied.State, stillCopied.TargetHead, fingerprint,
                        await ReadFingerprintAsync(sourcePath, cancellationToken), copiedRows));
                    ddl.CommandText = "ALTER TABLE TodoItems " + restore;
                    await ddl.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            // 2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract; FR-MCP-187 ac-ResumeAfterBatchCommit.
            // Simulate an unavailable audit store after the immutable seed is measured, before completing its journal.
            string? interruptedHead = null;
            string? interruptedDigest = null;
            var failure = await Assert.ThrowsAsync<IOException>(() =>
                FederationSeedPlanningService.WithVerifiedProjectAsync(provider, route, input, [], plan.ManifestHash,
                    (manifest, reader, token) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, token,
                        recordOperatorVerification: (head, digest, _) =>
                        {
                            interruptedHead = head;
                            interruptedDigest = digest;
                            return Task.FromException(new IOException("fixture_audit_store_unavailable"));
                        }), cancellationToken));
            Assert.Equal("fixture_audit_store_unavailable", failure.Message);
            var interrupted = await FederationSeedExecutor.StatusAsync(route, FederationSeedAttemptIdentity.FromManifest(plan),
                cancellationToken);
            Assert.Equal("verifying", interrupted.State);
            Assert.NotNull(interruptedHead);
            Assert.Equal(interruptedDigest, interrupted.VerificationHash);

            var verified = await FederationSeedPlanningService.WithVerifiedProjectAsync(provider, route, input, [],
                plan.ManifestHash, (manifest, reader, token) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, token,
                    recordOperatorVerification: (head, digest, _) =>
                    {
                        Assert.Equal(interruptedHead, head);
                        Assert.Equal(interruptedDigest, digest);
                        return Task.CompletedTask;
                    }), cancellationToken);
            Assert.Equal("verified", verified.State);
            Assert.Equal(interruptedHead, verified.TargetHead);
            Assert.Matches("^[0-9a-v]{32}$", verified.TargetHead!);
            Assert.Matches("^[0-9A-F]{64}$", verified.VerificationHash!);
            Assert.Equal(24, verified.Tables.Length);
            Assert.Equal(2, verified.Rows);

            var status = await FederationSeedExecutor.StatusAsync(route, FederationSeedAttemptIdentity.FromManifest(plan), cancellationToken);
            Assert.Equal(verified.TargetHead, status.TargetHead);
            Assert.Equal(verified.VerificationHash, status.VerificationHash);
            await using var observer = new MySqlConnection(fixture.ConnectionString);
            await observer.OpenAsync(cancellationToken);
            await using var query = observer.CreateCommand();
            query.CommandText = "SELECT Id, Title, Section, Priority FROM TodoItems AS OF @head";
            query.Parameters.AddWithValue("@head", verified.TargetHead);
            await using (var rows = await query.ExecuteReaderAsync(cancellationToken))
            {
                Assert.True(await rows.ReadAsync(cancellationToken));
                Assert.Equal(expectedTodo, (rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3)));
                Assert.False(await rows.ReadAsync(cancellationToken));
            }

            query.CommandText = "SELECT TodoId, ListType, Ordinal, Value FROM TodoItemListItems AS OF @head";
            await using (var rows = await query.ExecuteReaderAsync(cancellationToken))
            {
                Assert.True(await rows.ReadAsync(cancellationToken));
                Assert.Equal(expectedDescription, (rows.GetString(0), rows.GetString(1), rows.GetInt32(2), rows.GetString(3)));
                Assert.False(await rows.ReadAsync(cancellationToken));
            }

            query.CommandText = "SELECT COUNT(*) FROM qbrain_seed_batch AS OF @head";
            await Assert.ThrowsAsync<MySqlException>(() => query.ExecuteScalarAsync(cancellationToken));
            Assert.Equal(fingerprint, await ReadFingerprintAsync(sourcePath, cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Starts with an empty target through either CLI or MCP and verifies lifecycle parity across administrative surfaces.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit, ac-FailedVerifyCannotCutover and ac-SeedPhaseRejectsJoin;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    /// <param name="seedOverMcp">True to initiate the first copy through authenticated MCP; false to use the native CLI.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AdministrativeEntryPointsShareTheIsolatedSeedAndRefuseInvalidVerification(bool seedOverMcp) =>
        ExerciseAdministrativeSeedAsync(seedOverMcp, verifyAuditParity: false);

    /// <summary>Compares typed and installed verification receipts and independent persisted audits for the same seed.</summary>
    /// <remarks>2026-12-19: TASK-FEDPH7-007, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-010, TEST-MCP-231. The installed witness requires the pinned native wrapper probe.</remarks>
    [Fact]
    public Task InstalledFirstPartyWrappers_R3VerificationAuditMatchesTypedClient() =>
        ExerciseAdministrativeSeedAsync(seedOverMcp: false, verifyAuditParity: true);

    /// <summary>Creates one frozen source and isolated Dolt target for lifecycle and verification cases.</summary>
    /// <remarks>2026-12-19: TASK-FEDPH7-007, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-010, TEST-MCP-231. Both entry modes retain the same native seed setup.</remarks>
    private static async Task ExerciseAdministrativeSeedAsync(bool seedOverMcp, bool verifyAuditParity)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var fixture = new DoltNativeMigrationProbe();
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-admin-executor-");
        try
        {
            const string enrolledConnection = "Server=127.0.0.1;Port=1;Database=active_catalog;User ID=fixture;Connection Timeout=1";
            var workspace = verifyAuditParity
                ? directory.CreateSubdirectory("atlas-workspace").FullName
                : "/phase3-admin-seed-source";
            const string seedSource = "Mcp:Federation:Migration:Sources:legacy:";
            const string projectEntry = "Mcp:Federation:Projects:0:";
            var project = Guid.NewGuid();
            var migration = Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d");
            var route = new FederationProjectRoute(project, "LG", "fixture-owner", workspace,
                FederationProjectRoute.SeedRecoverySchema, "main", enrolledConnection);
            var sourcePath = Path.Combine(directory.FullName, "source.sqlite");
            var sourceConnection = new SqliteConnectionStringBuilder { DataSource = sourcePath, Pooling = false }.ConnectionString;
            var original = new DbContextOptionsBuilder<McpDbContext>();
            McpDatabaseProviderFactory.Configure(original, McpDatabaseProviderFactory.CreateOptions("sqlite", sourceConnection));
            await Phase3SeedPlanningServiceTests.CreateSourceAsync(original.Options, workspace, "TODO-7",
                "Native administration", cancellationToken);
            // 2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.
            long todoAuditRows;
            long genericAuditRows;
            string[] automaticSessions;
            await using (var snapshot = new McpDbContext(original.Options))
            {
                var workspaceId = WorkspaceIdentity.GetStorageKey(workspace);
                await snapshot.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE Workspaces
                    SET Name = 'Atlas café', PromptTemplate = 'portable κόσμος', StatusPrompt = 'verified',
                        ImplementPrompt = '', PlanPrompt = NULL, RunAs = 'local-fixture-user',
                        DataDirectory = '/local/private', CurrentRequirementLayerKey = 'owner-private-layer'
                    WHERE WorkspaceId = {workspaceId}
                    """, cancellationToken);
                await WriteSessionFixtureAsync(snapshot, workspaceId, cancellationToken);
                automaticSessions = await snapshot.SessionLogs.IgnoreQueryFilters()
                    .Where(row => row.WorkspaceId == workspaceId && row.SessionId != "S1")
                    .Select(row => row.SessionId).ToArrayAsync(cancellationToken);
                todoAuditRows = await snapshot.TodoAuditHistory.LongCountAsync(row => row.WorkspaceId == workspaceId, cancellationToken);
                genericAuditRows = await snapshot.DataAuditLogs.LongCountAsync(row => row.WorkspaceId == workspaceId, cancellationToken);
            }
            Assert.True(todoAuditRows + genericAuditRows > 0);
            var fingerprint = await ReadFingerprintAsync(sourcePath, cancellationToken);
            var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                [projectEntry + "ProjectId"] = project.ToString("D"),
                [projectEntry + "LocalPath"] = workspace,
                [projectEntry + "NodeId"] = "LG",
                [projectEntry + "OwnerSubjectId"] = route.OwnerSubjectId,
                [projectEntry + "SchemaVersion"] = route.SchemaVersion,
                [projectEntry + "Branch"] = "main",
                [projectEntry + "Provider"] = "dolt",
                [projectEntry + "ConnectionName"] = "ActiveCatalog",
                [seedSource + "ProjectId"] = project.ToString("D"),
                [seedSource + "WorkspaceId"] = WorkspaceIdentity.GetStorageKey(workspace),
                [seedSource + "OriginNodeId"] = "LG",
                [seedSource + "Provider"] = "sqlite",
                [seedSource + "ConnectionName"] = "FrozenSource",
                [seedSource + "BackupPath"] = sourcePath,
                [seedSource + "BackupFingerprint"] = fingerprint,
                [seedSource + "TransformationRevision"] = "fixture-v1",
                [seedSource + "PromotedSessions:0:SourceType"] = "Codex",
                [seedSource + "PromotedSessions:0:SessionId"] = "S1",
                [seedSource + "WriterInventory:0"] = "McpDbContext.SaveChanges",
                [seedSource + "WriterPolicies:0:Writer"] = "McpDbContext.SaveChanges",
                [seedSource + "WriterPolicies:0:Disposition"] = "Operational",
                [seedSource + "WriterPolicies:0:Reason"] = "Source writer remains on its legacy host",
                [$"Mcp:Federation:Migration:Targets:{project:D}:ConnectionName"] = "IsolatedCatalog",
                ["ConnectionStrings:ActiveCatalog"] = enrolledConnection,
                ["ConnectionStrings:FrozenSource"] = sourceConnection,
                ["ConnectionStrings:IsolatedCatalog"] = fixture.ConnectionString,
            };

            string[] args = ["--project-id", project.ToString("D"), "--workspace", workspace,
                "--source", "legacy", "--migration-id", migration.ToString("D")];
            var planned = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                settings, ["plan", .. args], cancellationToken);
            Assert.True(planned.ExitCode == 0, planned.Error);
            using var manifest = JsonDocument.Parse(planned.Output);
            var hash = manifest.RootElement.GetProperty("manifestHash").GetString()!;
            var dryRun = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                settings, ["dry-run", .. args], cancellationToken);
            Assert.True(dryRun.ExitCode == 0, dryRun.Error);
            using var dryRunManifest = JsonDocument.Parse(dryRun.Output);
            Assert.Equal(hash, dryRunManifest.RootElement.GetProperty("manifestHash").GetString());
            Assert.Equal(fingerprint, await ReadFingerprintAsync(sourcePath, cancellationToken));
            var promoted = Assert.Single(manifest.RootElement.GetProperty("promotedSessions").EnumerateArray());
            Assert.Equal("S1", promoted.GetProperty("sessionId").GetString());
            Assert.Equal(10, promoted.GetProperty("rows").GetInt64());
            var unavailablePromotion = new Dictionary<string, string?>(settings, StringComparer.OrdinalIgnoreCase)
            {
                [seedSource + "PromotedSessions:0:SessionId"] = "missing-session",
            };
            var missing = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                unavailablePromotion, ["plan", .. args], cancellationToken);
            Assert.Equal(1, missing.ExitCode);
            Assert.Equal("migration_verification_failed", missing.Error.Trim());
            string[] approval = ["--manifest-hash", hash, "--source-fingerprint", fingerprint];
            var execution = new FederationMigrationExecutionRequest(migration, project, "legacy", hash, fingerprint);
            if (verifyAuditParity)
            {
                var copied = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                    settings, ["run", .. args, .. approval], cancellationToken);
                Assert.True(copied.ExitCode == 0, copied.Error);
                await Phase3SeedPlanningServiceTests.AssertVerificationAuditParityAsync(directory.FullName,
                    settings, route, execution, cancellationToken);
                Assert.Equal(fingerprint, await ReadFingerprintAsync(sourcePath, cancellationToken));
                return;
            }

            await using var observer = new MySqlConnection(fixture.ConnectionString);
            await observer.OpenAsync(cancellationToken);
            await using var edit = observer.CreateCommand();

            await Phase3SeedPlanningServiceTests.AssertHostedPlanAsync(directory.FullName, settings, route,
                new(migration, project, "legacy"), hash, cancellationToken, async (send, sdk, callSeedMcp, readLocalAudit) =>
                {
                    int CountSeedAttemptTable() => Convert.ToInt32(edit.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
                    edit.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'qbrain_seed_attempt'";
                    Assert.Equal(0, CountSeedAttemptTable());
                    string firstCopy;
                    if (seedOverMcp)
                    {
                        using var stale = JsonDocument.Parse(await callSeedMcp("run",
                            execution with { SourceFingerprint = new string('0', 64) }));
                        Assert.Equal("migration_source_changed", stale.RootElement.GetProperty("code").GetString());
                        Assert.Equal(0, CountSeedAttemptTable());
                        firstCopy = await callSeedMcp("run", execution);
                    }
                    else
                    {
                        var copied = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                            settings, ["run", .. args, .. approval], cancellationToken);
                        Assert.True(copied.ExitCode == 0, copied.Error);
                        firstCopy = copied.Output;
                    }

                    using var copyReceipt = JsonDocument.Parse(firstCopy);
                    Assert.Equal("copied", copyReceipt.RootElement.GetProperty("state").GetString());
                    Assert.Equal(project, copyReceipt.RootElement.GetProperty("projectId").GetGuid());
                    Assert.Equal(migration, copyReceipt.RootElement.GetProperty("migrationId").GetGuid());
                    Assert.Equal(hash, copyReceipt.RootElement.GetProperty("manifestHash").GetString());
                    var appliedBatches = copyReceipt.RootElement.GetProperty("appliedBatches").GetInt64();
                    Assert.True(appliedBatches > 0);
                    Assert.Equal(1, CountSeedAttemptTable());
                    Assert.DoesNotContain(enrolledConnection, firstCopy, StringComparison.Ordinal);
                    Assert.DoesNotContain(fixture.ConnectionString, firstCopy, StringComparison.Ordinal);

                    foreach (var operation in new[] { "run", "resume" })
                    {
                        using var replay = JsonDocument.Parse(await callSeedMcp(operation, execution));
                        FederationSeedMcpLifecycleContract.AssertTransition(replay.RootElement, project,
                            migration, hash, "copied");
                        Assert.Equal(appliedBatches,
                            replay.RootElement.GetProperty("recognizedBatches").GetInt64());
                    }
                    edit.CommandText = "UPDATE TodoItems SET Done = 2 WHERE Id = 'TODO-7'";
                    Assert.Equal(1, await edit.ExecuteNonQueryAsync(cancellationToken));
                    using var refused = await send("verify", execution, route.OwnerSubjectId, "admin");
                    Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                    using var refusal = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(cancellationToken));
                    Assert.Equal("migration_verification_failed", refusal.RootElement.GetProperty("error").GetString());
                    using var mcpRefusal = JsonDocument.Parse(await callSeedMcp("verify", execution));
                    Assert.Equal("migration_verification_failed", mcpRefusal.RootElement.GetProperty("code").GetString());
                    Assert.DoesNotContain(await readLocalAudit(), record => record.Action == "seed_verification_recorded");
                    edit.CommandText = "SELECT COUNT(*) FROM dolt_log";
                    Assert.Equal(1L, Convert.ToInt64(await edit.ExecuteScalarAsync(cancellationToken),
                        System.Globalization.CultureInfo.InvariantCulture));
                    using var foreign = await send("abort", execution, "foreign-subject", "admin");
                    Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
                    var refusedExport = new FederationRecoveryExportRequest(project, Path.Combine(directory.FullName, "denied-recovery"));
                    using var exportDenied = await send("export-project", refusedExport, "foreign-subject", "admin");
                    Assert.Equal(HttpStatusCode.Forbidden, exportDenied.StatusCode);
                    Assert.False(Directory.Exists(refusedExport.OutputDirectory));
                    using var join = await send("run", execution with { Mode = "join" }, route.OwnerSubjectId, "admin");
                    Assert.Equal(HttpStatusCode.NotImplemented, join.StatusCode);

                    edit.CommandText = "UPDATE TodoItems SET Done = 0 WHERE Id = 'TODO-7'";
                    Assert.Equal(1, await edit.ExecuteNonQueryAsync(cancellationToken));
                    var overlapping = new Dictionary<string, string?>(settings, StringComparer.OrdinalIgnoreCase)
                    {
                        ["Mcp:Database:Sqlite:ConnectionString"] = sourceConnection,
                    };
                    var unsafeControl = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                        overlapping, ["verify", .. args, .. approval], cancellationToken);
                    Assert.Equal(1, unsafeControl.ExitCode);
                    Assert.Equal("migration_audit_store_overlaps_source", unsafeControl.Error.Trim());
                    Assert.Equal(fingerprint, await ReadFingerprintAsync(sourcePath, cancellationToken));
                    edit.CommandText = "SELECT COUNT(*) FROM dolt_log";
                    Assert.Equal(1L, Convert.ToInt64(await edit.ExecuteScalarAsync(cancellationToken),
                        System.Globalization.CultureInfo.InvariantCulture));

                    using var good = await send("verify", execution, route.OwnerSubjectId, "admin");
                    var response = await good.Content.ReadAsStringAsync(cancellationToken);
                    Assert.True(good.IsSuccessStatusCode, response);
                    using var verified = JsonDocument.Parse(response);
                    Assert.Equal("verified", verified.RootElement.GetProperty("state").GetString());
                    // 2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract and FR-MCP-184 ac-AuditReachesHub.
                    var firstAudit = await ReadVerifiedOperatorAuditAsync();

                    async Task<FederationAuditRecord> ReadVerifiedOperatorAuditAsync() =>
                        Phase3SeedPlanningServiceTests.AssertSeedOperatorAudit(await readLocalAudit(), project, migration,
                            route.NodeId, route.OwnerSubjectId, "Codex", hash,
                            verified.RootElement.GetProperty("targetHead").GetString()!,
                            verified.RootElement.GetProperty("verificationHash").GetString()!);
                    var historical = verified.RootElement.GetProperty("historicalAudit");
                    Assert.Equal(todoAuditRows, historical.GetProperty("todoRows").GetInt64());
                    Assert.Equal(genericAuditRows, historical.GetProperty("genericRows").GetInt64());
                    Assert.Equal(todoAuditRows + genericAuditRows, historical.GetProperty("prepared").GetInt64());
                    Assert.Equal(0, historical.GetProperty("alreadyPrepared").GetInt64());
                    var verifiedAgain = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                        settings, ["verify", .. args, .. approval], cancellationToken);
                    Assert.True(verifiedAgain.ExitCode == 0, verifiedAgain.Error);
                    using var cliVerification = JsonDocument.Parse(verifiedAgain.Output);
                    var retried = cliVerification.RootElement.GetProperty("historicalAudit");
                    Assert.Equal(0, retried.GetProperty("prepared").GetInt64());
                    Assert.Equal(todoAuditRows + genericAuditRows, retried.GetProperty("alreadyPrepared").GetInt64());
                    Assert.Equal(historical.GetProperty("receiptHash").GetString(), retried.GetProperty("receiptHash").GetString());
                    Assert.Equal(verified.RootElement.GetProperty("targetHead").GetString(),
                        cliVerification.RootElement.GetProperty("targetHead").GetString());
                    // 2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-1/2/3; TEST-MCP-235.
                    edit.CommandText = "SELECT * FROM Workspaces";
                    await using (var workspaceReader = await edit.ExecuteReaderAsync(cancellationToken))
                    {
                        Assert.True(await workspaceReader.ReadAsync(cancellationToken));
                        var observed = new Dictionary<string, string?>(StringComparer.Ordinal);
                        for (var column = 0; column < workspaceReader.FieldCount; column++)
                            observed.Add(workspaceReader.GetName(column), workspaceReader.IsDBNull(column) ? null : workspaceReader.GetString(column));
                        QBrainAi.Support.Mcp.Tests.Federation.Phase3.PortableWorkspaceSeedContract.AssertPortableConfiguration(observed, project.ToString("D"));
                        Assert.False(await workspaceReader.ReadAsync(cancellationToken));
                    }
                    await AssertPromotedSnapshotAsync(edit, automaticSessions, promoted.GetProperty("payloadHash").GetString()!,
                        cancellationToken);
                    // 2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.
                    var sqlitePath = Path.Combine(directory.FullName, "project-recovery.sqlite");
                    var verifiedRoute = route.ForIsolatedSeed(fixture.ConnectionString);
                    var snapshot = await FederationRecoverySqlite.ExportAsync(verifiedRoute, sqlitePath, false, [], cancellationToken);
                    Assert.Equal(verified.RootElement.GetProperty("targetHead").GetString(), snapshot.Head);
                    Assert.Equal(await ReadFingerprintAsync(sqlitePath, cancellationToken), snapshot.SqliteSha256);
                    await using var recovery = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = sqlitePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
                    }.ConnectionString);
                    await recovery.OpenAsync(cancellationToken);
                    await using var recovered = recovery.CreateCommand();
                    recovered.CommandText = "SELECT COUNT(*) FROM Workspaces WHERE WorkspaceId = '' AND Name = 'global'";
                    Assert.Equal(1L, await recovered.ExecuteScalarAsync(cancellationToken));
                    recovered.CommandText = """
                        SELECT WorkspaceId, Name, PromptTemplate, StatusPrompt, ImplementPrompt, PlanPrompt, IsEnabled
                        FROM Workspaces WHERE WorkspaceId <> ''
                        """;
                    await using (var portable = await recovered.ExecuteReaderAsync(cancellationToken))
                    {
                        Assert.True(await portable.ReadAsync(cancellationToken));
                        Assert.Equal(project.ToString("D"), portable.GetString(0));
                        Assert.Equal("Atlas café", portable.GetString(1));
                        Assert.Equal("portable κόσμος", portable.GetString(2));
                        Assert.Equal("verified", portable.GetString(3));
                        Assert.Equal("", portable.GetString(4));
                        Assert.True(portable.IsDBNull(5));
                        Assert.False(portable.GetBoolean(6));
                        Assert.False(await portable.ReadAsync(cancellationToken));
                    }

                    await AssertPromotedSnapshotAsync(recovered, automaticSessions, promoted.GetProperty("payloadHash").GetString()!,
                        cancellationToken);
                    var statusQuery = Microsoft.AspNetCore.Http.QueryString.Create(new Dictionary<string, string?>
                    {
                        ["migrationId"] = execution.MigrationId.ToString("D"),
                        ["projectId"] = execution.ProjectId.ToString("D"),
                        ["source"] = execution.Source,
                        ["manifestHash"] = execution.ManifestHash,
                        ["sourceFingerprint"] = execution.SourceFingerprint,
                        ["mode"] = execution.Mode,
                    });
                    using var status = await send("status" + statusQuery.ToUriComponent(), execution, route.OwnerSubjectId, "admin");
                    Assert.Equal(HttpStatusCode.OK, status.StatusCode);
                    using var statusBody = JsonDocument.Parse(await status.Content.ReadAsStringAsync(cancellationToken));
                    Assert.Equal(verified.RootElement.GetProperty("targetHead").GetString(),
                        statusBody.RootElement.GetProperty("targetHead").GetString());
                    var typedRequest = new QBrainAi.Client.Models.FederationMigrationExecutionRequest(project, migration,
                        execution.Source, hash, fingerprint);
                    var typedStatus = await sdk.Federation.GetSeedMigrationStatusAsync(typedRequest, cancellationToken);
                    Assert.Equal(statusBody.RootElement.GetProperty("targetHead").GetString(), typedStatus.TargetHead);
                    Assert.Equal(statusBody.RootElement.GetProperty("rows").GetInt64(), typedStatus.Rows);
                    // 2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-231.
                    using var mcpStatus = JsonDocument.Parse(await callSeedMcp("status", execution));
                    Assert.True(JsonElement.DeepEquals(statusBody.RootElement, mcpStatus.RootElement));
                    using var mcpVerified = JsonDocument.Parse(await callSeedMcp("verify", execution));
                    foreach (var field in new[] { "projectId", "migrationId", "state", "manifestHash", "targetHead", "verificationHash", "rows" })
                        Assert.True(JsonElement.DeepEquals(verified.RootElement.GetProperty(field), mcpVerified.RootElement.GetProperty(field)));
                    Assert.Equal(firstAudit, await ReadVerifiedOperatorAuditAsync());
                    await AssertMigrationProtocolAsync(sdk, typedRequest, typedStatus, cancellationToken);
                    Assert.Equal(firstAudit, await ReadVerifiedOperatorAuditAsync());
                    using var mcpAbort = JsonDocument.Parse(await callSeedMcp("abort", execution));
                    FederationSeedMcpLifecycleContract.AssertTransition(mcpAbort.RootElement, project,
                        migration, hash, "aborted");
                    Assert.Equal(typedStatus.TargetHead, mcpAbort.RootElement.GetProperty("targetHead").GetString());
                    var aborted = await sdk.Federation.ExecuteMigrationAsync(QBrainAi.Client.Models.FederationMigrationOperation.Abort,
                        typedRequest, cancellationToken);
                    Assert.Equal("aborted", aborted.State);
                    var closed = await sdk.Federation.GetSeedMigrationStatusAsync(typedRequest, cancellationToken);
                    Assert.Equal("aborted", closed.State);
                    Assert.Equal(typedStatus.TargetHead, closed.TargetHead);
                });

            var resumed = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                settings, ["resume", .. args, .. approval], cancellationToken);
            Assert.Equal(1, resumed.ExitCode);
            Assert.Equal("migration_attempt_closed", resumed.Error.Trim());
            Assert.Equal(fingerprint, await ReadFingerprintAsync(sourcePath, cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Checks R3 through the actual REPL protocol over the native migration route with the same fixture operator.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    private static async Task AssertMigrationProtocolAsync(QBrainAiClient sdk,
        QBrainAi.Client.Models.FederationMigrationExecutionRequest approved,
        QBrainAi.Client.Models.FederationMigrationExecutionReceipt expected, CancellationToken cancellationToken)
    {
        var yaml = new YamlSerializer();
        var protocol = new AgentStdioProtocol(yaml, new ReplCommandDispatcher(new GenericClientPassthrough(sdk)));

        AssertReceipt(await InvokeAsync("r3-status", "GetSeedMigrationStatusAsync", new { request = approved }));
        AssertReceipt(await InvokeAsync("r3-verify", "ExecuteMigrationAsync",
            new { operation = "Verify", request = approved }));

        var mismatched = approved with { ProjectId = Guid.NewGuid() };
        var denied = await Assert.ThrowsAsync<QBrainAiException>(() =>
            sdk.Federation.GetSeedMigrationStatusAsync(mismatched, cancellationToken));
        Assert.Equal("unauthorized_project", denied.ErrorCode);
        Assert.Equal((int)HttpStatusCode.Forbidden, denied.StatusCode);
        var refused = Assert.IsType<ErrorPayload>(await InvokeAsync("r3-denied", "GetSeedMigrationStatusAsync",
            new { request = mismatched }));
        Assert.Equal("r3-denied", refused.RequestId);
        Assert.Equal(denied.ErrorCode, refused.Code);
        Assert.NotNull(refused.Details);
        Assert.Equal("403", refused.Details["httpStatus"]?.ToString());
        Assert.False(refused.Retryable);
        AssertReceipt(await InvokeAsync("r3-after-denial", "GetSeedMigrationStatusAsync", new { request = approved }));

        void AssertReceipt(object? payload)
        {
            var result = Assert.IsType<ResultPayload>(payload);
            var receipt = Assert.IsAssignableFrom<IDictionary<object, object?>>(result.Result);
            Assert.Equal(expected.ProjectId.ToString("D"), receipt["projectId"]?.ToString());
            Assert.Equal(expected.MigrationId.ToString("D"), receipt["migrationId"]?.ToString());
            Assert.Equal(expected.ManifestHash, receipt["manifestHash"]?.ToString());
            Assert.Equal(expected.State, receipt["state"]?.ToString());
            Assert.Equal(expected.TargetHead, receipt["targetHead"]?.ToString());
            Assert.Equal(expected.VerificationHash, receipt["verificationHash"]?.ToString());
            Assert.Equal(expected.Rows?.ToString(System.Globalization.CultureInfo.InvariantCulture), receipt["rows"]?.ToString());
        }

        async Task<object?> InvokeAsync(string requestId, string method, object parameters)
        {
            var input = JsonSerializer.Serialize(new
            {
                type = "request",
                payload = new { requestId, method = $"client.Federation.{method}", @params = parameters },
            }, JsonSerializerOptions.Web);
            using var reader = new StringReader(input + "\n\n");
            using var writer = new StringWriter();
            await protocol.RunAsync(reader, writer, cancellationToken);
            var response = Assert.Single(yaml.DeserializeStream(writer.ToString()),
                envelope => envelope.Type is "result" or "error");
            return response.Payload;
        }
    }

    /// <summary>Seeds distinct automatic and explicitly selected native sessions with the full approved child graph.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    private static async Task WriteSessionFixtureAsync(McpDbContext source, string workspace, CancellationToken token)
    {
        var selected = new SessionLogEntity
        {
            Id = 1, WorkspaceId = workspace, SessionId = "S1", SourceType = "Codex", TurnCount = 1,
            AgentExecutablePath = "C:/host/private-executable.exe", SourceFilePath = "C:/host/private-transcript.json",
        };
        var turn = new SessionLogTurnEntity
        {
            Id = 1, WorkspaceId = workspace, RequestId = "turn-1", QueryTitle = "recover", PlanFile = "plan-a", TodoId = "TODO-7",
            Response = "token=fixture_response_value", RawContextJson = """{"value":"token=fixture_context_value"}""",
        };
        var commit = new SessionLogCommitEntity { Id = 1, WorkspaceId = workspace, Sha = "sha-a" };
        commit.Files.Add(new() { Id = 1, WorkspaceId = workspace, Path = "src/Workspace.cs" });
        turn.Commits.Add(commit);
        turn.Actions.Add(new() { Id = 1, WorkspaceId = workspace, Description = "read plan" });
        turn.Tags.Add(new() { Id = 1, WorkspaceId = workspace, Tag = "phase-3" });
        turn.ContextItems.Add(new() { Id = 1, WorkspaceId = workspace, ContextItem = "src/Workspace.cs" });
        turn.ProcessingDialog.Add(new()
        {
            Id = 1, WorkspaceId = workspace, Role = "assistant", Content = "safe context", Timestamp = DateTimeOffset.UnixEpoch,
        });
        turn.StringListItems.Add(new() { Id = 1, WorkspaceId = workspace, ListType = "DesignDecisions", Value = "verified" });
        selected.Turns.Add(turn);
        selected.Tags.Add(new() { Id = 1, WorkspaceId = workspace, Tag = "recovery" });
        source.SessionLogs.AddRange(selected, new() { Id = 2, WorkspaceId = workspace, SessionId = "auto-1", SourceType = "Codex" });
        await source.SaveChangesAsync(token);
    }

    /// <summary>Independently reads and validates the complete sanitized graph in authored Dolt storage.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    private static async Task AssertPromotedSnapshotAsync(System.Data.Common.DbCommand command, string[] automatic, string expectedHash, CancellationToken token)
    {
        command.CommandText = "SELECT SessionId, OriginNodeId, SourceType, `Rows`, PayloadHash, Payload FROM PromotedSessionSnapshots";
        await using var reader = await command.ExecuteReaderAsync(token);
        Assert.True(await reader.ReadAsync(token));
        var session = reader.GetString(0);
        Assert.Equal("LG", reader.GetString(1));
        Assert.Equal("Codex", reader.GetString(2));
        Assert.Equal(10, reader.GetInt64(3));
        Assert.Equal(expectedHash, reader.GetString(4));
        var payload = reader.GetFieldValue<byte[]>(5);
        Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(payload)));
        Assert.False(await reader.ReadAsync(token));

        using var graph = JsonDocument.Parse(payload);
        var rows = graph.RootElement.EnumerateArray().ToDictionary(
            row => row.GetProperty("table").GetString()!, StringComparer.Ordinal);
        var turn = rows["SessionLogTurns"].GetProperty("fields");
        var root = rows["SessionLogs"].GetProperty("fields");
        Assert.False(root.TryGetProperty("AgentExecutablePath", out _));
        Assert.False(root.TryGetProperty("SourceFilePath", out _));
        Assert.DoesNotContain("fixture_response_value", turn.GetProperty("Response").GetString(), StringComparison.Ordinal);
        using var raw = JsonDocument.Parse(turn.GetProperty("RawContextJson").GetString()!);
        Assert.Equal("[REDACTED:secret-assignment]", raw.RootElement.GetProperty("value").GetString());
        var observed = new[]
        {
            Child("SessionLogActions", "action", "turn", "Description"),
            Child("SessionLogCommits", "commit", "turn", "Sha"),
            Child("SessionLogCommitFiles", "commit-file", "commit", "Path"),
            Child("SessionLogTurnContexts", "context", "turn", "ContextItem"),
            Child("SessionLogProcessingDialogs", "dialog", "turn", "Content"),
            Child("SessionLogTurnStringLists", "string-list", "turn", "Value", "summary"),
            Child("SessionLogTags", "tag", "session", "Tag"),
            Child("SessionLogTurns", "turn", "session", "QueryTitle"),
            Child("SessionLogTurnTags", "turn-tag", "turn", "Tag"),
        };
        SessionPromotionContract.AssertPromoted(new(turn.GetProperty("PlanFile").GetString()!,
            turn.GetProperty("TodoId").GetString()!, [session], automatic, observed));

        PromotedSessionChild Child(string table, string kind, string parent, string property, string? keyPrefix = null)
        {
            var row = rows[table];
            var id = row.GetProperty("id").GetInt64();
            var parentId = row.GetProperty("parentId").GetInt64();
            Assert.Equal(1, parentId);
            var fields = row.GetProperty("fields");
            var originalParentColumn = parent switch
            {
                "session" => "SessionLogId",
                "commit" => "SessionLogCommitId",
                _ => "SessionLogTurnId",
            };
            Assert.Equal(parentId, fields.GetProperty(originalParentColumn).GetInt64());
            return new(kind, $"{keyPrefix ?? kind}-{id}", parent == "session" ? session : $"{parent}-{parentId}",
                fields.GetProperty(property).GetString()!);
        }
    }

    /// <summary>Independently hashes the native frozen SQLite file before and after the entire operation.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SourceRetainedAfterCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task<string> ReadFingerprintAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}
