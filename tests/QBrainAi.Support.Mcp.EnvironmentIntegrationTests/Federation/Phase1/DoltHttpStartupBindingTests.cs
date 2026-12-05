using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Models;
using QBrainAi.Support.Mcp.Tests.Federation.Phase1;
using Serilog;
using YamlDotNet.Serialization;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Starts the real HTTP application with a nonempty, disposable bootstrap source.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Healthy startup preserves a seeded project and still imports standalone data.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationMigrations")]
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class DoltHttpStartupBindingTests
{
    private const string ImportId = "startup-proof";
    private const string ImportTitle = "Bootstrap title";

    /// <summary>Checks production HTTP startup and the real TODO importer under both storage roles.</summary>
    [Fact]
    public async Task HttpHostImportFollowsStorageOwnership()
    {
        using var project = new DoltNativeMigrationProbe();
        DoltMigrationContract.PrepareStartupWitness(project);
        using var directory = new TemporaryDirectory();
        var enrolledPath = CreateWorkspace(directory.Path, "enrolled");
        var standalonePath = CreateWorkspace(directory.Path, "standalone");
        var before = project.ReadCorrectionState();
        var migrationInvocations = 0;
        await using (var instance = CreateHost(enrolledPath, project, () => Interlocked.Increment(ref migrationInvocations)))
        {
            using var client = instance.CreateClient();
            var storage = instance.Services.GetRequiredService<McpDatabaseRuntimeOptions>();
            Assert.Equal(McpDatabaseRole.VersionedProject, storage.Role);
            Assert.Equal(project.ConnectionString, storage.ProviderOptions.ConnectionString);
            var ready = await IsListeningAsync(client, instance.Services);
            DoltPhase1CorrectionContract.AssertEnrolledHttpStartup(before, project.ReadCorrectionState(), ready, ImportId, migrationInvocations);
            Assert.False(File.Exists(Path.Combine(enrolledPath, "todo-bootstrap.marker")));
        }

        var sqlitePath = Path.Combine(standalonePath, "mcp.db");
        Assert.False(File.Exists(sqlitePath));
        await using var standalone = CreateHost(standalonePath);
        using var standaloneClient = standalone.CreateClient();
        Assert.Equal(McpDatabaseRole.Standalone, standalone.Services.GetRequiredService<McpDatabaseRuntimeOptions>().Role);
        var standaloneReady = await IsListeningAsync(standaloneClient, standalone.Services);
        var after = await ReadStandaloneItemsAsync(sqlitePath);
        DoltPhase1CorrectionContract.AssertStandaloneHttpStartup(standaloneReady, $"{ImportId}|{ImportTitle}", [], after);
        Assert.True(File.Exists(Path.Combine(standalonePath, "todo-bootstrap.marker")));
    }

    /// <summary>Creates the same single-item import input under each isolated root.</summary>
    private static string CreateWorkspace(string root, string name)
    {
        var workspace = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        File.WriteAllText(Path.Combine(workspace, "appsettings.json"), JsonSerializer.Serialize(new Dictionary<string, object>()));
        var source = new Dictionary<string, TodoSection>
        {
            ["test"] = new TodoSection { LowPriority = [new TodoItem { Id = ImportId, Title = ImportTitle }] },
        };
        var yaml = new SerializerBuilder().ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build();
        File.WriteAllText(Path.Combine(workspace, "TODO.yaml"), yaml.Serialize(source));
        return workspace;
    }

    /// <summary>Uses normal Program startup with isolated paths and captures real EF migrator entry.</summary>
    private static WebApplicationFactory<McpApiEntryPoint> CreateHost(
        string workspace, DoltNativeMigrationProbe? project = null, Action? onMigration = null)
    {
        var factory = new StartupHostFactory(workspace, project, onMigration);
        factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return factory;
    }

    /// <summary>Supplies fixture configuration before top-level Program binds its storage role.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234. Host configuration reaches the real entry point before builder construction.</remarks>
    private sealed class StartupHostFactory(string workspace, DoltNativeMigrationProbe? project, Action? onMigration)
        : WebApplicationFactory<McpApiEntryPoint>
    {
        /// <inheritdoc />
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    [HostDefaults.EnvironmentKey] = "Phase1Integration",
                    [HostDefaults.ContentRootKey] = workspace,
                    ["DataFolder"] = workspace,
                    ["Mcp:RepoRoot"] = workspace,
                    ["Mcp:DataDirectory"] = workspace,
                    ["Mcp:Database:Provider"] = project is null ? "sqlite" : "dolt",
                    ["Mcp:Database:Role"] = project is null ? "standalone" : "versioned-project",
                    ["Mcp:Database:AutoMigrate"] = "true",
                    ["Mcp:Database:Dolt:ConnectionString"] = project?.ConnectionString ?? string.Empty,
                    ["Mcp:Database:Sqlite:ConnectionString"] = new SqliteConnectionStringBuilder
                    {
                        DataSource = Path.Combine(workspace, "mcp.db"),
                        Pooling = false,
                    }.ToString(),
                    ["Mcp:TodoFilePath"] = Path.Combine(workspace, "TODO.yaml"),
                    ["Mcp:TodoStorage:Provider"] = "database",
                    ["Mcp:TodoStorage:SqliteDataSource"] = Path.Combine(workspace, "todo-legacy.db"),
                    ["Mcp:TodoStorage:MigrateFromLegacySqlite"] = "false",
                    ["Mcp:SessionsPath"] = Path.Combine(workspace, "sessions"),
                    ["Mcp:GraphRag:Enabled"] = "false",
                    ["Mcp:Federation:Enabled"] = "false",
                    ["Mcp:Parseable:FallbackLogPath"] = Path.Combine(workspace, "qbrainai-.log"),
                    ["Mcp:Port"] = "0",
                }));
            return base.CreateHost(builder);
        }

        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            if (project is not null && onMigration is not null)
            {
                builder.ConfigureTestServices(services => services.ConfigureDbContext<McpDbContext>(options =>
                {
                    project.ConfigureObserver(options);
                    options.LogTo(_ => onMigration(), [RelationalEventId.MigrateUsingConnection]);
                }));
            }
        }

        /// <inheritdoc />
        public override async ValueTask DisposeAsync()
        {
            try
            {
                await base.DisposeAsync();
            }
            finally
            {
                // Program owns a static logger outside of DI. Flush its owned file before deleting fixture data.
                await Log.CloseAndFlushAsync();
            }
        }
    }

    /// <summary>Confirms readiness through the actual native loopback listener and host lifetime.</summary>
    private static async Task<bool> IsListeningAsync(HttpClient client, IServiceProvider services)
    {
        Assert.True(client.BaseAddress?.IsLoopback);
        using var response = await client.GetAsync("/alive", TestContext.Current.CancellationToken);
        return response.IsSuccessStatusCode
            && services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested;
    }

    /// <summary>Reads the exact imported item from a fresh, read-only standalone connection.</summary>
    private static async Task<string[]> ReadStandaloneItemsAsync(string sqlitePath)
    {
        var token = TestContext.Current.CancellationToken;
        var options = new SqliteConnectionStringBuilder { DataSource = sqlitePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        await using var connection = new SqliteConnection(options.ConnectionString);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id || '|' || Title FROM TodoItems ORDER BY Id";
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<string>();
        while (await reader.ReadAsync(token))
            rows.Add(reader.GetString(0));

        return [.. rows];
    }

    /// <summary>Owns only a temporary root created for this test.</summary>
    private sealed class TemporaryDirectory : IDisposable
    {
        /// <summary>Gets the run-owned fixture root.</summary>
        internal string Path { get; } = Directory.CreateTempSubdirectory("qbrain-http-startup-").FullName;

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
