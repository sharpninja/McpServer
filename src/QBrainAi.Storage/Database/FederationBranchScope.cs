namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>The project, node, and branch identity of a local query, write, or derived view.</summary>
/// <param name="ProjectId">Immutable shared project identity.</param>
/// <param name="NodeId">Node that owns this working copy.</param>
/// <param name="Branch">Exact Dolt branch name.</param>
/// <remarks>2026-12-06: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch; TR-MCP-FEDERATION-004;
/// TEST-MCP-225. Keep cache and query identity structural so distinct branch names cannot collide.
/// </remarks>
public readonly record struct FederationBranchScope(Guid ProjectId, string NodeId, string Branch);
