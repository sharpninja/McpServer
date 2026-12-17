namespace QBrainAi.Support.Mcp.Identity;

/// <summary>Identifies the preapproved owner and node for one operator identity action.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial and FR-MCP-183
/// ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.</remarks>
/// <param name="ProjectId">Project containing the configured node and owner membership.</param>
/// <param name="NodeId">Exact preapproved node.</param>
/// <param name="OwnerSubjectId">Exact preapproved human owner.</param>
public sealed record FederationOwnerManagementRequest(Guid ProjectId, string NodeId, string OwnerSubjectId);

/// <summary>Reports whether one preapproved protected identity operation changed durable state.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract and FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233. No credential material is returned.</remarks>
internal sealed record FederationOwnerManagementResult(int ContractVersion, Guid ProjectId, string NodeId,
    string OwnerSubjectId, string Operation, bool Changed);
