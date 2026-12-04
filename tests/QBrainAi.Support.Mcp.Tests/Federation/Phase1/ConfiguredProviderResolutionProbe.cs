using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Binds the proven selection assertions to runtime DI and EF design-time tooling.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Default unit usage preserves the offline provider check. The optional observer receives each real configured context
/// for the dedicated provider integration lane.</remarks>
internal sealed class ConfiguredProviderResolutionProbe(
    IReadOnlyDictionary<string, string>? connections = null,
    Action<McpDbContext, string>? observeConnection = null) : IProviderResolutionProbe
{
    private const string SqliteConnection = "Data Source=:memory:";
    private const string PostgreSqlConnection = "Host=localhost;Database=qbrain_provider_contract;Username=fixture";
    private const string SqlServerConnection = "Server=localhost;Database=qbrain_provider_contract;Integrated Security=True";
    private const string DoltConnection = "Server=127.0.0.1;Database=qbrain_provider_contract;User ID=fixture;Pooling=false";

    /// <inheritdoc />
    public ProviderResolution Resolve(string? providerKey, ProviderFactoryPath path)
    {
        try
        {
            return path switch
            {
                ProviderFactoryPath.Runtime => ResolveRuntime(providerKey),
                ProviderFactoryPath.DesignTime => ResolveDesignTime(providerKey),
                _ => throw new ArgumentOutOfRangeException(nameof(path), path, null),
            };
        }
        catch (UnsupportedMcpDatabaseProviderException)
        {
            return new ProviderResolution(null, null, null, UnsupportedMcpDatabaseProviderException.ErrorCode);
        }
    }

    /// <summary>Observes the provider chosen by the runtime registration using isolated configuration.</summary>
    private ProviderResolution ResolveRuntime(string? providerKey)
    {
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Database:Provider"] = providerKey,
            ["Mcp:Database:Sqlite:ConnectionString"] = ConnectionFor("sqlite"),
            ["Mcp:Database:PostgreSql:ConnectionString"] = ConnectionFor("postgresql"),
            ["Mcp:Database:SqlServer:ConnectionString"] = ConnectionFor("sqlserver"),
            ["Mcp:Database:Dolt:ConnectionString"] = ConnectionFor("dolt"),
        });
        var services = new ServiceCollection();
        services.AddConfiguredMcpDbContext(configuration, instanceName: null, isTestEnvironment: false);
        using var container = services.BuildServiceProvider();
        using var scope = container.CreateScope();
        var registered = scope.ServiceProvider.GetRequiredService<McpDatabaseProviderOptions>();
        var context = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        var selected = Observe(context, McpDatabaseProviderFactory.ResolveStrategy(registered.ProviderName));
        Assert.Equal(registered.MigrationsAssembly, selected.MigrationAssembly);
        Assert.Equal(ConnectionFor(providerKey), registered.ConnectionString);
        return selected;
    }

    /// <summary>Observes the EF tooling entry point with the original requested provider name.</summary>
    private ProviderResolution ResolveDesignTime(string? providerKey)
    {
        var connection = ConnectionFor(providerKey);
        string[] args = providerKey is null
            ? ["--connection", connection]
            : ["--provider", providerKey, "--connection", connection];
        using var context = new McpDbContextFactory().CreateDbContext(args);
        return Observe(context, McpDatabaseProviderFactory.ResolveStrategy(providerKey));
    }

    /// <summary>Checks the actual EF provider and reads the migration assembly from its context options.</summary>
    private ProviderResolution Observe(McpDbContext context, IMcpDatabaseProviderStrategy strategy)
    {
        var providerName = strategy.Kind switch
        {
            McpDatabaseProviderKind.Sqlite => "Microsoft.EntityFrameworkCore.Sqlite",
            McpDatabaseProviderKind.PostgreSql => "Npgsql.EntityFrameworkCore.PostgreSQL",
            McpDatabaseProviderKind.SqlServer => "Microsoft.EntityFrameworkCore.SqlServer",
            McpDatabaseProviderKind.Dolt => "Pomelo.EntityFrameworkCore.MySql",
            _ => throw new ArgumentOutOfRangeException(nameof(strategy)),
        };
        Assert.Equal(providerName, context.Database.ProviderName);
        var options = Assert.Single(context.GetService<IDbContextOptions>().Extensions.OfType<RelationalOptionsExtension>());
        observeConnection?.Invoke(context, strategy.CanonicalName);
        return new ProviderResolution(strategy.CanonicalName, strategy.GetType().Name, options.MigrationsAssembly, null);
    }

    /// <summary>Supplies provider-appropriate fixture settings without invoking the production resolver.</summary>
    private string ConnectionFor(string? key)
    {
        var canonical = key?.Trim().ToLowerInvariant() switch
        {
            "postgres" or "postgresql" or "npgsql" => "postgresql",
            "sql-server" or "sqlserver" or "mssql" => "sqlserver",
            "dolt" => "dolt",
            _ => "sqlite",
        };
        return connections is not null && connections.TryGetValue(canonical, out var configured)
            ? configured
            : FallbackConnectionFor(canonical);
    }

    /// <summary>Supplies the default offline settings for the existing unit tests.</summary>
    private static string FallbackConnectionFor(string key)
        => key switch
        {
            "postgresql" => PostgreSqlConnection,
            "sqlserver" => SqlServerConnection,
            "dolt" => DoltConnection,
            _ => SqliteConnection,
        };
}
