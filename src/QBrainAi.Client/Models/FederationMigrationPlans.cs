using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QBrainAi.Client.Models;

/// <summary>Read-only plan produced from the registered frozen source.</summary>
/// <remarks>2026-12-16: FR-MCP-182 ac-DifferentIdsSameTodoDetected and ac-LegacyCollisionPreservesReferences,
/// FR-MCP-187 ac-ChangedSnapshotRejected, TR-MCP-FEDERATION-009/014 and TEST-MCP-230/235.</remarks>
/// <param name="MigrationId">Stable ID of the planned migration.</param>
/// <param name="ProjectId">Exact authorized project.</param>
/// <param name="Mode">Seed source classification.</param>
/// <param name="SourceFingerprint">Hash of the quiesced source content.</param>
/// <param name="ManifestHash">Fingerprint required to execute this exact plan.</param>
/// <param name="Aliases">Previously approved origin-qualified aliases.</param>
/// <param name="Duplicates">Read-only evidence of same-work candidates across origins.</param>
/// <param name="LegacyCollisions">Colliding spellings and any already-reviewed canonical IDs.</param>
public sealed record FederationMigrationSeedPlan(Guid MigrationId, Guid ProjectId, string Mode, string SourceFingerprint,
    string ManifestHash, IReadOnlyList<FederationMigrationAliasEvidence> Aliases,
    IReadOnlyList<FederationMigrationDuplicateEvidence> Duplicates, IReadOnlyList<FederationMigrationCollisionEvidence> LegacyCollisions)
{
    /// <summary>Retains complete provider, table, and audit accounting from the server without narrowing numeric values.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? SourceAccounting { get; set; }
}

/// <summary>Identifies one reviewed alias by its original origin, kind and spelling.</summary>
/// <param name="OriginNodeId">Original node.</param>
/// <param name="EntityKind">Entity family.</param>
/// <param name="LegacyId">Exact original ID.</param>
/// <param name="CanonicalId">Approved canonical ID.</param>
/// <param name="ReviewId">Decision that authorized this alias.</param>
public sealed record FederationMigrationAliasEvidence(string OriginNodeId, string EntityKind, string LegacyId,
    string CanonicalId, string ReviewId);

/// <summary>Identifies two origin-qualified source rows and the evidence for their similarity.</summary>
/// <param name="FirstOriginNodeId">First source node.</param>
/// <param name="FirstId">First original ID.</param>
/// <param name="SecondOriginNodeId">Second source node.</param>
/// <param name="SecondId">Second original ID.</param>
/// <param name="EvidenceHash">Digest of the matching normalized fields.</param>
public sealed record FederationMigrationDuplicateEvidence(string FirstOriginNodeId, string FirstId, string SecondOriginNodeId,
    string SecondId, string EvidenceHash);

/// <summary>Identifies a legacy spelling retained independently by multiple origins.</summary>
/// <param name="LegacyId">Shared original spelling.</param>
/// <param name="Origins">Original nodes in server-reported order.</param>
/// <param name="ReviewedCanonicalIds">Canonical IDs in matching order after approval.</param>
public sealed record FederationMigrationCollisionEvidence(string LegacyId, IReadOnlyList<string> Origins,
    IReadOnlyList<string> ReviewedCanonicalIds);

/// <summary>Read-only reconciliation of a frozen legacy source with the verified published seed.</summary>
/// <param name="Source">Frozen source classification and potential identity conflicts.</param>
/// <param name="Baseline">Published main and exact common seed.</param>
/// <param name="Rows">Per-row comparison against the seed.</param>
/// <param name="ManifestHash">Fingerprint of all source, seed and review inputs.</param>
/// <param name="Mode">Join planning mode returned by the remote service.</param>
/// <param name="ReviewRequired">Whether some divergent rows still await approval.</param>
public sealed record FederationMigrationJoinPlan(FederationMigrationSeedPlan Source, FederationMigrationBaseline Baseline,
    IReadOnlyList<FederationMigrationJoinRow> Rows, string ManifestHash, string Mode, bool ReviewRequired);

/// <summary>Identifies the immutable seed and main observed from the authorized hub.</summary>
/// <param name="ProjectId">Exact project.</param>
/// <param name="Branch">Published main branch.</param>
/// <param name="HubEpoch">Epoch associated with the observation.</param>
/// <param name="SeedHead">Common seed anchor.</param>
/// <param name="PublishedHead">Observed tip of main.</param>
public sealed record FederationMigrationBaseline(Guid ProjectId, string Branch, Guid HubEpoch,
    string SeedHead, string PublishedHead);

