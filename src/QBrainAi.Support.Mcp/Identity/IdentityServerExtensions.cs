using Duende.IdentityServer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Identity;

/// <summary>
/// Extension methods to register the embedded IdentityServer in the QBrain.AI host.
/// </summary>
internal static class IdentityServerExtensions
{
    public static IServiceCollection AddMcpIdentityServer(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = configuration.GetSection(IdentityServerOptions.SectionName).Get<IdentityServerOptions>()
            ?? new IdentityServerOptions();

        if (!options.Enabled)
            return services;

        var identityConnectionString = ResolveIdentityConnectionString(configuration, options);

        // ASP.NET Core Identity backed by SQL Server
        services.AddDbContext<McpIdentityDbContext>(opts =>
            opts.UseSqlServer(identityConnectionString));

        services.AddIdentity<McpUser, IdentityRole>(opts =>
        {
            opts.Password.RequireDigit = false;
            opts.Password.RequiredLength = 4;
            opts.Password.RequireNonAlphanumeric = false;
            opts.Password.RequireUppercase = false;
            opts.Password.RequireLowercase = false;
            opts.User.RequireUniqueEmail = false;
        })
        .AddEntityFrameworkStores<McpIdentityDbContext>()
        .AddDefaultTokenProviders();

        // Duende IdentityServer
        var isBuilder = services.AddIdentityServer(idsvr =>
        {
            if (!string.IsNullOrWhiteSpace(options.IssuerUri))
                idsvr.IssuerUri = options.IssuerUri;

            idsvr.EmitStaticAudienceClaim = true;
            idsvr.UserInteraction.DeviceVerificationUrl = "/device";
            idsvr.UserInteraction.DeviceVerificationUserCodeParameter = "userCode";
        })
        .AddAspNetIdentity<McpUser>();

        // 2026-12-11: FR-MCP-185, TR-MCP-FEDERATION-012, TEST-MCP-233. The hub validates and revokes persisted grants.
        var federation = FederationIdentityStores.Resolve(configuration, options, identityConnectionString);
        if (federation is null)
        {
            isBuilder.AddInMemoryIdentityResources(IdentityServerConfig.GetIdentityResources())
                .AddInMemoryApiScopes(IdentityServerConfig.GetApiScopes(options))
                .AddInMemoryApiResources(IdentityServerConfig.GetApiResources(options))
                .AddInMemoryClients(IdentityServerConfig.GetClients(options));
        }
        else
        {
            federation.AddTo(isBuilder);
            services.AddSingleton(federation);
        }

        return services;
    }

    internal static string ResolveIdentityConnectionString(
        IConfiguration configuration,
        IdentityServerOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
            return options.ConnectionString;

        var provider = configuration["Mcp:Database:Provider"] ?? configuration["Mcp:DatabaseProvider"];
        if (string.Equals(provider, "sqlserver", StringComparison.OrdinalIgnoreCase))
        {
            var mcpSqlServerConnectionString =
                configuration["Mcp:Database:SqlServer:ConnectionString"]
                ?? configuration["Mcp:SqlServerConnectionString"]
                ?? configuration.GetConnectionString("McpSqlServer");

            if (!string.IsNullOrWhiteSpace(mcpSqlServerConnectionString))
                return mcpSqlServerConnectionString;
        }

        return $"Server=(localdb)\\MSSQLLocalDB;Database={options.DatabaseName};Trusted_Connection=True;MultipleActiveResultSets=true";
    }

    public static WebApplication UseMcpIdentityServer(this WebApplication app)
    {
        var options = app.Configuration.GetSection(IdentityServerOptions.SectionName).Get<IdentityServerOptions>()
            ?? new IdentityServerOptions();

        if (!options.Enabled)
            return app;

        app.UseIdentityServer();

        return app;
    }
}
