using System.Collections.Immutable;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Dispositions of frozen source data and writers during a project seed.</summary>
/// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FED-BACKFILL-001;
/// TEST-MCP-FED-BACKFILL-001. Require an explicit disposition for every inventoried source.</remarks>
internal enum FederationMigrationDisposition
{
    /// <summary>Copy approved typed project rows into the isolated Dolt target.</summary>
    Project,

    /// <summary>Prepare historical data for the unversioned audit ledger.</summary>
    Audit,

    /// <summary>Preserve the data in the separately managed operational storage.</summary>
    Operational,

    /// <summary>Rebuild the data after the verified project is opened.</summary>
    Derived,

    /// <summary>Account for the data with a documented exclusion.</summary>
    Excluded,
}

/// <summary>Independent aggregate of one physical source table in a quiesced snapshot.</summary>
/// <param name="Name">Exact provider-qualified table name.</param>
/// <param name="Rows">All source rows in the table.</param>
/// <param name="ProjectRows">Discovered project rows eligible for this migration.</param>
/// <param name="TypedHash">Canonical SHA-256 digest of the admitted rows.</param>
/// <param name="Projection">Exact reviewed layout, even when there are no admitted rows.</param>
/// <param name="PhysicalColumns">Verified complete physical column roster.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationMigrationSourceTable(
    string Name, long Rows, long ProjectRows, string TypedHash, FederationMigrationProjection? Projection = null,
    ImmutableArray<string> PhysicalColumns = default);

/// <summary>Approved mapping from a source table or writer to its explicit destination.</summary>
/// <param name="Disposition">Classified treatment of the source.</param>
/// <param name="Reason">Reason for the classification or exclusion.</param>
/// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FED-BACKFILL-001;
/// TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record FederationMigrationPolicy(FederationMigrationDisposition Disposition, string Reason);

/// <summary>Qualified original and reviewed canonical TODO identity scoped to this seed's project.</summary>
/// <param name="OriginNodeId">Original node identifier.</param>
/// <param name="EntityKind">Identity family used by the control alias store.</param>
/// <param name="LegacyId">Original spelling with no textual transformations.</param>
/// <param name="CanonicalId">Approved identity for relational references.</param>
/// <param name="ReviewId">Durable disposition record approving this mapping.</param>
/// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009;
/// TEST-MCP-230. Preserve historical text outside the alias mapping.</remarks>
internal sealed record FederationMigrationAlias(
    string OriginNodeId, string EntityKind, string LegacyId, string CanonicalId, string ReviewId);

/// <summary>Portable source facts used to find a same-work duplicate candidate.</summary>
/// <param name="OriginNodeId">Original node identifier.</param>
/// <param name="Id">Exact original TODO identity.</param>
/// <param name="Title">Authored TODO title.</param>
/// <param name="Description">Authored TODO description.</param>
/// <param name="Dependencies">Canonical dependency identifiers after approved alias resolution.</param>
/// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
internal sealed record FederationMigrationTodo(
    string OriginNodeId, string Id, string Title, string? Description, ImmutableArray<string> Dependencies)
{
    /// <summary>Retains the human labels recorded on this frozen row for read-only identity diagnostics.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    internal ImmutableArray<string> RequestedHumanIds { get; init; } = [];
}

/// <summary>Same-work candidate requiring a review while both source identities remain intact.</summary>
/// <param name="FirstOriginNodeId">Origin of the first candidate.</param>
/// <param name="FirstId">Exact first original TODO identifier.</param>
/// <param name="SecondOriginNodeId">Origin of the second candidate.</param>
/// <param name="SecondId">Exact second original TODO identifier.</param>
/// <param name="EvidenceHash">Hash binding normalized title, description, and dependencies.</param>
/// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
internal sealed record FederationMigrationDuplicate(
    string FirstOriginNodeId, string FirstId, string SecondOriginNodeId, string SecondId, string EvidenceHash);

/// <summary>One legacy identifier shared by separately retained source rows.</summary>
/// <param name="LegacyId">Exact spelling of the shared identifier.</param>
/// <param name="Origins">Distinct source origins in ordinal order.</param>
/// <param name="ReviewedCanonicalIds">Approved distinct keys in matching origin order. Empty while review is required.</param>
/// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
internal sealed record FederationMigrationCollision(
    string LegacyId, ImmutableArray<string> Origins, ImmutableArray<string> ReviewedCanonicalIds);

