using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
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
    /// <summary>Copies a migrated SQLite project and reads the reviewed mapped rows at the immutable Dolt commit.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-FailedVerifyCannotCutover; TEST-MCP-235.</remarks>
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
            await Phase3SeedPlanningServiceTests.CreateSourceAsync(options.Options, workspace, "TODO-7", "Native migration", cancellationToken);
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

            var verified = await FederationSeedPlanningService.WithVerifiedProjectAsync(provider, route, input, [],
                plan.ManifestHash, (manifest, reader, token) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, token),
                cancellationToken);
            Assert.Equal("verified", verified.State);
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
            query.CommandText = "SELECT Id FROM TodoItems AS OF @head";
            query.Parameters.AddWithValue("@head", verified.TargetHead);
            Assert.Equal("EXEC-TODO-LG-007", await query.ExecuteScalarAsync(cancellationToken));
            query.CommandText = "SELECT Value FROM TodoItemListItems AS OF @head";
            Assert.Equal("Preserve the approved scope for TODO-7", await query.ExecuteScalarAsync(cancellationToken));
            query.CommandText = "SELECT COUNT(*) FROM qbrain_seed_batch AS OF @head";
            await Assert.ThrowsAsync<MySqlException>(() => query.ExecuteScalarAsync(cancellationToken));
            Assert.Equal(fingerprint, await ReadFingerprintAsync(sourcePath, cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Starts through the real CLI and verifies, aborts and checks authorization through the hosted REST surface.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit, ac-FailedVerifyCannotCutover and ac-SeedPhaseRejectsJoin;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [Fact]
    public async Task AdministrativeEntryPointsShareTheIsolatedSeedAndRefuseInvalidVerification()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var fixture = new DoltNativeMigrationProbe();
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-admin-executor-");
        try
        {
            const string enrolledConnection = "Server=127.0.0.1;Port=1;Database=active_catalog;User ID=fixture;Connection Timeout=1";
            const string workspace = "/phase3-admin-seed-source";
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
            var copied = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(directory.FullName,
                settings, ["run", .. args, .. approval], cancellationToken);
            Assert.True(copied.ExitCode == 0, copied.Error);
            using var copyReceipt = JsonDocument.Parse(copied.Output);
            Assert.Equal("copied", copyReceipt.RootElement.GetProperty("state").GetString());
            Assert.DoesNotContain(enrolledConnection, copied.Output, StringComparison.Ordinal);
            Assert.DoesNotContain(fixture.ConnectionString, copied.Output, StringComparison.Ordinal);

            var execution = new FederationMigrationExecutionRequest(migration, project, "legacy", hash, fingerprint);
            await using var observer = new MySqlConnection(fixture.ConnectionString);
            await observer.OpenAsync(cancellationToken);
            await using var edit = observer.CreateCommand();
            edit.CommandText = "UPDATE TodoItems SET Done = 2 WHERE Id = 'TODO-7'";
            Assert.Equal(1, await edit.ExecuteNonQueryAsync(cancellationToken));
            await Phase3SeedPlanningServiceTests.AssertHostedPlanAsync(directory.FullName, settings, route,
                new(migration, project, "legacy"), hash, cancellationToken, async send =>
                {
                    using var refused = await send("verify", execution, route.OwnerSubjectId, "admin");
                    Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                    using var refusal = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(cancellationToken));
                    Assert.Equal("migration_verification_failed", refusal.RootElement.GetProperty("error").GetString());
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
                    using var aborted = await send("abort", execution, route.OwnerSubjectId, "admin");
                    Assert.Equal(HttpStatusCode.OK, aborted.StatusCode);
                    using var abortBody = JsonDocument.Parse(await aborted.Content.ReadAsStringAsync(cancellationToken));
                    Assert.Equal("aborted", abortBody.RootElement.GetProperty("state").GetString());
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
