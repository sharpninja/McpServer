using Microsoft.EntityFrameworkCore.Design;

namespace QBrainAi.Support.Mcp.Storage.DoltMigrations;

/// <summary>Exposes the shared context factory to EF tooling when the Dolt migrations assembly is the target project.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// A newly created migrations assembly cannot use a migration attribute to discover the storage context.</remarks>
public sealed class DoltMigrationsDesignTimeFactory : IDesignTimeDbContextFactory<McpDbContext>
{
    /// <inheritdoc/>
    public McpDbContext CreateDbContext(string[] args) => new McpDbContextFactory().CreateDbContext(args);
}