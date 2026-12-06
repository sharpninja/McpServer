using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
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

            var options = new DbContextOptionsBuilder<McpDbContext>();
            route.ConfigureDatabase(options);
            var workspace = new WorkspaceContext();
            workspace.BindProject(route);
            await using var context = new McpDbContext(options.Options, workspace);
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
