using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Plans, reviews, imports, and verifies a frozen legacy project through the authenticated native hub.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview,
    /// TR-MCP-FEDERATION-014 and TEST-MCP-235. The fixture retains independent native public, legacy and isolated catalogs.</remarks>
    private static async Task VerifyAuthenticatedJoinAsync(DirectoryInfo root, FederationNativeCloneRemote remote, string pin,
        string secret, string active, string published, string seed, FederationHubEnrollmentStore enrollment,
        Func<Task> refreshFixtureReadArchive, CancellationToken token)
    {
        const string name = "frozen-legacy";
        const string sourceId = "LEGACY-7";
        const string sourceTitle = "Reviewed legacy title";
        const string canonical = "T1";
        const string sourceOrigin = "LG";
        var workspace = root.FullName;
        var sourceFile = Path.Combine(workspace, "legacy-join.sqlite");
        var sourceConnection = new SqliteConnectionStringBuilder { DataSource = sourceFile, Pooling = false }.ConnectionString;
        var sourceOptions = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(sourceOptions, McpDatabaseProviderFactory.CreateOptions("sqlite", sourceConnection));
        await Phase3SeedPlanningServiceTests.CreateSourceAsync(sourceOptions.Options, workspace, sourceId, sourceTitle, token);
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
        var request = candidate with { ManifestHash = approved.ManifestHash, JoinReview = [decision] };
        var receipt = await FederationMigrationAdministration.ExecuteJoinAsync("run", request, route, settings, ledger,
            integration, Owner, token);
        var main = Assert.IsType<string>(receipt.ReviewedMain);
        Assert.NotEqual(seed, receipt.ImportedHead);
        Assert.NotEqual(receipt.ImportedHead, main);
        Assert.Equal((seed, main), (receipt.SeedHead, await ReadHeadAsync(published, "main", token)));
        Assert.Equal(sourceTitle, await RunPublicationFixtureSqlAsync(published,
            "SELECT Title FROM TodoItems WHERE Id='T1'", token));
        var publicTarget = await enrollment.ReadOrInitializeTargetAsync(Atlas, "main", main, token);
        Assert.Equal((main, 1L), (publicTarget.Head, publicTarget.Generation));

        // The fixture's pinned read server uses its own detached archive; update that replica from the observed public ref.
        await refreshFixtureReadArchive();
        var verified = await FederationMigrationAdministration.ExecuteJoinAsync("verify", request, route, settings, ledger,
            integration, Owner, token);
        Assert.Equal(receipt, verified);
        var decisionAudit = Assert.Single(await ledger.ReadHistoricalAsync(Atlas, Node, token));
        Assert.Equal((migrationId.ToString("D"), "join_review_recorded"), (decisionAudit.EntityId, decisionAudit.Action));
        Assert.Contains(approved.ManifestHash, decisionAudit.Payload, StringComparison.Ordinal);
        await using var untouched = File.OpenRead(sourceFile);
        Assert.Equal(fingerprint, Convert.ToHexString(await SHA256.HashDataAsync(untouched, token)));
    }
}

/// <summary>Validates migration join against the pinned authenticated node and hub entry paths.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview,
/// TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed class FederationReviewedJoinBindingTests
{
    /// <summary>Publishes reviewed M1 through the native transport, using the independent verified source ledger.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public Task FrozenSourceRequiresReviewThenPublishesThroughTheNormalWorkerTransport() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("AutomaticReviewedJoin", nativeUpload: true,
            recoveryBackend: FederationOrdinaryRecoveryBindingTests.ReadPinnedBackend());
}
