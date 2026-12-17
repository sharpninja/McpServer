using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace QBrainAi.Client.Models;

/// <summary>Identifies a supported operation on an approved migration plan.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187
/// ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235.</remarks>
public enum FederationMigrationOperation
{
    /// <summary>Starts or replays the exact approved attempt.</summary>
    Run,
    /// <summary>Continues an existing approved attempt.</summary>
    Resume,
    /// <summary>Verifies the exact isolated migration and records seed verification evidence.</summary>
    Verify,
    /// <summary>Closes the isolated seed attempt.</summary>
    Abort,
}

/// <summary>Addresses an approved frozen source and manifest through the operator migration routes.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-ChangedSnapshotRejected and ac-MigrationJoinDivergentRowRequiresReview;
/// TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
/// <param name="ProjectId">Exact enrolled project.</param>
/// <param name="MigrationId">Stable attempt identifier.</param>
/// <param name="Source">Server-registered source name.</param>
/// <param name="ManifestHash">Reviewed manifest digest.</param>
/// <param name="SourceFingerprint">Exact frozen source digest.</param>
/// <param name="Mode">Seed or join, as specified in the review.</param>
/// <param name="JoinReview">Exact frozen row decisions required for a reviewed join.</param>
public sealed record FederationMigrationExecutionRequest(
    [property: JsonPropertyName("projectId")] Guid ProjectId,
    [property: JsonPropertyName("migrationId")] Guid MigrationId,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("manifestHash")] string ManifestHash,
    [property: JsonPropertyName("sourceFingerprint")] string SourceFingerprint,
    [property: JsonPropertyName("mode")] string Mode = "seed",
    [property: JsonPropertyName("joinReview")] IReadOnlyList<FederationMigrationJoinDecision>? JoinReview = null);

/// <summary>Durable evidence from an isolated seed operation or reviewed join.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-JoinCutoverRequiresReviewedMain;
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. The seed and join properties match their wire receipts.</remarks>
/// <param name="ProjectId">Exact enrolled project.</param>
/// <param name="MigrationId">Stable attempt identifier.</param>
/// <param name="ManifestHash">Digest of the applied or verified manifest.</param>
public sealed record FederationMigrationExecutionReceipt(Guid ProjectId, Guid MigrationId, string ManifestHash)
{
    /// <summary>Seed attempt state.</summary>
    public string? State { get; init; }
    /// <summary>New seed batches applied by this operation.</summary>
    public long? AppliedBatches { get; init; }
    /// <summary>Existing verified seed batches recognized by this operation.</summary>
    public long? RecognizedBatches { get; init; }
    /// <summary>Number of rows accounted for by the seed operation.</summary>
    public long? Rows { get; init; }
    /// <summary>Recorded Dolt head of the isolated seed target.</summary>
    public string? TargetHead { get; init; }
    /// <summary>Seed target verification digest.</summary>
    public string? VerificationHash { get; init; }
    /// <summary>Seed table counts and typed hashes.</summary>
    public IReadOnlyList<FederationMigrationTableEvidence>? Tables { get; init; }
    /// <summary>Historical audit verification and preparation counts for a seed.</summary>
    public FederationMigrationHistoricalAudit? HistoricalAudit { get; init; }
    /// <summary>Frozen source fingerprint echoed by the join.</summary>
    public string? SourceFingerprint { get; init; }
    /// <summary>Isolated migration branch created for the join.</summary>
    public string? Branch { get; init; }
    /// <summary>Common already-published seed ancestor for the join.</summary>
    public string? SeedHead { get; init; }
    /// <summary>Independently verified imported join head.</summary>
    public string? ImportedHead { get; init; }
    /// <summary>Current reviewed integrated main, when verified.</summary>
    public string? ReviewedMain { get; init; }
    /// <summary>Verified audit accounting when the join is ready for cutover.</summary>
    public FederationMigrationCutoverReadiness? CutoverReadiness { get; init; }
}

/// <summary>Exact count and typed hash for one verified project table.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed record FederationMigrationTableEvidence(string Table, long Rows, string TypedHash);

/// <summary>Local historical audit preparation and receipt evidence.</summary>
/// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011 and TEST-MCP-232.</remarks>
public sealed record FederationMigrationHistoricalAudit(long TodoRows, long GenericRows, long Prepared,
    long AlreadyPrepared, string ReceiptHash);

/// <summary>Remote audit evidence for a reviewed join's cutover readiness.</summary>
/// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified and FR-MCP-187 ac-JoinCutoverRequiresReviewedMain;
/// TR-MCP-FEDERATION-011/014 and TEST-MCP-232/235.</remarks>
public sealed record FederationMigrationCutoverReadiness(Guid HubEpoch, long TodoRows, long GenericRows, string ReceiptHash);

/// <summary>Requests recovery artifacts in a new directory on the authorized project's server.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
/// <param name="ProjectId">Exact registered project.</param>
/// <param name="OutputDirectory">New destination on the owning server.</param>
public sealed record FederationRecoveryExportRequest(
    [property: JsonPropertyName("projectId")] Guid ProjectId,
    [property: JsonPropertyName("outputDirectory")] string OutputDirectory);

/// <summary>Verified recovery artifacts belonging to one project and capture boundary.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed record FederationRecoveryExportReceipt(Guid ProjectId, string Mode, string Boundary, string SchemaVersion,
    string RetainedSourceSha256, IReadOnlyList<FederationRecoveryBranchEvidence> Branches,
    FederationRecoveryArchiveEvidence? Archive, FederationRecoveryOperationalEvidence? Operational);

/// <summary>Verifies a captured branch, its working root and portable SQLite data.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites; TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed record FederationRecoveryBranchEvidence(string Branch, string Head, string WorkingRoot, string SqlitePath,
    string SqliteSha256, IReadOnlyList<FederationMigrationTableEvidence> Tables);

/// <summary>Verifies independently restored native Dolt refs and archive bytes.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed record FederationRecoveryArchiveEvidence(string Path, string Sha256, IReadOnlyList<FederationRestoredBranchEvidence> Branches);

/// <summary>Measures a restored branch including ancestry and uncommitted working data.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed record FederationRestoredBranchEvidence(string Branch, string Head, string CommittedRoot, string StagedRoot,
    string WorkingRoot, IReadOnlyList<string> Parents);

/// <summary>Verifies the operational stores captured under the same boundary as the project export.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed record FederationRecoveryOperationalEvidence(string Boundary, string ControlAndAuditPath,
    string ControlAndAuditSha256, string IdentityPath, string IdentitySha256, long AuditRows, long OutboxRows);