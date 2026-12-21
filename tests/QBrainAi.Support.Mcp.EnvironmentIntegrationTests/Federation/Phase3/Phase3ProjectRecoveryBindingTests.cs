using QBrainAi.Support.Mcp.DatabaseMaintenance;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Collections.Immutable;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OptionsFactory = Microsoft.Extensions.Options.Options;
using MySqlConnector;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Storage;

using QBrainAi.Support.Mcp.Tests.Federation.Phase3;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Exercises the real project recovery command across both ref histories and the operational stores.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
[Trait("Category", "Integration")]
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class Phase3ProjectRecoveryBindingTests
{
    /// <summary>Recovers both local branch graphs without modifying their history or the retained source.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    /// <param name="useMcp">Selects the authenticated MCP transport or the existing native CLI.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FullProjectCommandPreservesTheAuthoredGraphsAndPrivateDraft(bool useMcp) =>
        Phase3FrozenServerSourceTests.WithSqlServerFixtureAsync(
            (identity, open, toggle, token) => VerifyRecoveryCommandAsync(identity, open, toggle, useMcp, token),
            TestContext.Current.CancellationToken);

    /// <summary>Runs the full project export and reopens every artifact from its one fixture manifest.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-007, TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains.</remarks>
    internal static Task VerifyWholeBackupAsync(CancellationToken cancellationToken) =>
        Phase3FrozenServerSourceTests.WithSqlServerFixtureAsync(
            (identity, open, toggle, token) => VerifyRecoveryCommandAsync(identity, open, toggle,
                useMcp: false, token, reopenWholeBackup: true), cancellationToken);

    /// <summary>Seeds native source data, creates distinct branch histories, and verifies the normal export entry point.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task VerifyRecoveryCommandAsync(McpDatabaseProviderOptions identity, Func<DbConnection> openIdentity,
        Func<bool, Task> _, bool useMcp, CancellationToken token, bool reopenWholeBackup = false)
    {
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-full-project-");
        using var dolt = new DoltNativeMigrationProbe();
        try
        {
            var workspace = directory.FullName;
            var key = WorkspaceIdentity.GetStorageKey(workspace);
            var sourcePath = Path.Combine(workspace, "retained.sqlite");
            var controlPath = Path.Combine(workspace, "control.sqlite");
            var sourceSettings = new SqliteConnectionStringBuilder { DataSource = sourcePath, Pooling = false };
            var source = McpDatabaseProviderFactory.CreateOptions("sqlite", sourceSettings.ConnectionString);
            var sourceOptions = new DbContextOptionsBuilder<McpDbContext>();
            McpDatabaseProviderFactory.Configure(sourceOptions, source);
            await Phase3SeedPlanningServiceTests.CreateSourceAsync(sourceOptions.Options, workspace, "TODO-7", "before cutover", token);
            await using (var original = new McpDbContext(sourceOptions.Options))
                await WriteProjectFixtureAsync(original, key, token);

            var retainedHash = await FileHashAsync(sourcePath, token);
            var project = Guid.NewGuid();
            var route = new FederationProjectRoute(project, "LG", "fixture-owner", workspace,
                FederationProjectRoute.SeedRecoverySchema, "main", dolt.ConnectionString);
            var sanitizer = new SessionLogSanitizer(OptionsFactory.Create(
                new SessionLogSanitizationOptions { Enabled = true }));
            var input = new FederationMigrationPlanInput(Guid.NewGuid(), project, key, source.ProviderKind, "", route.SchemaVersion,
                retainedHash, "full-recovery-v1", [], [], ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty, [], [])
            {
                SourceOriginNodeId = "LG",
                IsPortableMemoryValue = static (_, _) => true,
                SanitizePortableText = sanitizer.SanitizeString,
                SanitizePortableJson = sanitizer.SanitizeStoredJson,
                PromotedSessions = [new("Codex", "S1")],
            };
            var seed = await FederationSeedPlanningService.PlanAsync(source, route, input, [], token);
            await FederationSeedPlanningService.WithVerifiedProjectAsync(source, route, input, [], seed.ManifestHash,
                (manifest, reader, ct) => FederationSeedExecutor.CopyAsync(route, manifest, reader, false, ct), token);
            var seeded = await FederationSeedPlanningService.WithVerifiedProjectAsync(source, route, input, [], seed.ManifestHash,
                (manifest, reader, ct) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, ct), token);
            Assert.Equal("verified", seeded.State);

            string mainHead;
            string mainRoot;
            string featureHead;
            string featureRoot;
            await using (var writer = new MySqlConnection(dolt.ConnectionString))
            {
                await writer.OpenAsync(token);
                await ReadAsync(writer, "UPDATE TodoItems SET Title = 'post-cutover' WHERE Id = 'TODO-7'", token);
                await ReadAsync(writer, "CALL DOLT_COMMIT('-Am', 'accepted main recovery fixture')", token);
                mainHead = Assert.IsType<string>(await ReadAsync(writer, "SELECT DOLT_HASHOF('HEAD')", token));
                mainRoot = Assert.IsType<string>(await ReadAsync(writer, "SELECT DOLT_HASHOF_DB('WORKING')", token));
                await ReadAsync(writer, "CALL DOLT_CHECKOUT('-b', 'feature')", token);
                await ReadAsync(writer, "UPDATE TodoItems SET Title = 'feature accepted' WHERE Id = 'ISSUE-2'", token);
                await ReadAsync(writer, "CALL DOLT_COMMIT('-Am', 'private branch baseline')", token);
                featureHead = Assert.IsType<string>(await ReadAsync(writer, "SELECT DOLT_HASHOF('HEAD')", token));
                await ReadAsync(writer, "UPDATE TodoItems SET Title = 'draft' WHERE Id = 'ISSUE-2'", token);
                featureRoot = Assert.IsType<string>(await ReadAsync(writer, "SELECT DOLT_HASHOF_DB('WORKING')", token));
            }

            await using (var identityConnection = openIdentity())
            {
                await identityConnection.OpenAsync(token);
                await ReadAsync(identityConnection, "CREATE TABLE dbo.RecoveryIdentity (Id int PRIMARY KEY); INSERT dbo.RecoveryIdentity VALUES (1);", token);
            }

            var controlSettings = new SqliteConnectionStringBuilder { DataSource = controlPath, Pooling = false };
            var services = new ServiceCollection();
            services.AddDbContext<McpDbContext>(options => McpDatabaseProviderFactory.Configure(options,
                McpDatabaseProviderFactory.CreateOptions("sqlite", controlSettings.ConnectionString)));
            services.AddSingleton<FederationIdentityStore>();
            services.AddSingleton<FederationAuditLedger>();
            await using var dependencies = services.BuildServiceProvider();
            await using (var scope = dependencies.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.MigrateAsync(token);

            await dependencies.GetRequiredService<FederationIdentityStore>()
                .AddAliasAsync(project, "LA", "EXEC-TODO", "older-7", "TODO-7", token);
            var settings = Configure(route, identity.ConnectionString, dolt.ConnectionString, key, sourcePath, retainedHash,
                controlSettings.ConnectionString);
            await using var receiver = reopenWholeBackup
                ? Phase3RecoveryOperationalBackupTests.BuildControl(Path.Combine(workspace, "isolated-audit-receiver.sqlite"))
                : null;
            var beforeArchive = reopenWholeBackup
                ? await FederationRecoveryDoltArchive.InspectAsync(route, token)
                : [];
            if (receiver is not null)
            {
                await using (var receiverScope = receiver.CreateAsyncScope())
                    await receiverScope.ServiceProvider.GetRequiredService<McpDbContext>().Database.MigrateAsync(token);
                var origin = dependencies.GetRequiredService<FederationAuditLedger>();
                var hub = receiver.GetRequiredService<FederationAuditLedger>();
                var delivered = await Phase3RecoveryOperationalBackupTests.WriteAuditAsync(origin, project, "delivered", token);
                await origin.AcknowledgeAsync(delivered, await hub.ReceiveAsync(delivered, token), token);
                await Phase3RecoveryOperationalBackupTests.WriteAuditAsync(origin, project, "pending", token);
            }
            var output = Path.Combine(workspace, "full-recovery");
            string[] arguments = ["export-project", "--workspace", workspace, "--project-id", project.ToString("D"),
                "--output-directory", output];
            string result;
            if (useMcp)
                result = await ExportThroughMcpAsync(directory, settings, route, retainedHash, mainHead, output, token);
            else
            {
                var command = await Phase3SeedPlanningServiceTests.RunMigrationCommandAsync(workspace, settings, arguments, token);
                Assert.True(command.ExitCode == 0, command.Error);
                result = command.Output;
            }

            using var response = JsonDocument.Parse(result);
            var manifest = response.RootElement;
            Assert.Equal(project, manifest.GetProperty("projectId").GetGuid());
            Assert.Equal("project", manifest.GetProperty("mode").GetString());
            Assert.Equal(retainedHash, manifest.GetProperty("retainedSourceSha256").GetString());
            var boundary = manifest.GetProperty("boundary").GetString();
            Assert.False(string.IsNullOrWhiteSpace(boundary));
            Assert.Equal(boundary, manifest.GetProperty("operational").GetProperty("boundary").GetString());

            using var retained = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "manifest.json"), token));
            FederationSeedMcpLifecycleContract.AssertSamePlan(retained.RootElement, manifest);
            var branches = manifest.GetProperty("branches").EnumerateArray().ToArray();
            Assert.Equal(new[] { "feature", "main" }, branches.Select(branch => branch.GetProperty("branch").GetString()));
            await AssertRecoveredGraphAsync(branches[0], project, featureHead, featureRoot, "draft", token);
            await AssertRecoveredGraphAsync(branches[1], project, mainHead, mainRoot, "accepted", token);

            var archive = manifest.GetProperty("archive");
            var restored = archive.GetProperty("branches").EnumerateArray().ToArray();
            Assert.Equal(new[] { "feature", "main" }, restored.Select(branch => branch.GetProperty("branch").GetString()));
            Assert.Equal(featureHead, restored[0].GetProperty("head").GetString());
            Assert.Equal(featureRoot, restored[0].GetProperty("workingRoot").GetString());
            Assert.Equal(mainHead, Assert.Single(restored[0].GetProperty("parents").EnumerateArray()).GetString());
            Assert.Equal(mainHead, restored[1].GetProperty("head").GetString());
            Assert.Equal(seeded.TargetHead, Assert.Single(restored[1].GetProperty("parents").EnumerateArray()).GetString());
            Assert.Equal(retainedHash, await FileHashAsync(sourcePath, token));

            if (receiver is not null)
                await Phase8FullProjectRecoveryBindingTests.AssertRestoredArtifactsAsync(route, beforeArchive,
                    dolt.ConnectionString, settings["ConnectionStrings:RestoreDolt"]!, identity.ConnectionString, sourcePath, output,
                    receiver.GetRequiredService<FederationAuditLedger>(), token);

            await using var observer = new MySqlConnection(dolt.ConnectionString);
            await observer.OpenAsync(token);
            Assert.Equal(mainHead, await ReadAsync(observer, "SELECT DOLT_HASHOF('HEAD')", token));
            await ReadAsync(observer, "CALL DOLT_CHECKOUT('feature')", token);
            Assert.Equal(featureHead, await ReadAsync(observer, "SELECT DOLT_HASHOF('HEAD')", token));
            Assert.Equal(featureRoot, await ReadAsync(observer, "SELECT DOLT_HASHOF_DB('WORKING')", token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Tests the real authenticated export surface using its original retained source and provider fixtures.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains,
    /// TR-MCP-FEDERATION-010/012/014 and TEST-MCP-231/233/235.</remarks>
    private static async Task<string> ExportThroughMcpAsync(DirectoryInfo root, Dictionary<string, string?> settings,
        FederationProjectRoute route, string retainedHash, string mainHead, string output, CancellationToken token)
    {
        settings[HostDefaults.EnvironmentKey] = "Test";
        settings[HostDefaults.ContentRootKey] = root.FullName;
        settings["DataFolder"] = root.FullName;
        settings["Mcp:RepoRoot"] = root.FullName;
        settings["Mcp:UseInMemoryDatabaseForTests"] = "false";
        settings["Mcp:Database:Role"] = "control";
        settings["Mcp:GraphRag:Enabled"] = "false";
        settings["Mcp:Auth:Authority"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority;
        settings["Mcp:Auth:Audience"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience;
        var signingKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        await using var host = new Phase3SeedPlanningServiceTests.SeedPlanningHost(settings, signingKey);
        var wrapperScript = Environment.GetEnvironmentVariable(InstalledDiagnosticWrapper.ScriptVariable);
        if (!string.IsNullOrWhiteSpace(wrapperScript))
            host.UseKestrel(0);
        using var http = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (!string.IsNullOrWhiteSpace(wrapperScript))
            http.BaseAddress = InstalledDiagnosticWrapper.GetSocketOrigin(host.Services);
        await using (var initialize = host.Services.CreateAsyncScope())
        {
            var control = initialize.ServiceProvider.GetRequiredService<McpDbContext>();
            control.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = WorkspaceIdentity.GetStorageKey(route.LocalPath),
                WorkspacePath = route.LocalPath, Name = "Recovery export fixture", IsPrimary = true,
            });
            await control.SaveChangesAsync(token);
        }
        var keys = host.Services.GetRequiredService<WorkspaceTokenService>();
        var workspaceKey = keys.GetToken(route.LocalPath) ?? keys.GenerateToken(route.LocalPath);
        var bearer = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority,
            Audience = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience,
            Subject = new ClaimsIdentity([new Claim("sub", route.OwnerSubjectId), new Claim("realm_roles", "admin")]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256),
        });
        async Task<string> CallAsync(string mode, string destination, string? tokenValue)
        {
            var headers = new Dictionary<string, string> { ["X-Workspace-Path"] = route.LocalPath, ["X-Api-Key"] = workspaceKey };
            if (tokenValue is not null)
                headers["Authorization"] = "Bearer " + tokenValue;
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "/mcp-transport"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = headers,
            }, http, ownsHttpClient: false);
            await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: token);
            var outcome = await mcp.CallToolAsync("federation_migration_export_" + mode, new Dictionary<string, object?>
            {
                ["workspacePath"] = route.LocalPath, ["request"] = new FederationRecoveryExportRequest(route.ProjectId, destination),
            }, cancellationToken: token);
            Assert.False(outcome.IsError == true, mode);
            return Assert.IsType<TextContentBlock>(Assert.Single(outcome.Content)).Text;
        }

        var todoPath = Path.Combine(root.FullName, "todos-recovery");
        foreach (var (mode, deniedPath) in new[] { ("project", output), ("todos", todoPath) })
        {
            using var denied = JsonDocument.Parse(await CallAsync(mode, deniedPath, null));
            Assert.Equal("invalid_token", denied.RootElement.GetProperty("code").GetString());
            Assert.False(Directory.Exists(deniedPath));
        }

        using var todos = JsonDocument.Parse(await CallAsync("todos", todoPath, bearer));
        Assert.Equal("todos", todos.RootElement.GetProperty("mode").GetString());
        Assert.Equal(retainedHash, todos.RootElement.GetProperty("retainedSourceSha256").GetString());
        var branch = Assert.Single(todos.RootElement.GetProperty("branches").EnumerateArray());
        Assert.Equal("main", branch.GetProperty("branch").GetString());
        Assert.Equal(mainHead, branch.GetProperty("head").GetString());
        var sqlitePath = branch.GetProperty("sqlitePath").GetString()!;
        var sqliteHash = await FileHashAsync(sqlitePath, token);
        Assert.Equal(branch.GetProperty("sqliteSha256").GetString(), sqliteHash);
        await using var snapshot = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sqlitePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ConnectionString);
        await snapshot.OpenAsync(token);
        Assert.Equal("post-cutover", await ReadAsync(snapshot, "SELECT Title FROM TodoItems WHERE Id='TODO-7'", token));
        using var refused = JsonDocument.Parse(await CallAsync("todos", todoPath, bearer));
        Assert.Equal("export_destination_exists", refused.RootElement.GetProperty("code").GetString());
        Assert.Equal(sqliteHash, await FileHashAsync(sqlitePath, token));

        // 2026-12-18: TEST-MCP-231. Compare native installed R3 exports with the authorized typed export.
        if (!string.IsNullOrWhiteSpace(wrapperScript))
        {
            var typed = new QBrainAi.Client.FederationClient(http, new QBrainAi.Client.QBrainAiClientOptions
            {
                BaseUrl = http.BaseAddress!,
                WorkspacePath = route.LocalPath,
                BearerToken = bearer,
            });
            var typedReceipt = await typed.ExportMigrationTodosAsync(
                new QBrainAi.Client.Models.FederationRecoveryExportRequest(route.ProjectId,
                    Path.Combine(root.FullName, "todos-recovery-typed")), token);
            Assert.Equal(retainedHash, typedReceipt.RetainedSourceSha256);
            Assert.Equal(mainHead, Assert.Single(typedReceipt.Branches).Head);
            var wrapper = await InstalledDiagnosticWrapper.CreateAsync(wrapperScript, route.LocalPath,
                Path.Combine(root.FullName, "export-wrapper-home"), http.BaseAddress!, workspaceKey, bearer, token);
            foreach (var layout in InstalledDiagnosticWrapper.SelectLayouts())
            {
                var destination = Path.Combine(root.FullName, "todos-recovery-" + layout);
                var response = await wrapper.InvokeAsync(layout, "Export", route.ProjectId, token,
                    "-Destination", destination);
                Assert.Equal("result", response.GetProperty("type").GetString());
                var receipt = Assert.IsType<QBrainAi.Client.Models.FederationRecoveryExportReceipt>(
                    response.GetProperty("result").Deserialize<QBrainAi.Client.Models.FederationRecoveryExportReceipt>(
                        JsonSerializerOptions.Web));
                Assert.Equal((typedReceipt.ProjectId, typedReceipt.Mode, typedReceipt.SchemaVersion,
                    typedReceipt.RetainedSourceSha256), (receipt.ProjectId, receipt.Mode, receipt.SchemaVersion,
                    receipt.RetainedSourceSha256));
                Assert.False(string.IsNullOrWhiteSpace(receipt.Boundary));
                var typedBranch = Assert.Single(typedReceipt.Branches);
                var observed = Assert.Single(receipt.Branches);
                Assert.Equal((typedBranch.Branch, typedBranch.Head, typedBranch.WorkingRoot),
                    (observed.Branch, observed.Head, observed.WorkingRoot));
                Assert.Equal(observed.SqliteSha256, await FileHashAsync(observed.SqlitePath, token));
                await using var recovered = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = observed.SqlitePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
                }.ConnectionString);
                await recovered.OpenAsync(token);
                Assert.Equal("post-cutover", await ReadAsync(recovered, "SELECT Title FROM TodoItems WHERE Id='TODO-7'", token));
                var retry = await wrapper.InvokeAsync(layout, "Export", route.ProjectId, token, "-Destination", destination);
                Assert.Equal("error", retry.GetProperty("type").GetString());
                Assert.Equal("export_destination_exists", retry.GetProperty("code").GetString());
                Assert.Equal(observed.SqliteSha256, await FileHashAsync(observed.SqlitePath, token));
                TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
                {
                    fixture = "R3Export",
                    layout,
                    agent = response.GetProperty("agent").GetString(),
                    receipt.ProjectId,
                    receipt.Boundary,
                    receipt.RetainedSourceSha256,
                    observed.Head,
                    observed.WorkingRoot,
                    observed.SqliteSha256,
                    retry = retry.GetProperty("code").GetString(),
                }));
            }
        }

        return await CallAsync("project", output, bearer);
    }

    /// <summary>Writes independently pinned legacy application graphs and one sanitized promotion candidate.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task WriteProjectFixtureAsync(McpDbContext source, string workspace, CancellationToken token)
    {
        await source.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE Workspaces SET PromptTemplate = 'user-defined prompt' WHERE WorkspaceId = {workspace}
            """, token);
        source.TodoItems.Add(new TodoItemEntity
        {
            WorkspaceId = workspace, Id = "ISSUE-2", Title = "accepted", Section = "fixture", Priority = "medium",
        });
        var requirements = new[]
        {
            new RequirementEntity { WorkspaceId = workspace, Kind = "fr", Id = "FR-RECOVERY-1", Title = "functional requirement" },
            new RequirementEntity { WorkspaceId = workspace, Kind = "tr", Id = "TR-RECOVERY-1", Title = "technical requirement" },
        };
        source.RequirementAcceptanceCriteria.Add(new RequirementAcceptanceCriterionEntity
        {
            WorkspaceId = workspace, RequirementKind = "fr", RequirementId = "FR-RECOVERY-1",
            CriterionId = "observe", Text = "observable requirement",
        });
        source.Requirements.AddRange(requirements);
        source.Actors.Add(new ActorEntity { WorkspaceId = workspace, ActorId = 41, Name = "operator" });
        var useCase = new UseCaseEntity { WorkspaceId = workspace, UseCaseId = 42, Title = "operator recovery", VersionNumber = 1 };
        useCase.UseCaseActors.Add(new() { WorkspaceId = workspace, UseCaseId = 42, ActorId = 41, IsPrimary = true });
        var flow = new UseCaseFlowEntity { WorkspaceId = workspace, FlowId = 43, UseCaseId = 42, Name = "restore flow" };
        flow.Steps.Add(new() { WorkspaceId = workspace, StepId = 44, FlowId = 43, StepNumber = 1, Action = "verify", ActorId = 41 });
        useCase.Flows.Add(flow);
        source.UseCases.Add(useCase);
        var memory = new MemoryEntity
        {
            Id = "W1", Category = "fact", Scope = MemoryEntity.WorkspaceScope, WorkspaceId = workspace,
            Text = "workspace mémoire", Version = 4, CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        };
        source.Memories.Add(memory);
        source.Entry(memory).Property("IsDeleted").CurrentValue = true;
        source.MemoryVersions.Add(new MemoryVersionEntity { MemoryId = "W1", VersionNumber = 3, Content = "previous mémoire" });
        var promoted = new SessionLogEntity { Id = 17, WorkspaceId = workspace, SessionId = "S1", SourceType = "Codex", TurnCount = 1 };
        var turn = new SessionLogTurnEntity { Id = 18, WorkspaceId = workspace, RequestId = "restore-request", QueryTitle = "restore request" };
        turn.Actions.Add(new() { Id = 19, WorkspaceId = workspace, Description = "local action" });
        promoted.Turns.Add(turn);
        source.SessionLogs.Add(promoted);
        await source.SaveChangesAsync(token);

        source.TodoItemTasks.Add(new TodoItemTaskEntity { WorkspaceId = workspace, TodoId = "TODO-7", Task = "native recovery test" });
        source.TodoRequirementLinks.Add(new TodoRequirementLinkEntity
        {
            WorkspaceId = workspace, TodoId = "TODO-7", RequirementKind = "fr", RequirementId = "FR-RECOVERY-1",
        });
        source.RequirementTraceabilityLinks.Add(new RequirementTraceabilityLinkEntity
        {
            WorkspaceId = workspace, SourceKind = "fr", FrId = "FR-RECOVERY-1", TargetKind = "tr", TargetId = "TR-RECOVERY-1",
        });
        source.TodoDocumentMetadata.Add(new TodoDocumentMetadataEntity { WorkspaceId = workspace, CodeReviewReference = "external document" });
        await source.SaveChangesAsync(token);
        var sourceCriterion = await source.RequirementAcceptanceCriteria.AsNoTracking().IgnoreQueryFilters()
            .SingleAsync(row => row.RequirementId == "FR-RECOVERY-1", token);
        Assert.Equal("observe", sourceCriterion.CriterionId);
        Assert.Equal("observable requirement", sourceCriterion.Text);
    }

    /// <summary>Builds the normal administrative configuration for the fixture's enrolled route and retained source.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static Dictionary<string, string?> Configure(FederationProjectRoute route, string identity, string author,
        string legacyKey, string sourcePath, string hash, string control)
    {
        const string project = "Mcp:Federation:Projects:0:";
        const string source = "Mcp:Federation:Migration:Sources:legacy:";
        var restorePort = Environment.GetEnvironmentVariable("QBRAIN_PHASE3_RECOVERY_RESTORE_DOLT_PORT");
        Assert.True(uint.TryParse(restorePort, out var port) && port is >= 1024 and <= 65535);
        var restore = new MySqlConnectionStringBuilder { Server = "127.0.0.1", Port = port, UserID = "root", Pooling = false };
        return new(StringComparer.OrdinalIgnoreCase)
        {
            [project + "ProjectId"] = route.ProjectId.ToString("D"),
            [project + "LocalPath"] = route.LocalPath,
            [project + "NodeId"] = route.NodeId,
            [project + "OwnerSubjectId"] = route.OwnerSubjectId,
            [project + "SchemaVersion"] = route.SchemaVersion,
            [project + "Branch"] = route.Branch,
            [project + "Provider"] = "dolt",
            [project + "ConnectionName"] = "ActiveDolt",
            [source + "ProjectId"] = route.ProjectId.ToString("D"),
            [source + "WorkspaceId"] = legacyKey,
            [source + "OriginNodeId"] = route.NodeId,
            [source + "Provider"] = "sqlite",
            [source + "BackupPath"] = sourcePath,
            [source + "BackupFingerprint"] = hash,
            ["Mcp:Federation:Migration:Recovery:ArchiveRestoreConnectionName"] = "RestoreDolt",
            ["ConnectionStrings:ActiveDolt"] = author,
            ["ConnectionStrings:RestoreDolt"] = restore.ConnectionString,
            ["Mcp:IdentityServer:ConnectionString"] = identity,
            ["Mcp:Database:Provider"] = "sqlite",
            ["Mcp:Database:Sqlite:ConnectionString"] = control,
            ["Mcp:DataDirectory"] = route.LocalPath,
        };
    }

    /// <summary>Reads known stable keys, child relationships, versions, tombstones and promotion fields from the reopened branch.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task AssertRecoveredGraphAsync(JsonElement branch, Guid project, string head, string workingRoot,
        string secondTitle, CancellationToken token)
    {
        Assert.Equal(head, branch.GetProperty("head").GetString());
        Assert.Equal(workingRoot, branch.GetProperty("workingRoot").GetString());
        var path = branch.GetProperty("sqlitePath").GetString()!;
        Assert.Equal(branch.GetProperty("sqliteSha256").GetString(), await FileHashAsync(path, token));
        var settings = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        await using var snapshot = new SqliteConnection(settings.ConnectionString);
        await snapshot.OpenAsync(token);
        Assert.Equal("ok", await ReadAsync(snapshot, "PRAGMA integrity_check", token));
        Assert.Null(await ReadAsync(snapshot, "PRAGMA foreign_key_check", token));
        var witnesses = new (string Value, string Query)[]
        {
            ("post-cutover", "SELECT Title FROM TodoItems WHERE Id='TODO-7'"),
            (secondTitle, "SELECT Title FROM TodoItems WHERE Id='ISSUE-2'"),
            ("Preserve the approved scope for TODO-7", "SELECT Value FROM TodoItemListItems WHERE TodoId='TODO-7'"),
            ("native recovery test", "SELECT Task FROM TodoItemTasks WHERE TodoId='TODO-7'"),
            ("external document", "SELECT CodeReviewReference FROM TodoDocumentMetadata WHERE SingletonId=1"),
            ("FR-RECOVERY-1", "SELECT RequirementId FROM TodoRequirementLinks WHERE TodoId='TODO-7'"),
            ("functional requirement", "SELECT Title FROM Requirements WHERE Id='FR-RECOVERY-1'"),
            ("observable requirement", "SELECT Text FROM RequirementAcceptanceCriteria WHERE RequirementId='FR-RECOVERY-1' AND CriterionId='observe'"),
            ("TR-RECOVERY-1", "SELECT TargetId FROM RequirementTraceabilityLinks WHERE FrId='FR-RECOVERY-1'"),
            ("operator recovery", "SELECT Title FROM UseCases WHERE UseCaseId=42 AND VersionNumber=1"),
            ("operator", "SELECT a.Name FROM Actors a JOIN UseCaseActors l ON a.ActorId=l.ActorId WHERE l.UseCaseId=42 AND a.ActorId=41"),
            ("restore flow", "SELECT Name FROM UseCaseFlows WHERE FlowId=43 AND UseCaseId=42"),
            ("verify", "SELECT Action FROM UseCaseSteps WHERE StepId=44 AND FlowId=43 AND ActorId=41"),
            ("workspace mémoire", "SELECT Text FROM Memories WHERE Id='W1' AND Version=4 AND IsDeleted=1"),
            ("previous mémoire", "SELECT Content FROM MemoryVersions WHERE MemoryId='W1' AND VersionNumber=3"),
            ("user-defined prompt", "SELECT PromptTemplate FROM Workspaces WHERE WorkspaceId <> ''"),
            ("TODO-7", "SELECT EntityKey FROM DataAuditLogs WHERE SourceType='FederationIdAlias' AND Actor='LA' AND EntityKind='EXEC-TODO'"),
        };
        foreach (var (value, query) in witnesses)
            Assert.Equal(value, await ReadAsync(snapshot, query, token));

        Assert.Equal(project.ToString("D"), await ReadAsync(snapshot, "SELECT WorkspaceId FROM TodoItems WHERE Id='TODO-7'", token));
        var payload = Assert.IsType<byte[]>(await ReadAsync(snapshot, "SELECT Payload FROM PromotedSessionSnapshots WHERE SessionId='S1'", token));
        var hash = Convert.ToHexString(SHA256.HashData(payload));
        Assert.Equal(hash, await ReadAsync(snapshot, "SELECT PayloadHash FROM PromotedSessionSnapshots WHERE SessionId='S1'", token));
        using var graph = JsonDocument.Parse(payload);
        var rows = graph.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("table").GetString()!, StringComparer.Ordinal);
        Assert.Equal(3, rows.Count);
        Assert.Equal(17, rows["SessionLogTurns"].GetProperty("parentId").GetInt64());
        Assert.Equal("restore request", rows["SessionLogTurns"].GetProperty("fields").GetProperty("QueryTitle").GetString());
        Assert.Equal(18, rows["SessionLogActions"].GetProperty("parentId").GetInt64());
        Assert.Equal("local action", rows["SessionLogActions"].GetProperty("fields").GetProperty("Description").GetString());
    }

    /// <summary>Executes fixed SQL against a fixture-owned database.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<object?> ReadAsync(DbConnection connection, string query, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = query;
        return await command.ExecuteScalarAsync(token);
    }

    /// <summary>Independently hashes the authored source or exported file.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<string> FileHashAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }
}