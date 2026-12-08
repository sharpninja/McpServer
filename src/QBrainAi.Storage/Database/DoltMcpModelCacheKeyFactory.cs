using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Separates Dolt project models from standalone models within a shared EF service provider.</summary>
/// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.
/// Project IDs and branches select connection and query scope. They share the same authored entity model.</remarks>
internal sealed class DoltMcpModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies)
    : ModelCacheKeyFactory(dependencies)
{
    /// <inheritdoc />
    public override object Create(DbContext context) => Create(context, designTime: false);

    /// <inheritdoc />
    public override object Create(DbContext context, bool designTime) =>
        // 2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.
        (base.Create(context, designTime),
            (context as McpDbContext)?.ProjectRoute is { } project
                ? (IsProject: true, HasSeedRecovery: project.SchemaVersion == FederationProjectRoute.SeedRecoverySchema)
                : (IsProject: false, HasSeedRecovery: false));
}
