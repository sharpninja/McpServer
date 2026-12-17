using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace QBrainAi.Client.Models;

/// <summary>Specifies the operator-reviewed maintenance target and exact inventory.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-186
/// ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested,
/// TR-MCP-FEDERATION-010/013, TEST-MCP-231/234.</remarks>
/// <param name="ProjectId">Federated project ID.</param>
/// <param name="RequestId">Immutable attestation request ID.</param>
/// <param name="MaintenanceEpoch">Epoch for this maintenance operation.</param>
/// <param name="Operation">Reviewed binary or schema-contract operation.</param>
/// <param name="TargetBinaryVersion">Required binary version.</param>
/// <param name="TargetSchemaVersion">Required schema version.</param>
/// <param name="ExpandHead">Exact schema expansion commit, when required.</param>
/// <param name="InventoryFingerprint">Exact fingerprint of the reviewed branches and roots.</param>
/// <param name="TargetBinarySha256">Expected replacement binary hash, when required.</param>
/// <param name="HubEpoch">Exact hub epoch for a schema contract, when required.</param>
/// <param name="ContractMigrationId">Exact schema-contract migration identifier, when required.</param>
public sealed record FederationMaintenanceRequest(
    [property: JsonPropertyName("projectId")] Guid ProjectId,
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("maintenanceEpoch")] Guid MaintenanceEpoch,
    [property: JsonPropertyName("operation")] string Operation,
    [property: JsonPropertyName("targetBinaryVersion")] string TargetBinaryVersion,
    [property: JsonPropertyName("targetSchemaVersion")] string TargetSchemaVersion,
    [property: JsonPropertyName("expandHead")] string? ExpandHead,
    [property: JsonPropertyName("inventoryFingerprint")] string InventoryFingerprint,
    [property: JsonPropertyName("targetBinarySha256")] string? TargetBinarySha256 = null,
    [property: JsonPropertyName("hubEpoch")] Guid? HubEpoch = null,
    [property: JsonPropertyName("contractMigrationId")] string? ContractMigrationId = null);

/// <summary>Reports the native branch roots and running versions observed by the project owner.</summary>
/// <param name="ProjectId">Project whose inventory was read.</param>
/// <param name="NodeId">Owner node whose branch inventory was measured.</param>
/// <param name="BinaryVersion">Version of the observed server binary.</param>
/// <param name="SchemaVersion">Version of the observed schema.</param>
/// <param name="Branches">Exact native branch inventory.</param>
/// <param name="Fingerprint">Fingerprint to use in a maintenance request.</param>
public sealed record FederationMaintenanceInventory(Guid ProjectId, string NodeId, string BinaryVersion,
    string SchemaVersion, IReadOnlyList<FederationMaintenanceBranch> Branches, string Fingerprint);

/// <summary>Records the head and native roots for one branch in an operator's maintenance inventory.</summary>
/// <param name="Branch">Exact branch name.</param>
/// <param name="Head">Native commit at the branch tip.</param>
/// <param name="CommittedRoot">Committed database root at that tip.</param>
/// <param name="StagedRoot">Staged root at observation.</param>
/// <param name="WorkingRoot">Working root, including any draft.</param>
/// <param name="Parents">Ordered native parent commits.</param>
public sealed record FederationMaintenanceBranch(string Branch, string Head, string CommittedRoot, string StagedRoot,
    string WorkingRoot, IReadOnlyList<string> Parents);

/// <summary>Returns the operator and inventory bound to one exact maintenance request.</summary>
/// <param name="Request">Attested request and maintenance target.</param>
/// <param name="Inventory">Exact branch inventory acknowledged by the operator.</param>
/// <param name="Actor">Authorized subject who made the attestation.</param>
/// <param name="AttestedUtc">Time the attestation was recorded.</param>
public sealed record FederationMaintenanceAttestation(FederationMaintenanceRequest Request,
    FederationMaintenanceInventory Inventory, string Actor, DateTimeOffset AttestedUtc);