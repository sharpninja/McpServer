using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using QBrainAi.Support.Mcp.Storage.Entities;
using System.Security.Cryptography;
using QBrainAi.Support.Mcp.Tests.Federation.Phase3;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Storage;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Compares the actual REST and MCP operator transports on the same native join planning fixture.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor
    /// and ac-MigrationJoinDivergentRowRequiresReview, TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235.</remarks>
    private static async Task VerifyJoinOperatorTransportsAsync(DirectoryInfo root, FederationProjectRoute route,
        IConfiguration settings, FederationMigrationPlanRequest pending, FederationMigrationPlanRequest reviewed,
        string pendingHash, string reviewedHash, string expectedPublishedHead, string activeConnection,
        FederationAuditLedger ledger, FederationJoinIntegration integration,
        Func<Func<string, FederationMigrationExecutionRequest, Task<JsonElement>>, Task> exerciseExecution, CancellationToken token)
    {
        var directory = root.CreateSubdirectory("join-planning-transport");
        var hostSettings = settings.AsEnumerable().Where(item => item.Value is not null)
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
        const string enrollment = "Mcp:Federation:Projects:0:";
        hostSettings[HostDefaults.EnvironmentKey] = "Test";
        hostSettings[HostDefaults.ContentRootKey] = directory.FullName;
        hostSettings["DataFolder"] = directory.FullName;
        hostSettings["Mcp:RepoRoot"] = directory.FullName;
        hostSettings["Mcp:DataDirectory"] = directory.FullName;
        hostSettings["Mcp:UseInMemoryDatabaseForTests"] = "false";
        hostSettings["Mcp:Database:Sqlite:ConnectionString"] = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory.FullName, "transport-control.sqlite"), Pooling = false,
        }.ConnectionString;
        hostSettings["Mcp:Database:Provider"] = "sqlite";
        hostSettings["Mcp:Database:Role"] = "control";
        hostSettings["Mcp:GraphRag:Enabled"] = "false";
        hostSettings["Mcp:Auth:Authority"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority;
        hostSettings["Mcp:Auth:Audience"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience;
        hostSettings[enrollment + "ProjectId"] = route.ProjectId.ToString("D");
        hostSettings[enrollment + "LocalPath"] = route.LocalPath;
        hostSettings[enrollment + "NodeId"] = route.NodeId;
        hostSettings[enrollment + "OwnerSubjectId"] = route.OwnerSubjectId;
        hostSettings[enrollment + "SchemaVersion"] = route.SchemaVersion;
        hostSettings[enrollment + "Branch"] = route.Branch;
        hostSettings[enrollment + "Provider"] = "dolt";
        hostSettings[enrollment + "CreatorTag"] = route.CreatorTag;
        hostSettings[enrollment + "ConnectionName"] = "JoinPlanningActive";
        hostSettings["ConnectionStrings:JoinPlanningActive"] = activeConnection;

        var signingKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        await using var host = new Phase3SeedPlanningServiceTests.SeedPlanningHost(hostSettings, signingKey, testServices: testServices =>
        {
            // The native fixture advances recovery and audit dispatch explicitly so it can observe each incomplete state.
            testServices.RemoveAll<IHostedService>();
            testServices.RemoveAll<FederationAuditLedger>().AddSingleton(ledger);
            testServices.RemoveAll<FederationJoinIntegration>().AddSingleton(integration);
        });
        using var http = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await using (var initialize = host.Services.CreateAsyncScope())
        {
            var control = initialize.ServiceProvider.GetRequiredService<McpDbContext>();
            await control.Database.EnsureCreatedAsync(token);
            control.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = WorkspaceIdentity.GetStorageKey(route.LocalPath),
                WorkspacePath = route.LocalPath, Name = "Join planning fixture", IsPrimary = true,
            });
            await control.SaveChangesAsync(token);
        }

        var bearer = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority,
            Audience = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience,
            Subject = new ClaimsIdentity([new Claim("sub", route.OwnerSubjectId), new Claim("realm_roles", "admin")]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256),
        });
        var keys = host.Services.GetRequiredService<WorkspaceTokenService>();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp-transport"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string>
            {
                ["X-Workspace-Path"] = route.LocalPath,
                ["X-Api-Key"] = keys.GetToken(route.LocalPath) ?? keys.GenerateToken(route.LocalPath),
                ["Authorization"] = "Bearer " + bearer,
            },
        }, http, ownsHttpClient: false);
        await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: token);
        foreach (var (request, expectedHash, requiresReview) in new[] { (pending, pendingHash, true), (reviewed, reviewedHash, false) })
        {
            using var rest = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/migration/plan")
            {
                Content = JsonContent.Create(request),
            };
            rest.Headers.Add("X-Workspace-Path", route.LocalPath);
            rest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var response = await http.SendAsync(rest, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var expected = await response.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Equal(expectedHash, expected.GetProperty("manifestHash").GetString());
            Assert.Equal(expectedPublishedHead, expected.GetProperty("baseline").GetProperty("publishedHead").GetString());
            Assert.Equal(requiresReview, expected.GetProperty("reviewRequired").GetBoolean());
            foreach (var tool in new[] { "federation_migration_plan", "federation_migration_dry_run" })
            {
                var outcome = await mcp.CallToolAsync(tool,
                    new Dictionary<string, object?> { ["workspacePath"] = route.LocalPath, ["request"] = request },
                    cancellationToken: token);
                Assert.False(outcome.IsError == true, tool);
                var content = Assert.IsType<TextContentBlock>(Assert.Single(outcome.Content)).Text;
                var observed = JsonSerializer.Deserialize<JsonElement>(content);
                FederationSeedMcpLifecycleContract.AssertSamePlan(expected, observed);
            }
        }

        await exerciseExecution(async (operation, request) =>
        {
            var outcome = await mcp.CallToolAsync("federation_join_migration_" + operation,
                new Dictionary<string, object?> { ["workspacePath"] = route.LocalPath, ["request"] = request },
                cancellationToken: token);
            Assert.False(outcome.IsError == true, operation);
            var content = Assert.IsType<TextContentBlock>(Assert.Single(outcome.Content)).Text;
            return JsonSerializer.Deserialize<JsonElement>(content);
        });
    }

    /// <summary>Plans, reviews, imports, and verifies a frozen legacy project through the authenticated native hub.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview,
    /// TR-MCP-FEDERATION-014 and TEST-MCP-235. The fixture retains independent native public, legacy and isolated catalogs.</remarks>
    private static async Task VerifyAuthenticatedJoinAsync(DirectoryInfo root, FederationNativeCloneRemote remote, string pin,
        string secret, string active, string published, string seed, FederationHubEnrollmentStore enrollment,
        Func<Task<FederationAuditLedger>> refreshFixtureReadArchive, bool resumeThroughMcp, CancellationToken token)
    {
        const string name = "frozen-legacy";
        const string sourceId = "LEGACY-7";
        const string sourceTitle = "Reviewed legacy title";
        const string canonical = "T1";
        const string sourceOrigin = Node;
        var workspace = root.FullName;
        var sourceFile = Path.Combine(workspace, "legacy-join.sqlite");
        var sourceConnection = new SqliteConnectionStringBuilder { DataSource = sourceFile, Pooling = false }.ConnectionString;
        var sourceProvider = McpDatabaseProviderFactory.CreateOptions("sqlite", sourceConnection);
        await Phase3HistoricalAuditPreparationTests.CreateSourceAsync(sourceProvider, token, workspace, sourceId, sourceTitle);
        await using (var frozen = new SqliteConnection(sourceConnection))
        {
            await frozen.OpenAsync(token);
            await using var checkpoint = frozen.CreateCommand();
            checkpoint.CommandText = "PRAGMA journal_mode=DELETE";
            Assert.Equal("delete", await checkpoint.ExecuteScalarAsync(token));
        }

        var readOnlySource = new SqliteConnectionStringBuilder(sourceConnection) { Mode = SqliteOpenMode.ReadOnly };
        var sourceAudit = await Phase3HistoricalAuditPreparationTests.ReadOriginalAsync(readOnlySource.ConnectionString,
            token, workspace, sourceOrigin);
        string fingerprint;
        await using (var input = File.OpenRead(sourceFile))
            fingerprint = Convert.ToHexString(await SHA256.HashDataAsync(input, token));

        using var isolated = new DoltNativeMigrationProbe();
        var route = new FederationProjectRoute(Atlas, Node, Owner, workspace, FederationProjectRoute.SeedRecoverySchema,
            "main", active, "AA");
        var projectId = Atlas.ToString("D");
        var clone = $"Mcp:Federation:InitialClone:{projectId}";
        var registration = $"Mcp:Federation:Migration:Sources:{name}";
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Federation:Enabled"] = "true",
            ["Mcp:Federation:Role"] = "LocalProxy",
            ["Mcp:Federation:HubGatewayOrigin"] = remote.Endpoint.GetLeftPart(UriPartial.Authority),
            ["Mcp:Federation:HubGatewayCertificateSha256"] = pin,
            [$"Mcp:Federation:NodeCredentials:{Node}"] = secret,
            [$"{clone}:Endpoint"] = remote.Endpoint.AbsoluteUri,
            [$"{clone}:ExecutablePath"] = remote.ExecutablePath,
            [$"{clone}:ExecutableSha256"] = remote.ExecutableSha256,
            [$"{clone}:TransportPolicyPath"] = remote.TransportPolicyPath,
            [$"Mcp:Federation:Migration:Targets:{projectId}:ConnectionName"] = "JoinCatalog",
            ["ConnectionStrings:JoinCatalog"] = isolated.ConnectionString,
            ["ConnectionStrings:LegacyCatalog"] = sourceConnection,
            [$"{registration}:ProjectId"] = projectId,
            [$"{registration}:WorkspaceId"] = WorkspaceIdentity.GetStorageKey(workspace),
            [$"{registration}:Provider"] = "sqlite",
            [$"{registration}:OriginNodeId"] = sourceOrigin,
            [$"{registration}:ConnectionName"] = "LegacyCatalog",
            [$"{registration}:BackupPath"] = sourceFile,
            [$"{registration}:BackupFingerprint"] = fingerprint,
            [$"{registration}:TransformationRevision"] = "join-native-fixture-v1",
            [$"{registration}:Aliases:0:OriginNodeId"] = sourceOrigin,
            [$"{registration}:Aliases:0:EntityKind"] = "EXEC-TODO",
            [$"{registration}:Aliases:0:LegacyId"] = sourceId,
            [$"{registration}:Aliases:0:CanonicalId"] = canonical,
            [$"{registration}:Aliases:0:ReviewId"] = "join-native-fixture-map",
            [$"{registration}:WriterInventory:0"] = "McpDbContext.SaveChanges",
            [$"{registration}:WriterPolicies:0:Writer"] = "McpDbContext.SaveChanges",
            [$"{registration}:WriterPolicies:0:Disposition"] = "Operational",
            [$"{registration}:WriterPolicies:0:Reason"] = "The frozen source writer stays on its legacy route",
        }).Build();

        var ledgerConnection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(workspace, "join-control.sqlite"),
            Pooling = false,
        }.ConnectionString;
        await using var services = new ServiceCollection().AddSingleton<FederationAuditLedger>()
            .AddDbContext<McpDbContext>(options => options.UseSqlite(ledgerConnection)).BuildServiceProvider();
        await using (var initialize = services.CreateAsyncScope())
            await initialize.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
        var ledger = services.GetRequiredService<FederationAuditLedger>();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var leases = new FederationBranchEditLeaseStore(scopes, TimeProvider.System,
            root.CreateSubdirectory("join-edit-admission").FullName);
        var intents = new FederationCommitIntentStore(scopes, TimeProvider.System);
        var observations = new FederationPublishedObservationStore(scopes, TimeProvider.System);
        var history = new FederationLocalHistoryService(leases, intents, observations, value => value, () => true, TimeProvider.System);
        var lifecycle = new FederationBranchLifecycleService(leases, new FederationBranchSelection(), history);
        var integration = new FederationJoinIntegration(leases, lifecycle, intents, new(history, intents, leases));

        var migrationId = Guid.NewGuid();
        var planning = new FederationMigrationPlanRequest(migrationId, Atlas, name, "join");
        var pending = await FederationMigrationAdministration.PlanJoinAsync(planning, route, settings, token);
        Assert.Equal((seed, seed), (pending.Baseline.SeedHead, pending.Baseline.PublishedHead));
        Assert.True(pending.ReviewRequired);
        var divergence = Assert.Single(pending.Rows, row => row.Table == "TodoItems" && row.RequiresReview);
        var candidate = new FederationMigrationExecutionRequest(migrationId, Atlas, name, pending.ManifestHash, fingerprint, "join");
        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FederationMigrationAdministration.ExecuteJoinAsync("run", candidate, route, settings, ledger, integration, Owner, token));
        Assert.Equal("needs_review", denied.Message);
        Assert.Equal(seed, await ReadHeadAsync(published, "main", token));
        Assert.Empty(await ledger.ReadHistoricalAsync(Atlas, Node, token));

        var decision = new FederationJoinDecision(divergence.Table, divergence.KeyHash, divergence.SourceHash,
            Assert.IsType<string>(divergence.SeedHash), Guid.NewGuid(), "take");
        var approved = await FederationMigrationAdministration.PlanJoinAsync(planning with { JoinReview = [decision] }, route, settings, token);
        Assert.False(approved.ReviewRequired);
        await VerifyJoinOperatorTransportsAsync(root, route, settings, planning, planning with { JoinReview = [decision] },
            pending.ManifestHash, approved.ManifestHash, seed, active, ledger, integration, ExerciseOperationsAsync, token);

        async Task ExerciseOperationsAsync(Func<string, FederationMigrationExecutionRequest, Task<JsonElement>> call)
        {
            foreach (var operation in new[] { "run", "resume" })
                Assert.Equal("needs_review", (await call(operation, candidate)).GetProperty("code").GetString());
            Assert.Equal(seed, await ReadHeadAsync(published, "main", token));
            var request = candidate with { ManifestHash = approved.ManifestHash, JoinReview = [decision] };
            Assert.Equal("migration_verification_failed",
                (await call("cutover_readiness", request)).GetProperty("code").GetString());
            Assert.Equal(seed, await ReadHeadAsync(published, "main", token));
            Assert.Empty(await ledger.ReadOutboxAsync(Atlas, Node, token, includeAcknowledged: true));
            Assert.Equal("remote_unavailable", (await call("run", request)).GetProperty("code").GetString());
            var staged = await FederationMigrationAdministration.ExecuteJoinAsync("verify", request, route, settings,
                ledger, integration, Owner, token);
            FederationSeedMcpLifecycleContract.AssertSamePlan(
                JsonSerializer.SerializeToElement(staged, JsonSerializerOptions.Web), await call("verify", request));
            Assert.Null(staged.ReviewedMain);
            Assert.NotEqual(seed, staged.ImportedHead);
            var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationMigrationAdministration.ExecuteJoinAsync("cutover", request, route, settings, ledger, integration, Owner, token));
            Assert.Equal("migration_verification_failed", blocked.Message);
            Assert.Equal(seed, await ReadHeadAsync(published, "main", token));

            string main;
            if (resumeThroughMcp)
            {
                var resumed = await call("resume", request);
                Assert.False(resumed.TryGetProperty("code", out var error), error.ToString());
                Assert.Equal(migrationId, resumed.GetProperty("migrationId").GetGuid());
                Assert.Equal(request.ManifestHash, resumed.GetProperty("manifestHash").GetString());
                Assert.Equal(staged.ImportedHead, resumed.GetProperty("importedHead").GetString());
                main = Assert.IsType<string>(resumed.GetProperty("reviewedMain").GetString());
            }
            else
            {
                var localTarget = FederationMigrationAdministration.ReadIsolatedJoinTarget(route, settings)!;
                var nodeOptions = settings.GetSection(FederationOptions.SectionName).Get<FederationOptions>()!;
                using var nodeControl = new FederationNodeControlClient(nodeOptions, settings);
                var delivered = await integration.RecoverPendingAsync(localTarget,
                    new FederationNodePublicationTransport(localTarget, nodeControl), token);
                Assert.NotNull(delivered);
                main = delivered.Head;
            }

            var receipt = staged with { ReviewedMain = main };
            Assert.NotEqual(receipt.ImportedHead, main);
            Assert.Equal((seed, main), (receipt.SeedHead, await ReadHeadAsync(published, "main", token)));
            Assert.Equal(sourceTitle, await RunPublicationFixtureSqlAsync(published,
                "SELECT Title FROM TodoItems WHERE Id='T1'", token));
            var publicTarget = await enrollment.ReadOrInitializeTargetAsync(Atlas, "main", main, token);
            Assert.Equal((main, 1L), (publicTarget.Head, publicTarget.Generation));

            // The fixture's pinned read server uses its own detached archive; update that replica from the observed public ref.
            var hubLedger = await refreshFixtureReadArchive();
            var missingAudit = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationMigrationAdministration.ExecuteJoinAsync("cutover", request, route, settings, ledger, integration, Owner, token));
            Assert.Equal("migration_verification_failed", missingAudit.Message);
            Assert.Empty(await hubLedger.ReadAsync(Atlas, Node, token));
            var dispatcher = new FederationAuditDispatcher(ledger, scopes, new FederationProjectWriteJournal(ledger, leases));
            await VerifyAutomaticHistoricalAuditAsync(settings, route, ledger, hubLedger, dispatcher, publicTarget.HubEpoch,
                sourceId, sourceAudit, async () =>
                {
                    var oneMissing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        FederationMigrationAdministration.ExecuteJoinAsync("cutover", request, route, settings, ledger, integration, Owner, token));
                    Assert.Equal("migration_verification_failed", oneMissing.Message);
                    Assert.Equal(main, await ReadHeadAsync(published, "main", token));
                }, token);
            var readiness = await FederationMigrationAdministration.ExecuteJoinAsync("cutover", request, route, settings, ledger,
                integration, Owner, token);
            var auditReceipt = Assert.IsType<FederationJoinCutoverAudit>(readiness.CutoverReadiness);
            Assert.Equal((publicTarget.HubEpoch, 100L, 20L), (auditReceipt.HubEpoch, auditReceipt.TodoRows, auditReceipt.GenericRows));
            Assert.Equal(receipt, readiness with { CutoverReadiness = null });
            Assert.Equal(main, await ReadHeadAsync(published, "main", token));
            var verified = await FederationMigrationAdministration.ExecuteJoinAsync("verify", request, route, settings, ledger,
                integration, Owner, token);
            Assert.Equal(receipt, verified);
            FederationSeedMcpLifecycleContract.AssertSamePlan(
                JsonSerializer.SerializeToElement(verified, JsonSerializerOptions.Web), await call("verify", request));
            FederationSeedMcpLifecycleContract.AssertSamePlan(
                JsonSerializer.SerializeToElement(readiness, JsonSerializerOptions.Web), await call("cutover_readiness", request));
            Assert.Equal(main, await ReadHeadAsync(published, "main", token));
            var decisionAudit = Assert.Single(await ledger.ReadHistoricalAsync(Atlas, Node, token),
                record => record.Action == "join_review_recorded");
            Assert.Equal((migrationId.ToString("D"), "join_review_recorded"), (decisionAudit.EntityId, decisionAudit.Action));
            Assert.Contains(approved.ManifestHash, decisionAudit.Payload, StringComparison.Ordinal);
        }
        await using var untouched = File.OpenRead(sourceFile);
        Assert.Equal(fingerprint, Convert.ToHexString(await SHA256.HashDataAsync(untouched, token)));
    }

    /// <summary>Uses the normal epoch recovery dispatcher to deliver exact immutable records after an acknowledgement gap.</summary>
    /// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified and FR-MCP-188 ac-ImportedOperationalRowsRemainInert;
    /// TR-MCP-FEDERATION-011/015; TEST-MCP-232/236.</remarks>
    private static async Task VerifyAutomaticHistoricalAuditAsync(IConfiguration configuration, FederationProjectRoute route,
        FederationAuditLedger origin, FederationAuditLedger hub, FederationAuditDispatcher dispatcher, Guid epoch,
        string sourceId, IReadOnlyList<HistoricalAuditRow> source, Func<Task> verifyOneMissing, CancellationToken token)
    {
        var outbox = await origin.ReadOutboxAsync(Atlas, Node, token);
        Assert.Equal(120, outbox.Count);
        Assert.Equal(100, source.Count(row => row.Table == "TodoAuditHistory"));
        Assert.Equal(20, source.Count(row => row.Table == "DataAuditLogs"));
        Assert.All(outbox, record => Assert.Equal(FederationAuditRecord.HashPayload(record.Payload), record.PayloadHash));
        var options = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>()!;
        using var node = new FederationNodeControlClient(options, configuration);
        var transport = node.CreateAuditTransport(route, epoch);
        foreach (var record in outbox.Take(119))
            Assert.Equal(new FederationAuditReceipt(Node, record.RecordId, record.PayloadHash), await transport.DeliverAsync(record, token));

        // Acknowledgements for the first 119 records were lost. The epoch reconciliation path must
        // read them back and deliver only the one remaining record without replaying a command.
        Assert.Equal(120, (await origin.ReadOutboxAsync(Atlas, Node, token)).Count);
        var offered = outbox.Select(FederationAuditRecordKey.FromRecord).ToArray();
        Assert.Equal(offered[^1], Assert.Single(await transport.RequestMissingAsync(Atlas, offered, token)));
        await verifyOneMissing();
        await dispatcher.ReconcileRestoredLedgerAsync(route, transport,
            (keys, cancellationToken) => transport.RequestMissingAsync(Atlas, keys, cancellationToken), token);

        Assert.Empty(await origin.ReadOutboxAsync(Atlas, Node, token));
        var retained = await hub.ReadAsync(Atlas, Node, token);
        Assert.Equal(outbox, retained);
        var observed = Phase3HistoricalAuditPreparationTests.ToObservations(retained, sourceId);
        Assert.Equal(source.OrderBy(row => row.Table, StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal),
            observed.OrderBy(row => row.Table, StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal));
        Assert.Empty(await transport.RequestMissingAsync(Atlas, offered, token));
    }
}

