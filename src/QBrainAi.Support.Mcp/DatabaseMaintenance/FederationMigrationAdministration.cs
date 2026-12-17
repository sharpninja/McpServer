using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using MySqlConnector;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Requests a read-only seed plan for a server-registered frozen source.</summary>
/// <param name="MigrationId">Stable identifier for this plan and its later attempt.</param>
/// <param name="ProjectId">Exact enrolled project identifier.</param>
/// <param name="Source">Server configuration reference to the frozen source registration.</param>
/// <param name="Mode">Seed mode. Join is unavailable in Phase 3.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-SeedPhaseRejectsJoin;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
public sealed record FederationMigrationPlanRequest(Guid MigrationId, Guid ProjectId, string Source, string Mode = "seed")
{
    /// <summary>Explicit row decisions bound to the immutable versions returned by the join dry run.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FederationJoinDecision>? JoinReview { get; init; }
}

/// <summary>Addresses one approved seed attempt using the fingerprints returned by its dry run.</summary>
/// <param name="MigrationId">Stable attempt identifier.</param>
/// <param name="ProjectId">Exact enrolled project identifier.</param>
/// <param name="Source">Configured frozen source reference.</param>
/// <param name="ManifestHash">Hash of the reviewed manifest.</param>
/// <param name="SourceFingerprint">Content fingerprint of the source bound into that manifest.</param>
/// <param name="Mode">Seed or authenticated join mode.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-SeedPhaseRejectsJoin;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
public sealed record FederationMigrationExecutionRequest(
    Guid MigrationId, Guid ProjectId, string Source, string ManifestHash, string SourceFingerprint, string Mode = "seed")
{
    /// <summary>Exact approved join decisions bound to the source and C0 row versions.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FederationJoinDecision>? JoinReview { get; init; }
}

