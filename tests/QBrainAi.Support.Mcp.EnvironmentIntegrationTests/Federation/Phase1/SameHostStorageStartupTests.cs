using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase1;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Proves startup ownership in a host that resolves standalone SQLite and an enrolled Dolt project.</summary>
/// <remarks>2026-12-04: TASK-FEDPH1-004, FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. The keyed composition is local to this test.
/// Both registrations use the same configuration and startup paths as the production hosts.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationMigrations")]
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class SameHostStorageStartupTests(ITestOutputHelper output)
{
    /// <summary>Checks that startup migrates SQLite and leaves the co-resident project untouched, even with auto-migrate enabled.</summary>
    [Fact]
    public async Task StartupMigratesStandaloneSqliteAndExcludesEnrolledDolt()
    {
        using var project = new DoltNativeMigrationProbe();
        var before = DoltMigrationContract.PrepareStartupWitness(project);
        var cancellationToken = TestContext.Current.CancellationToken;
        var store = new FederationDoltContractStore();
        using var standaloneConnection = store.OpenLocal("sameHostStandalone");
        Assert.Equal(0L, FederationDoltContractStore.Scalar(standaloneConnection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory'"));

        var projectConfigurations = 0;
        var builder = Host.CreateApplicationBuilder([]);
        builder.Services.AddKeyedSingleton("standalone", (_, _) =>
            ConfigureStorage("standalone", "sqlite", "Sqlite", standaloneConnection.ConnectionString));
        builder.Services.AddKeyedSingleton("versioned-project", (_, _) =>
            ConfigureStorage("versioned-project", "dolt", "Dolt", project.ConnectionString,
                () => projectConfigurations++));
        using var host = builder.Build();

        var standalone = host.Services.GetRequiredKeyedService<ServiceProvider>("standalone");
        var enrolled = host.Services.GetRequiredKeyedService<ServiceProvider>("versioned-project");
        var standaloneRuntime = standalone.GetRequiredService<McpDatabaseRuntimeOptions>();
        var projectRuntime = enrolled.GetRequiredService<McpDatabaseRuntimeOptions>();
        Assert.Equal(McpDatabaseProviderKind.Sqlite, standaloneRuntime.ProviderOptions.ProviderKind);
        Assert.Equal(McpDatabaseProviderKind.Dolt, projectRuntime.ProviderOptions.ProviderKind);
        Assert.True(standaloneRuntime.StartupOwnsSchema);
        Assert.True(projectRuntime.AutoMigrate);
        Assert.False(projectRuntime.StartupOwnsSchema);

        var standaloneCallbacks = 0;
        var standaloneMigrationCount = 0;
        Assert.True(await StartupStorageBootstrap.TryInitializeDatabaseAsync(standalone, async (_, context, token) =>
        {
            standaloneCallbacks++;
            Assert.Equal("Microsoft.EntityFrameworkCore.Sqlite", context.Database.ProviderName);
            Assert.Empty(await context.Database.GetPendingMigrationsAsync(token));
            standaloneMigrationCount = (await context.Database.GetAppliedMigrationsAsync(token)).Count();
        }, NullLogger.Instance, cancellationToken));
        Assert.Equal(1, standaloneCallbacks);
        Assert.True(standaloneMigrationCount > 0);

        var projectCallbacks = 0;
        Assert.False(await StartupStorageBootstrap.TryInitializeDatabaseAsync(enrolled, (_, _, _) =>
        {
            projectCallbacks++;
            return Task.CompletedTask;
        }, NullLogger.Instance, cancellationToken));
        Assert.Equal(0, projectCallbacks);
        Assert.Equal(0, projectConfigurations);
        var after = project.Inspect();
        DoltMigrationContract.AssertVersionedProjectUnchanged(before, after);

        await using var projectScope = enrolled.CreateAsyncScope();
        var ownedContext = projectScope.ServiceProvider.GetRequiredService<McpDbContext>();
        Assert.Equal("Pomelo.EntityFrameworkCore.MySql", ownedContext.Database.ProviderName);
        ownedContext.OverrideWorkspaceId(DoltNativeMigrationProbe.Workspace);
        Assert.Equal(Assert.Single(before.Rows).Id, await ownedContext.SessionLogs.Select(row => row.SessionId).SingleAsync(cancellationToken));
        Assert.Equal(1, projectConfigurations);
        output.WriteLine($"Standalone SQLite migrations: {standaloneMigrationCount}. Enrolled Dolt schema: {after.Schema}. Project startup context activations: 0. Project history and committed HEAD: {after.Head}.");
    }

    /// <summary>Registers the unmodified production context factory for a named test-only storage scope.</summary>
    private static ServiceProvider ConfigureStorage(
        string role, string provider, string section, string connectionString, Action? onConfigured = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Database:Role"] = role,
            ["Mcp:Database:Provider"] = provider,
            ["Mcp:Database:AutoMigrate"] = "true",
            [$"Mcp:Database:{section}:ConnectionString"] = connectionString,
        }).Build();
        var services = new ServiceCollection();
        services.AddConfiguredMcpDbContext(configuration, instanceName: null, isTestEnvironment: false);
        if (onConfigured is not null)
            services.ConfigureDbContext<McpDbContext>(_ => onConfigured());
        return services.BuildServiceProvider(validateScopes: true);
    }
}