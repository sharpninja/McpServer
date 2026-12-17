namespace QBrainAi.Client.Models;

/// <summary>Identifies one protected owner operation for the exact approved project and node.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-012 and TEST-MCP-233.</remarks>
/// <param name="ProjectId">Project with the configured owner binding.</param>
/// <param name="NodeId">Approved node identifier.</param>
/// <param name="OwnerSubjectId">Approved owner subject identifier.</param>
public sealed record FederationOwnerManagementRequest(Guid ProjectId, string NodeId, string OwnerSubjectId);

/// <summary>Reports a protected owner or node operation without including credential material.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract and FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.</remarks>
/// <param name="ContractVersion">Federation contract version.</param>
/// <param name="ProjectId">Project owning the approved binding.</param>
/// <param name="NodeId">Approved node identifier.</param>
/// <param name="OwnerSubjectId">Approved owner subject identifier.</param>
/// <param name="Operation">Operator action performed.</param>
/// <param name="Changed">Whether the durable protected state changed.</param>
public sealed record FederationOwnerManagementResult(int ContractVersion, Guid ProjectId, string NodeId,
    string OwnerSubjectId, string Operation, bool Changed);
