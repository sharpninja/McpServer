using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Reads permanent aliases within an already authorized Federation project.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-PluginIdentityDiagnostics and FR-MCP-183
/// ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-009/010 and TEST-MCP-229/231.</remarks>
internal static class FederationAliasReader
{
    /// <summary>Returns an exact alias match or a stable read diagnostic.</summary>
    /// <exception cref="FederationHistoryException">The input is invalid, the alias is absent, or the origin is ambiguous.</exception>
    internal static async Task<FederationAliasLookup> ReadAsync(FederationIdentityStore store, Guid projectId,
        string entityKind, string legacyId, string? originNodeId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entityKind) || string.IsNullOrWhiteSpace(legacyId) ||
            (originNodeId is not null && string.IsNullOrWhiteSpace(originNodeId)))
            throw new FederationHistoryException("invalid_request");

        string? canonicalId;
        try
        {
            canonicalId = await store.ResolveAliasAsync(projectId, entityKind, legacyId, originNodeId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (InvalidOperationException error) when (error.Message == "ambiguous_legacy_id")
        {
            throw new FederationHistoryException("ambiguous_legacy_id");
        }

        return canonicalId is null
            ? throw new FederationHistoryException("not_found")
            : new(1, projectId, entityKind, legacyId, originNodeId, canonicalId);
    }
}

/// <summary>Echoes the exact alias lookup and returns its materialized canonical identity.</summary>
/// <remarks>2026-12-17: FR-MCP-182 ac-PluginIdentityDiagnostics, TR-MCP-FEDERATION-009 and TEST-MCP-229.</remarks>
internal sealed record FederationAliasLookup(int ContractVersion, Guid ProjectId, string EntityKind, string LegacyId,
    string? OriginNodeId, string CanonicalId);
