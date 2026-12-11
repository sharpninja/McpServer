using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>
/// TR-MCP-HEALTH-003 / FR-MCP-TRIAGESTORE-002: runs host-startup storage work without
/// killing the process when the backend is unreachable. Liveness (<c>/health</c>) must
/// still come up after an SSL pre-login handshake timeout or similar connection-class
/// failure.
/// </summary>
public static class StartupStorageBootstrap
{
    /// <summary>Prepares an owned startup database before running its host-specific initialization.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013,
    /// TEST-MCP-234. HTTP and stdio share this storage ownership boundary.</remarks>
    /// <param name="services">The host's configured service provider.</param>
    /// <param name="initializeOwnedDatabase">Additional work for a ready standalone or control store.</param>
    /// <param name="logger">The host startup logger.</param>
    /// <param name="cancellationToken">Cancellation token for startup database work.</param>
    /// <returns>Whether the host should continue initialization of the owned database.</returns>
    public static async Task<bool> TryInitializeDatabaseAsync(
        IServiceProvider services,
        Func<IServiceProvider, McpDbContext, CancellationToken, Task> initializeOwnedDatabase,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(initializeOwnedDatabase);
        var runtime = services.GetRequiredService<McpDatabaseRuntimeOptions>();
        if (!runtime.StartupOwnsSchema)
            return false;

        await using var scope = services.CreateAsyncScope();
        return await TryInitializeAsync(async token =>
        {
            var context = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await McpDatabaseMigrationCoordinator.EnsureReadyAsync(context, runtime, token).ConfigureAwait(false);
            // 2026-12-11: FR-MCP-176/179/186, TR-MCP-FEDERATION-003/006/013, TEST-MCP-224/227/234.
            if (services.GetService<FederationHubPublicRepositories>() is { } hub)
            {
                await FederationHubControlDbContext.EnsureReadyAsync(runtime, token).ConfigureAwait(false);
                var enrollment = services.GetRequiredService<FederationHubEnrollmentStore>();
                await hub.ProvisionMembershipsAsync(enrollment, token).ConfigureAwait(false);
            }

            await initializeOwnedDatabase(scope.ServiceProvider, context, token).ConfigureAwait(false);
        }, logger, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Invokes <paramref name="initialize"/>. Returns <see langword="true"/> on success.
    /// Classified backend-unavailable failures are logged and return <see langword="false"/>.
    /// Other exceptions propagate.
    /// </summary>
    /// <param name="initialize">Startup storage work (migrate, probe, backfill).</param>
    /// <param name="logger">Logger for swallowed backend-unavailable failures.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when initialize completed.</returns>
    public static async Task<bool> TryInitializeAsync(
        Func<CancellationToken, Task> initialize,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(logger);

        try
        {
            await initialize(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (StorageBackendUnavailability.IsBackendUnavailable(ex))
        {
            logger.LogError(
                ex,
                "Startup storage initialization skipped because the backend is unreachable. Process remains up for /health.");
            return false;
        }
    }
}
