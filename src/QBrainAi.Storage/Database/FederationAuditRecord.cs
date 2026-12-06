using System.Security.Cryptography;
using System.Text;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>A portable append-only audit record delivered independently of Dolt history.</summary>
/// <remarks>2026-12-06: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004,
/// TR-MCP-FEDERATION-011, TEST-MCP-232. Coordinate delivery by origin node and record ID.</remarks>
/// <param name="OriginNodeId">Node that captured the local audit event.</param>
/// <param name="RecordId">Immutable delivery identifier.</param>
/// <param name="ProjectId">Shared identity of the affected project.</param>
/// <param name="EntityKind">Domain kind of the affected entity.</param>
/// <param name="EntityId">Stable project-local entity identifier.</param>
/// <param name="OriginSequence">Positive sequence allocated by the origin ledger.</param>
/// <param name="OccurredUtc">UTC time of the captured event.</param>
/// <param name="Actor">Authenticated subject or identified system writer.</param>
/// <param name="Action">Canonical domain action.</param>
/// <param name="PayloadVersion">Version of the sanitized payload.</param>
/// <param name="PayloadHash">SHA-256 of the exact UTF-8 payload bytes.</param>
/// <param name="Payload">Sanitized, transferable audit content.</param>
public sealed record FederationAuditRecord(
    string OriginNodeId,
    Guid RecordId,
    Guid ProjectId,
    string EntityKind,
    string EntityId,
    long OriginSequence,
    DateTimeOffset OccurredUtc,
    string Actor,
    string Action,
    int PayloadVersion,
    string PayloadHash,
    string Payload)
{
    /// <summary>Computes the canonical hash of the exact payload without normalizing it.</summary>
    public static string HashPayload(string payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
}

/// <summary>Records the working-set evidence used to recover a cross-store write.</summary>
/// <param name="Record">The durable pending audit record.</param>
/// <param name="Branch">The branch affected by the SQL operation.</param>
/// <param name="Before">Working-set root before the local transaction.</param>
/// <param name="After">Working-set root inside the SQL transaction after the domain change.</param>
internal sealed record FederationAuditIntent(FederationAuditRecord Record, string Branch, string Before, string After);

/// <summary>Identifies the exact durable audit record written by the receiver.</summary>
/// <param name="OriginNodeId">Origin from the unique ledger key.</param>
/// <param name="RecordId">Record from the unique ledger key.</param>
/// <param name="PayloadHash">Hash stored by the receiver.</param>
public sealed record FederationAuditReceipt(string OriginNodeId, Guid RecordId, string PayloadHash);
