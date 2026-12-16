using System.Text.Json;
using System.Text.Json.Serialization;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Transports a prepared operator receipt from its owner node through the existing control grant.</summary>
/// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Hub identity comes from the grant, never from the report alone.</remarks>
internal sealed record FederationContractEvidence(Guid HubEpoch, FederationMaintenanceAttestation Attestation);

/// <summary>Confirms that the hub recorded the exact node fence under its current epoch.</summary>
/// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
internal sealed record FederationContractEvidenceReceipt(Guid ProjectId, Guid HubEpoch, Guid MaintenanceEpoch,
    Guid RequestId, string InventoryFingerprint, string State = "fenced");

/// <summary>Serializes and deserializes the typed federation control payloads.</summary>
/// <remarks>2026-12-15: TR-MCP-FEDERATION-013 and TEST-MCP-234. No credentials are part of the wire models.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationContractEvidence))]
[JsonSerializable(typeof(FederationContractEvidenceReceipt))]
internal sealed partial class FederationContractEvidenceJsonContext : JsonSerializerContext;
