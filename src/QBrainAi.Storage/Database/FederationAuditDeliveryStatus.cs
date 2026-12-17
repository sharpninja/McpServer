namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Local audit delivery evidence for one project origin.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-184 ac-AuditReachesHub and ac-AuditRetryIdempotent,
/// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-010 and TEST-MCP-231/232.</remarks>
/// <param name="ContractVersion">Federation wire contract version.</param>
/// <param name="ProjectId">Exact project owning the delivery records.</param>
/// <param name="NodeId">Exact local origin for the delivery records.</param>
/// <param name="Pending">Delivery candidates without a durable local acknowledgement.</param>
/// <param name="LocallyAcknowledged">Delivery candidates with a durable local acknowledgement from the hub.</param>
public sealed record FederationAuditDeliveryStatus(
    int ContractVersion, Guid ProjectId, string NodeId, int Pending, int LocallyAcknowledged);