/// <summary>Frozen project source and the immutable mapping inputs for a seed plan.</summary>
/// <param name="MigrationId">Scoped operation identity supplied by the caller.</param>
/// <param name="ProjectId">Target project identity.</param>
/// <param name="SourceWorkspaceId">Exact legacy workspace key selected in the frozen source.</param>
/// <param name="Provider">Resolved legacy provider.</param>
/// <param name="SourceSchema">Observed source schema identity.</param>
/// <param name="TargetSchema">Verified compatible target schema identity.</param>
/// <param name="SourceFingerprint">Exact source snapshot fingerprint.</param>
/// <param name="TransformationRevision">Revision binding approved row and field conversion rules.</param>
/// <param name="Tables">Source table inventory discovered independently of policy.</param>
/// <param name="Writers">Source writer inventory discovered independently of policy.</param>
/// <param name="TablePolicies">Explicit approved table dispositions.</param>
/// <param name="WriterPolicies">Explicit approved writer dispositions.</param>
/// <param name="Aliases">Reviewed permanent alias decisions.</param>
/// <param name="Todos">Portable TODO facts from this project's source inventories.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected, FR-MCP-182
/// ac-LegacyCollisionPreservesReferences and ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
internal sealed record FederationMigrationPlanInput(
    Guid MigrationId,
    Guid ProjectId,
    string SourceWorkspaceId,
    McpDatabaseProviderKind Provider,
    string SourceSchema,
    string TargetSchema,
    string SourceFingerprint,
    string TransformationRevision,
    ImmutableArray<FederationMigrationSourceTable> Tables,
    ImmutableArray<string> Writers,
    ImmutableDictionary<string, FederationMigrationPolicy> TablePolicies,
    ImmutableDictionary<string, FederationMigrationPolicy> WriterPolicies,
    ImmutableArray<FederationMigrationAlias> Aliases,
    ImmutableArray<FederationMigrationTodo> Todos)
{
    /// <summary>Registered node owning this frozen source when the plan is built from the deployed model.</summary>
    internal string? SourceOriginNodeId { get; init; }

    /// <summary>Migration IDs from the installed legacy model, in ordinal order.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal ImmutableArray<string> ExpectedSourceMigrations { get; init; }

    /// <summary>Server-side portability and sanitizer rule bound to the transformation revision.</summary>
    /// <remarks>2026-12-08: FR-MCP-MEMORY-008 and FR-MCP-187 ac-ThreeSourceProviderRoundTrip;
    /// TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
    internal Func<string, string, bool>? IsPortableMemoryValue { get; init; }

    /// <summary>Existing server sanitizer applied to explicitly approved portable text.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-3; TEST-MCP-235.</remarks>
    internal Func<string?, string?>? SanitizePortableText { get; init; }

    /// <summary>Structured session payload sanitizer, including encoded context and original entry fields.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    internal Func<string, string>? SanitizePortableJson { get; init; }

    /// <summary>Explicit legacy sessions authorized for sanitized project promotion.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    internal ImmutableArray<FederationPromotedSessionSelection> PromotedSessions { get; init; } = [];

    /// <summary>Digests calculated from the complete selected graph in the frozen transaction.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    internal ImmutableArray<FederationPromotedSessionReceipt> PromotedSessionReceipts { get; init; } = [];

    /// <summary>Physical hash of the retained provider backup used to establish this snapshot.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal string? SourceBackupFingerprint { get; init; }

    /// <summary>Verified retained peer snapshots contributing independently observed TODO facts.</summary>
    internal ImmutableArray<FederationMigrationPeerSnapshot> PeerSnapshots { get; init; } = [];
}

/// <summary>Retained digest and disposition for a source inventory entry.</summary>
/// <param name="Table">Actual source and admitted counts and digest.</param>
/// <param name="Policy">Explicit disposition applied to the source.</param>
/// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FED-BACKFILL-001;
/// TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record FederationMigrationTablePlan(FederationMigrationSourceTable Table, FederationMigrationPolicy Policy);

