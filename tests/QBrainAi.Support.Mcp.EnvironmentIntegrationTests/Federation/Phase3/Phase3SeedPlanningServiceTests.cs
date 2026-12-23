using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using QBrainAi.Client;
using QBrainAi.Repl.Core;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

using QBrainAi.Support.Mcp.Tests.Federation.Phase3;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Verifies the shared seed planning service against the real legacy schema and project model.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-ThreeSourceProviderRoundTrip;
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. Exercises the complete deployed SQLite migration chain.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase3SeedPlanningServiceTests
{
    private const string RequestedHumanId = "IMPL-UNITGREEN-001";
    private const string ProvisionalId = "EXEC-TODO-LB-091";
    private const string CanonicalId = "EXEC-TODO-LG-007";

    /// <summary>Proves that the audit oracle detects missing, misattributed, mismatched, and duplicate records.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002/003, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-184 ac-AuditReachesHub, TR-MCP-FEDERATION-010/011, TEST-MCP-231/232.
    /// 2026-12-19: TASK-FEDPH7-007, FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010,
    /// TEST-MCP-231. Rejects missing audit, incorrect project and attempt, and a different verified target head.</remarks>
    [Fact]
    public void SeedOperatorAuditMockGate()
    {
        var project = Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb");
        var migration = Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d");
        var manifestHash = new string('A', 64);
        var verificationHash = new string('B', 64);
        var head = "verified-seed-head";

        FederationAuditRecord MakeRecord(string actor, string agent, string digest)
        {
            var payload = JsonSerializer.Serialize(new
            {
                migrationId = migration, manifestHash, targetHead = head, verificationHash = digest, agentSource = agent,
            });
            return new("LG", Guid.NewGuid(), project, "migration", migration.ToString("D"), 1, DateTimeOffset.UnixEpoch,
                actor, "seed_verification_recorded", 1, FederationAuditRecord.HashPayload(payload), payload);
        }

        void Check(IReadOnlyList<FederationAuditRecord> records) =>
            AssertSeedOperatorAudit(records, project, migration, "LG", "fixture-owner", "Codex", manifestHash, head, verificationHash);

        var valid = MakeRecord("fixture-owner", "Codex", verificationHash);
        Check([valid]);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check([]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check([valid with { ProjectId = Guid.Empty }]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check([valid with { EntityId = Guid.Empty.ToString("D") }]));
        var wrongHeadPayload = JsonSerializer.Serialize(new
        {
            migrationId = migration, manifestHash, targetHead = "another-seed-head", verificationHash, agentSource = "Codex",
        });
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check([valid with
        {
            Payload = wrongHeadPayload, PayloadHash = FederationAuditRecord.HashPayload(wrongHeadPayload),
        }]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check([MakeRecord("Codex", "Codex", verificationHash)]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check([MakeRecord("fixture-owner", "GrokCode", verificationHash)]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check([MakeRecord("fixture-owner", "Codex", new string('C', 64))]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check([valid, valid]));
    }

    /// <summary>Checks the durable verification audit envelope against the approved operator and verified attempt.</summary>
    internal static FederationAuditRecord AssertSeedOperatorAudit(IReadOnlyList<FederationAuditRecord> records,
        Guid project, Guid migration, string node, string actor, string agent, string manifest, string head, string digest)
    {
        var record = Assert.Single(records, item => item.Action == "seed_verification_recorded");
        Assert.Equal(project, record.ProjectId);
        Assert.Equal(node, record.OriginNodeId);
        Assert.Equal("migration", record.EntityKind);
        Assert.Equal(migration.ToString("D"), record.EntityId);
        Assert.Equal(actor, record.Actor);
        Assert.True(record.OriginSequence > 0);
        Assert.Equal(1, record.PayloadVersion);
        Assert.Equal(FederationAuditRecord.HashPayload(record.Payload), record.PayloadHash);
        using var document = JsonDocument.Parse(record.Payload);
        Assert.Equal(migration, document.RootElement.GetProperty("migrationId").GetGuid());
        Assert.Equal(manifest, document.RootElement.GetProperty("manifestHash").GetString());
        Assert.Equal(head, document.RootElement.GetProperty("targetHead").GetString());
        Assert.Equal(digest, document.RootElement.GetProperty("verificationHash").GetString());
        Assert.Equal(agent, document.RootElement.GetProperty("agentSource").GetString());
        return record;
    }

    /// <summary>Proves that migration-status assertions reject a wrong denial, wrong project, and leaked receipt data.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-010/012, TEST-MCP-231/233.</remarks>
    [Fact]
    public void OperatorMigrationStatusMockGate()
    {
        var project = Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb");
        string Reply(string code, Guid projectId) => JsonSerializer.Serialize(new { code, projectId });

        AssertMigrationStatusDenial(Reply("invalid_token", project), "invalid_token", project);
        AssertMigrationStatusDenial(Reply("unauthorized_project", project), "unauthorized_project", project);
        AssertMigrationStatusDenial(Reply("invalid_migration_scope", project), "invalid_migration_scope", project);

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertMigrationStatusDenial(Reply("invalid_migration_scope", project), "invalid_token", project));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertMigrationStatusDenial(Reply("invalid_token", Guid.NewGuid()), "invalid_token", project));
        var leaked = JsonSerializer.Serialize(new { code = "invalid_token", projectId = project, targetHead = "fixture-head" });
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertMigrationStatusDenial(leaked, "invalid_token", project));
    }

    /// <summary>Checks a normalized migration status refusal with no isolated target receipt.</summary>
    private static void AssertMigrationStatusDenial(string response, string code, Guid projectId)
    {
        using var document = JsonDocument.Parse(response);
        Assert.Equal(code, document.RootElement.GetProperty("code").GetString());
        Assert.Equal(projectId, document.RootElement.GetProperty("projectId").GetGuid());
        Assert.False(document.RootElement.TryGetProperty("targetHead", out _));
        Assert.False(document.RootElement.TryGetProperty("verificationHash", out _));
    }

    /// <summary>Plans a modeled frozen source without opening the future Dolt target or changing the preserved file.</summary>
    [Fact]
    public async Task PlansMigratedSqliteWithInstalledLegacyAndProjectModels()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-service-");
        try
        {
            var path = Path.Combine(directory.FullName, "legacy #snapshot.sqlite");
            var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
            var options = McpDatabaseProviderFactory.CreateOptions("sqlite", connectionString);
            var contextOptions = new DbContextOptionsBuilder<McpDbContext>();
            McpDatabaseProviderFactory.Configure(contextOptions, options);
            var workspace = Directory.CreateDirectory(Path.Combine(directory.FullName, "atlas-workspace")).FullName;
            var workspaceId = WorkspaceIdentity.GetStorageKey(workspace);
            var installed = await CreateSourceAsync(contextOptions.Options, workspace, "TODO-7", "Reviewed legacy fixture",
                cancellationToken);
            var before = await ReadFingerprintAsync(path, cancellationToken);
            var projectId = Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb");
            var route = new FederationProjectRoute(projectId, "LG", "fixture-owner", workspace, "phase2", "main",
                "Server=127.0.0.1;Port=1;Database=fixture;User ID=fixture;Connection Timeout=1");
            var input = new FederationMigrationPlanInput(
                Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"), projectId, workspaceId, McpDatabaseProviderKind.Sqlite,
                "", "phase2", before, "fixture-v1", [], [], ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty, [], [])
            {
                SourceOriginNodeId = "LG",
                IsPortableMemoryValue = static (_, _) => true,
            };

            var first = await FederationSeedPlanningService.PlanAsync(options, route, input, [], cancellationToken);
            var second = await FederationSeedPlanningService.PlanAsync(options, route, input, [], cancellationToken);
            Assert.Equal(first.ManifestHash, second.ManifestHash);
            Assert.Equal(installed, first.SourceSchema);
            Assert.Equal(before, first.SourceFingerprint);
            Assert.Equal("LG", first.SourceOriginNodeId);
            Assert.Equal(24, first.Tables.Count(table => table.Policy.Disposition == FederationMigrationDisposition.Project));
            Assert.Equal(2, first.Tables.Count(table => table.Policy.Disposition == FederationMigrationDisposition.Audit));
            Assert.DoesNotContain(first.Tables, table => table.Table.Name == "HostileReviewArtifactLinks");
            var sqliteLock = Assert.Single(first.Tables, table => table.Table.Name == "__EFMigrationsLock");
            Assert.Equal(FederationMigrationDisposition.Operational, sqliteLock.Policy.Disposition);
            Assert.Equal(0L, sqliteLock.Table.Rows);
            var workspaceTable = Assert.Single(first.Tables, table => table.Table.Name == "Workspaces");
            Assert.Equal(0L, workspaceTable.Table.ProjectRows);
            Assert.Equal(before, await ReadFingerprintAsync(path, cancellationToken));
            var reviewed = input with { Aliases = [new("LG", "EXEC-TODO", "TODO-7", "EXEC-TODO-LG-007", "fixture-review")] };
            var approved = await FederationSeedPlanningService.PlanAsync(options, route, reviewed, [], cancellationToken);
            var count = await FederationSeedPlanningService.WithVerifiedProjectAsync(options, route, reviewed, [],
                approved.ManifestHash, ReadMappedProjectAsync, cancellationToken);
            Assert.Equal(2, count);

            await AssertLocalCommandAsync(directory.FullName, connectionString, path, input, route, cancellationToken);

            var missingWorkspace = input with { SourceWorkspaceId = "missing-workspace" };
            var rejection = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationSeedPlanningService.PlanAsync(options, route, missingWorkspace, [], cancellationToken));
            Assert.Equal("The registered workspace is missing or ambiguous in the frozen source.", rejection.Message);

            var wrongProject = input with { ProjectId = Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d") };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationSeedPlanningService.PlanAsync(options, route, wrongProject, [], cancellationToken));

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(cancellationToken);
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp") VALUES (1, '2026-12-08 09:00:00')
                    """;
                Assert.Equal(1, await command.ExecuteNonQueryAsync(cancellationToken));
            }

            var locked = await ReadFingerprintAsync(path, cancellationToken);
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() => FederationSeedPlanningService.PlanAsync(
                options, route, input with { SourceFingerprint = locked }, [], cancellationToken));
            Assert.Equal("Frozen source has an active writer in '__EFMigrationsLock'.", busy.Message);
            Assert.Equal(locked, await ReadFingerprintAsync(path, cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Checks mapped project ownership, parent order, legacy links and retained historical text.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; FR-MCP-187 ac-ThreeSourceProviderRoundTrip;
    /// TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
    private static async Task<int> ReadMappedProjectAsync(FederationMigrationManifest manifest,
        FederationSeedProjectReader reader, CancellationToken cancellationToken)
    {
        var labels = reader.Tables.Select(table => table.Target.Name).ToList();
        Assert.Equal(24, labels.Count);
        Assert.True(labels.IndexOf("TodoItems") < labels.IndexOf("TodoItemListItems"));
        Assert.True(labels.IndexOf("Memories") < labels.IndexOf("MemoryVersions"));
        var count = 0;
        foreach (var table in reader.Tables)
        {
            await foreach (var page in reader.ReadBatchesAsync(table, 1, cancellationToken))
            {
                var cells = page.Projection.Columns.Zip(Assert.Single(page.Rows))
                    .ToDictionary(pair => pair.First.Name, pair => pair.Second, StringComparer.Ordinal);
                Assert.Equal(manifest.ProjectId.ToString("D"), cells["WorkspaceId"]);
                if (page.Table == "TodoItems")
                    Assert.Equal("EXEC-TODO-LG-007", cells["Id"]);
                else
                {
                    Assert.Equal("TodoItemListItems", page.Table);
                    Assert.Equal("EXEC-TODO-LG-007", cells["TodoId"]);
                    Assert.Equal("Preserve the approved scope for TODO-7", cells["Value"]);
                }

                count++;
            }
        }

        return count;
    }

    /// <summary>Creates fixture data through the provider-owned migrations and original EF model.</summary>
    internal static async Task<string> CreateSourceAsync(
        DbContextOptions<McpDbContext> options, string workspace, string todoId, string title, CancellationToken cancellationToken)
    {
        var workspaceId = WorkspaceIdentity.GetStorageKey(workspace);
        await using var db = new McpDbContext(options);
        await db.Database.MigrateAsync(cancellationToken);
        var installed = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Last();
        db.Workspaces.Add(new WorkspaceEntity { WorkspaceId = workspaceId, WorkspacePath = workspace, Name = "Atlas" });
        await db.SaveChangesAsync(cancellationToken);
        db.TodoItems.Add(new TodoItemEntity
        {
            WorkspaceId = workspaceId, Id = todoId, Title = title, Section = "fixture", Priority = "medium",
        });
        await db.SaveChangesAsync(cancellationToken);
        db.TodoItemListItems.Add(new TodoItemListItemEntity
        {
            WorkspaceId = workspaceId, TodoId = todoId, ListType = "Description", Value = "Preserve the approved scope for TODO-7",
        });
        await db.SaveChangesAsync(cancellationToken);
        return installed;
    }

    private static async Task AssertLocalCommandAsync(
        string directory, string sourceConnection, string snapshot, FederationMigrationPlanInput input, FederationProjectRoute route,
        CancellationToken cancellationToken)
    {
        const string enrollment = "Mcp:Federation:Projects:0:";
        const string source = "Mcp:Federation:Migration:Sources:legacy:";
        const string peer = "Mcp:Federation:Migration:Sources:peer:";
        const string peerWorkspace = "/home/fixture/atlas";
        var peerPath = Path.Combine(directory, "peer.sqlite");
        var peerConnection = new SqliteConnectionStringBuilder { DataSource = peerPath, Pooling = false }.ConnectionString;
        var peerContext = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(peerContext, McpDatabaseProviderFactory.CreateOptions("sqlite", peerConnection));
        await CreateSourceAsync(peerContext.Options, peerWorkspace, "TODO-91", " reviewed LEGACY fixture ", cancellationToken);
        await using (var peerDb = new McpDbContext(peerContext.Options))
        {
            var peerWorkspaceId = WorkspaceIdentity.GetStorageKey(peerWorkspace);
            peerDb.TodoItems.Add(new TodoItemEntity
            {
                WorkspaceId = peerWorkspaceId, Id = ProvisionalId, Title = "Reviewed legacy fixture",
                Section = "fixture", Priority = "medium",
            });
            await peerDb.SaveChangesAsync(cancellationToken);
            peerDb.TodoItemListItems.AddRange(
                new TodoItemListItemEntity
                {
                    WorkspaceId = peerWorkspaceId, TodoId = ProvisionalId,
                    ListType = "Description", Value = "Preserve the approved scope for TODO-7",
                },
                new TodoItemListItemEntity
                {
                    WorkspaceId = peerWorkspaceId, TodoId = ProvisionalId,
                    ListType = TodoItemListItemEntity.FederationHumanIdListType, Value = RequestedHumanId,
                });
            await peerDb.SaveChangesAsync(cancellationToken);
        }
        var peerHash = await ReadFingerprintAsync(peerPath, cancellationToken);
        const string fixtureDolt = "Server=127.0.0.1;Port=1;Database=fixture;User ID=fixture;Connection Timeout=1";
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [$"{enrollment}ProjectId"] = route.ProjectId.ToString("D"),
            [$"{enrollment}LocalPath"] = route.LocalPath,
            [$"{enrollment}NodeId"] = route.NodeId,
            [$"{enrollment}OwnerSubjectId"] = route.OwnerSubjectId,
            [$"{enrollment}SchemaVersion"] = route.SchemaVersion,
            [$"{enrollment}Branch"] = route.Branch,
            [$"{enrollment}Provider"] = "dolt",
            [$"{enrollment}ConnectionName"] = "target-fixture",
            ["ConnectionStrings:target-fixture"] = fixtureDolt,
            ["ConnectionStrings:source-fixture"] = sourceConnection,
            ["ConnectionStrings:peer-fixture"] = peerConnection,
            [$"{source}ProjectId"] = route.ProjectId.ToString("D"),
            [$"{source}WorkspaceId"] = input.SourceWorkspaceId,
            [$"{source}OriginNodeId"] = route.NodeId,
            [$"{source}Provider"] = "sqlite",
            [$"{source}ConnectionName"] = "source-fixture",
            [$"{source}BackupPath"] = snapshot,
            [$"{source}BackupFingerprint"] = input.SourceFingerprint,
            [$"{source}TransformationRevision"] = input.TransformationRevision,
            [$"{source}WriterInventory:0"] = "McpDbContext.SaveChanges",
            [$"{source}WriterPolicies:0:Writer"] = "McpDbContext.SaveChanges",
            [$"{source}WriterPolicies:0:Disposition"] = "Operational",
            [$"{source}WriterPolicies:0:Reason"] = "Original writer remains on the retained source",
            [$"{source}PeerSources:0"] = "peer",
            [$"{peer}ProjectId"] = route.ProjectId.ToString("D"),
            [$"{peer}WorkspaceId"] = WorkspaceIdentity.GetStorageKey(peerWorkspace),
            [$"{peer}OriginNodeId"] = "LB",
            [$"{peer}Provider"] = "sqlite",
            [$"{peer}ConnectionName"] = "peer-fixture",
            [$"{peer}BackupPath"] = peerPath,
            [$"{peer}BackupFingerprint"] = peerHash,
            [$"{peer}TransformationRevision"] = input.TransformationRevision,
            [$"{peer}WriterInventory:0"] = "McpDbContext.SaveChanges",
            [$"{peer}WriterPolicies:0:Writer"] = "McpDbContext.SaveChanges",
            [$"{peer}WriterPolicies:0:Disposition"] = "Operational",
            [$"{peer}WriterPolicies:0:Reason"] = "Original writer remains on the retained source",
        };
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var request = new FederationMigrationPlanRequest(input.MigrationId, route.ProjectId, "legacy");
        var expected = await FederationMigrationAdministration.PlanAsync(request, route, configuration, cancellationToken);
        var result = await RunMigrationCommandAsync(directory, settings,
            ["plan", "--project-id", route.ProjectId.ToString("D"), "--workspace", route.LocalPath, "--source", "legacy",
                "--migration-id", input.MigrationId.ToString("D")], cancellationToken);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Empty(result.Error);
        var json = result.Output;
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected.ManifestHash, document.RootElement.GetProperty("manifestHash").GetString());
        Assert.Equal(input.SourceFingerprint, document.RootElement.GetProperty("sourceBackupFingerprint").GetString());
        Assert.DoesNotContain(sourceConnection, json, StringComparison.Ordinal);
        Assert.DoesNotContain(fixtureDolt, json, StringComparison.Ordinal);
        Assert.DoesNotContain(peerConnection, json, StringComparison.Ordinal);
        var candidate = Assert.Single(document.RootElement.GetProperty("duplicates").EnumerateArray(),
            item => item.GetProperty("firstId").GetString() == "TODO-91");
        Assert.Equal("TODO-91", candidate.GetProperty("firstId").GetString());
        Assert.Equal("TODO-7", candidate.GetProperty("secondId").GetString());
        var observedPeer = Assert.Single(document.RootElement.GetProperty("peerSnapshots").EnumerateArray());
        Assert.Equal("LB", observedPeer.GetProperty("originNodeId").GetString());
        Assert.Equal(peerHash, observedPeer.GetProperty("backupFingerprint").GetString());
        Assert.Empty(document.RootElement.GetProperty("aliases").EnumerateArray());
        Assert.Equal(input.SourceFingerprint, await ReadFingerprintAsync(snapshot, cancellationToken));
        Assert.Equal(peerHash, await ReadFingerprintAsync(peerPath, cancellationToken));
        await AssertHostedPlanAsync(directory, settings, route, request, expected.ManifestHash, cancellationToken,
            verifyIdentityReview: true);
        Assert.Equal(input.SourceFingerprint, await ReadFingerprintAsync(snapshot, cancellationToken));
        Assert.Equal(peerHash, await ReadFingerprintAsync(peerPath, cancellationToken));
    }

    /// <summary>Runs the actual maintenance entry point with fixture-only trusted registrations.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-SeedPhaseRejectsJoin;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<(int ExitCode, string Output, string Error)> RunMigrationCommandAsync(
        string directory, Dictionary<string, string?> settings, string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("Mcp__", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("QBrainAi__", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);

        foreach (var (key, value) in settings)
            start.Environment[key.Replace(":", "__", StringComparison.Ordinal)] = value;

        foreach (var argument in new[] { typeof(FederationMigrationPlanRequest).Assembly.Location, "database", "migrate" }.Concat(arguments))
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the migration command.");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await stdout, await stderr);
    }

    /// <summary>Exercises the actual administration route and JWT authorization against the same frozen sources.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-DifferentIdsSameTodoDetected and FR-MCP-187 ac-ChangedSnapshotRejected,
    /// TEST-MCP-230/235. Bind the typed client to the authenticated host and verify exact source and duplicate evidence.
    /// 2026-12-18: ac-PluginIdentityDiagnostics. Compare the installed signed-in wrapper to the same frozen fixture.</remarks>
    internal static async Task AssertHostedPlanAsync(
        string directory, Dictionary<string, string?> settings, FederationProjectRoute route,
        FederationMigrationPlanRequest request, string expectedHash, CancellationToken cancellationToken,
        Func<Func<string, object, string, string, Task<HttpResponseMessage>>, QBrainAiClient,
            Func<string, FederationMigrationExecutionRequest, Task<string>>,
            Func<Task<IReadOnlyList<FederationAuditRecord>>>, Task>? exerciseOperations = null,
        bool verifyIdentityReview = false)
    {
        settings[HostDefaults.EnvironmentKey] = "Test";
        settings[HostDefaults.ContentRootKey] = directory;
        settings["DataFolder"] = directory;
        settings["Mcp:RepoRoot"] = directory;
        settings["Mcp:DataDirectory"] = directory;
        // 2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.
        settings["Mcp:UseInMemoryDatabaseForTests"] = (exerciseOperations is null && !verifyIdentityReview).ToString();
        settings["Mcp:Database:Sqlite:ConnectionString"] = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "admin-control.sqlite"), Pooling = false,
        }.ConnectionString;
        settings["Mcp:Database:Provider"] = "sqlite";
        settings["Mcp:Database:Role"] = "control";
        settings["Mcp:GraphRag:Enabled"] = "false";
        settings["Mcp:Auth:Authority"] = SeedPlanningHost.Authority;
        settings["Mcp:Auth:Audience"] = SeedPlanningHost.Audience;
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        FederationHubEnrollmentStore? hub = null;
        if (verifyIdentityReview)
        {
            var hubOptions = McpDatabaseProviderFactory.CreateOptions("sqlite", new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory, "identity-review-hub.sqlite"), Pooling = false,
            }.ConnectionString);
            await FederationHubControlDbContext.EnsureReadyAsync(new(hubOptions, new(false, null, null, null, null, null, null)),
                cancellationToken);
            hub = new(hubOptions, TimeProvider.System);
            await hub.ProvisionAsync(route.ProjectId, route.NodeId, route.OwnerSubjectId, route.SchemaVersion, cancellationToken);
            await hub.ReserveHumanIdAsync(new(Guid.NewGuid(), route.ProjectId, "Todo", RequestedHumanId, route.NodeId),
                route.OwnerSubjectId, cancellationToken);
        }
        await using var host = new SeedPlanningHost(settings, key, hub);
        var wrapperScript = verifyIdentityReview
            ? Environment.GetEnvironmentVariable(InstalledDiagnosticWrapper.ScriptVariable)
            : null;
        if (!string.IsNullOrWhiteSpace(wrapperScript))
            host.UseKestrel(0);
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (!string.IsNullOrWhiteSpace(wrapperScript))
            client.BaseAddress = InstalledDiagnosticWrapper.GetSocketOrigin(host.Services);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await control.Database.EnsureCreatedAsync(cancellationToken);
            control.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = WorkspaceIdentity.GetStorageKey(route.LocalPath), WorkspacePath = route.LocalPath,
                Name = "Fixture", IsPrimary = true,
            });
            await control.SaveChangesAsync(cancellationToken);
        }

        Task<HttpResponseMessage> SendAsync(FederationMigrationPlanRequest plan, string subject, string role) =>
            SendOperationAsync("plan", plan, subject, role);

        string IssueToken(string subject, string role) =>
            new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = SeedPlanningHost.Authority, Audience = SeedPlanningHost.Audience,
                Subject = new ClaimsIdentity([new Claim("sub", subject), new Claim("realm_roles", role)]),
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            });

        async Task<HttpResponseMessage> SendOperationAsync(string operation, object body, string subject, string role)
        {
            var token = IssueToken(subject, role);
            var isQuery = operation.StartsWith("status?", StringComparison.Ordinal);
            using var message = new HttpRequestMessage(isQuery ? HttpMethod.Get : HttpMethod.Post, "/mcpserver/federation/migration/" + operation);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            message.Headers.Add("X-Workspace-Path", route.LocalPath);
            if (operation == "verify")
                message.Headers.Add("X-Federation-Agent", nameof(FederationAgentSource.Codex));
            if (!isQuery)
                message.Content = JsonContent.Create(body);
            return await client.SendAsync(message, cancellationToken);
        }

        using var successful = await SendAsync(request, route.OwnerSubjectId, "admin");
        var body = await successful.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(successful.IsSuccessStatusCode, body);
        using var manifest = JsonDocument.Parse(body);
        Assert.Equal(expectedHash, manifest.RootElement.GetProperty("manifestHash").GetString());

        var authorized = new QBrainAiClient(client, new QBrainAiClientOptions
        {
            BaseUrl = client.BaseAddress!,
            WorkspacePath = route.LocalPath,
            BearerToken = IssueToken(route.OwnerSubjectId, "admin"),
            FederationAgent = FederationAgentSource.Codex,
        });
        var typed = await authorized.Federation.PlanSeedMigrationAsync(request.ProjectId, request.MigrationId, request.Source, cancellationToken);
        Assert.Equal(request.ProjectId, typed.ProjectId);
        Assert.Equal(request.MigrationId, typed.MigrationId);
        Assert.Equal(expectedHash, typed.ManifestHash);
        Assert.Equal(manifest.RootElement.GetProperty("sourceFingerprint").GetString(), typed.SourceFingerprint);
        Assert.NotNull(typed.SourceAccounting);
        Assert.Equal(manifest.RootElement.GetProperty("sourceBackupFingerprint").GetString(),
            typed.SourceAccounting["sourceBackupFingerprint"].GetString());
        Assert.Equal(manifest.RootElement.GetProperty("tables").GetArrayLength(), typed.SourceAccounting["tables"].GetArrayLength());
        Assert.Equal(manifest.RootElement.GetProperty("aliases").GetArrayLength(), typed.Aliases.Count);
        Assert.Equal(manifest.RootElement.GetProperty("duplicates").EnumerateArray().Select(candidate => (
                candidate.GetProperty("firstOriginNodeId").GetString(), candidate.GetProperty("firstId").GetString(),
                candidate.GetProperty("secondOriginNodeId").GetString(), candidate.GetProperty("secondId").GetString(),
                candidate.GetProperty("evidenceHash").GetString())),
            typed.Duplicates.Select(candidate => ((string?)candidate.FirstOriginNodeId, (string?)candidate.FirstId,
                (string?)candidate.SecondOriginNodeId, (string?)candidate.SecondId, (string?)candidate.EvidenceHash)));

        var foreign = new FederationClient(client, new QBrainAiClientOptions
        {
            BaseUrl = client.BaseAddress!,
            WorkspacePath = route.LocalPath,
            BearerToken = IssueToken("another-owner", "admin"),
        });
        var refusal = await Assert.ThrowsAsync<QBrainAiException>(() =>
            foreign.PlanSeedMigrationAsync(request.ProjectId, request.MigrationId, request.Source, cancellationToken));
        Assert.Equal((int)HttpStatusCode.Forbidden, refusal.StatusCode);

        var keys = host.Services.GetRequiredService<WorkspaceTokenService>();
        var workspaceKey = keys.GetToken(route.LocalPath) ?? keys.GenerateToken(route.LocalPath);
        using var keyOnlyPlan = new HttpRequestMessage(HttpMethod.Post, "/mcpserver/federation/migration/plan")
        {
            Content = JsonContent.Create(request),
        };
        keyOnlyPlan.Headers.Add("X-Workspace-Path", route.LocalPath);
        keyOnlyPlan.Headers.Add("X-Api-Key", workspaceKey);
        using var keyOnlyRefusal = await client.SendAsync(keyOnlyPlan, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, keyOnlyRefusal.StatusCode);

        // 2026-12-17: FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-012 and TEST-MCP-233.
        // Exercise the marker-key client configuration used by the wrappers through their REPL protocol.
        var markerClient = new QBrainAiClient(client, new QBrainAiClientOptions
        {
            BaseUrl = client.BaseAddress!,
            WorkspacePath = route.LocalPath,
            ApiKey = workspaceKey,
            FederationAgent = FederationAgentSource.Codex,
        });
        var yaml = new YamlSerializer();
        var protocol = new AgentStdioProtocol(yaml, new ReplCommandDispatcher(new GenericClientPassthrough(markerClient)));
        var nonOperatorClient = new QBrainAiClient(client, new QBrainAiClientOptions
        {
            BaseUrl = client.BaseAddress!,
            WorkspacePath = route.LocalPath,
            BearerToken = IssueToken(route.OwnerSubjectId, "user"),
            FederationAgent = FederationAgentSource.Codex,
        });
        var nonOperatorProtocol = new AgentStdioProtocol(yaml, new ReplCommandDispatcher(new GenericClientPassthrough(nonOperatorClient)));
        var exactExecution = new QBrainAi.Client.Models.FederationMigrationExecutionRequest(
            request.ProjectId, request.MigrationId, request.Source, expectedHash, typed.SourceFingerprint);
        var markerCalls = new (string Id, string Method, object Parameters)[]
        {
            ("plan", nameof(FederationClient.PlanSeedMigrationAsync), new { request.ProjectId, request.MigrationId, request.Source }),
            ("status", nameof(FederationClient.GetSeedMigrationStatusAsync), new { request = exactExecution }),
        };
        var mutations = Enum.GetNames<QBrainAi.Client.Models.FederationMigrationOperation>()
            .Select(operation => (Id: operation, Method: nameof(FederationClient.ExecuteMigrationAsync),
                Parameters: (object)new { operation, request = exactExecution }));
        foreach (var (id, method, parameters) in markerCalls.Concat(mutations))
        {
            var input = JsonSerializer.Serialize(new
            {
                type = "request",
                payload = new { requestId = id, method = $"client.Federation.{method}", @params = parameters },
            }, JsonSerializerOptions.Web);
            await AssertOperatorRefusalAsync(protocol, input, id, "invalid_token", "401");
            await AssertOperatorRefusalAsync(nonOperatorProtocol, input, id, "unauthorized_project", "403");
        }

        async Task AssertOperatorRefusalAsync(AgentStdioProtocol caller, string input, string requestId, string code, string status)
        {
            using var reader = new StringReader(input + "\n\n");
            using var writer = new StringWriter();
            await caller.RunAsync(reader, writer, cancellationToken);
            var response = Assert.Single(yaml.DeserializeStream(writer.ToString()), item => item.Type is "result" or "error");
            var denied = Assert.IsType<ErrorPayload>(response.Payload);
            Assert.Equal(requestId, denied.RequestId);
            Assert.NotNull(denied.Details);
            Assert.Equal(code, denied.Code);
            Assert.Equal(status, denied.Details["httpStatus"]?.ToString());
            Assert.False(denied.Retryable);
        }

        using var nonAdminRefusal = await SendAsync(request, route.OwnerSubjectId, "user");
        Assert.Equal(HttpStatusCode.Forbidden, nonAdminRefusal.StatusCode);

        // 2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract and FR-MCP-185 ac-PluginLeastPrivilegeDenial.
        // Pin the authorized validation outcome using the existing REST route before checking streamable MCP.
        var invalidStatus = new FederationMigrationExecutionRequest(request.MigrationId, request.ProjectId, request.Source,
            expectedHash, "not-a-fingerprint");
        using var restStatus = await SendOperationAsync("status", invalidStatus, route.OwnerSubjectId, "admin");
        Assert.Equal(HttpStatusCode.Conflict, restStatus.StatusCode);
        using var restDiagnostic = JsonDocument.Parse(await restStatus.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal("invalid_migration_scope", restDiagnostic.RootElement.GetProperty("error").GetString());

        foreach (var operation in new[] { "status", "verify", "run", "resume", "abort" })
        {
            AssertMigrationStatusDenial(await CallSeedMcpAsync(operation, null), "invalid_token", request.ProjectId);
            AssertMigrationStatusDenial(await CallSeedMcpAsync(operation, IssueToken(route.OwnerSubjectId, "user")),
                "unauthorized_project", request.ProjectId);
            AssertMigrationStatusDenial(await CallSeedMcpAsync(operation, IssueToken(route.OwnerSubjectId, "admin")),
                "invalid_migration_scope", request.ProjectId);
        }

        var missingSource = request with { Source = "missing-source" };
        using var restMissing = await SendAsync(missingSource, route.OwnerSubjectId, "admin");
        Assert.Equal(HttpStatusCode.Conflict, restMissing.StatusCode);
        using var restMissingDiagnostic = JsonDocument.Parse(await restMissing.Content.ReadAsStringAsync(cancellationToken));
        var missingCode = restMissingDiagnostic.RootElement.GetProperty("error").GetString();
        Assert.Equal("invalid_migration_scope", missingCode);
        foreach (var operation in new[] { "plan", "dry_run" })
        {
            var toolName = "federation_migration_" + operation;
            var ownerToken = IssueToken(route.OwnerSubjectId, "admin");
            using var planResult = JsonDocument.Parse(await CallMigrationMcpAsync(toolName, request, ownerToken));
            FederationSeedMcpLifecycleContract.AssertSamePlan(manifest.RootElement, planResult.RootElement);
            AssertMigrationStatusDenial(await CallMigrationMcpAsync(toolName, request, null),
                "invalid_token", request.ProjectId);
            AssertMigrationStatusDenial(await CallMigrationMcpAsync(toolName, request, IssueToken(route.OwnerSubjectId, "user")),
                "unauthorized_project", request.ProjectId);
            AssertMigrationStatusDenial(await CallMigrationMcpAsync(toolName, missingSource, ownerToken),
                missingCode!, request.ProjectId);
        }

        Task<string> CallSeedMcpAsync(string operation, string? bearer, FederationMigrationExecutionRequest? statusRequest = null) =>
            CallMigrationMcpAsync($"federation_seed_migration_{operation}", statusRequest ?? invalidStatus, bearer);

        async Task<string> CallMigrationMcpAsync(string toolName, object arguments, string? bearer)
        {
            var headers = new Dictionary<string, string>
            {
                ["X-Api-Key"] = workspaceKey,
                ["X-Workspace-Path"] = route.LocalPath,
                ["X-Federation-Agent"] = nameof(FederationAgentSource.Codex),
            };
            if (bearer is not null)
                headers["Authorization"] = "Bearer " + bearer;
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(client.BaseAddress!, "/mcp-transport"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = headers,
            }, client, ownsHttpClient: false);
            await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
            var response = await mcp.CallToolAsync(toolName,
                new Dictionary<string, object?> { ["workspacePath"] = route.LocalPath, ["request"] = arguments },
                cancellationToken: cancellationToken);
            var text = Assert.IsType<TextContentBlock>(Assert.Single(response.Content)).Text;
            Assert.False(response.IsError == true, text);
            return text;
        }

        if (verifyIdentityReview)
        {
            var aliases = host.Services.GetRequiredService<FederationIdentityStore>();
            await aliases.AddAliasAsync(route.ProjectId, originNodeId: route.NodeId, family: "EXEC-TODO", legacyId: "TODO-7",
                canonicalId: CanonicalId, cancellationToken: cancellationToken);
            var review = await authorized.Federation.ReadMigrationIdentityReviewAsync(request.ProjectId, request.MigrationId,
                request.Source, expectedHash, cancellationToken);
            var workspaceReader = new FederationClient(client, new QBrainAiClientOptions
            {
                BaseUrl = client.BaseAddress!,
                WorkspacePath = route.LocalPath,
                ApiKey = workspaceKey,
            });
            var workspaceReview = await workspaceReader.ReadMigrationIdentityReviewAsync(request.ProjectId,
                request.MigrationId, request.Source, expectedHash, cancellationToken);
            Assert.Equal(JsonSerializer.Serialize(review), JsonSerializer.Serialize(workspaceReview));

            var wrongProject = await Assert.ThrowsAsync<QBrainAiException>(() => workspaceReader.ReadMigrationIdentityReviewAsync(
                Guid.NewGuid(), request.MigrationId, request.Source, expectedHash, cancellationToken));
            Assert.Equal((int)HttpStatusCode.Forbidden, wrongProject.StatusCode);

            var defaultReader = new FederationClient(client, new QBrainAiClientOptions
            {
                BaseUrl = client.BaseAddress!,
                WorkspacePath = route.LocalPath,
                ApiKey = keys.GetDefaultToken(route.LocalPath) ?? keys.GenerateDefaultToken(route.LocalPath),
            });
            var defaultDenied = await Assert.ThrowsAsync<QBrainAiException>(() => defaultReader.ReadMigrationIdentityReviewAsync(
                request.ProjectId, request.MigrationId, request.Source, expectedHash, cancellationToken));
            Assert.Equal((int)HttpStatusCode.Forbidden, defaultDenied.StatusCode);

            using var operatorOnlyRequest = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/migration/identity-review");
            operatorOnlyRequest.Headers.Add("X-Api-Key", workspaceKey);
            operatorOnlyRequest.Headers.Add("X-Workspace-Path", route.LocalPath);
            operatorOnlyRequest.Content = JsonContent.Create(new
            {
                request.ProjectId, request.MigrationId, request.Source, ManifestHash = expectedHash,
            });
            using var operatorOnlyResponse = await client.SendAsync(operatorOnlyRequest, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, operatorOnlyResponse.StatusCode);

            using var mcpEvidence = JsonDocument.Parse(await ReadMcpIdentityAsync(workspaceKey, request.ProjectId, expectedHash));
            var expectedEvidence = JsonSerializer.SerializeToElement(workspaceReview, JsonSerializerOptions.Web);
            Assert.True(JsonElement.DeepEquals(expectedEvidence, mcpEvidence.RootElement));
            if (!string.IsNullOrWhiteSpace(wrapperScript))
            {
                var wrapper = await InstalledDiagnosticWrapper.CreateAsync(wrapperScript, route.LocalPath,
                    Path.Combine(directory, "wrapper-home"), client.BaseAddress!, workspaceKey,
                    IssueToken(route.OwnerSubjectId, "admin"), cancellationToken);
                // The REPL's production YAML serializer omits null fields. Compare every emitted field
                // to the typed response using that same wire convention, including the reserved IDs and outcomes.
                var wrapperIdentityOptions = new JsonSerializerOptions(JsonSerializerOptions.Web)
                {
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                };
                var expectedWrapperEvidence = JsonSerializer.SerializeToElement(workspaceReview, wrapperIdentityOptions);
                foreach (var layout in InstalledDiagnosticWrapper.SelectLayouts())
                {
                    var plan = await wrapper.InvokeAsync(layout, "Plan", route.ProjectId, cancellationToken, "-MigrationId",
                        request.MigrationId.ToString("D"), "-Source", request.Source);
                    Assert.Equal("result", plan.GetProperty("type").GetString());
                    FederationSeedMcpLifecycleContract.AssertSamePlan(manifest.RootElement, plan.GetProperty("result"));
                    Assert.Equal(typed.ManifestHash, plan.GetProperty("result").GetProperty("manifestHash").GetString());
                    var observed = await ReadWrapperAsync(layout, expectedHash);
                    Assert.Equal("result", observed.GetProperty("type").GetString());
                    var observedEvidence = observed.GetProperty("result");
                    Assert.True(JsonElement.DeepEquals(expectedWrapperEvidence, observedEvidence),
                        $"Expected typed identity {expectedWrapperEvidence}. Observed installed {layout} identity {observedEvidence}.");
                    var rejected = await ReadWrapperAsync(layout, new string('0', 64));
                    Assert.Equal("error", rejected.GetProperty("type").GetString());
                    Assert.Equal("migration_source_changed", rejected.GetProperty("code").GetString());
                    Assert.Equal(409, rejected.GetProperty("httpStatus").GetInt32());
                    Assert.Null(await aliases.ResolveAliasAsync(route.ProjectId, "EXEC-TODO", ProvisionalId, "LB", cancellationToken));
                    Assert.Equal(CanonicalId, await aliases.ResolveAliasAsync(route.ProjectId, "EXEC-TODO", "TODO-7",
                        route.NodeId, cancellationToken));
                    TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
                    {
                        layout,
                        evidence = observed.GetProperty("result"),
                        staleRefusal = rejected.GetProperty("code").GetString(),
                        migration = request.MigrationId,
                        manifest = typed.ManifestHash,
                        agent = plan.GetProperty("agent").GetString(),
                        aliasesUnchanged = true,
                    }));
                }

                Task<JsonElement> ReadWrapperAsync(string layout, string manifestHash) =>
                    wrapper.InvokeAsync(layout, "Identity", route.ProjectId, cancellationToken, "-MigrationId",
                        request.MigrationId.ToString("D"), "-Source", request.Source, "-ManifestHash", manifestHash);
            }

            using var foreignMcp = JsonDocument.Parse(await ReadMcpIdentityAsync(workspaceKey, Guid.NewGuid(), expectedHash));
            Assert.Equal("unauthorized_project", foreignMcp.RootElement.GetProperty("code").GetString());
            using var staleMcp = JsonDocument.Parse(await ReadMcpIdentityAsync(workspaceKey, request.ProjectId, new string('0', 64)));
            Assert.Equal("migration_source_changed", staleMcp.RootElement.GetProperty("code").GetString());

            async Task<string> ReadMcpIdentityAsync(string apiKey, Guid projectId, string manifestHash)
            {
                var transport = new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = new Uri(client.BaseAddress!, "/mcp-transport"),
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = apiKey },
                }, client, ownsHttpClient: false);
                await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
                var wire = await mcp.SendRequestAsync(new JsonRpcRequest
                {
                    Id = new RequestId(10),
                    Method = RequestMethods.ToolsCall,
                    Params = new JsonObject
                    {
                        ["name"] = "federation_identity_review",
                        ["arguments"] = JsonSerializer.SerializeToNode(new
                        {
                            workspacePath = route.LocalPath, projectId, request.MigrationId, request.Source, manifestHash,
                        }, JsonSerializerOptions.Web),
                    },
                }, cancellationToken);
                var result = Assert.IsType<CallToolResult>(wire.Result?.Deserialize<CallToolResult>(McpJsonUtilities.DefaultOptions));
                var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
                Assert.False(result.IsError == true, text);
                return text;
            }

            var pair = Assert.Single(review.Candidates, item => item.First.LegacyId == ProvisionalId);
            Assert.Equal(("LB", ProvisionalId, RequestedHumanId, "reserved"),
                (pair.First.OriginNodeId, pair.First.ProvisionalId, pair.First.RequestedHumanId, pair.First.ReservationOutcome));
            Assert.Equal((route.NodeId, "TODO-7", CanonicalId, "not_requested"),
                (pair.Second.OriginNodeId, pair.Second.LegacyId, pair.Second.CanonicalId, pair.Second.ReservationOutcome));
            var duplicate = Assert.Single(typed.Duplicates, item => item.FirstId == ProvisionalId);
            Assert.Equal(duplicate.EvidenceHash, pair.EvidenceHash);
            Assert.Equal(100, pair.SimilarityScore);
            Assert.Equal("normalized_title_description_linked_dependencies", pair.SimilarityBasis);
            Assert.Null(await aliases.ResolveAliasAsync(route.ProjectId, "EXEC-TODO", ProvisionalId, "LB", cancellationToken));
            Assert.Equal(CanonicalId, await aliases.ResolveAliasAsync(route.ProjectId, "EXEC-TODO", "TODO-7", route.NodeId, cancellationToken));
            var stale = await Assert.ThrowsAsync<McpConflictException>(() => workspaceReader.ReadMigrationIdentityReviewAsync(
                request.ProjectId, request.MigrationId, request.Source, new string('0', 64), cancellationToken));
            Assert.Equal("migration_source_changed", stale.ErrorCode);
            var blockedReview = await Assert.ThrowsAsync<QBrainAiException>(() => foreign.ReadMigrationIdentityReviewAsync(
                request.ProjectId, request.MigrationId, request.Source, expectedHash, cancellationToken));
            Assert.Equal((int)HttpStatusCode.Forbidden, blockedReview.StatusCode);
        }

        using var nonAdmin = await SendAsync(request, route.OwnerSubjectId, "member");
        Assert.Equal(HttpStatusCode.Forbidden, nonAdmin.StatusCode);
        using var otherOwner = await SendAsync(request, "another-owner", "admin");
        Assert.Equal(HttpStatusCode.Forbidden, otherOwner.StatusCode);
        using var join = await SendAsync(request with { Mode = "join" }, route.OwnerSubjectId, "admin");
        Assert.Equal(HttpStatusCode.NotImplemented, join.StatusCode);
        Assert.Contains("unsupported_capability", await join.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        if (exerciseOperations is not null)
            await exerciseOperations(SendOperationAsync, authorized,
                (operation, statusRequest) => CallSeedMcpAsync(operation, IssueToken(route.OwnerSubjectId, "admin"), statusRequest),
                () => host.Services.GetRequiredService<FederationAuditLedger>()
                    .ReadHistoricalAsync(route.ProjectId, route.NodeId, cancellationToken));
    }

    /// <summary>Verifies the same frozen seed through separate authenticated typed and installed control hosts.</summary>
    /// <remarks>2026-12-19: TASK-FEDPH7-007, FR-MCP-183 ac-EveryPluginUsesSameContract;
    /// TR-MCP-FEDERATION-010, TEST-MCP-231. Each call must leave its own record in a newly created SQLite ledger.</remarks>
    internal static async Task AssertVerificationAuditParityAsync(string directory, Dictionary<string, string?> settings,
        FederationProjectRoute route, FederationMigrationExecutionRequest execution, CancellationToken cancellationToken)
    {
        var script = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PHASE7_SEED_VERIFY_PROBE");
        if (string.IsNullOrWhiteSpace(script))
        {
            var first = await ObserveAsync("typed-only", FederationAgentSource.Codex, installed: false);
            var second = await ObserveAsync("typed-only-retry", FederationAgentSource.Codex, installed: false);
            Assert.Equal(first.Payload, second.Payload);
            TestContext.Current.TestOutputHelper?.WriteLine("Typed control-ledger replay only. Installed seed verify probe absent.");
            return;
        }

        (string Layout, FederationAgentSource Source)[] layouts =
        [
            ("claude-code", FederationAgentSource.ClaudeCode),
            ("claude-cowork", FederationAgentSource.ClaudeCowork),
            ("cline", FederationAgentSource.Cline),
            ("cline-v2", FederationAgentSource.Cline),
            ("codex", FederationAgentSource.Codex),
            ("copilot", FederationAgentSource.Copilot),
            ("grok-bot", FederationAgentSource.GrokBot),
            ("grok", FederationAgentSource.GrokCode),
            ("opencode", FederationAgentSource.OpenCode),
        ];
        foreach (var (layout, source) in layouts)
        {
            var typed = await ObserveAsync(layout, source, installed: false);
            var installed = await ObserveAsync(layout, source, installed: true);
            Assert.Equal(typed.Payload, installed.Payload);
            Assert.Equal(typed.Actor, installed.Actor);
            Assert.Equal(typed.RecordId, installed.RecordId);
            TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
            {
                layout, agent = source.ToString(), project = route.ProjectId, actor = installed.Actor,
                installed.EntityId, typed.PayloadHash, installed.Payload, independentLedgers = true,
            }));
        }

        async Task<FederationAuditRecord> ObserveAsync(string layout, FederationAgentSource source, bool installed)
        {
            var side = Directory.CreateDirectory(Path.Combine(directory, layout + (installed ? "-installed" : "-typed"))).FullName;
            var configured = new Dictionary<string, string?>(settings, StringComparer.OrdinalIgnoreCase)
            {
                [HostDefaults.EnvironmentKey] = "Test",
                [HostDefaults.ContentRootKey] = side,
                ["DataFolder"] = side,
                ["Mcp:RepoRoot"] = side,
                ["Mcp:DataDirectory"] = side,
                ["Mcp:UseInMemoryDatabaseForTests"] = "false",
                ["Mcp:Database:Sqlite:ConnectionString"] = new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(side, "verification-control.sqlite"), Pooling = false,
                }.ConnectionString,
                ["Mcp:Database:Provider"] = "sqlite",
                ["Mcp:Database:Role"] = "control",
                ["Mcp:GraphRag:Enabled"] = "false",
                ["Mcp:Auth:Authority"] = SeedPlanningHost.Authority,
                ["Mcp:Auth:Audience"] = SeedPlanningHost.Audience,
            };
            var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
            await using var host = new SeedPlanningHost(configured, key);
            if (installed)
                host.UseKestrel(0);
            using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            if (installed)
                client.BaseAddress = InstalledDiagnosticWrapper.GetSocketOrigin(host.Services);
            await using (var scope = host.Services.CreateAsyncScope())
            {
                var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
                await control.Database.EnsureCreatedAsync(cancellationToken);
                control.Workspaces.Add(new WorkspaceEntity
                {
                    WorkspaceId = WorkspaceIdentity.GetStorageKey(route.LocalPath), WorkspacePath = route.LocalPath,
                    Name = "Seed verification fixture", IsPrimary = true,
                });
                await control.SaveChangesAsync(cancellationToken);
            }

            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = SeedPlanningHost.Authority, Audience = SeedPlanningHost.Audience,
                Subject = new ClaimsIdentity([new Claim("sub", route.OwnerSubjectId), new Claim("realm_roles", "admin")]),
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            });
            var request = new QBrainAi.Client.Models.FederationMigrationExecutionRequest(execution.ProjectId,
                execution.MigrationId, execution.Source, execution.ManifestHash, execution.SourceFingerprint);
            var ledger = host.Services.GetRequiredService<FederationAuditLedger>();
            Assert.DoesNotContain(await ledger.ReadHistoricalAsync(route.ProjectId, route.NodeId, cancellationToken),
                record => record.Action == "seed_verification_recorded");

            QBrainAi.Client.Models.FederationMigrationExecutionReceipt receipt;
            if (installed)
            {
                var keys = host.Services.GetRequiredService<WorkspaceTokenService>();
                var workspaceKey = keys.GetToken(route.LocalPath) ?? keys.GenerateToken(route.LocalPath);
                var wrapper = await InstalledDiagnosticWrapper.CreateAsync(script!, route.LocalPath,
                    Path.Combine(side, "wrapper-home"), client.BaseAddress!, workspaceKey, token, cancellationToken);
                var response = await wrapper.InvokeAsync(layout, "Verify", route.ProjectId, cancellationToken,
                    "-TypedArguments", JsonSerializer.Serialize(new { operation = "Verify", request }, JsonSerializerOptions.Web));
                Assert.Equal("result", response.GetProperty("type").GetString());
                Assert.Equal(source.ToString(), response.GetProperty("agent").GetString());
                receipt = Assert.IsType<QBrainAi.Client.Models.FederationMigrationExecutionReceipt>(response.GetProperty("result")
                    .Deserialize<QBrainAi.Client.Models.FederationMigrationExecutionReceipt>(JsonSerializerOptions.Web));
            }
            else
            {
                var typed = new FederationClient(client, new QBrainAiClientOptions
                {
                    BaseUrl = client.BaseAddress!, WorkspacePath = route.LocalPath, BearerToken = token, FederationAgent = source,
                });
                receipt = await typed.ExecuteMigrationAsync(QBrainAi.Client.Models.FederationMigrationOperation.Verify,
                    request, cancellationToken);
            }

            Assert.Equal("verified", receipt.State);
            Assert.Equal(request.ProjectId, receipt.ProjectId);
            Assert.Equal(request.MigrationId, receipt.MigrationId);
            Assert.Equal(request.ManifestHash, receipt.ManifestHash);
            var head = Assert.IsType<string>(receipt.TargetHead);
            var digest = Assert.IsType<string>(receipt.VerificationHash);
            Assert.False(string.IsNullOrWhiteSpace(head));
            Assert.False(string.IsNullOrWhiteSpace(digest));
            return AssertSeedOperatorAudit(await ledger.ReadHistoricalAsync(route.ProjectId, route.NodeId, cancellationToken),
                request.ProjectId, request.MigrationId, route.NodeId, route.OwnerSubjectId, source.ToString(),
                request.ManifestHash, head, digest);
        }
    }

    /// <summary>Starts normal HTTP routing with local fixture JWT discovery and an isolated control database.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade. Reuse for hosted maintenance JWT validation.
    /// 2026-12-22: TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch. Allow a fixture-only configuration witness.
    /// </remarks>
    internal sealed class SeedPlanningHost(Dictionary<string, string?> settings, SymmetricSecurityKey key,
        FederationHubEnrollmentStore? hub = null, Action<IServiceCollection>? testServices = null,
        Action<IConfigurationBuilder>? testConfiguration = null)
        : WebApplicationFactory<McpApiEntryPoint>
    {
        internal const string Authority = "https://fixture-identity.invalid";
        internal const string Audience = "mcp-server-api";

        /// <inheritdoc />
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(settings));
            return base.CreateHost(builder);
        }

        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            if (testConfiguration is not null)
                builder.ConfigureAppConfiguration((_, configuration) => testConfiguration(configuration));

            builder.ConfigureTestServices(services =>
            {
                if (hub is not null)
                    services.AddSingleton(hub);
                testServices?.Invoke(services);

                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    var configuration = new OpenIdConnectConfiguration { Issuer = Authority };
                    configuration.SigningKeys.Add(key);
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                });
            });
        }
    }

    private static async Task<string> ReadFingerprintAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}