/// <summary>Resolves approved migration inputs from local server configuration for CLI and REST administration.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-SeedPhaseRejectsJoin,
/// FR-MCP-182 ac-LegacyCollisionPreservesReferences and ac-DifferentIdsSameTodoDetected;
/// TR-MCP-FEDERATION-009/014 and TEST-MCP-230/235.</remarks>
internal static partial class FederationMigrationAdministration
{
    /// <summary>Dispatches an authorized request to the read-only planner for its exact migration mode.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187 ac-ChangedSnapshotRejected,
    /// TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235. REST and MCP share mode selection.</remarks>
    /// <param name="request">The exact registered source and requested migration mode.</param>
    /// <param name="project">The previously authorized enrolled project.</param>
    /// <param name="configuration">Server registrations and provider settings.</param>
    /// <param name="cancellationToken">Cancels the read-only planning operation.</param>
    /// <returns>The seed manifest or the join manifest and inventory for the requested mode.</returns>
    internal static async Task<object> PlanForModeAsync(FederationMigrationPlanRequest request, FederationProjectRoute project,
        IConfiguration configuration, CancellationToken cancellationToken) => request.Mode switch
        {
            "seed" => await PlanAsync(request, project, configuration, cancellationToken).ConfigureAwait(false),
            "join" => await PlanJoinAsync(request, project, configuration, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidOperationException("unsupported_capability"),
        };

    /// <summary>Checks the transport request against the registered project and retained source backup.</summary>
    /// <param name="request">Invocation IDs and the configured source reference.</param>
    /// <param name="target">Authorized host-local project, resolved by the caller.</param>
    /// <param name="configuration">Trusted server configuration holding the source and reference names.</param>
    /// <param name="cancellationToken">Cancels the read-only operation.</param>
    /// <returns>Immutable planning evidence with no source connection settings.</returns>
    /// <exception cref="InvalidOperationException">Registration, approval, backup or source inspection failed.</exception>
    internal static async Task<FederationMigrationManifest> PlanAsync(
        FederationMigrationPlanRequest request, FederationProjectRoute target, IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        ValidateScope(request, target);
        var registration = await LoadFrozenSourceAsync(request, target, configuration, cancellationToken).ConfigureAwait(false);
        var result = await InspectAsync(registration, target, cancellationToken).ConfigureAwait(false);
        return result.Manifest;
    }

    /// <summary>Inventories a registered frozen source against an authorized clone without changing project routing.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235. The hub supplies the exact already-published seed anchor automatically.</remarks>
    internal static async Task<FederationMigrationJoinPlan> PlanJoinAsync(FederationMigrationPlanRequest request,
        FederationProjectRoute project, IConfiguration configuration, CancellationToken cancellationToken)
    {
        ValidateIdentity(request, project);
        if (request.Mode != "join")
            throw new InvalidOperationException("unsupported_capability");

        var options = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>();
        if (options is not { Enabled: true } || string.IsNullOrWhiteSpace(options.HubGatewayOrigin))
            throw new InvalidOperationException("unsupported_capability");

        var main = project.ForBranch("main");
        var registration = await LoadFrozenSourceAsync(request, main, configuration, cancellationToken).ConfigureAwait(false);
        var source = await InspectAsync(registration, main, cancellationToken).ConfigureAwait(false);
        using var control = new FederationNodeControlClient(options, configuration);
        var baseline = await control.ReadJoinBaseAsync(main, cancellationToken).ConfigureAwait(false);
        var root = Directory.CreateTempSubdirectory("qbrain-migration-join-");
        try
        {
            await using var clone = await control.OpenIncomingAsync(main, root, cancellationToken).ConfigureAwait(false);
            await using var connection = new MySqlConnection(clone.BranchConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var inventory = await FederationSeedPlanningService.WithVerifiedProjectAsync(registration.Provider, main,
                registration.Input, registration.LegacyHistory, source.Manifest.ManifestHash,
                (_, reader, token) => FederationJoinInventory.ReadAsync(connection, baseline.PublishedHead,
                    baseline.SeedHead, reader, token, request.JoinReview), cancellationToken).ConfigureAwait(false);
            await VerifyBackupAsync(registration.BackupPath, registration.BackupFingerprint, cancellationToken).ConfigureAwait(false);
            return FederationMigrationJoinPlan.Create(source.Manifest, baseline, inventory);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Executes a scoped seed operation against the separately registered isolated Dolt target.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, ac-ResumeAfterBatchCommit,
    /// ac-FailedVerifyCannotCutover and ac-SeedPhaseRejectsJoin; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// 2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.
    /// A federated seed queues exact verified audit records for the existing authenticated retrying dispatcher.</remarks>
    internal static async Task<FederationSeedExecutionReceipt> ExecuteAsync(
        string operation, FederationMigrationExecutionRequest request, FederationProjectRoute project, IConfiguration configuration,
        FederationAuditLedger? ledger, CancellationToken cancellationToken, FederationSeedOperator? verifiedOperator = null)
    {
        var plan = new FederationMigrationPlanRequest(request.MigrationId, request.ProjectId, request.Source, request.Mode);
        ValidateScope(plan, project);
        if (operation is not ("run" or "resume" or "verify" or "status" or "abort"))
            throw new InvalidOperationException("unsupported_capability");
        if (!IsSha256(request.ManifestHash) || !IsSha256(request.SourceFingerprint))
            throw new InvalidOperationException("invalid_migration_scope");

        var target = configuration.GetSection($"{FederationOptions.SectionName}:Migration:Targets:{project.ProjectId:D}");
        var connection = configuration.GetConnectionString(Require(target, "ConnectionName"));
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("migration_target_unavailable");

        var isolated = project.ForIsolatedSeed(connection);
        var identity = new FederationSeedAttemptIdentity(request.ProjectId, request.MigrationId, isolated.SchemaVersion,
            request.ManifestHash.ToUpperInvariant(), request.SourceFingerprint.ToUpperInvariant());
        if (operation == "status")
            return await FederationSeedExecutor.StatusAsync(isolated, identity, cancellationToken).ConfigureAwait(false);
        if (operation == "abort")
            return await FederationSeedExecutor.AbortAsync(isolated, identity, cancellationToken).ConfigureAwait(false);

        var registration = await LoadFrozenSourceAsync(plan, project, configuration, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(registration.Input.SourceFingerprint, identity.SourceFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("migration_source_changed");

        var federationEnabled = configuration.GetValue<bool>($"{FederationOptions.SectionName}:Enabled");
        var result = await FederationSeedPlanningService.WithVerifiedProjectAsync(
            registration.Provider, isolated, registration.Input, registration.LegacyHistory, identity.ManifestHash,
            (manifest, reader, token) => operation == "verify"
                ? FederationSeedExecutor.VerifyAsync(isolated, manifest, reader, token, prepareHistoricalAudit: async auditToken =>
                {
                    if (ledger is null)
                        throw new InvalidOperationException("migration_audit_store_unavailable");
                    await ledger.VerifyPreparationStoreAsync(registration.Provider, registration.BackupPath,
                        registration.BackupFingerprint, auditToken).ConfigureAwait(false);
                    var origin = manifest.SourceOriginNodeId ?? throw new InvalidOperationException("invalid_migration_scope");
                    var audit = await reader.PrepareHistoricalAuditAsync(ledger, auditToken).ConfigureAwait(false);
                    if (federationEnabled && audit.RecordKeys.Length > 0)
                    {
                        if (!string.Equals(origin, project.NodeId, StringComparison.Ordinal))
                            throw new InvalidOperationException("unauthorized_project");

                        await VerifyBackupAsync(registration.BackupPath, registration.BackupFingerprint, auditToken)
                            .ConfigureAwait(false);
                        await ledger.QueueHistoricalDeliveryAsync(project.ProjectId, origin, identity.MigrationId,
                            audit.RecordKeys, auditToken).ConfigureAwait(false);
                    }

                    return audit;
                }, recordOperatorVerification: verifiedOperator is null ? null :
                    (head, digest, auditToken) => FederationSeedVerificationAudit.RecordAsync(
                        ledger ?? throw new InvalidOperationException("migration_audit_store_unavailable"),
                        project, identity, verifiedOperator, head, digest, federationEnabled, auditToken))
                : FederationSeedExecutor.CopyAsync(isolated, manifest, reader, operation == "resume", token),
            cancellationToken).ConfigureAwait(false);
        await VerifyBackupAsync(registration.BackupPath, registration.BackupFingerprint, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Verifies authorization scope and resolves the retained local source and archive verifier for recovery.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235. Both administrative entry points execute this path.</remarks>
    internal static async Task<FederationRecoveryManifest> ExportAsync(FederationRecoveryExportRequest request,
        FederationProjectRoute project, bool todosOnly, IConfiguration configuration, IServiceScopeFactory scopes,
        FederationBranchEditLeaseStore leases, CancellationToken cancellationToken)
    {
        if (request.ProjectId != project.ProjectId || string.IsNullOrWhiteSpace(request.OutputDirectory) ||
            !Path.IsPathFullyQualified(request.OutputDirectory))
            throw new InvalidOperationException("invalid_migration_scope");

        if (!todosOnly && project.SchemaVersion != FederationProjectRoute.SeedRecoverySchema)
            throw new InvalidOperationException("incompatible_schema");

        var migration = configuration.GetSection($"{FederationOptions.SectionName}:Migration");
        var localSourceKey = WorkspaceIdentity.GetStorageKey(project.LocalPath);
        var candidates = migration.GetSection("Sources").GetChildren().Where(source =>
            Guid.TryParse(source["ProjectId"], out var projectId) && projectId == project.ProjectId &&
            source["WorkspaceId"] == localSourceKey && source["OriginNodeId"] == project.NodeId &&
            string.Equals(source["Provider"], "sqlite", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length != 1)
            throw new InvalidOperationException("invalid_migration_scope");

        var source = candidates[0];
        var originalPath = Require(source, "BackupPath");
        var expectedHash = Require(source, "BackupFingerprint");
        if (!Path.IsPathFullyQualified(originalPath) || !IsSha256(expectedHash))
            throw new InvalidOperationException("invalid_migration_scope");

        var observedHash = await VerifyBackupAsync(originalPath, expectedHash, cancellationToken).ConfigureAwait(false);
        var fullOutputPath = Path.GetFullPath(request.OutputDirectory);
        if (File.Exists(fullOutputPath) || Directory.Exists(fullOutputPath))
            throw new InvalidOperationException("export_destination_exists");

        string? verifier = null;
        if (!todosOnly)
        {
            var recovery = migration.GetSection("Recovery");
            var connectionName = recovery["ArchiveRestoreConnectionName"];
            verifier = string.IsNullOrWhiteSpace(connectionName) ? null : configuration.GetConnectionString(connectionName);
            if (string.IsNullOrWhiteSpace(verifier))
                throw new InvalidOperationException("migration_archive_verifier_unavailable");
        }

        return await FederationRecoveryExport.ExportAsync(project, fullOutputPath, originalPath, observedHash,
            todosOnly, configuration, scopes, leases, verifier, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads the designated frozen source and separately validates all registered peer snapshots.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static async Task<SeedRegistration> LoadFrozenSourceAsync(
        FederationMigrationPlanRequest request, FederationProjectRoute target, IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var source = ResolveSource(configuration, request.Source, request.ProjectId);
        var aliases = source.GetSection("Aliases").GetChildren()
            .Select(item => new FederationMigrationAlias(Require(item, "OriginNodeId"),
                Require(item, "EntityKind"), Require(item, "LegacyId"), Require(item, "CanonicalId"),
                Require(item, "ReviewId"))).ToImmutableArray();
        var origins = new HashSet<string>(StringComparer.Ordinal) { Require(source, "OriginNodeId") };
        var peers = ImmutableArray.CreateBuilder<FederationMigrationPeerSnapshot>();
        var peerFacts = ImmutableArray.CreateBuilder<FederationMigrationTodo>();
        foreach (var reference in source.GetSection("PeerSources").Get<string[]>() ?? [])
        {
            var peer = ResolveSource(configuration, reference, request.ProjectId);
            var origin = Require(peer, "OriginNodeId");
            if (!origins.Add(origin))
                throw new InvalidOperationException("invalid_migration_scope");

            var registeredPeer = await LoadRegistrationAsync(
                request, target, configuration, peer, aliases, [], [], cancellationToken).ConfigureAwait(false);
            var inspected = await InspectAsync(registeredPeer, target, cancellationToken).ConfigureAwait(false);
            peerFacts.AddRange(inspected.SourceTodos);
            peers.Add(new(origin, inspected.Manifest.Provider, inspected.Manifest.SourceFingerprint,
                inspected.Manifest.SourceBackupFingerprint!));
        }

        return await LoadRegistrationAsync(request, target, configuration, source, aliases,
            peerFacts.ToImmutable(), peers.ToImmutable(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads one trusted registration with its retained backup and approved writer policy.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static async Task<SeedRegistration> LoadRegistrationAsync(
        FederationMigrationPlanRequest request, FederationProjectRoute target, IConfiguration configuration,
        IConfigurationSection source, ImmutableArray<FederationMigrationAlias> aliases,
        ImmutableArray<FederationMigrationTodo> peerFacts, ImmutableArray<FederationMigrationPeerSnapshot> peers,
        CancellationToken cancellationToken)
    {
        var connection = configuration.GetConnectionString(Require(source, "ConnectionName"));
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("migration_source_connection_unavailable");

        var provider = McpDatabaseProviderFactory.CreateOptions(Require(source, "Provider"), connection);
        var backupHash = Require(source, "BackupFingerprint");
        var backupPath = Require(source, "BackupPath");
        var writers = source.GetSection("WriterInventory").Get<string[]>() ?? [];
        var policies = source.GetSection("WriterPolicies").GetChildren()
            .ToImmutableDictionary(item => Require(item, "Writer"), ReadWriterPolicy, StringComparer.Ordinal);
        if (writers.Length == 0 || policies.IsEmpty)
            throw new InvalidOperationException("migration_writer_inventory_unavailable");

        var archived = source.GetSection("LegacyMigrationIds").Get<string[]>() ?? [];

        var sanitize = configuration.GetSection(SessionLogSanitizationOptions.SectionName).Get<SessionLogSanitizationOptions>()
            ?? new SessionLogSanitizationOptions();
        sanitize.Enabled = true;
        var sanitizer = new SessionLogSanitizer(new OptionsWrapper<SessionLogSanitizationOptions>(sanitize));
        var machineLocalIds = (source.GetSection("MachineLocalMemoryIds").Get<string[]>() ?? [])
            .ToHashSet(StringComparer.Ordinal);

        var observedBackup = await VerifyBackupAsync(backupPath, backupHash, cancellationToken).ConfigureAwait(false);
        var input = new FederationMigrationPlanInput(request.MigrationId, request.ProjectId,
            Require(source, "WorkspaceId"), provider.ProviderKind, "", target.SchemaVersion,
            provider.ProviderKind == McpDatabaseProviderKind.Sqlite ? observedBackup : Require(source, "ContentFingerprint"),
            Require(source, "TransformationRevision"), [], [.. writers],
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty, policies, aliases, peerFacts)
        {
            SourceOriginNodeId = Require(source, "OriginNodeId"),
            SourceBackupFingerprint = observedBackup,
            PeerSnapshots = peers,
            // 2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-3; TEST-MCP-235.
            SanitizePortableText = sanitizer.SanitizeString,
            SanitizePortableJson = sanitizer.SanitizeStoredJson,
            // 2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.
            PromotedSessions = [.. source.GetSection("PromotedSessions").GetChildren().Select(item =>
                new FederationPromotedSessionSelection(Require(item, "SourceType"), Require(item, "SessionId")))],
            IsPortableMemoryValue = (field, value) => !(field == nameof(MemoryEntity.Id) && machineLocalIds.Contains(value)) &&
                string.Equals(sanitizer.SanitizeString(value), value, StringComparison.Ordinal),
        };
        return new(provider, input, [.. archived], backupPath, observedBackup);
    }

    /// <summary>Inspects one registered source without opening a target or changing source data.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static async Task<FederationSeedSourceInspection> InspectAsync(
        SeedRegistration registration, FederationProjectRoute project, CancellationToken cancellationToken)
    {
        var result = await FederationSeedPlanningService.InspectAsync(
            registration.Provider, project, registration.Input, registration.LegacyHistory, cancellationToken).ConfigureAwait(false);
        await VerifyBackupAsync(registration.BackupPath, registration.BackupFingerprint, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Checks identity and the Phase 3 mode before any provider connection is selected.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SeedPhaseRejectsJoin; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static void ValidateScope(FederationMigrationPlanRequest request, FederationProjectRoute project)
    {
        ValidateIdentity(request, project);
        if (!string.Equals(request.Mode, "seed", StringComparison.Ordinal))
            throw new InvalidOperationException("unsupported_capability");
    }

    /// <summary>Requires an exact authorized project and nonempty migration identifier in either migration mode.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static void ValidateIdentity(FederationMigrationPlanRequest request, FederationProjectRoute project)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(project);
        if (request.MigrationId == Guid.Empty || request.ProjectId != project.ProjectId)
            throw new InvalidOperationException("invalid_migration_scope");
    }

    /// <summary>Checks exact SHA-256 formatting before addressing a durable attempt.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static bool IsSha256(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    /// <summary>Local configuration and verified backup identity for one source, never returned to a caller.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private sealed record SeedRegistration(McpDatabaseProviderOptions Provider, FederationMigrationPlanInput Input,
        ImmutableArray<string> LegacyHistory, string BackupPath, string BackupFingerprint);

    private static IConfigurationSection ResolveSource(IConfiguration configuration, string reference, Guid projectId)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.Any(character =>
            !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.')))
            throw new InvalidOperationException("invalid_migration_scope");

        var source = configuration.GetSection($"{FederationOptions.SectionName}:Migration:Sources:{reference}");
        if (!Guid.TryParse(source["ProjectId"], out var registeredProject) || registeredProject != projectId)
            throw new InvalidOperationException("invalid_migration_scope");

        return source;
    }

    /// <summary>Returns a stable failure token without rendering provider messages or connection values.</summary>
    /// <param name="exception">Failure from registration validation or the provider.</param>
    /// <returns>The transport's safe diagnostic token.</returns>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static string GetFailureCode(Exception exception)
    {
        // 2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.
        if (exception is DoltIncompatibleSchemaException)
            return DoltIncompatibleSchemaException.ErrorCode;

        if (exception is HttpRequestException)
            return "remote_unavailable";

        if (exception is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
            return "migration_source_unavailable";

        return exception.Message switch
        {
            "migration_source_changed" or "unsupported_provider" or "unsupported_capability" or "invalid_migration_scope"
                or "migration_source_connection_unavailable" or "migration_writer_inventory_unavailable"
                or "invalid_migration_writer_policy" or "migration_target_unavailable" or "migration_attempt_closed"
                or "migration_attempt_conflict" or "migration_verification_failed" or "target_not_empty"
                or "incompatible_schema" or "ambiguous_legacy_id" or "migration_audit_store_unavailable"
                or "migration_audit_store_overlaps_source" or "audit_id_conflict" or "export_destination_exists"
                or "migration_archive_verifier_unavailable" or "migration_control_store_unavailable"
                or "migration_identity_store_unavailable" or "remote_unavailable" or "tls_peer_untrusted"
                or "hub_epoch_changed" or "unauthorized_project" or "migration_review_changed"
                or "invalid_migration_review" or "needs_review" or "head_changed" => exception.Message,
            _ => "migration_source_invalid",
        };
    }

    private static FederationMigrationPolicy ReadWriterPolicy(IConfigurationSection section)
    {
        if (!Enum.TryParse<FederationMigrationDisposition>(section["Disposition"], ignoreCase: false, out var disposition) ||
            !Enum.IsDefined(disposition))
            throw new InvalidOperationException("invalid_migration_writer_policy");

        return new(disposition, Require(section, "Reason"));
    }

    private static string Require(IConfiguration configuration, string key) =>
        configuration[key] is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Missing migration registration setting '{key}'.");

    private static async Task<string> VerifyBackupAsync(string path, string expected, CancellationToken cancellationToken)
    {
        var observed = await ReadFileHashAsync(path, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(expected, observed, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("migration_source_changed");

        return observed;
    }

    /// <summary>Reads the exact file bytes used by the retained-source and recovery artifact receipts.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-SourceRetainedAfterCutover and ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    internal static async Task<string> ReadFileHashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }
}
