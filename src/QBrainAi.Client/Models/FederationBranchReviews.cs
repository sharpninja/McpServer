using System.Text.Json;
using System.Text.Json.Serialization;

namespace QBrainAi.Client.Models;

/// <summary>Versioned conflict reviews scoped to an authorized project and branch.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-SameCellConflictNeedsReview and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-228/231.</remarks>
public sealed record FederationProjectReviewList(int ContractVersion, Guid ProjectId, string Branch,
    IReadOnlyList<FederationProjectReview> Items);

/// <summary>Retains the exact alternatives, conflict diagnostics and disposition of a scoped review.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-SameCellConflictNeedsReview/ac-DeleteUpdateNeedsReview and TEST-MCP-228.</remarks>
public sealed record FederationProjectReview(Guid ReviewId, Guid ProjectId, string Branch, IReadOnlyList<string> BaseHeads,
    string LocalHead, string IncomingHead, string CandidateRef, IReadOnlyList<FederationProjectReviewRow> ConflictingRows,
    IReadOnlyList<FederationProjectReviewCell> ConflictingCells, IReadOnlyList<FederationProjectReviewSchemaConflict> SchemaConflicts,
    IReadOnlyList<string> ValidationErrors, DateTimeOffset CreatedUtc, DateTimeOffset LastNotifiedUtc, string? Actor,
    string Severity, int AgeSeconds, FederationProjectReviewDecision? Resolution);

/// <summary>Reports each native version of a conflicting row and preserves absent rows separately from null column values.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-DeleteUpdateNeedsReview and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewRow(string Table, IReadOnlyDictionary<string, JsonElement>? Base,
    IReadOnlyDictionary<string, JsonElement>? Local, IReadOnlyDictionary<string, JsonElement>? Incoming,
    IReadOnlyDictionary<string, JsonElement>? RowKey);

/// <summary>Reports the native values of one conflicting cell.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-SameCellConflictNeedsReview and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewCell(string Table, IReadOnlyDictionary<string, JsonElement>? RowKey, string Column,
    FederationProjectReviewCellSide Base, FederationProjectReviewCellSide Local, FederationProjectReviewCellSide Incoming);

/// <summary>Distinguishes a deleted row from a present cell containing a null value.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-DeleteUpdateNeedsReview and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewCellSide(bool Deleted, JsonElement? Value);

/// <summary>Reports an incompatible native schema change and its retained definitions.</summary>
/// <remarks>2026-12-16: FR-MCP-180 and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewSchemaConflict(string Table, string? BaseSchema, string? LocalSchema,
    string? IncomingSchema, string Description);

/// <summary>Identifies the authorized resolution and resulting commit for a reviewed pair of heads.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewDecision(Guid RequestId, string LocalHead, string IncomingHead, string Choice,
    string Actor, string CommitHash);

/// <summary>Returns an archived review and the verified working set when previewed.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewInspection(int ContractVersion, FederationProjectReview Review, string? WorkingSet);

/// <summary>Submits the same reviewed heads, choice and request identity across retries.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewResolution(
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("localHead")] string LocalHead,
    [property: JsonPropertyName("incomingHead")] string IncomingHead,
    [property: JsonPropertyName("choice")] string Choice);

/// <summary>Reports the resolution commit and its publication state for the exact review.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-228/231.</remarks>
public sealed record FederationProjectReviewResult(int ContractVersion, Guid ProjectId, string Branch, Guid ReviewId,
    string CommitHash, string PublicationState);

/// <summary>Returns durable operator notices for one project branch.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewInbox(int ContractVersion, Guid ProjectId, string Branch,
    IReadOnlyList<FederationProjectReviewNotice> Items);

/// <summary>Identifies a persisted notice and the operation age at notification time.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
public sealed record FederationProjectReviewNotice(Guid Id, string Severity, DateTimeOffset ObservedAt, int? AgeSeconds);