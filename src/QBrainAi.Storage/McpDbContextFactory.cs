using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Storage;

/// <summary>
/// Design-time factory for <see cref="McpDbContext"/>.
/// Used by EF Core tooling (dotnet-ef) to create a context instance at design time.
/// </summary>
public sealed class McpDbContextFactory : IDesignTimeDbContextFactory<McpDbContext>
{
    private const string DefaultSqliteConnectionString = "Data Source=mcp_design_time.db";
    private const string DefaultPostgreSqlConnectionString = "Host=localhost;Port=5432;Database=mcp_design_time;Username=postgres;Password=postgres";
    private const string DefaultSqlServerConnectionString = "Server=(localdb)\\MSSQLLocalDB;Database=mcp_design_time;Trusted_Connection=True;TrustServerCertificate=True";

    /// <inheritdoc />
    /// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Resolve the provider before connection options so unknown names receive the same refusal as runtime.</remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members attributed with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "This factory is only for EF Core design-time tooling; trimmed runtime hosts do not invoke it.")]
    public McpDbContext CreateDbContext(string[] args)
    {
        var providerName = GetArgumentValue(args, "provider")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_EF_PROVIDER")
            ?? "sqlite";
        var strategy = McpDatabaseProviderFactory.ResolveStrategy(providerName);
        var connectionString = ResolveConnectionString(strategy.Kind, args);
        var migrationsAssembly = GetArgumentValue(args, "migrations-assembly")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_EF_MIGRATIONS_ASSEMBLY");
        var providerOptions = McpDatabaseProviderFactory.CreateOptions(providerName, connectionString, migrationsAssembly);

        var optionsBuilder = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(optionsBuilder, providerOptions);
        return new McpDbContext(optionsBuilder.Options);
    }

    private static string ResolveConnectionString(McpDatabaseProviderKind provider, string[] args)
    {
        var explicitConnectionString = GetArgumentValue(args, "connection")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_EF_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(explicitConnectionString))
        {
            return NormalizeSqliteConnectionString(provider, explicitConnectionString);
        }

        return provider switch
        {
            McpDatabaseProviderKind.Sqlite => NormalizeSqliteConnectionString(
                provider,
                GetArgumentValue(args, "sqlite-data-source")
                    ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_SQLITE_DATA_SOURCE")
                    ?? DefaultSqliteConnectionString),
            McpDatabaseProviderKind.PostgreSql => QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_POSTGRES_CONNECTION_STRING")
                ?? DefaultPostgreSqlConnectionString,
            McpDatabaseProviderKind.SqlServer => QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_SQLSERVER_CONNECTION_STRING")
                ?? DefaultSqlServerConnectionString,
            McpDatabaseProviderKind.Dolt => ResolveDoltConnectionString(),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unsupported MCP database provider."),
        };
    }

    /// <summary>Loads explicit Dolt tooling configuration without contacting the database.</summary>
    private static string ResolveDoltConnectionString()
    {
        var connectionString = QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_DOLT_CONNECTION_STRING");
        return !string.IsNullOrWhiteSpace(connectionString)
            ? connectionString
            : throw new InvalidOperationException("Specify --connection or MCP_DOLT_CONNECTION_STRING for Dolt design-time tooling.");
    }

    /// <summary>Expands a plain SQLite file path without modifying other providers' connection strings.</summary>
    private static string NormalizeSqliteConnectionString(McpDatabaseProviderKind provider, string connectionString)
    {
        if (provider != McpDatabaseProviderKind.Sqlite)
        {
            return connectionString;
        }

        return connectionString.Contains('=', StringComparison.Ordinal)
            ? connectionString
            : $"Data Source={connectionString}";
    }

    private static string? GetArgumentValue(string[] args, string key)
    {
        if (args.Length == 0)
        {
            return null;
        }

        var prefix = $"--{key}=";
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return arg[prefix.Length..];
            }

            if (string.Equals(arg, $"--{key}", StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
            {
                return args[index + 1];
            }
        }

        return null;
    }
}
