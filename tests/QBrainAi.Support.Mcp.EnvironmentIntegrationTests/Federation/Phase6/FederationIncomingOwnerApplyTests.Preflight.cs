using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Binds the discriminating preflight contract to native branch data and a reopened control ledger.</summary>
    /// <remarks>2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested;
    /// TR-MCP-FEDERATION-013, TEST-MCP-234. Each check also compares independent before and after native roots.</remarks>
    [Fact]
    public Task MaintenancePreflightBindsNativeInventoryAndAttestation() =>
        Contract.VerifyMaintenancePreflightAsync(ObserveMaintenancePreflightAsync);

    /// <summary>Attests exact fixture state, then measures independent dirty, stale, unattested and ancestry refusals.</summary>
    private static async Task<IReadOnlyList<Contract.MaintenancePreflightSample>> ObserveMaintenancePreflightAsync()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("qbrain-maintenance-preflight-");
        try
        {
            using var dolt = new LocalProjectDoltFixture(root.FullName);
            var project = Guid.NewGuid();
            await dolt.PrepareAsync(token, project, schema: FederationProjectRoute.SeedRecoverySchema);
            var route = new FederationProjectRoute(project, "node-b", "owner-b", root.FullName,
                FederationProjectRoute.SeedRecoverySchema, "main", dolt.ProjectConnection);
            var file = Path.Join(root.FullName, "control.db");
            await using var services = new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={file};Pooling=False"))
                .BuildServiceProvider();
            var scopes = services.GetRequiredService<IServiceScopeFactory>();
            await using (var setup = scopes.CreateAsyncScope())
                await setup.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);

            var gates = new FederationBranchEditLeaseStore(scopes, TimeProvider.System, root.CreateSubdirectory("gates").FullName);
            var service = new FederationMaintenanceReadiness(gates, scopes, TimeProvider.System);
            var main = new MySqlConnectionStringBuilder(dolt.ProjectConnection) { Pooling = false }.ConnectionString;
            var feature = new MySqlConnectionStringBuilder(main);
            feature.Database += "/feature/unpublished";
            await RunInventorySqlAsync(main, "ALTER TABLE TodoItems ADD COLUMN ExpandMarker VARCHAR(24) NULL", token);
            await RunInventorySqlAsync(main, "CALL DOLT_COMMIT('-Am', 'expand authority')", token);
            var expand = (await ReadInventoryPinsAsync(main, token)).Head;
            await RunInventorySqlAsync(main, "CALL DOLT_BRANCH('feature/unpublished')", token);
            await RunInventorySqlAsync(feature.ConnectionString, "UPDATE TodoItems SET Title='unpublished before maintenance' WHERE Id='T1'", token);
            await RunInventorySqlAsync(feature.ConnectionString, "CALL DOLT_COMMIT('-Am', 'feature change')", token);

            var initial = await service.ReadInventoryAsync(route, token);
            var request = new FederationMaintenanceRequest(project, Guid.NewGuid(), Guid.NewGuid(), "contract",
                "2.0.0", "schema2", expand, initial.Fingerprint);
            var attested = await service.AttestAsync(route, request, "owner-b", token);
            var receipt = Assert.IsType<FederationMaintenanceAttestation>(attested.Attestation);
            Assert.Equal(request, receipt.Request);
            Assert.Equal("owner-b", receipt.Actor);
            Assert.Equal(expand, Assert.Single(receipt.Inventory.Branches, branch => branch.Branch == "main").Head);
            Assert.Contains(receipt.Inventory.Branches, branch => branch.Branch == "feature/unpublished");
            service = new FederationMaintenanceReadiness(gates, scopes, TimeProvider.System);
            var duplicate = await service.AttestAsync(route, request, "owner-b", token);
            Assert.Equal(receipt.AttestedUtc, Assert.IsType<FederationMaintenanceAttestation>(duplicate.Attestation).AttestedUtc);
            var differentTarget = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                service.AttestAsync(route, request with { TargetBinaryVersion = "9.0.0" }, "owner-b", token));
            Assert.Equal("request_id_conflict", differentTarget.Code);

            async Task<Contract.MaintenancePreflightSample> RunAsync(string scenario, FederationMaintenanceRequest candidate)
            {
                var beforeMain = await ReadInventoryPinsAsync(main, token);
                var beforeFeature = await ReadInventoryPinsAsync(feature.ConnectionString, token);
                var observed = await service.PreflightAsync(route, candidate, token);
                Assert.Equal(beforeMain, await ReadInventoryPinsAsync(main, token));
                Assert.Equal(beforeFeature, await ReadInventoryPinsAsync(feature.ConnectionString, token));
                return new(scenario, observed.Attestation is null ? 409 : 200, observed.Code, observed.BlockedBranch);
            }

            var verified = await RunAsync("verified", request);
            var binaryBeforeEdit = request with { RequestId = Guid.NewGuid(), Operation = "binary" };
            Assert.NotNull((await service.AttestAsync(route, binaryBeforeEdit, "owner-b", token)).Attestation);
            await RunInventorySqlAsync(feature.ConnectionString, "UPDATE TodoItems SET Title='protected draft' WHERE Id='T1'", token);
            var dirty = await RunAsync("dirty", request with { Operation = "binary" });
            var refusedDirty = await service.BeginAsync(route, binaryBeforeEdit, "owner-b", token);
            Assert.Equal("maintenance_not_ready", refusedDirty.Code);
            Assert.Equal("feature/unpublished", refusedDirty.BlockedBranch);
            Assert.Null(gates.ReadMaintenanceFence(route.Scope));
            Assert.Equal("protected draft", await RunInventorySqlAsync(feature.ConnectionString, "SELECT Title FROM TodoItems WHERE Id='T1'", token));
            await RunInventorySqlAsync(feature.ConnectionString, "UPDATE TodoItems SET Title='unpublished before maintenance' WHERE Id='T1'", token);
            var unattested = await RunAsync("unattested", request with { RequestId = Guid.NewGuid() });
            var epochChanged = await RunAsync("epoch-changed", request with { MaintenanceEpoch = Guid.NewGuid() });
            await RunInventorySqlAsync(feature.ConnectionString, "UPDATE TodoItems SET Title='new exact inventory' WHERE Id='T1'", token);
            await RunInventorySqlAsync(feature.ConnectionString, "CALL DOLT_COMMIT('-Am', 'inventory changed')", token);
            var inventoryChanged = await RunAsync("inventory-changed", request);

            await RunInventorySqlAsync(main, "ALTER TABLE TodoItems ADD COLUMN LaterExpandMarker VARCHAR(24) NULL", token);
            await RunInventorySqlAsync(main, "CALL DOLT_COMMIT('-Am', 'second expand authority')", token);
            var later = (await ReadInventoryPinsAsync(main, token)).Head;
            var current = await service.ReadInventoryAsync(route, token);
            var expandNotAncestor = await RunAsync("expand-not-ancestor",
                request with { RequestId = Guid.NewGuid(), ExpandHead = later, InventoryFingerprint = current.Fingerprint });
            // A binary upgrade needs the fetched schema commit even though an old feature need not have merged it yet.
            var binary = request with { RequestId = Guid.NewGuid(), Operation = "binary",
                ExpandHead = later, InventoryFingerprint = current.Fingerprint };
            Assert.NotNull((await service.AttestAsync(route, binary, "owner-b", token)).Attestation);
            Assert.NotNull((await service.PreflightAsync(route, binary, token)).Attestation);

            async Task<Contract.MaintenancePreflightSample> CheckUnfetchedAsync(string scenario, string? expandPin)
            {
                var update = binary with { RequestId = Guid.NewGuid(), ExpandHead = expandPin };
                var beforeMain = await ReadInventoryPinsAsync(main, token);
                var beforeFeature = await ReadInventoryPinsAsync(feature.ConnectionString, token);
                var denied = await service.AttestAsync(route, update, "owner-b", token);
                Assert.Null(denied.Attestation);
                Assert.Equal(beforeMain, await ReadInventoryPinsAsync(main, token));
                Assert.Equal(beforeFeature, await ReadInventoryPinsAsync(feature.ConnectionString, token));
                return new(scenario, denied.Attestation is null ? 409 : 200, denied.Code, denied.BlockedBranch);
            }

            var missingExpand = await CheckUnfetchedAsync("binary-missing-expand", null);
            var unknownExpand = await CheckUnfetchedAsync("binary-unknown-expand", new string('v', 32));
            var authorized = await service.BeginAsync(route, binary, "owner-b", token);
            Assert.NotNull(authorized.Attestation);
            var blockedFeature = await Assert.ThrowsAsync<FederationBranchEditException>(async () =>
            {
                await using var write = await gates.EnterAsync(route.ForBranch("feature/unpublished").Scope, token);
            });
            Assert.Equal("maintenance_not_ready", blockedFeature.Code);
            Assert.Equal(current.Fingerprint, (await service.ReadInventoryAsync(route, token)).Fingerprint);
            Assert.NotNull((await service.BeginAsync(route, binary, "owner-b", token)).Attestation);
            Assert.Null((await service.BeginAsync(route, binary, "another-owner", token)).Attestation);
            Assert.Null((await service.BeginAsync(route, binary with { MaintenanceEpoch = Guid.NewGuid() }, "owner-b", token)).Attestation);
            var clock = TimeProvider.System;
            var history = new FederationLocalHistoryService(gates, new FederationCommitIntentStore(scopes, clock),
                new FederationPublishedObservationStore(scopes, clock), value => value, () => true, clock);
            var branches = new FederationBranchLifecycleService(gates, new FederationBranchSelection(), history);
            var create = new FederationBranchCreateRequest(Guid.NewGuid(), "main", later, "feature/during-maintenance");
            var beforeCreation = await FederationBranchLifecycleService.ListBranchNamesAsync(route, token);
            var blockedCreate = await Assert.ThrowsAsync<FederationBranchEditException>(() =>
                branches.CreateAsync(route, create, token));
            Assert.Equal("maintenance_not_ready", blockedCreate.Code);
            Assert.Equal(beforeCreation, await FederationBranchLifecycleService.ListBranchNamesAsync(route, token));

            var binding = Assert.IsType<string>(gates.ReadMaintenanceFence(route.Scope));
            await using (var coordinator = await gates.EnterMaintenanceCoordinatorAsync(route.Scope, token))
                gates.ReleaseMaintenanceFence(route.Scope, binding);
            Assert.Equal(later, await branches.CreateAsync(route, create, token));
            Assert.Contains(create.Branch, await FederationBranchLifecycleService.ListBranchNamesAsync(route, token));
            return [verified, dirty, unattested, inventoryChanged, epochChanged, expandNotAncestor, missingExpand, unknownExpand];
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}