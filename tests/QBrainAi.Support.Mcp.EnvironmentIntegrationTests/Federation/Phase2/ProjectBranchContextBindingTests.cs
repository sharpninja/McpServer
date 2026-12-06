using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Runs the branch contract against native pooled rentals and the route-bound TODO query.</summary>
/// <remarks>2026-12-06: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch,
/// TR-MCP-FEDERATION-004, TEST-MCP-225. Exercise independent catalog and branch identity.
/// </remarks>
[Trait("Category", "Integration")]
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class ProjectBranchContextBindingTests
{
    /// <summary>Verifies actual EF cache ownership and model isolation across Dolt context roles.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.
    /// Model inspection requires no connection. The pooled read case below still proves native isolation.</remarks>
    [Fact]
    public void DistinctModelsShareEfServices()
    {
        const string connectionString = "Server=127.0.0.1;Database=project;User ID=fixture";
        var standaloneOptions = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(standaloneOptions, McpDatabaseProviderFactory.CreateOptions("dolt", connectionString));
        using var standalone = new McpDbContext(standaloneOptions.Options);
        var atlas = CreateRoute(FederationLocalExecutionContract.Atlas, AppContext.BaseDirectory, connectionString);
        var orion = CreateRoute(Guid.Parse("311244f7-abc3-4063-be50-a6124728b95a"), AppContext.BaseDirectory, connectionString);
        using var firstProject = CreateProjectContext(atlas);
        using var secondProject = CreateProjectContext(orion.ForBranch("feature/search"));
        ProjectBranchContextContract.AssertModelIsolation(Observe(standalone), Observe(firstProject), Observe(secondProject));
    }

    /// <summary>Creates a context with the production project options and bound workspace scope.</summary>
    /// <remarks>2026-12-06: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch; TR-MCP-FEDERATION-004; TEST-MCP-225.</remarks>
    private static McpDbContext CreateProjectContext(FederationProjectRoute route)
    {
        var options = new DbContextOptionsBuilder<McpDbContext>();
        route.ConfigureDatabase(options);
        var workspace = new WorkspaceContext();
        workspace.BindProject(route);
        return new McpDbContext(options.Options, workspace);
    }

    /// <summary>Reads the EF singleton, runtime model, and presence of the session ledger entity.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    private static ModelBoundaryObservation Observe(McpDbContext context) =>
        new(context.GetService<IModelSource>(), context.Model, context.Model.FindEntityType(typeof(SessionLogEntity)) is not null);

    /// <summary>Alternates EF reads through warmed, single-connection pools.</summary>
    [Fact]
    public async Task PooledConnectionDoesNotLeakBranch()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var atlasDirectory = Directory.CreateTempSubdirectory("phase2-atlas-");
        var orionDirectory = Directory.CreateTempSubdirectory("phase2-orion-");
        using var atlas = new LocalProjectDoltFixture(atlasDirectory.FullName);
        using var orion = new LocalProjectDoltFixture(orionDirectory.FullName);
        var orionId = Guid.Parse("311244f7-abc3-4063-be50-a6124728b95a");
        try
        {
            await atlas.PrepareAsync(cancellationToken, title: "main");
            await orion.PrepareAsync(cancellationToken, orionId, "orion");
            atlas.SeedFeatureBranch();
            var atlasRoute = CreateRoute(FederationLocalExecutionContract.Atlas, atlasDirectory.FullName, atlas.ProjectConnection);
            var orionRoute = CreateRoute(orionId, orionDirectory.FullName, orion.ProjectConnection);
            var probe = new NativeBranchProbe(atlasRoute, orionRoute);
            await ProjectBranchContextContract.AssertIsolationAsync(probe);
            Assert.Equal(100, probe.Reads[atlasRoute.Scope] + probe.Reads[atlasRoute.ForBranch("feature/search").Scope] - 1);
        }
        finally
        {
            atlas.Dispose();
            orion.Dispose();
            atlasDirectory.Delete(recursive: true);
            orionDirectory.Delete(recursive: true);
        }
    }

    /// <summary>Builds a branch-scoped route with a one-connection pool per connection string.</summary>
    private static FederationProjectRoute CreateRoute(Guid projectId, string path, string connectionString)
    {
        var builder = new MySqlConnectionStringBuilder(connectionString)
        {
            Pooling = true,
            ConnectionReset = true,
            MaximumPoolSize = 1,
        };
        return new FederationProjectRoute(
            projectId, "LG", FederationLocalExecutionContract.AuthorizedOwner, path, "phase1", "main", builder.ConnectionString);
    }

    /// <summary>Reads the actual backend catalog, branch, rows and structured query scope on the rental.</summary>
    private sealed class NativeBranchProbe(FederationProjectRoute atlas, FederationProjectRoute orion) : IProjectBranchReadProbe
    {
        private readonly FederationProjectRoute _feature = atlas.ForBranch("feature/search");
        private readonly Dictionary<FederationBranchScope, long> _connectionIds = new();

        /// <summary>Per-scope counts of successfully reused native connections.</summary>
        internal Dictionary<FederationBranchScope, int> Reads { get; } = new();

        /// <inheritdoc />
        public async Task<BranchQuery> ReadAsync(BranchQuery request)
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var route = (request.Project, request.Branch) switch
            {
                ("Atlas", "main") => atlas,
                ("Atlas", "feature/search") => _feature,
                ("Orion", "main") => orion,
                _ => throw new ArgumentOutOfRangeException(nameof(request)),
            };

            await using var context = CreateProjectContext(route);
            await context.Database.OpenConnectionAsync(cancellationToken);
            var connection = Assert.IsType<MySqlConnection>(context.Database.GetDbConnection());
            var activeBranch = Assert.IsType<string>(FederationDoltContractStore.Scalar(connection, "SELECT ACTIVE_BRANCH()"));
            var activeDatabase = Assert.IsType<string>(FederationDoltContractStore.Scalar(connection, "SELECT DATABASE()"));
            Assert.Contains(activeDatabase, new[] { LocalProjectDoltFixture.ProjectDatabase, LocalProjectDoltFixture.ProjectDatabase + "/" + activeBranch });
            var rental = Convert.ToInt64(FederationDoltContractStore.Scalar(connection, "SELECT CONNECTION_ID()"),
                System.Globalization.CultureInfo.InvariantCulture);
            var scope = Assert.IsType<FederationProjectRoute>(context.ProjectRoute).Scope;
            if (_connectionIds.TryGetValue(scope, out var firstRental))
                Assert.Equal(firstRental, rental);
            else
                _connectionIds.Add(scope, rental);
            Reads[scope] = Reads.GetValueOrDefault(scope) + 1;

            var todo = await context.TodoItems.AsNoTracking().SingleAsync(row => row.Id == request.Id, cancellationToken);
            var projectId = Guid.Parse(todo.WorkspaceId);
            Assert.Equal(scope.ProjectId, projectId);
            var project = projectId == atlas.ProjectId ? "Atlas" : projectId == orion.ProjectId ? "Orion" : projectId.ToString("D");
            var indexKey = new BranchIndexKey(project, scope.NodeId, scope.Branch, todo.Id);
            return new BranchQuery(project, scope.NodeId, activeBranch, todo.Id, todo.Title, indexKey);
        }
    }
}
