namespace QBrainAi.Support.Mcp.Services;

/// <summary>
/// TR-MCP-MT-001: Per-request ambient context holding the resolved workspace identity.
/// Registered as a scoped service and populated by the workspace resolution middleware
/// before downstream services execute.
/// </summary>
public sealed class WorkspaceContext
{
    /// <summary>Identifies the authenticated subject or system writer responsible for project mutations.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-AuditReachesHub; TR-MCP-AUDIT-004.</remarks>
    public string? ProjectActor { get; set; }

    /// <summary>The editing session and issued fence supplied for a project write.</summary>
    /// <remarks>2026-12-06: FR-MCP-189 ac-ExpiredLeaseFenced; TR-MCP-FEDERATION-016.</remarks>
    public Storage.Database.FederationBranchEditToken? ProjectEditToken { get; set; }

    /// <summary>The local project selected for this domain scope, if enrolled.</summary>
    /// <remarks>2026-12-06: FR-MCP-174 ac-NodeWorksWithHubUnavailable; TR-MCP-FEDERATION-001.
    /// HTTP workspace discovery and authentication use scopes without a project binding.
    /// </remarks>
    public Storage.Database.FederationProjectRoute? ProjectRoute { get; private set; }

    /// <summary>Records one immutable project route before the scope creates its database context.</summary>
    /// <param name="route">The local project and branch selected by the workspace catalog.</param>
    public void BindProject(Storage.Database.FederationProjectRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (ProjectRoute is not null && !ReferenceEquals(ProjectRoute, route))
            throw new InvalidOperationException("A project route cannot change within a domain scope.");

        ProjectRoute = route;
        WorkspacePath = route.LocalPath;
    }

    /// <summary>Normalized absolute path to the workspace root folder.</summary>
    public string? WorkspacePath { get; set; }

    /// <summary>Human-readable workspace name.</summary>
    public string? WorkspaceName { get; set; }

    /// <summary>Override directory for mcp.db and related data files. Null = <see cref="WorkspacePath"/>.</summary>
    public string? DataDirectory { get; set; }

    /// <summary>Relative path to the TODO file within the workspace.</summary>
    public string? TodoFilePath { get; set; }

    /// <summary>Path to the sessions directory within the workspace.</summary>
    public string? SessionsPath { get; set; }

    /// <summary>Path to the external docs directory within the workspace.</summary>
    public string? ExternalDocsPath { get; set; }

    /// <summary>Whether local authentication validated the full key for the resolved workspace.</summary>
    /// <remarks>2026-12-06: FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies; TR-MCP-FEDERATION-012.</remarks>
    public bool HasFullWorkspaceKey { get; set; }

    /// <summary>Whether the API key used was a default (anonymous) token rather than full-access.</summary>
    public bool IsDefaultKey { get; set; }

    /// <summary>Whether workspace resolution succeeded (i.e. <see cref="WorkspacePath"/> is non-null).</summary>
    public bool IsResolved => WorkspacePath is not null;

    /// <summary>
    /// TR-MCP-FED-PATH-001: Derives <see cref="SessionsPath"/> and <see cref="ExternalDocsPath"/>
    /// from a workspace root using the root's own path syntax.
    /// </summary>
    /// <param name="workspacePath">Resolved workspace root (any platform).</param>
    /// <param name="pathNormalizer">Path normalizer; defaults to the process host.</param>
    public void SetDerivedPaths(string workspacePath, QBrainAi.Client.IWorkspacePathNormalizer? pathNormalizer = null)
    {
        var normalizer = pathNormalizer ?? QBrainAi.Client.WorkspacePathNormalizer.Process;
        SessionsPath = normalizer.Combine(workspacePath, "docs", "sessions");
        ExternalDocsPath = normalizer.Combine(workspacePath, "docs", "external");
    }
}
