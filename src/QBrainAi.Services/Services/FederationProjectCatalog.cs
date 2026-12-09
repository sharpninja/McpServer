using Microsoft.Extensions.Configuration;
using QBrainAi.Client;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Resolves a normalized host workspace path to its pre-provisioned local project.</summary>
/// <remarks>2026-12-06: FR-MCP-174 ac-NodeWorksWithHubUnavailable; FR-MCP-176
/// ac-DifferentHostPathsSameProject; TR-MCP-FEDERATION-001/003. The catalog is a snapshot of the host's
/// unversioned enrollment records. Resolution performs no network I/O and has no default-project fallback.
/// </remarks>
public sealed class FederationProjectCatalog
{
    private readonly IWorkspacePathNormalizer _normalizer;
    private readonly Dictionary<string, FederationProjectRoute> _routes = new(StringComparer.Ordinal);

    /// <summary>Validates the local enrollment configuration before the server accepts requests.</summary>
    /// <param name="options">Configured federation topology and local projects.</param>
    /// <param name="configuration">Source of named host-local connections.</param>
    /// <param name="normalizer">Repository workspace path normalizer.</param>
    public FederationProjectCatalog(
        FederationOptions options,
        IConfiguration configuration,
        IWorkspacePathNormalizer normalizer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(normalizer);

        _normalizer = normalizer;
        var effectiveDirectProxy = options.Enabled &&
            options.Role is FederationRole.Standalone or FederationRole.DirectProxy;
        var proxyPaths = effectiveDirectProxy
            ? options.WorkspaceRoutes
                .Where(route => !string.IsNullOrWhiteSpace(route.WorkspacePath) && !string.IsNullOrWhiteSpace(route.TargetName))
                .Select(route => GetPathKey(route.WorkspacePath))
                .ToHashSet(StringComparer.Ordinal)
            : [];

        foreach (var item in options.Projects)
        {
            if (!string.Equals(item.Provider, "dolt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("An enrolled federation project requires Dolt storage.");

            ArgumentException.ThrowIfNullOrWhiteSpace(item.LocalPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(item.ConnectionName);
            var path = normalizer.Normalize(item.LocalPath);
            var key = WorkspaceIdentity.GetStorageKey(path);
            if (effectiveDirectProxy && (!string.IsNullOrWhiteSpace(options.DefaultTarget) || proxyPaths.Contains(key)))
                throw new InvalidOperationException("DirectProxy cannot forward an enrolled federation project.");

            var connection = configuration.GetConnectionString(item.ConnectionName);
            if (string.IsNullOrWhiteSpace(connection))
                throw new InvalidOperationException("An enrolled federation project requires a named local Dolt connection.");

            var route = new FederationProjectRoute(
                item.ProjectId, item.NodeId, item.OwnerSubjectId, path, item.SchemaVersion, item.Branch, connection, item.CreatorTag);
            if (!_routes.TryAdd(key, route))
                throw new InvalidOperationException("A workspace path can identify only one enrolled project.");
        }
    }

    /// <summary>Enumerates the host's enrolled project routes for server-owned local recovery.</summary>
    /// <remarks>2026-12-08: FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart and TEST-MCP-223.</remarks>
    public IEnumerable<FederationProjectRoute> LocalRoutes => _routes.Values.DistinctBy(route => route.Scope);

    /// <summary>Finds the exact enrollment by normalized workspace identity.</summary>
    /// <param name="workspacePath">Resolved workspace path, if present.</param>
    /// <returns>The route for this path or null when it has no enrollment.</returns>
    public FederationProjectRoute? Find(string? workspacePath) =>
        _routes.Count == 0 || string.IsNullOrWhiteSpace(workspacePath)
            ? null
            : _routes.GetValueOrDefault(GetPathKey(workspacePath));

    /// <summary>Uses the same syntax-sensitive storage key as the control store.</summary>
    private string GetPathKey(string path) => WorkspaceIdentity.GetStorageKey(_normalizer.Normalize(path));
}
