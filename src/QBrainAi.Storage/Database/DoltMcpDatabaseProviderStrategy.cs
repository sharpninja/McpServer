using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Configures the Dolt MySQL-wire provider and its separate migrations for <see cref="McpDbContext"/>.</summary>
/// <remarks>
/// 2026-12-04: FR-MCP-186 ac-FourProvidersResolve, ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Use the B1 server compatibility level without contacting
/// the database during selection so the same configuration works for EF design-time tooling.
/// </remarks>
public sealed class DoltMcpDatabaseProviderStrategy : IMcpDatabaseProviderStrategy
{
    private static readonly MySqlServerVersion s_serverVersion = new(new Version(8, 0, 33));

    /// <inheritdoc />
    public McpDatabaseProviderKind Kind => McpDatabaseProviderKind.Dolt;

    /// <inheritdoc />
    public string CanonicalName => "dolt";

    /// <inheritdoc />
    public IReadOnlyCollection<string> Aliases { get; } = ["dolt"];

    /// <inheritdoc />
    public string DefaultMigrationsAssembly => "QBrainAi.Storage.DoltMigrations";

    /// <inheritdoc />
    public void Configure(DbContextOptionsBuilder optionsBuilder, McpDatabaseProviderOptions providerOptions)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentNullException.ThrowIfNull(providerOptions);

        optionsBuilder.UseMySql(
            providerOptions.ConnectionString,
            s_serverVersion,
            mysql => mysql.MigrationsAssembly(providerOptions.MigrationsAssembly));
        optionsBuilder.ReplaceService<IModelCustomizer, DoltMcpModelCustomizer>();
    }
}
