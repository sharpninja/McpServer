using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Receipts for the independently verified migration branch, before any merge or routing change.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationJoinExecutionReceipt(Guid ProjectId, Guid MigrationId, string SourceFingerprint,
    string ManifestHash, string Branch, string SeedHead, string ImportedHead, string? ReviewedMain = null);

internal static partial class FederationMigrationAdministration
{
    /// <summary>Stages the exact approved legacy import through the authenticated hub and registered isolated catalog.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<FederationJoinExecutionReceipt> ExecuteJoinAsync(string operation,
        FederationMigrationExecutionRequest request, FederationProjectRoute project, IConfiguration configuration,
        FederationAuditLedger? ledger, FederationJoinIntegration? integration, string actor, CancellationToken cancellationToken)
    {
        var options = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>();
        if (operation is not ("run" or "resume" or "verify") || options is not { Enabled: true } ||
            string.IsNullOrWhiteSpace(options.HubGatewayOrigin))
            throw new InvalidOperationException("unsupported_capability");

        var plan = new FederationMigrationPlanRequest(request.MigrationId, request.ProjectId, request.Source, request.Mode)
            { JoinReview = request.JoinReview };
        ValidateIdentity(plan, project);
        if (!IsSha256(request.ManifestHash) || !IsSha256(request.SourceFingerprint) || project.CreatorTag is not { } tag)
            throw new InvalidOperationException("invalid_migration_scope");
        if (ledger is null)
            throw new InvalidOperationException("migration_audit_store_unavailable");
        if (operation != "verify" && integration is null)
            throw new InvalidOperationException("migration_control_store_unavailable");

        var main = project.ForBranch("main");
        var registration = await LoadFrozenSourceAsync(plan, main, configuration, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(request.SourceFingerprint, registration.Input.SourceFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("migration_source_changed");

        var initial = await InspectAsync(registration, main, cancellationToken).ConfigureAwait(false);
        using var control = new FederationNodeControlClient(options, configuration);
        var baseline = await control.ReadJoinBaseAsync(main, cancellationToken).ConfigureAwait(false);
        var isolated = ReadIsolatedJoinTarget(project, configuration)
            ?? throw new InvalidOperationException("migration_target_unavailable");
        var branch = $"migration/{tag}/{request.MigrationId:D}";
        var root = Directory.CreateTempSubdirectory("qbrain-migration-import-");
        try
        {
            await using var clone = await control.OpenIncomingAsync(main, root.CreateSubdirectory("published"), cancellationToken)
                .ConfigureAwait(false);
            await using var published = new MySqlConnection(clone.BranchConnectionString);
            await published.OpenAsync(cancellationToken).ConfigureAwait(false);
            var import = await FederationSeedPlanningService.WithVerifiedProjectAsync(registration.Provider, main, registration.Input,
                registration.LegacyHistory, initial.Manifest.ManifestHash, async (manifest, reader, token) =>
                {
                    await FederationJoinInventory.VerifySeedAsync(published, baseline.PublishedHead, baseline.SeedHead, token)
                        .ConfigureAwait(false);
                    var prepared = await FederationJoinInventory.PrepareAsync(published, baseline.SeedHead, reader,
                        request.JoinReview, true, token).ConfigureAwait(false);
                    var approved = FederationMigrationJoinPlan.Create(manifest, baseline, prepared.Inventory);
                    if (!string.Equals(approved.ManifestHash, request.ManifestHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("migration_review_changed");

                    await ledger.VerifyPreparationStoreAsync(registration.Provider, registration.BackupPath,
                        registration.BackupFingerprint, token).ConfigureAwait(false);
                    await VerifyBackupAsync(registration.BackupPath, registration.BackupFingerprint, token).ConfigureAwait(false);
                    await using var destination = isolated.CreateUntrackedContext();
                    await destination.Database.OpenConnectionAsync(token).ConfigureAwait(false);
                    var native = (MySqlConnection)destination.Database.GetDbConnection();
                    var identity = FederationSeedAttemptIdentity.FromManifest(manifest) with { ManifestHash = approved.ManifestHash };
                    string head;
                    if (operation == "verify")
                    {
                        await FederationDetachedRefTransfer.ScalarAsync(native, "CALL DOLT_CHECKOUT(@branch)", token,
                            ("@branch", branch)).ConfigureAwait(false);
                        head = await FederationJoinExecutor.VerifyAsync(native, branch, baseline.SeedHead, identity, reader,
                            prepared, token).ConfigureAwait(false);
                        await FederationJoinReviewAudit.VerifyAsync(ledger, main, approved, token).ConfigureAwait(false);
                    }
                    else
                    {
                        await PrepareJoinBranchAsync(native, published, root, isolated.ProjectId, branch, baseline, token)
                            .ConfigureAwait(false);
                        head = await FederationJoinExecutor.ExecuteAsync(native, branch, baseline.SeedHead, identity, reader, prepared,
                            audit => FederationJoinReviewAudit.AppendAsync(ledger, main, approved, actor, audit), token).ConfigureAwait(false);
                    }
                    await VerifyBackupAsync(registration.BackupPath, registration.BackupFingerprint, token).ConfigureAwait(false);
                    var reviewedMain = operation == "verify"
                        ? await FederationJoinReviewedMain.ReadAsync(isolated, baseline, head, token).ConfigureAwait(false)
                        : null;
                    return new FederationJoinExecutionReceipt(identity.ProjectId, identity.MigrationId, identity.SourceFingerprint,
                        identity.ManifestHash, branch, baseline.SeedHead, head, reviewedMain);
                }, cancellationToken).ConfigureAwait(false);
            if (operation == "verify")
                return import;

            var delivered = await integration!.CompleteAsync(isolated, import, baseline, actor,
                new FederationNodePublicationTransport(isolated, control), cancellationToken).ConfigureAwait(false);
            var publishedMain = await control.ReadJoinBaseAsync(main, cancellationToken).ConfigureAwait(false);
            var reviewed = await FederationJoinReviewedMain.ReadAsync(isolated, publishedMain, import.ImportedHead,
                cancellationToken).ConfigureAwait(false);
            if (reviewed != delivered.Head)
                throw new InvalidOperationException("migration_verification_failed");

            return import with { ReviewedMain = reviewed };
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Resolves the separately registered migration target through the same checks for execution and background recovery.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static FederationProjectRoute? ReadIsolatedJoinTarget(FederationProjectRoute project, IConfiguration configuration)
    {
        var name = configuration[$"{FederationOptions.SectionName}:Migration:Targets:{project.ProjectId:D}:ConnectionName"];
        var settings = string.IsNullOrWhiteSpace(name) ? null : configuration.GetConnectionString(name);
        return string.IsNullOrWhiteSpace(settings) ? null :
            project.ForIsolatedSeed(new MySqlConnectionStringBuilder(settings) { Pooling = false }.ConnectionString);
    }

    /// <summary>Imports the authenticated main into an empty target or verifies preserved ancestry before switching to J1 staging.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task PrepareJoinBranchAsync(MySqlConnection destination, MySqlConnection published,
        DirectoryInfo operation, Guid project, string branch, FederationJoinBase baseline, CancellationToken cancellationToken)
    {
        var lockName = "qbrain-join-bootstrap:" + project.ToString("N");
        var held = await FederationDetachedRefTransfer.ScalarAsync(destination, "SELECT GET_LOCK(@name, 0)", cancellationToken,
            ("@name", lockName)).ConfigureAwait(false);
        if (Convert.ToInt64(held, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException("migration_attempt_conflict");

        try
        {
            var state = await FederationHistorySql.ReadStateAsync(destination, cancellationToken).ConfigureAwait(false);
            if (state.Dirty)
                throw new InvalidOperationException("migration_verification_failed");

            var catalog = await FederationSeedExecutor.ReadCatalogAsync(destination, cancellationToken).ConfigureAwait(false);
            if (catalog.Count == 0)
            {
                var branches = await FederationDetachedRefTransfer.ScalarAsync(destination, "SELECT COUNT(*) FROM dolt_branches",
                    cancellationToken).ConfigureAwait(false);
                var roots = await FederationDetachedRefTransfer.ScalarAsync(destination, "SELECT COUNT(*) FROM dolt_log",
                    cancellationToken).ConfigureAwait(false);
                if (Convert.ToInt64(branches, CultureInfo.InvariantCulture) != 1 ||
                    Convert.ToInt64(roots, CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("migration_verification_failed");

                await using var transfer = new FederationDetachedRefTransfer(destination, operation.CreateSubdirectory("transfer"));
                await transfer.PushAsync(published, "main", cancellationToken).ConfigureAwait(false);
                await transfer.FetchAsync("main", baseline.PublishedHead, cancellationToken).ConfigureAwait(false);
                await FederationDetachedRefTransfer.ScalarAsync(destination, "CALL DOLT_RESET('--hard', @head)",
                    cancellationToken, ("@head", baseline.PublishedHead)).ConfigureAwait(false);
                state = await FederationHistorySql.ReadStateAsync(destination, cancellationToken).ConfigureAwait(false);
                if (state.Dirty || state.Head != baseline.PublishedHead)
                    throw new InvalidOperationException("migration_verification_failed");
            }

            var ancestor = await FederationDetachedRefTransfer.ScalarAsync(destination, "SELECT DOLT_MERGE_BASE(@seed, @head)",
                cancellationToken, ("@seed", baseline.SeedHead), ("@head", state.Head)).ConfigureAwait(false);
            if (!Equals(ancestor, baseline.SeedHead))
                throw new InvalidOperationException("migration_verification_failed");

            var existing = await FederationDetachedRefTransfer.ScalarAsync(destination, "SELECT hash FROM dolt_branches WHERE name = @branch",
                cancellationToken, ("@branch", branch)).ConfigureAwait(false);
            if (existing is null)
                await FederationDetachedRefTransfer.ScalarAsync(destination, "CALL DOLT_BRANCH(@branch, @seed)",
                    cancellationToken, ("@branch", branch), ("@seed", baseline.SeedHead)).ConfigureAwait(false);

            await FederationDetachedRefTransfer.ScalarAsync(destination, "CALL DOLT_CHECKOUT(@branch)",
                cancellationToken, ("@branch", branch)).ConfigureAwait(false);
        }
        finally
        {
            if (destination.State == System.Data.ConnectionState.Open)
                await FederationDetachedRefTransfer.ScalarAsync(destination, "SELECT RELEASE_LOCK(@name)", CancellationToken.None,
                    ("@name", lockName)).ConfigureAwait(false);
        }
    }
}
