using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

/// <summary>Exercises the durable operator maintenance fence on the native host filesystem.</summary>
/// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationMaintenanceFenceBindingTests
{
    /// <summary>Checks that an exact maintenance fence survives a new store instance and excludes other branch writes.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. The operation contract is bound to the real host admission gate.</remarks>
    [Fact]
    public async Task ActiveMaintenanceScopeBlocksBranchAdmissionUntilExactRelease()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var services = new ServiceCollection().BuildServiceProvider();
        var root = Directory.CreateTempSubdirectory("qbrain-maintenance-gate-");
        try
        {
            var scope = new FederationBranchScope(Guid.NewGuid(), "node-b", "main");
            var branch = scope with { Branch = "feature/unpublished" };
            var differentProject = scope with { ProjectId = Guid.NewGuid() };
            const string binding = "attested-operation";
            var owner = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, root.FullName);
            await using var reservation = await owner.EnterMaintenanceCoordinatorAsync(scope, cancellation);
            owner.WriteMaintenanceFence(scope, binding);

            var reopened = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, root.FullName);
            var operationCalls = 0;
            var denied = await Assert.ThrowsAsync<FederationBranchEditException>(async () =>
            {
                await using var admission = await reopened.EnterAsync(branch, cancellation);
                operationCalls++;
            });
            Assert.Equal("maintenance_not_ready", denied.Code);
            Assert.Equal(0, operationCalls);
            Assert.Equal(binding, reopened.ReadMaintenanceFence(scope));
            Assert.Throws<FederationBranchEditException>(() => reopened.ReleaseMaintenanceFence(scope, "stale-operation"));

            await using var other = await reopened.EnterAsync(differentProject, cancellation);
            Assert.Equal(binding, reopened.ReadMaintenanceFence(scope));
            owner.ReleaseMaintenanceFence(scope, binding);
            Assert.Null(reopened.ReadMaintenanceFence(scope));
            await using var released = await reopened.EnterAsync(branch, cancellation);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
