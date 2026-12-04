using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Identity;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Canonical SQL Server migration layout for the three isolated Phase 0 identity contexts.</summary>
/// <remarks>
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; acceptance criterion; change and reason</description></listheader>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185
/// ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233:
/// defines distinct migration histories for Duende configuration, Duende operational, and ASP.NET Identity data.</description></item>
/// </list>
/// </remarks>
internal static class Phase0IdentitySqlServerLayout
{
    /// <summary>Configuration-context migration history table.</summary>
    internal const string ConfigurationHistory = "__EFMigrationsHistory_Configuration";

    /// <summary>Operational-context migration history table.</summary>
    internal const string OperationalHistory = "__EFMigrationsHistory_Operational";

    /// <summary>Human-identity-context migration history table.</summary>
    internal const string HumanIdentityHistory = "__EFMigrationsHistory_HumanIdentity";

    /// <summary>Gets the assembly that owns the three test-only migration sets.</summary>
    internal static string MigrationsAssembly => typeof(Phase0IdentitySqlServerLayout).Assembly.GetName().Name!;

    /// <summary>Creates design-time SQL Server options for one isolated identity database.</summary>
    /// <typeparam name="TContext">EF context being scaffolded.</typeparam>
    /// <param name="database">Safe design-time database name.</param>
    /// <param name="historyTable">Context-specific migration history table.</param>
    /// <returns>Configured typed options.</returns>
    internal static void Configure(DbContextOptionsBuilder builder, string database, string historyTable)
    {
        var connection = $"Server=(localdb)\\MSSQLLocalDB;Database={database};Trusted_Connection=True;TrustServerCertificate=True";
        builder.UseSqlServer(connection, sql =>
        {
            sql.MigrationsAssembly(MigrationsAssembly);
            sql.MigrationsHistoryTable(historyTable);
        });
    }
}

/// <summary>Creates the Duende configuration context for EF migration scaffolding only.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-005 B5; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
public sealed class Phase0ConfigurationDbContextFactory : IDesignTimeDbContextFactory<ConfigurationDbContext>
{
    /// <inheritdoc />
    public ConfigurationDbContext CreateDbContext(string[] args)
    {
        var services = new ServiceCollection();
        services.AddConfigurationDbContext(options => options.ConfigureDbContext = builder =>
            Phase0IdentitySqlServerLayout.Configure(builder, "QBrainFedPh0_Design_Configuration",
                Phase0IdentitySqlServerLayout.ConfigurationHistory));
        return services.BuildServiceProvider().GetRequiredService<ConfigurationDbContext>();
    }
}

/// <summary>Creates the Duende operational context for EF migration scaffolding only.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-005 B5; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
public sealed class Phase0PersistedGrantDbContextFactory : IDesignTimeDbContextFactory<PersistedGrantDbContext>
{
    /// <inheritdoc />
    public PersistedGrantDbContext CreateDbContext(string[] args)
    {
        var services = new ServiceCollection();
        services.AddOperationalDbContext(options => options.ConfigureDbContext = builder =>
            Phase0IdentitySqlServerLayout.Configure(builder, "QBrainFedPh0_Design_Operational",
                Phase0IdentitySqlServerLayout.OperationalHistory));
        return services.BuildServiceProvider().GetRequiredService<PersistedGrantDbContext>();
    }
}

/// <summary>Creates the protected ASP.NET Identity context for EF migration scaffolding only.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-005 B5; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
public sealed class Phase0McpIdentityDbContextFactory : IDesignTimeDbContextFactory<McpIdentityDbContext>
{
    /// <inheritdoc />
    public McpIdentityDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<McpIdentityDbContext>();
        Phase0IdentitySqlServerLayout.Configure(builder, "QBrainFedPh0_Design_HumanIdentity",
            Phase0IdentitySqlServerLayout.HumanIdentityHistory);
        return new McpIdentityDbContext(builder.Options);
    }
}
