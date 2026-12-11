using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Maps the hub protocol tables in the host control database with their own EF migration history.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject, FR-MCP-179 ac-PollReadDoesNotAcknowledge,
/// FR-MCP-186 ac-OriginalProviderMigrationsUnchanged, TR-MCP-FEDERATION-003/006/013, TEST-MCP-224/227/234.
/// The same unversioned database backup includes these tables and their history.</remarks>
internal abstract class FederationHubControlDbContext : DbContext
{
    private const string HistoryTable = "__FederationHubMigrationsHistory";

    /// <summary>Initializes a control model for the configured relational provider.</summary>
    [RequiresUnreferencedCode("EF Core DbContext construction requires the preserved storage model.")]
    protected FederationHubControlDbContext(DbContextOptions options) : base(options)
    {
    }

    /// <summary>Opens the control database using its configured provider and connection.</summary>
    /// <param name="provider">Resolved settings for the host control database.</param>
    [RequiresUnreferencedCode("EF Core DbContext construction requires the preserved storage model.")]
    internal static FederationHubControlDbContext Open(McpDatabaseProviderOptions provider)
    {
        var options = CreateOptions(provider.ProviderName, provider.ConnectionString);
        return provider.ProviderKind switch
        {
            McpDatabaseProviderKind.Sqlite => new FederationHubSqliteDbContext(options),
            McpDatabaseProviderKind.SqlServer => new FederationHubSqlServerDbContext(options),
            McpDatabaseProviderKind.PostgreSql => new FederationHubPostgreSqlDbContext(options),
            McpDatabaseProviderKind.Dolt => new FederationHubDoltDbContext(options),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider.ProviderKind, "Unsupported Federation control provider."),
        };
    }

    /// <summary>Prepares the hub control schema before the host accepts Federation requests.</summary>
    /// <param name="runtime">Configured storage ownership and migration policy.</param>
    /// <param name="cancellationToken">Cancels storage startup work.</param>
    /// <remarks>2026-12-11: FR-MCP-179 and FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup,
    /// TR-MCP-FEDERATION-006/013, TEST-MCP-227/234.</remarks>
    internal static async Task EnsureReadyAsync(McpDatabaseRuntimeOptions runtime, CancellationToken cancellationToken)
    {
        if (!runtime.StartupOwnsSchema)
            throw new InvalidOperationException("Federation control storage cannot use a versioned project database.");

        await using var db = Open(runtime.ProviderOptions);
        if (!db.Database.GetMigrations().Any())
            throw new InvalidOperationException("No provider migration is available for Federation control storage.");

        if (runtime.AutoMigrate)
        {
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
        if (pending.Any())
            throw new InvalidOperationException(
                "Database migrations must be applied by the schema administrator before runtime startup. Pending Federation control migrations: "
                + string.Join(", ", pending));
    }

    /// <summary>Builds runtime and design-time options through the existing provider strategy.</summary>
    protected static DbContextOptions CreateOptions(string provider, string connectionString)
    {
        var strategy = McpDatabaseProviderFactory.ResolveStrategy(provider);
        var assembly = typeof(FederationHubControlDbContext).Assembly.GetName().Name!;
        var settings = new McpDatabaseProviderOptions(strategy.Kind, strategy.CanonicalName, connectionString, assembly)
        {
            MigrationsHistoryTable = HistoryTable,
        };
        var builder = new DbContextOptionsBuilder();
        McpDatabaseProviderFactory.Configure(builder, settings);
        builder.ConfigureWarnings(warnings => warnings.Throw(RelationalEventId.PendingModelChangesWarning));
        return builder.Options;
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        FederationSyncSubscription.ConfigureModel(modelBuilder);
        FederationHubHumanIdReservation.ConfigureModel(modelBuilder);
    }
}

/// <summary>Selects the SQLite migration chain for the Federation control model.</summary>
/// <remarks>2026-12-11: FR-MCP-179, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
internal sealed class FederationHubSqliteDbContext : FederationHubControlDbContext
{
    /// <summary>Supplies the model to EF design-time tooling without contacting the configured host.</summary>
    [RequiresUnreferencedCode("EF Core design-time tooling preserves the storage model.")]
    public FederationHubSqliteDbContext() : this(CreateOptions("sqlite", "Data Source=federation_hub_design.db"))
    {
    }

    /// <summary>Uses the current host's unversioned SQLite connection at runtime.</summary>
    [RequiresUnreferencedCode("EF Core DbContext construction requires the preserved storage model.")]
    internal FederationHubSqliteDbContext(DbContextOptions options) : base(options)
    {
    }
}

/// <summary>Selects the SQL Server migration chain for the Federation control model.</summary>
/// <remarks>2026-12-11: FR-MCP-179, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
internal sealed class FederationHubSqlServerDbContext : FederationHubControlDbContext
{
    /// <summary>Supplies the model to EF design-time tooling without contacting the configured host.</summary>
    [RequiresUnreferencedCode("EF Core design-time tooling preserves the storage model.")]
    public FederationHubSqlServerDbContext() : this(CreateOptions("sqlserver", "Server=localhost;Database=federation_hub_design;Integrated Security=true"))
    {
    }

    /// <summary>Uses the current host's unversioned SQL Server connection at runtime.</summary>
    [RequiresUnreferencedCode("EF Core DbContext construction requires the preserved storage model.")]
    internal FederationHubSqlServerDbContext(DbContextOptions options) : base(options)
    {
    }
}

/// <summary>Selects the PostgreSQL migration chain for the Federation control model.</summary>
/// <remarks>2026-12-11: FR-MCP-179, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
internal sealed class FederationHubPostgreSqlDbContext : FederationHubControlDbContext
{
    /// <summary>Supplies the model to EF design-time tooling without contacting the configured host.</summary>
    [RequiresUnreferencedCode("EF Core design-time tooling preserves the storage model.")]
    public FederationHubPostgreSqlDbContext() : this(CreateOptions("postgresql", "Host=localhost;Database=federation_hub_design"))
    {
    }

    /// <summary>Uses the current host's unversioned PostgreSQL connection at runtime.</summary>
    [RequiresUnreferencedCode("EF Core DbContext construction requires the preserved storage model.")]
    internal FederationHubPostgreSqlDbContext(DbContextOptions options) : base(options)
    {
    }
}

/// <summary>Selects the Dolt migration chain for the Federation control model.</summary>
/// <remarks>2026-12-11: FR-MCP-179, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
internal sealed class FederationHubDoltDbContext : FederationHubControlDbContext
{
    /// <summary>Supplies the model to EF design-time tooling without contacting the configured host.</summary>
    [RequiresUnreferencedCode("EF Core design-time tooling preserves the storage model.")]
    public FederationHubDoltDbContext() : this(CreateOptions("dolt", "Server=127.0.0.1;Database=federation_hub_design;User ID=root"))
    {
    }

    /// <summary>Uses the current host's unversioned Dolt connection at runtime.</summary>
    [RequiresUnreferencedCode("EF Core DbContext construction requires the preserved storage model.")]
    internal FederationHubDoltDbContext(DbContextOptions options) : base(options)
    {
    }
}