/// <summary>Accounts for one mapped source row and the applicable reviewed decision.</summary>
/// <param name="Table">Mapped table.</param>
/// <param name="KeyHash">Exact key digest.</param>
/// <param name="SourceHash">Frozen row digest.</param>
/// <param name="SeedHash">Compared seed row digest, when a row exists.</param>
/// <param name="ReviewId">Applied review, when one exists.</param>
/// <param name="Choice">Applied review choice.</param>
/// <param name="SelectedHash">Resolved digest named by the review.</param>
public sealed record FederationMigrationJoinRow(string Table, string KeyHash, string SourceHash, string? SeedHash,
    Guid? ReviewId, string? Choice, string? SelectedHash);

/// <summary>References an existing review choice for the exact mapped, frozen and seed versions.</summary>
/// <param name="Table">Mapped table.</param>
/// <param name="KeyHash">Exact key digest.</param>
/// <param name="SourceHash">Reviewed frozen row digest.</param>
/// <param name="SeedHash">Reviewed seed row digest.</param>
/// <param name="ReviewId">Identifier of the authorized choice.</param>
/// <param name="Choice">Keep, take or manual as defined by the server.</param>
/// <param name="ManualValues">Explicit typed overrides for a manual decision.</param>
public sealed record FederationMigrationJoinDecision(
    [property: JsonPropertyName("table")] string Table,
    [property: JsonPropertyName("keyHash")] string KeyHash,
    [property: JsonPropertyName("sourceHash")] string SourceHash,
    [property: JsonPropertyName("seedHash")] string SeedHash,
    [property: JsonPropertyName("reviewId")] Guid ReviewId,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("manualValues")] IReadOnlyDictionary<string, JsonElement>? ManualValues = null);

/// <summary>Transports an operator's dry-run request without accepting a source path or connection details.</summary>
/// <param name="MigrationId">Stable plan identifier.</param>
/// <param name="ProjectId">Exact project identifier.</param>
/// <param name="Source">Name of the configured frozen source.</param>
/// <param name="Mode">Seed or join dry run.</param>
/// <param name="JoinReview">Explicit row dispositions when planning a join.</param>
public sealed record FederationMigrationPlanningBody(
    [property: JsonPropertyName("migrationId")] Guid MigrationId,
    [property: JsonPropertyName("projectId")] Guid ProjectId,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("joinReview")] IReadOnlyList<FederationMigrationJoinDecision>? JoinReview = null);

/// <summary>Returns exact frozen migration identity evidence through the operator's read-only workflow.</summary>
/// <param name="ContractVersion">Identity-review contract version.</param>
/// <param name="ProjectId">Exact authorized project.</param>
/// <param name="MigrationId">Exact migration attempt.</param>
/// <param name="ManifestHash">Current verified frozen plan digest.</param>
/// <param name="Candidates">Ordered duplicate evidence.</param>
/// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
public sealed record FederationMigrationIdentityReview(int ContractVersion, Guid ProjectId, Guid MigrationId, string ManifestHash,
    IReadOnlyList<FederationMigrationIdentityCandidate> Candidates);

/// <summary>Pairs both source identities with evidence for review.</summary>
/// <param name="First">First origin-qualified source identity.</param>
/// <param name="Second">Second origin-qualified source identity.</param>
/// <param name="EvidenceHash">Digest of the independently normalized similarity evidence.</param>
/// <param name="SimilarityScore">Percentage match on the compared normalized features.</param>
/// <param name="SimilarityBasis">The features that produced the matching digest.</param>
public sealed record FederationMigrationIdentityCandidate(FederationMigrationIdentitySide First,
    FederationMigrationIdentitySide Second, string EvidenceHash, int SimilarityScore, string SimilarityBasis);

/// <summary>Exposes observed identity fields without creating an alias or attempting a reservation.</summary>
/// <param name="OriginNodeId">Registered origin that supplied the row.</param>
/// <param name="LegacyId">Exact frozen source identifier.</param>
/// <param name="CanonicalId">Reviewed canonical alias, if one exists.</param>
/// <param name="ProvisionalId">Tagged generated identifier for a recorded offline request.</param>
/// <param name="RequestedHumanId">Requested reserved label, when recorded.</param>
/// <param name="ReservationOutcome">Reservation state seen by the local node.</param>
/// <param name="ReservationDiagnostic">Stable reason when the outcome is unavailable.</param>
public sealed record FederationMigrationIdentitySide(string OriginNodeId, string LegacyId, string? CanonicalId,
    string? ProvisionalId, string? RequestedHumanId, string ReservationOutcome, string? ReservationDiagnostic);