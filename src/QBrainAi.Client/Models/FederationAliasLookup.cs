namespace QBrainAi.Client.Models;

/// <summary>Identifies the lookup scope and its permanent canonical identity.</summary>
/// <remarks>2026-12-17: FR-MCP-182 ac-PluginIdentityDiagnostics and FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-009/010 and TEST-MCP-229/231.</remarks>
/// <param name="ContractVersion">Federation contract version.</param>
/// <param name="ProjectId">Exact project that owns the alias.</param>
/// <param name="EntityKind">Alias identity family.</param>
/// <param name="LegacyId">Exact legacy identifier supplied by the caller.</param>
/// <param name="OriginNodeId">Origin supplied for an explicit lookup, if any.</param>
/// <param name="CanonicalId">Canonical identity returned by the project.</param>
public sealed record FederationAliasLookup(int ContractVersion, Guid ProjectId, string EntityKind, string LegacyId,
    string? OriginNodeId, string CanonicalId);
