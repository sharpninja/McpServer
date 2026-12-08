using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Services;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>One host-local enrollment and its immutable Dolt project route.</summary>
/// <remarks>2026-12-06: FR-MCP-174 ac-NodeWorksWithHubUnavailable, ac-HubUsesSameLocalExecution,
/// ac-OfflineLocalReadAfterWrite; FR-MCP-176 ac-DifferentHostPathsSameProject; TR-MCP-FEDERATION-001/003.
/// Keep the shared project identity separate from host-local paths and the connection reference.
/// </remarks>
public sealed class FederationProjectRoute
{
    /// <summary>Project schema including the defined portable seed and recovery domains.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    internal const string SeedRecoverySchema = "phase3";

    private readonly McpDatabaseProviderOptions _provider;
    private readonly string _database;
    private readonly DoltProjectConnectionGuard _connectionGuard;

    /// <summary>Creates a route for an operator-provisioned local Dolt project.</summary>
    /// <param name="projectId">Immutable shared project identity.</param>
    /// <param name="nodeId">Identity of the host retaining the working copy.</param>
    /// <param name="ownerSubjectId">Local IdentityServer owner subject.</param>
    /// <param name="localPath">Canonical workspace path on this host.</param>
    /// <param name="schemaVersion">Enrolled schema identifier.</param>
    /// <param name="branch">Dolt branch selected for the working copy.</param>
    /// <param name="connectionString">Host-local Dolt connection for the project's database.</param>
    /// <param name="creatorTag">Permanent creator tag, or the node ID when it already has tag syntax.</param>
    public FederationProjectRoute(
        Guid projectId,
        string nodeId,
        string ownerSubjectId,
        string localPath,
        string schemaVersion,
        string branch,
        string connectionString,
        string? creatorTag = null)
    {
        ProjectId = projectId != Guid.Empty
            ? projectId
            : throw new ArgumentException("A nonempty project ID is required.", nameof(projectId));
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerSubjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        NodeId = nodeId;
        if (creatorTag is not null && !FederationGeneratedIdentity.IsCreatorTag(creatorTag))
            throw new ArgumentException("The enrolled creator tag must contain two uppercase ASCII letters or digits.", nameof(creatorTag));
        CreatorTag = creatorTag ?? (FederationGeneratedIdentity.IsCreatorTag(nodeId) ? nodeId : null);
        OwnerSubjectId = ownerSubjectId;
        LocalPath = localPath;
        SchemaVersion = schemaVersion;
        Branch = branch;

        MySqlConnectionStringBuilder builder;
        try
        {
            builder = new MySqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new ArgumentException("The local Dolt project connection is invalid.", nameof(connectionString));
        }

        if (string.IsNullOrWhiteSpace(builder.Database) || builder.Database.Contains('/'))
            throw new ArgumentException("The local Dolt connection must select an unqualified project database.", nameof(connectionString));

        _database = builder.Database;
        builder.Database = string.Concat(_database, "/", branch);
        _provider = McpDatabaseProviderFactory.CreateOptions("dolt", builder.ConnectionString);
        _connectionGuard = new DoltProjectConnectionGuard(_database, Scope);
    }

    /// <summary>Immutable project identity shared between machines.</summary>
    public Guid ProjectId { get; }

    /// <summary>Host-local node identity.</summary>
    public string NodeId { get; }

    /// <summary>Permanent allocation identity, independent of the selected branch.</summary>
    /// <remarks>2026-12-06: FR-MCP-182 ac-BranchRevertDoesNotReuseSequence; TR-MCP-FEDERATION-009.</remarks>
    public string? CreatorTag { get; }

    /// <summary>Local human identity bound to the enrollment.</summary>
    public string OwnerSubjectId { get; }

    /// <summary>Canonical host-local path for this enrollment.</summary>
    public string LocalPath { get; }

    /// <summary>Schema identity approved at enrollment.</summary>
    public string SchemaVersion { get; }

    /// <summary>Branch bound for the lifetime of the route.</summary>
    public string Branch { get; }

    /// <summary>Identity shared by branch-bound query and write scopes.</summary>
    public FederationBranchScope Scope => new(ProjectId, NodeId, Branch);

    /// <summary>Creates a separate immutable route for another branch of this working copy.</summary>
    /// <param name="branch">Exact branch selected from the enrolled project.</param>
    /// <returns>A route with independent connection and query scope identity.</returns>
    /// <remarks>2026-12-06: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch; TR-MCP-FEDERATION-004.</remarks>
    public FederationProjectRoute ForBranch(string branch)
    {
        var connection = new MySqlConnectionStringBuilder(_provider.ConnectionString) { Database = _database };
        return new FederationProjectRoute(
            ProjectId, NodeId, OwnerSubjectId, LocalPath, SchemaVersion, branch, connection.ConnectionString, CreatorTag);
    }

    /// <summary>Creates a seed-only route for a separately registered catalog without changing this enrollment.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SourceRetainedAfterCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal FederationProjectRoute ForIsolatedSeed(string connectionString)
    {
        var targetDatabase = new MySqlConnectionStringBuilder(connectionString).Database;
        if (string.IsNullOrWhiteSpace(targetDatabase) ||
            string.Equals(_database, targetDatabase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("invalid_migration_scope");

        return new(ProjectId, NodeId, OwnerSubjectId, LocalPath, SchemaVersion, "main", connectionString, CreatorTag);
    }

    /// <summary>Creates a branch-bound inspection context with the normal project model and connection guard.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// No project write journal is installed for these recovery reads.</remarks>
    internal McpDbContext CreateUntrackedContext()
    {
        var workspace = new WorkspaceContext();
        workspace.BindProject(this);
        var options = new DbContextOptionsBuilder<McpDbContext>();
        ConfigureDatabase(options);
        return new(options.Options, workspace);
    }

    /// <summary>Applies the private connection and per-lease verification to a route-bound context.</summary>
    /// <param name="options">Options for the route-bound context.</param>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.
    /// Bind this route to the workspace before constructing the context so its model excludes operational rows.</remarks>
    public void ConfigureDatabase(DbContextOptionsBuilder options)
    {
        McpDatabaseProviderFactory.Configure(options, _provider);
        options.AddInterceptors(_connectionGuard);
    }
}
