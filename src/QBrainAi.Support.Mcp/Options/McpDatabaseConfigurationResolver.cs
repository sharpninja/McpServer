using QBrainAi.Client;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace QBrainAi.Support.Mcp.Options;

/// <summary>
/// Resolves effective MCP database-provider configuration and applies it to service registration.
/// </summary>
internal static class McpDatabaseConfigurationResolver
{
    private const string InMemoryDatabaseName = "mcp-tests";

    /// <summary>
    /// Adds the configured <see cref="McpDbContext"/> registration for the selected provider.
    /// </summary>
    /// <param name="services">Service collection receiving the DbContext registration.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="instanceName">Optional MCP instance name.</param>
    /// <param name="isTestEnvironment">Whether the current host environment is <c>Test</c>.</param>
    /// <returns>The effective persistent store settings, or <see langword="null"/> for the in-memory test store.</returns>
    /// <remarks>2026-12-05: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234. Reuse the resolved ownership for HTTP startup registration.</remarks>
    public static McpDatabaseRuntimeOptions? AddConfiguredMcpDbContext(
        this IServiceCollection services,
        IConfiguration configuration,
        string? instanceName,
        bool isTestEnvironment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var federation = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>()
            ?? new FederationOptions();
        var projects = new FederationProjectCatalog(federation, configuration, WorkspacePathNormalizer.Process);
        services.AddSingleton(projects);
        // 2026-12-06: FR-MCP-184 ac-AuditReachesHub; TR-MCP-AUDIT-004; TEST-MCP-232.
        services.AddSingleton<FederationAuditLedger>();
        services.AddSingleton<FederationAuditDispatcher>();
        // 2026-12-06: FR-MCP-182 ac-TwoNodesCreateDistinctIds/ac-BranchRevertDoesNotReuseSequence; TEST-MCP-230.
        services.AddSingleton<FederationIdentityStore>();
        // 2026-12-06: FR-MCP-189 ac-ExpiredLeaseFenced; TR-MCP-FEDERATION-016; TEST-MCP-237.
        // Resolve host-local lock files through the same instance data directory as other host state.
        services.TryAddSingleton(TimeProvider.System);
        var branchGates = McpInstanceResolver.ResolveDataPath(configuration, instanceName, "federation-branch-gates");
        services.AddSingleton(provider => new FederationBranchEditLeaseStore(
            provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<TimeProvider>(), branchGates));
        services.AddSingleton<FederationProjectWriteJournal>();
        // 2026-12-08: FR-MCP-175 ac-VersionCommitTriggersSync and FR-MCP-184 ac-CommitPreviewBlocksSecret.
        services.AddSingleton<FederationCommitIntentStore>();
        services.AddSingleton<FederationPublishedObservationStore>();
        // 2026-12-13: FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.
        services.AddSingleton<FederationReviewControlStore>();
        services.AddSingleton<FederationBranchReviewReader>();
        // 2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.
        services.AddSingleton<FederationBranchStatusReader>();
        // 2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003 and TEST-MCP-224.
        services.AddSingleton<FederationLocalEnrollment>();
        services.AddSingleton<FederationBranchHistoryReader>();
        // 2026-12-08: TASK-FEDPH4-002, FR-MCP-177, FR-MCP-183, TEST-MCP-225/231.
        services.AddSingleton<FederationBranchSelection>();
        services.AddSingleton<FederationBranchLifecycleService>();
        // 2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested, TEST-MCP-234.
        services.AddSingleton<QBrainAi.Support.Mcp.DatabaseMaintenance.FederationMaintenanceReadiness>();
        services.AddSingleton(provider => new FederationLocalHistoryService(
            provider.GetRequiredService<FederationBranchEditLeaseStore>(),
            provider.GetRequiredService<FederationCommitIntentStore>(),
            provider.GetRequiredService<FederationPublishedObservationStore>(),
            provider.GetRequiredService<ISessionLogSanitizer>().SanitizeString,
            () => provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<SessionLogSanitizationOptions>>().Value.Enabled,
            provider.GetRequiredService<TimeProvider>()));

        // 2026-12-08: FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart, TR-MCP-FEDERATION-002 and TEST-MCP-223.
        services.AddSingleton<FederationPublicationRecovery>();
        // 2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain; TR-MCP-FEDERATION-014; TEST-MCP-235.
        services.AddSingleton<QBrainAi.Support.Mcp.DatabaseMaintenance.FederationJoinIntegration>();
        if (federation.Enabled && federation.Projects.Count > 0)
        {
            services.AddHostedService<FederationPublicationRecoveryStartup>();
            // 2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006 and TEST-MCP-227.
            if (federation.HubGatewayCertificateSha256 is not null)
            {
                services.AddSingleton<FederationNodePollCadence>();
                services.AddSingleton(_ => new FederationNodeControlClient(federation, configuration));
                // 2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-231.
                services.AddSingleton<FederationSyncDemand>();
                services.AddSingleton<FederationPublicationOperations>();
                // 2026-12-13: TASK-FEDPH6-001, TR-MCP-FEDERATION-005/007/016 and TEST-MCP-226/228/237.
                services.AddSingleton<FederationIncomingOwnerApply>();
                // 2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228.
                var localReviewRoot = McpInstanceResolver.ResolveDataPath(configuration, instanceName, "federation-local-reviews");
                services.AddSingleton(provider => new FederationNodeIncomingIntegration(
                    provider.GetRequiredService<FederationNodeControlClient>(),
                    provider.GetRequiredService<FederationIncomingOwnerApply>(),
                    provider.GetRequiredService<FederationReviewControlStore>(),
                    provider.GetRequiredService<FederationPublishedObservationStore>(), localReviewRoot));
                services.AddSingleton<FederationReviewResolution>();
                // 2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-231.
                // Status reads the same worker instance that owns the authenticated polls and claims.
                services.AddSingleton<FederationNodePollingWorker>();
                services.AddHostedService(provider => provider.GetRequiredService<FederationNodePollingWorker>());
            }
        }

        if (isTestEnvironment && ShouldUseInMemoryDatabase(configuration, instanceName))
        {
            services.AddDbContext<McpDbContext>((provider, options) =>
            {
                var project = provider.GetService<WorkspaceContext>()?.ProjectRoute;
                if (project is not null)
                {
                    project.ConfigureDatabase(options);
                    return;
                }

                options.UseInMemoryDatabase(InMemoryDatabaseName);
                options.EnableSensitiveDataLogging();
            }, ServiceLifetime.Scoped, ServiceLifetime.Scoped);
            return null;
        }

        var runtimeOptions = ResolveRuntimeOptions(configuration, instanceName);
        var providerOptions = runtimeOptions.ProviderOptions;
        // 2026-12-11: FR-MCP-176/179/185, TR-MCP-FEDERATION-003/006/012, TEST-MCP-224/227/233.
        if (federation is { Enabled: true, Role: FederationRole.Hub, HubPublicRepositories.Count: > 0 })
        {
            services.AddSingleton(new FederationHubPublicRepositories(federation, configuration, runtimeOptions));
            services.AddSingleton<FederationHubEnrollmentStore>();
            services.AddSingleton<QBrainAi.Support.Mcp.DatabaseMaintenance.FederationHubContractReadiness>();
            services.AddSingleton<FederationHubRecovery>();
            services.AddScoped<Identity.FederationReferenceTokenAdmission>();
            if (!string.IsNullOrWhiteSpace(federation.HubGatewayOrigin))
            {
                services.AddSingleton(new FederationNativeRemoteCatalog(federation, configuration));
                services.AddGrpc();
                services.AddSingleton<FederationHubCandidateValidator>();
                // 2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228.
                if (federation.HubReviewIngressRepositories.Count > 0)
                {
                    var reviewRoot = McpInstanceResolver.ResolveDataPath(configuration, instanceName, "federation-review-retention");
                    services.AddSingleton(provider => new FederationHubReviewReceiptStore(
                        provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<TimeProvider>(), reviewRoot));
                }
            }
        }
        services.AddSingleton(runtimeOptions);
        services.AddSingleton(providerOptions);
        services.AddDbContext<McpDbContext>((provider, options) =>
        {
            var project = provider.GetService<WorkspaceContext>()?.ProjectRoute;
            if (project is null)
                McpDatabaseProviderFactory.Configure(options, providerOptions);
            else
                project.ConfigureDatabase(options);
        }, ServiceLifetime.Scoped, ServiceLifetime.Scoped);
        return runtimeOptions;
    }

