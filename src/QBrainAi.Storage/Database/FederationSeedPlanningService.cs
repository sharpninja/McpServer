using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using QBrainAi.Support.Mcp.Services;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Shared application entry for planning one registered frozen database against a Dolt project.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-ThreeSourceProviderRoundTrip,
/// FR-MCP-182 ac-LegacyCollisionPreservesReferences and ac-DifferentIdsSameTodoDetected;
/// TR-MCP-FEDERATION-009/014 and TEST-MCP-230/235.</remarks>
internal static class FederationSeedPlanningService
{
    /// <summary>Builds the native source and project model bindings, then inspects the frozen source.</summary>
    /// <param name="sourceOptions">Provider and credentials resolved from the trusted source registration.</param>
    /// <param name="projectRoute">Authorized project route used to resolve the target model without opening it.</param>
    /// <param name="input">Scoped operation, retained source fingerprint and approved transformation evidence.</param>
    /// <param name="legacyHistory">Exact pre-adoption migration IDs approved for this registered source.</param>
    /// <param name="cancellationToken">Cancels the read-only plan.</param>
    /// <returns>The immutable plan bound to the actual installed legacy and target model definitions.</returns>
    /// <exception cref="InvalidOperationException">The source, target, project or legacy schema selection is incompatible.</exception>
    internal static async Task<FederationMigrationManifest> PlanAsync(
        McpDatabaseProviderOptions sourceOptions, FederationProjectRoute projectRoute, FederationMigrationPlanInput input,
        ImmutableArray<string> legacyHistory, CancellationToken cancellationToken) =>
        (await InspectAsync(sourceOptions, projectRoute, input, legacyHistory, cancellationToken).ConfigureAwait(false)).Manifest;

    /// <summary>Inspects the frozen source and returns its locally scoped TODO evidence for peer review.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    internal static async Task<FederationSeedSourceInspection> InspectAsync(
        McpDatabaseProviderOptions sourceOptions, FederationProjectRoute projectRoute, FederationMigrationPlanInput input,
        ImmutableArray<string> legacyHistory, CancellationToken cancellationToken) =>
        await InspectWithinSnapshotAsync(sourceOptions, projectRoute, input, legacyHistory,
            static (_, _, _, inspection, _) => Task.FromResult(inspection), cancellationToken).ConfigureAwait(false);

    /// <summary>Runs one seed operation on the same source transaction that produced the approved manifest.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-ResumeAfterBatchCommit;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static Task<TResult> WithVerifiedProjectAsync<TResult>(
        McpDatabaseProviderOptions sourceOptions, FederationProjectRoute route, FederationMigrationPlanInput input,
        ImmutableArray<string> legacyHistory, string approvedManifestHash,
        Func<FederationMigrationManifest, FederationSeedProjectReader, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken) =>
        InspectWithinSnapshotAsync(sourceOptions, route, input, legacyHistory,
            async (source, sourceModel, targetModel, inspection, token) =>
            {
                if (!string.Equals(inspection.Manifest.ManifestHash, approvedManifestHash, StringComparison.Ordinal))
                    throw new InvalidOperationException("migration_verification_failed");

                FederationSeedMigrationPlanner.RequireReviewedCollisions(inspection.Manifest);
                var reader = await FederationSeedProjectReader.CreateAsync(source, inspection.Manifest,
                    sourceModel, targetModel, input.IsPortableMemoryValue, input.SanitizePortableText,
                    inspection.SessionSnapshots, token).ConfigureAwait(false);
                return await execute(inspection.Manifest, reader, token).ConfigureAwait(false);
            }, cancellationToken);

    /// <summary>Shares physical source, model and exact history verification across planning and seed execution.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-ThreeSourceProviderRoundTrip;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task<TResult> InspectWithinSnapshotAsync<TResult>(
        McpDatabaseProviderOptions sourceOptions, FederationProjectRoute projectRoute, FederationMigrationPlanInput input,
        ImmutableArray<string> legacyHistory,
        Func<FederationFrozenMigrationSource, IRelationalModel, IRelationalModel, FederationSeedSourceInspection,
            CancellationToken, Task<TResult>> consume, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceOptions);
        ArgumentNullException.ThrowIfNull(projectRoute);
        ArgumentNullException.ThrowIfNull(input);
        if (input.ProjectId != projectRoute.ProjectId ||
            !string.Equals(input.TargetSchema, projectRoute.SchemaVersion, StringComparison.Ordinal))
            throw new InvalidOperationException("The frozen source registration belongs to a different project or target schema.");

        if (sourceOptions.ProviderKind != input.Provider ||
            input.Provider is not (McpDatabaseProviderKind.Sqlite or McpDatabaseProviderKind.PostgreSql or McpDatabaseProviderKind.SqlServer))
            throw new InvalidOperationException("unsupported_provider");

        ArgumentException.ThrowIfNullOrWhiteSpace(input.SourceOriginNodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.SourceWorkspaceId);
        if (legacyHistory.IsDefault)
            throw new ArgumentException("The retained pre-adoption history must be supplied explicitly.", nameof(legacyHistory));

        var sourceBuilder = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(sourceBuilder, sourceOptions);
        await using var sourceModelContext = new McpDbContext(sourceBuilder.Options);
        var owned = sourceModelContext.GetService<IMigrationsAssembly>().Migrations.Keys
            .Order(StringComparer.Ordinal).ToImmutableArray();
        if (owned.IsEmpty || legacyHistory.Any(id => string.IsNullOrWhiteSpace(id) || owned.Contains(id, StringComparer.Ordinal)))
            throw new InvalidOperationException("The legacy provider migration chain is incompatible with its retained history.");

        var workspace = new WorkspaceContext();
        workspace.BindProject(projectRoute);
        var targetBuilder = new DbContextOptionsBuilder<McpDbContext>();
        projectRoute.ConfigureDatabase(targetBuilder);
        await using var targetModelContext = new McpDbContext(targetBuilder.Options, workspace);
        var sourceModel = sourceModelContext.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var targetModel = targetModelContext.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var catalog = FederationSeedModelCatalog.Create(sourceModel, targetModel, sourceOptions.ProviderKind);
        var projections = catalog.Where(pair => pair.Value.Projection is not null)
            .ToImmutableDictionary(pair => pair.Key, pair => pair.Value.Projection!, StringComparer.Ordinal);

        await using var source = await FederationFrozenMigrationSource.OpenAsync(sourceOptions, cancellationToken)
            .ConfigureAwait(false);
        // 2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.
        var snapshots = await FederationPromotedSessionReader.ReadAsync(source, sourceModel, input, cancellationToken)
            .ConfigureAwait(false);
        var inspection = await FederationSeedMigrationPlanner.InspectSourceAsync(
            source, input with
            {
                SourceSchema = owned[^1],
                ExpectedSourceMigrations = [.. owned.Concat(legacyHistory).Order(StringComparer.Ordinal)],
                PromotedSessionReceipts = [.. snapshots.Select(snapshot => new FederationPromotedSessionReceipt(
                    snapshot.OriginNodeId, snapshot.SourceType, snapshot.SessionId, snapshot.Rows, snapshot.PayloadHash))],
            }, catalog, projections, cancellationToken).ConfigureAwait(false);
        var result = await consume(source, sourceModel, targetModel, inspection with { SessionSnapshots = snapshots },
            cancellationToken).ConfigureAwait(false);
        if (source.Provider == McpDatabaseProviderKind.Sqlite)
            await source.VerifySqliteFingerprintAsync(input.SourceFingerprint, cancellationToken).ConfigureAwait(false);

        return result;
    }
}