/// <summary>Validates migration join against the pinned authenticated node and hub entry paths.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview,
/// TR-MCP-FEDERATION-014 and TEST-MCP-235.
/// <para>2026-12-17: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, TR-MCP-FEDERATION-014 and TEST-MCP-235. This test owns identity catalogs on the shared SQL Server fixture.</para></remarks>
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class FederationReviewedJoinBindingTests
{
    /// <summary>Publishes reviewed M1 through the native transport, using the independent verified source ledger.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public Task FrozenSourceRequiresReviewThenPublishesThroughTheNormalWorkerTransport() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("AutomaticReviewedJoin", nativeUpload: true,
            recoveryBackend: FederationOrdinaryRecoveryBindingTests.ReadPinnedBackend());
}

/// <summary>Resumes an interrupted join through the enrolled operator's native MCP transport.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187 ac-JoinCutoverRequiresReviewedMain,
/// TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235. The existing worker recovery fixture remains independent.
/// <para>2026-12-17: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, TR-MCP-FEDERATION-014 and TEST-MCP-235. This test owns identity catalogs on the shared SQL Server fixture.</para></remarks>
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class FederationReviewedJoinMcpResumeTests
{
    /// <summary>Continues the exact staged import and publishes one reviewed main commit after a lost prepare.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public Task ResumeThroughMcpRecoversTheSameImportAndPublishesExactlyOnce() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("ReviewedJoinMcpResume", nativeUpload: true,
            recoveryBackend: FederationOrdinaryRecoveryBindingTests.ReadPinnedBackend());
}