    /// <summary>
    /// Resolves the configured provider and connection string to a normalized provider option set.
    /// </summary>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="instanceName">Optional MCP instance name.</param>
    /// <returns>The resolved provider options.</returns>
    public static McpDatabaseProviderOptions ResolveProviderOptions(IConfiguration configuration, string? instanceName)
        => ResolveRuntimeOptions(configuration, instanceName).ProviderOptions;

    /// <summary>
    /// Resolves the configured provider, connection string, and native encryption settings into one runtime contract.
    /// </summary>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="instanceName">Optional MCP instance name.</param>
    /// <returns>The resolved runtime options.</returns>
    /// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Dolt uses its own named connection settings across HTTP and stdio startup.</remarks>
    public static McpDatabaseRuntimeOptions ResolveRuntimeOptions(IConfiguration configuration, string? instanceName)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var requestedProvider = ResolveRequestedProvider(configuration, instanceName);
        var strategy = McpDatabaseProviderFactory.ResolveStrategy(requestedProvider);
        var migrationsAssembly = GetEffectiveDatabaseValue(configuration, instanceName, "MigrationsAssembly")
            ?? McpInstanceResolver.GetEffectiveMcpValue(configuration, instanceName, "DatabaseMigrationsAssembly")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_DATABASE_MIGRATIONS_ASSEMBLY");

