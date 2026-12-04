using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>
/// Applies provider-owned migrations while preserving compatibility with databases that
/// were previously tracked by the legacy shared migration history.
/// </summary>
public static class McpDatabaseMigrationCoordinator
{
    /// <summary>
    /// Applies the configured provider-owned migration chain to the supplied database context.
    /// </summary>
    /// <param name="dbContext">Database context to migrate.</param>
    /// <param name="providerOptions">Resolved provider options for the current runtime.</param>
    /// <param name="cancellationToken">Cancellation token for async database work.</param>
    /// <returns>A task that completes when migration processing finishes.</returns>
    public static async Task ApplyMigrationsAsync(
        McpDbContext dbContext,
        McpDatabaseProviderOptions providerOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(providerOptions);

        // TR-MCP-PATHNORM-001: legacy keys must be rejected before migrations issue canonical queries.
        await ValidateWorkspaceKeysBeforeMigrationAsync(dbContext, cancellationToken).ConfigureAwait(false);
        if (providerOptions.ProviderKind == McpDatabaseProviderKind.Dolt)
        {
            var pending = await DoltMigrationSchema.ReadPendingAsync(dbContext, cancellationToken).ConfigureAwait(false);
            if (pending.Length > 0)
                await dbContext.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        await AdoptLegacyHistoryAsync(dbContext, cancellationToken).ConfigureAwait(false);
        await dbContext.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Applies migrations or verifies an operator-migrated database before runtime use.</summary>
    public static async Task EnsureReadyAsync(
        McpDbContext dbContext,
        McpDatabaseRuntimeOptions runtimeOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(runtimeOptions);
        // 2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.
        if (!runtimeOptions.StartupOwnsSchema)
            return;

        if (runtimeOptions.AutoMigrate)
        {
            await ApplyMigrationsAsync(dbContext, runtimeOptions.ProviderOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ValidateWorkspaceKeysBeforeMigrationAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var pending = runtimeOptions.ProviderOptions.ProviderKind == McpDatabaseProviderKind.Dolt
            ? await DoltMigrationSchema.ReadPendingAsync(dbContext, cancellationToken).ConfigureAwait(false)
            : (await dbContext.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToArray();
        if (pending.Length > 0)
            throw new InvalidOperationException(
                "Database migrations must be applied by the schema administrator before runtime startup. Pending: "
                + string.Join(", ", pending));
    }

    private static async Task ValidateWorkspaceKeysBeforeMigrationAsync(McpDbContext dbContext, CancellationToken cancellationToken)
    {
        // Provider existence probes are raw infrastructure reads. A missing server catalog must
        // remain eligible for normal first-start creation by MigrateAsync.
        var creator = dbContext.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>();
        if (await creator.ExistsAsync(cancellationToken).ConfigureAwait(false))
            await WorkspacePathRekeyGuard.ValidateStartupAsync(dbContext.Database.GetDbConnection(), cancellationToken).ConfigureAwait(false);
    }

    private static async Task AdoptLegacyHistoryAsync(McpDbContext dbContext, CancellationToken cancellationToken)
    {
        var definedMigrations = dbContext.GetService<IMigrationsAssembly>().Migrations.Keys.ToArray();
        if (definedMigrations.Length == 0)
        {
            return;
        }

        var baselineMigrationId = definedMigrations[0];
        var appliedMigrations = (await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToArray();
        if (appliedMigrations.Length == 0
            || appliedMigrations.Contains(baselineMigrationId, StringComparer.OrdinalIgnoreCase)
            || !appliedMigrations.Any(applied => !definedMigrations.Contains(applied, StringComparer.OrdinalIgnoreCase)))
        {
            return;
        }

        var historyRepository = dbContext.GetService<IHistoryRepository>();
        var insertScript = historyRepository.GetInsertScript(
            new HistoryRow(baselineMigrationId, GetProductVersion()));

        await dbContext.Database.ExecuteSqlRawAsync(insertScript, cancellationToken).ConfigureAwait(false);
    }

    private static string GetProductVersion()
        => typeof(DbContext).Assembly.GetName().Version?.ToString() ?? "9.0.0";
}