/// <summary>Immutable migration plan suitable for durable storage and resume verification.</summary>
/// <param name="MigrationId">Stable invocation identity.</param>
/// <param name="ProjectId">The single authorized project.</param>
/// <param name="SourceWorkspaceId">Exact legacy workspace key selected in the frozen source.</param>
/// <param name="Provider">Original provider type.</param>
/// <param name="SourceSchema">Observed source schema.</param>
/// <param name="TargetSchema">Compatible target schema.</param>
/// <param name="SourceFingerprint">Original immutable source identity.</param>
/// <param name="TransformationRevision">Reviewed transformation revision.</param>
/// <param name="ManifestHash">Hash binding the exact migration plan and data accounting.</param>
/// <param name="Tables">Complete table accounting, in ordinal order.</param>
/// <param name="Writers">Explicit source writer dispositions.</param>
/// <param name="Aliases">Ordered approved aliases suitable for persistence in control storage.</param>
/// <param name="Duplicates">Same-work candidates requiring explicit disposition.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; FR-MCP-182 ac-LegacyCollisionPreservesReferences
/// and ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
internal sealed record FederationMigrationManifest(
    Guid MigrationId,
    Guid ProjectId,
    string SourceWorkspaceId,
    McpDatabaseProviderKind Provider,
    string SourceSchema,
    string TargetSchema,
    string SourceFingerprint,
    string TransformationRevision,
    string ManifestHash,
    ImmutableArray<FederationMigrationTablePlan> Tables,
    ImmutableSortedDictionary<string, FederationMigrationPolicy> Writers,
    ImmutableArray<FederationMigrationAlias> Aliases,
    ImmutableArray<FederationMigrationDuplicate> Duplicates)
{
    /// <summary>Registered origin of the preserved database used to create the seed.</summary>
    public string? SourceOriginNodeId { get; init; }

    /// <summary>Physical hash of the approved backup independently verified during administration.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    public string? SourceBackupFingerprint { get; init; }

    /// <summary>Exact peer snapshots inspected for legacy duplicate candidates.</summary>
    public ImmutableArray<FederationMigrationPeerSnapshot> PeerSnapshots { get; init; } = [];

    /// <summary>Cross-origin TODO identifier collisions and their reviewed dispositions.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    public ImmutableArray<FederationMigrationCollision> LegacyCollisions { get; init; } = [];

    /// <summary>Seed is the only mode supported by this manifest.</summary>
    public string Mode => "seed";

    /// <summary>Complete sanitized graph accounting without disclosing payload in the dry run.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    public ImmutableArray<FederationPromotedSessionReceipt> PromotedSessions { get; init; } = [];
}


/// <summary>Identity and fingerprints of an independently inspected peer source.</summary>
/// <param name="OriginNodeId">The registered origin for legacy IDs resolved on the peer.</param>
/// <param name="Provider">Peer native source provider.</param>
/// <param name="ContentFingerprint">Exact observed peer snapshot identity.</param>
/// <param name="BackupFingerprint">Physical identity of the verified retained peer backup.</param>
/// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
internal sealed record FederationMigrationPeerSnapshot(
    string OriginNodeId, McpDatabaseProviderKind Provider, string ContentFingerprint, string BackupFingerprint);

/// <summary>Internal row evidence gathered while inspecting the frozen source and producing the public manifest.</summary>
/// <param name="Manifest">Immutable, credential-free record of the inspection.</param>
/// <param name="SourceTodos">Scoped TODO facts available only for in-process duplicate detection.</param>
/// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
internal sealed record FederationSeedSourceInspection(
    FederationMigrationManifest Manifest, ImmutableArray<FederationMigrationTodo> SourceTodos)
{
    /// <summary>Sanitized payloads staged only inside the frozen source transaction.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    internal ImmutableArray<FederationPromotedSession> SessionSnapshots { get; init; } = [];
}

/// <summary>Looks up approved foreign-key remapping by the exact same identity tuple as permanent aliases.</summary>
/// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.
/// Only call for identity columns and relational links. Historical and prose fields remain unchanged.</remarks>
internal sealed class FederationMigrationIdentityMap
{
    private readonly ImmutableDictionary<(string Origin, string Family, string Legacy), string> _reviewed;

    /// <summary>Indexes the reviewed alias rows already bound to the immutable manifest.</summary>
    /// <param name="manifest">Approved migration manifest for one project.</param>
    internal FederationMigrationIdentityMap(FederationMigrationManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        _reviewed = manifest.Aliases.ToImmutableDictionary(
            alias => (alias.OriginNodeId, alias.EntityKind, alias.LegacyId), alias => alias.CanonicalId);
    }

    /// <summary>Returns the reviewed canonical key or retains the original key if no alias was needed.</summary>
    /// <param name="origin">Stable identity of the source node.</param>
    /// <param name="family">Entity family of the referenced key.</param>
    /// <param name="legacy">Exact legacy key carried in the source value.</param>
    /// <returns>The actual key to write to the corresponding target identity or relationship column.</returns>
    internal string Resolve(string origin, string family, string legacy) =>
        _reviewed.TryGetValue((origin, family, legacy), out var canonical) ? canonical : legacy;
}
