using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Configures the Dolt MySQL-wire provider and its separate migrations for <see cref="McpDbContext"/>.</summary>
/// <remarks>
/// 2026-12-04: FR-MCP-186 ac-FourProvidersResolve, ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Use the B1 server compatibility level without contacting
/// the database during selection so the same configuration works for EF design-time tooling.
/// 2026-12-05: FR-MCP-186 ac-FourProvidersResolve, ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013;
/// TEST-MCP-234. Dolt 2.7.4 can cancel the first transaction command when it receives the second
/// before replying. MySqlConnector 2.6.2 sends these commands separately with pipelining disabled.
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

        var connection = new MySqlConnectionStringBuilder(providerOptions.ConnectionString) { Pipelining = false };
        optionsBuilder.UseMySql(
            connection.ConnectionString,
            s_serverVersion,
            mysql =>
            {
                mysql.MigrationsAssembly(providerOptions.MigrationsAssembly);
                providerOptions.ConfigureHistoryTable(table => mysql.MigrationsHistoryTable(table));
            });
        optionsBuilder.ReplaceService<IModelCustomizer, DoltMcpModelCustomizer>();
        // 2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.
        // Partition cached models by storage role inside the shared Dolt service provider.
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, DoltMcpModelCacheKeyFactory>();
    }
}