        var connectionString = strategy.Kind switch
        {
            McpDatabaseProviderKind.Sqlite => ResolveSqliteConnectionString(configuration, instanceName),
            McpDatabaseProviderKind.PostgreSql => ResolvePostgreSqlConnectionString(configuration, instanceName),
            McpDatabaseProviderKind.SqlServer => ResolveSqlServerConnectionString(configuration, instanceName),
            McpDatabaseProviderKind.Dolt => ResolveDoltConnectionString(configuration, instanceName),
            _ => throw new InvalidOperationException($"Unsupported MCP database provider '{requestedProvider}'."),
        };

        var autoMigrateRaw = GetEffectiveDatabaseValue(configuration, instanceName, "AutoMigrate");
        if (autoMigrateRaw is not null && !bool.TryParse(autoMigrateRaw, out _))
            throw new InvalidOperationException("Mcp:Database:AutoMigrate must be true or false.");
        var autoMigrate = autoMigrateRaw is null || bool.Parse(autoMigrateRaw);
        var role = ResolveDatabaseRole(GetEffectiveDatabaseValue(configuration, instanceName, "Role"));

        return new McpDatabaseRuntimeOptions(
            McpDatabaseProviderFactory.CreateOptions(requestedProvider, connectionString, migrationsAssembly),
            ResolveEncryptionOptions(configuration, instanceName),
            autoMigrate,
            role);
    }

    /// <summary>Resolves the selected database's startup schema ownership.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    private static McpDatabaseRole ResolveDatabaseRole(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            null or "standalone" => McpDatabaseRole.Standalone,
            "control" => McpDatabaseRole.Control,
            "versioned-project" => McpDatabaseRole.VersionedProject,
            _ => throw new InvalidOperationException("Mcp:Database:Role must be standalone, control, or versioned-project."),
        };

    private static bool ShouldUseInMemoryDatabase(IConfiguration configuration, string? instanceName)
    {
        var raw = McpInstanceResolver.GetEffectiveMcpValue(configuration, instanceName, "UseInMemoryDatabaseForTests");
        return !bool.TryParse(raw, out var enabled) || enabled;
    }

    private static string ResolveSqliteConnectionString(IConfiguration configuration, string? instanceName)
    {
        var configuredConnectionString = GetEffectiveDatabaseValue(configuration, instanceName, "Sqlite:ConnectionString");
        if (!string.IsNullOrWhiteSpace(configuredConnectionString))
        {
            return configuredConnectionString;
        }

        var configuredDataSource = GetEffectiveDatabaseValue(configuration, instanceName, "Sqlite:DataSource")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_SQLITE_DATA_SOURCE");
        if (!string.IsNullOrWhiteSpace(configuredDataSource))
        {
            return configuredDataSource.Contains('=', StringComparison.Ordinal)
                ? configuredDataSource
                : $"Data Source={McpInstanceResolver.ResolveDataPath(configuration, instanceName, configuredDataSource)}";
        }

        var dataSource = McpInstanceResolver.ResolveSqliteDataSource(configuration, instanceName);
        return $"Data Source={dataSource}";
    }

    private static string ResolvePostgreSqlConnectionString(IConfiguration configuration, string? instanceName)
    {
        var configured = GetEffectiveDatabaseValue(configuration, instanceName, "PostgreSql:ConnectionString")
            ?? McpInstanceResolver.GetEffectiveMcpValue(configuration, instanceName, "PostgresConnectionString")
            ?? configuration.GetConnectionString("Mcp");
        var connectionConfiguration = new ConfigurationManager();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            connectionConfiguration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Mcp"] = configured
            });
        }

        var resolved = new RailwayConnectionStringBuilder(connectionConfiguration)
            .WithConfigKey("Mcp")
            .WithEnvironmentFallback(
                "DATABASE_URL",
                "POSTGRES_CONNECTION_STRING",
                "MCP_POSTGRES_CONNECTION_STRING")
            .Build();

        if (string.IsNullOrWhiteSpace(resolved))
        {
            throw new InvalidOperationException(
                "Mcp:PostgresConnectionString (or ConnectionStrings:Mcp) is required when Mcp:DatabaseProvider is postgresql.");
        }

        return resolved;
    }

    private static string ResolveSqlServerConnectionString(IConfiguration configuration, string? instanceName)
    {
        var resolved = GetEffectiveDatabaseValue(configuration, instanceName, "SqlServer:ConnectionString")
            ?? McpInstanceResolver.GetEffectiveMcpValue(configuration, instanceName, "SqlServerConnectionString")
            ?? configuration.GetConnectionString("McpSqlServer")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_SQLSERVER_CONNECTION_STRING");

        if (string.IsNullOrWhiteSpace(resolved))
        {
            throw new InvalidOperationException(
                "Mcp:SqlServerConnectionString (or ConnectionStrings:McpSqlServer) is required when Mcp:DatabaseProvider is sqlserver.");
        }

        return resolved;
    }

    /// <summary>Requires an explicit Dolt connection without reusing another provider's settings.</summary>
    private static string ResolveDoltConnectionString(IConfiguration configuration, string? instanceName)
    {
        var resolved = GetEffectiveDatabaseValue(configuration, instanceName, "Dolt:ConnectionString")
            ?? McpInstanceResolver.GetEffectiveMcpValue(configuration, instanceName, "DoltConnectionString")
            ?? configuration.GetConnectionString("McpDolt")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_DOLT_CONNECTION_STRING");

        return !string.IsNullOrWhiteSpace(resolved)
            ? resolved
            : throw new InvalidOperationException(
                "Mcp:Database:Dolt:ConnectionString (or ConnectionStrings:McpDolt) is required when Mcp:DatabaseProvider is dolt.");
    }

    private static string ResolveRequestedProvider(IConfiguration configuration, string? instanceName)
        => GetEffectiveDatabaseValue(configuration, instanceName, "Provider")
            ?? McpInstanceResolver.GetEffectiveMcpValue(configuration, instanceName, "DatabaseProvider")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_DATABASE_PROVIDER")
            ?? "sqlite";

    private static McpDatabaseEncryptionOptions ResolveEncryptionOptions(IConfiguration configuration, string? instanceName)
    {
        var enabledRaw = GetEffectiveDatabaseValue(configuration, instanceName, "Encryption:Enabled")
            ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_DATABASE_ENCRYPTION_ENABLED");
        var enabled = bool.TryParse(enabledRaw, out var parsedEnabled) && parsedEnabled;

        return new McpDatabaseEncryptionOptions(
            enabled,
            GetEffectiveDatabaseValue(configuration, instanceName, "Encryption:Sqlite:Key")
                ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_SQLITE_ENCRYPTION_KEY"),
            GetEffectiveDatabaseValue(configuration, instanceName, "Encryption:Sqlite:SeeToolPath")
                ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_SQLITE_SEE_TOOL_PATH"),
            GetEffectiveDatabaseValue(configuration, instanceName, "Encryption:PostgreSql:KeyProvider")
                ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_POSTGRES_TDE_KEY_PROVIDER"),
            GetEffectiveDatabaseValue(configuration, instanceName, "Encryption:PostgreSql:PrincipalKey")
                ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_POSTGRES_TDE_PRINCIPAL_KEY"),
            GetEffectiveDatabaseValue(configuration, instanceName, "Encryption:SqlServer:CertificateName")
                ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_SQLSERVER_TDE_CERTIFICATE"),
            GetEffectiveDatabaseValue(configuration, instanceName, "Encryption:SqlServer:DatabaseEncryptionKeyName")
                ?? QBrainAi.Common.AgentCli.ProductEnvironment.GetLegacy("MCP_SQLSERVER_TDE_DATABASE_ENCRYPTION_KEY"));
    }

    private static string? GetEffectiveDatabaseValue(IConfiguration configuration, string? instanceName, string nestedKey)
    {
        if (!string.IsNullOrWhiteSpace(instanceName))
        {
            var instanceValue = configuration[$"Mcp:Instances:{instanceName}:Database:{nestedKey}"];
            if (!string.IsNullOrWhiteSpace(instanceValue))
            {
                return instanceValue;
            }
        }

        return configuration[$"Mcp:Database:{nestedKey}"];
    }
}
