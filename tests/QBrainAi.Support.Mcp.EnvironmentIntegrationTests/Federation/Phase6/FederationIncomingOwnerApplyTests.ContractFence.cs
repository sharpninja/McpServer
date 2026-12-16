using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationSchemaContractAssertions;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Binds the mock-proven refusal and success assertions to a disposable native schema effect and durable peer reports.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. The fixture creates the destructive witness itself.</remarks>
    [Fact]
    public async Task ContractEffectRequiresEveryCurrentOperatorFence()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("qbrain-contract-fence-");
        try
        {
            using var dolt = new LocalProjectDoltFixture(root.FullName);
            var project = Guid.NewGuid();
            const string schema = FederationProjectRoute.SeedRecoverySchema;
            await dolt.PrepareAsync(token, project, schema: schema);
            var main = new MySqlConnectionStringBuilder(dolt.ProjectConnection) { Pooling = false }.ConnectionString;
            // 2026-12-16: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.
            // Give the unpublished branch its own clean pre-expand commit instead of branching from the expand.
            var beforeExpand = (await ReadInventoryPinsAsync(main, token)).Head;
            await RunInventorySqlAsync(main, "CALL DOLT_BRANCH('feature/private')", token);
            var feature = new MySqlConnectionStringBuilder(main);
            feature.Database += "/feature/private";
            await RunInventorySqlAsync(feature.ConnectionString,
                "UPDATE TodoItems SET Note='unpublished pre-expand feature' WHERE Id='T1'", token);
            await RunInventorySqlAsync(feature.ConnectionString, "CALL DOLT_COMMIT('-Am', 'fixture legacy feature')", token);
            var featureBefore = await ReadInventoryPinsAsync(feature.ConnectionString, token);

            await RunInventorySqlAsync(main, "ALTER TABLE TodoItems ADD COLUMN ContractWitness VARCHAR(24) NULL", token);
            await RunInventorySqlAsync(main, "CALL DOLT_COMMIT('-Am', 'fixture expand')", token);
            var expand = (await ReadInventoryPinsAsync(main, token)).Head;
            await RunInventorySqlAsync(main, "CALL DOLT_BRANCH('maintenance/schema-witness')", token);
            var staging = new MySqlConnectionStringBuilder(main);
            staging.Database += "/maintenance/schema-witness";
            var before = await ReadInventoryPinsAsync(main, token);
            var staged = await ReadInventoryPinsAsync(staging.ConnectionString, token);

            var control = $"Data Source={Path.Join(root.FullName, "hub.db")};Pooling=False";
            await using var services = new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite(control)).BuildServiceProvider();
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
            var scopes = services.GetRequiredService<IServiceScopeFactory>();
            var provider = McpDatabaseProviderFactory.CreateOptions("sqlite", control);
            var encryption = new McpDatabaseEncryptionOptions(false, null, null, null, null, null, null);
            await FederationHubControlDbContext.EnsureReadyAsync(new McpDatabaseRuntimeOptions(provider, encryption), token);
            var time = new ContractTestClock();
            var gates = new FederationBranchEditLeaseStore(scopes, time, root.FullName);
            var enrollment = new FederationHubEnrollmentStore(provider, time, gates);
            var registered = await enrollment.ReadOrInitializeTargetAsync(project, "main", expand, token);
            var hub = new FederationHubContractReadiness(enrollment, gates, scopes, time);
            var local = new FederationMaintenanceReadiness(gates, scopes, time);
            var a = new FederationProjectRoute(project, "node-a", "owner-a", root.FullName, schema, "main", dolt.ProjectConnection);
            var b = new FederationProjectRoute(project, "node-b", "owner-b", root.FullName, schema, "main", dolt.ProjectConnection);
            var installed = await local.ReadInventoryAsync(a, token);
            var target = new FederationSchemaContractTarget(project, registered.HubEpoch, Guid.NewGuid(), expand,
                installed.BinaryVersion, "schema-witness", "20261215000100_ContractWitness");
            foreach (var route in new[] { a, b })
            {
                await enrollment.ProvisionAsync(project, route.NodeId, route.OwnerSubjectId, schema, token);
                await enrollment.EnrollAsync(route.NodeId, new(Guid.NewGuid(), project, route.NodeId, route.OwnerSubjectId,
                    "main", schema), (_, _, _) => Task.FromResult(registered), token);
            }

            async Task<FederationMaintenanceRequest> RequestForAsync(FederationProjectRoute route)
            {
                var inventory = await local.ReadInventoryAsync(route, token);
                Assert.Contains(inventory.Branches, branch => branch.Branch == "feature/private");
                return new(project, Guid.NewGuid(), target.MaintenanceEpoch, "contract",
                    target.TargetBinaryVersion, target.TargetSchemaVersion, expand, inventory.Fingerprint,
                    HubEpoch: target.HubEpoch, ContractMigrationId: target.MigrationId);
            }

            await using (var featureDatabase = new MySqlConnection(feature.ConnectionString))
            await using (var hubDatabase = FederationHubControlDbContext.Open(provider))
            {
                await featureDatabase.OpenAsync(token);
                var mergeBase = Assert.IsType<string>(await FederationDetachedRefTransfer.ScalarAsync(featureDatabase,
                    "SELECT DOLT_MERGE_BASE(@feature, @expand)", token,
                    ("@feature", featureBefore.Head), ("@expand", expand)));
                var projectKey = project.ToString("D");
                var published = await hubDatabase.Set<FederationHubPublishedBranch>().AsNoTracking()
                    .Where(branch => branch.ProjectId == projectKey).ToArrayAsync(token);
                var publicHead = Assert.Single(published, branch => branch.Branch == "main").Head;
                var check = await local.AttestAsync(a, await RequestForAsync(a), a.OwnerSubjectId, token);
                var attemptedEffects = 0;
                var rejected = await Assert.ThrowsAsync<FederationHistoryException>(() => hub.ApplyAsync(target, "hub-operator",
                    (_, _) =>
                    {
                        attemptedEffects++;
                        return Task.FromResult(expand);
                    }, token));
                var preserved = before == await ReadInventoryPinsAsync(main, token) &&
                    staged == await ReadInventoryPinsAsync(staging.ConnectionString, token) &&
                    featureBefore == await ReadInventoryPinsAsync(feature.ConnectionString, token);
                Assert.Equal("maintenance_not_ready", check.Code);
                Contract.VerifyUnattestedFeature(new(expand, publicHead, beforeExpand, featureBefore.Head, mergeBase,
                    published.Any(branch => branch.Branch == "feature/private"),
                    featureBefore.Working == featureBefore.Committed && featureBefore.Staged == featureBefore.Committed,
                    check.BlockedBranch, check.Attestation is not null, gates.ReadMaintenanceFence(a.Scope) is not null,
                    new(409, rejected.Code, attemptedEffects, false, preserved, false)));

                await FederationDetachedRefTransfer.ScalarAsync(featureDatabase,
                    "CALL DOLT_MERGE('-m', 'fixture advance private feature to expand', @expand)", token, ("@expand", expand));
                Assert.Equal("unpublished pre-expand feature", await RunInventorySqlAsync(feature.ConnectionString,
                    "SELECT Note FROM TodoItems WHERE Id='T1'", token));
                Assert.Equal(expand, await FederationDetachedRefTransfer.ScalarAsync(featureDatabase,
                    "SELECT DOLT_MERGE_BASE(DOLT_HASHOF('HEAD'), @expand)", token, ("@expand", expand)));
            }

            async Task<FederationMaintenanceAttestation> PrepareAsync(FederationProjectRoute route)
            {
                var request = await RequestForAsync(route);
                Assert.NotNull((await local.AttestAsync(route, request, route.OwnerSubjectId, token)).Attestation);
                return Assert.IsType<FederationMaintenanceAttestation>(
                    (await local.BeginAsync(route, request, route.OwnerSubjectId, token)).Attestation);
            }

            var proofA = await PrepareAsync(a);
            var proofB = await PrepareAsync(b);
            Task<FederationContractEvidenceReceipt> ReportAsync(FederationMaintenanceAttestation receipt, CancellationToken ct) =>
                hub.RecordAsync(new(target.HubEpoch, receipt), receipt.Inventory.NodeId, receipt.Actor, ct);
            Assert.Equal("fenced", (await ReportAsync(proofA, token)).State);
            var earlyRelease = await local.ReleaseContractAsync(a, proofA.Request, a.OwnerSubjectId, ReportAsync, token);
            Assert.Equal("maintenance_not_ready", earlyRelease.Code);
            var foreign = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                hub.RecordAsync(new(target.HubEpoch, proofB), a.NodeId, a.OwnerSubjectId, token));
            Assert.Equal("unauthorized_project", foreign.Code);

            var effects = 0;
            async Task<string> ApplyNativeAsync(FederationSchemaContractTarget command, CancellationToken ct)
            {
                Assert.Equal(target, command);
                Assert.NotNull(gates.ReadMaintenanceFence(a.Scope));
                Assert.NotNull(gates.ReadMaintenanceFence(b.Scope));
                effects++;
                await RunInventorySqlAsync(staging.ConnectionString, "ALTER TABLE TodoItems DROP COLUMN ContractWitness", ct);
                await RunInventorySqlAsync(staging.ConnectionString, "CALL DOLT_COMMIT('-Am', 'fixture contraction')", ct);
                Assert.NotNull(gates.ReadMaintenanceFence(a.Scope));
                Assert.NotNull(gates.ReadMaintenanceFence(b.Scope));
                return (await ReadInventoryPinsAsync(staging.ConnectionString, ct)).Head;
            }

            async Task RefusesAsync(FederationSchemaContractTarget candidate)
            {
                var failure = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                    hub.ApplyAsync(candidate, "hub-operator", ApplyNativeAsync, token));
                var preserved = before == await ReadInventoryPinsAsync(main, token) &&
                    staged == await ReadInventoryPinsAsync(staging.ConnectionString, token);
                Contract.VerifyBlocked(new(409, failure.Code, effects, false, preserved, false));
            }

            await RefusesAsync(target);
            Assert.Equal("fenced", (await ReportAsync(proofB, token)).State);
            await RefusesAsync(target with { MaintenanceEpoch = Guid.NewGuid() });
            await RefusesAsync(target with { ExpandHead = new string('v', 32) });
            time.Now += TimeSpan.FromMinutes(3);
            await RefusesAsync(target);
            await ReportAsync(proofA, token);
            await ReportAsync(proofB, token);

            // 2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
            // TR-MCP-FEDERATION-013 and TEST-MCP-234.
            var unsubscribed = new FederationProjectRoute(project, "node-c", "owner-c", root.FullName, schema,
                "main", dolt.ProjectConnection);
            var unsubscribedProof = await PrepareAsync(unsubscribed);
            var absentSubscription = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                ReportAsync(unsubscribedProof, token));
            Assert.Equal("unauthorized_project", absentSubscription.Code);

            var cancelledTarget = target with { MaintenanceEpoch = Guid.NewGuid() };
            var aborted = await hub.AbortAsync(cancelledTarget, "hub-operator", token);
            Assert.Equal("aborted", aborted.State);
            Assert.Null(aborted.Commit);
            Assert.Equal(aborted, await hub.AbortAsync(cancelledTarget, "hub-operator", token));
            await RefusesAsync(cancelledTarget);

            await Assert.ThrowsAsync<IOException>(() => hub.ApplyAsync(target, "hub-operator",
                (_, _) => throw new IOException("fixture lost its effect result"), token));
            var unsafeAbort = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                hub.AbortAsync(target, "hub-operator", token));
            Assert.Equal("maintenance_not_ready", unsafeAbort.Code);
            var unsafeRelease = await local.ReleaseContractAsync(a, proofA.Request, a.OwnerSubjectId, ReportAsync, token);
            Assert.Equal("maintenance_not_ready", unsafeRelease.Code);
            Assert.NotNull(gates.ReadMaintenanceFence(a.Scope));
            Assert.NotNull(gates.ReadMaintenanceFence(b.Scope));
            Assert.Equal(staged, await ReadInventoryPinsAsync(staging.ConnectionString, token));

            var done = await hub.ApplyAsync(target, "hub-operator", ApplyNativeAsync, token);
            Assert.Equal("completed", done.State);
            Assert.Equal(done, await hub.ApplyAsync(target, "hub-operator", ApplyNativeAsync, token));
            Contract.VerifyAllowed(new(200, null, effects, gates.ReadMaintenanceFence(a.Scope) is not null &&
                gates.ReadMaintenanceFence(b.Scope) is not null, before == await ReadInventoryPinsAsync(main, token), false));
            Assert.Equal(before, await ReadInventoryPinsAsync(main, token));
            Assert.NotEqual(staged.Head, done.Commit);
            Assert.NotNull((await local.ReleaseContractAsync(a, proofA.Request, a.OwnerSubjectId, ReportAsync, token)).Attestation);
            Assert.NotNull((await local.ReleaseContractAsync(b, proofB.Request, b.OwnerSubjectId, ReportAsync, token)).Attestation);
            Assert.Null(gates.ReadMaintenanceFence(a.Scope));
            Assert.Null(gates.ReadMaintenanceFence(b.Scope));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Controls the hub observation window independently of wall-clock time.</summary>
    private sealed class ContractTestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
