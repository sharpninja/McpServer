using System.Collections.Concurrent;
using QBrainAi.Support.Mcp.Ingestion;
using QBrainAi.Support.Mcp.Storage.Database;
using Microsoft.Extensions.Options;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>
/// TR-MCP-MT-001: Resolves the correct <see cref="ITodoService"/> for the current
/// <see cref="WorkspaceContext"/>. For the primary workspace, returns the existing
/// singleton; for other workspaces, creates and caches workspace-specific instances.
/// </summary>
public sealed class TodoServiceResolver : IDisposable
{
    private readonly ConcurrentDictionary<string, ITodoService> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(FederationBranchScope Scope, string Path), ITodoService> _projectServices = new();
    private readonly ITodoService _primaryService;
    private readonly ITodoServiceFactory _todoServiceFactory;
    private readonly string _primaryWorkspacePath;

    private readonly QBrainAi.Client.IWorkspacePathNormalizer _pathNormalizer;
    private readonly FederationProjectCatalog? _projects;

    /// <summary>
    /// Initializes a new instance of the <see cref="TodoServiceResolver"/> class. TR-MCP-FED-PATH-001:
    /// workspace keys use the path normalizer (process host by default).
    /// </summary>
    public TodoServiceResolver(
        ITodoService primaryService,
        IOptions<IngestionOptions> ingestionOptions,
        ITodoServiceFactory todoServiceFactory,
        QBrainAi.Client.IWorkspacePathNormalizer? pathNormalizer = null,
        FederationProjectCatalog? projects = null)
    {
        _pathNormalizer = pathNormalizer ?? QBrainAi.Client.WorkspacePathNormalizer.Process;
        _primaryService = primaryService ?? throw new ArgumentNullException(nameof(primaryService));
        ArgumentNullException.ThrowIfNull(ingestionOptions);
        _todoServiceFactory = todoServiceFactory ?? throw new ArgumentNullException(nameof(todoServiceFactory));

        _primaryWorkspacePath = _pathNormalizer.Normalize(ingestionOptions.Value.RepoRoot ?? ".");
        _projects = projects;
    }

    /// <summary>
    /// Resolves the <see cref="ITodoService"/> for the given workspace context.
    /// Enrolled projects use their bound local service, including when the checkout is the primary workspace.
    /// </summary>
    /// <remarks>2026-12-06: FR-MCP-174 ac-NodeWorksWithHubUnavailable, ac-HubUsesSameLocalExecution;
    /// TR-MCP-FEDERATION-001. Select the project before taking the legacy primary-service shortcut.
    /// </remarks>
    public ITodoService Resolve(WorkspaceContext workspaceContext)
    {
        if (!workspaceContext.IsResolved)
            return _primaryService;

        // 2026-12-06: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch; TR-MCP-FEDERATION-004.
        // 2026-12-08: TASK-FEDPH4-002, TEST-MCP-225. Route ordinary HTTP and MCP TODO work to the authorized session branch.
        var project = workspaceContext.ProjectRoute ??
            FederationProjectRequest.SelectFor(_projects?.Find(workspaceContext.WorkspacePath));
        if (project is not null)
            return _projectServices.GetOrAdd((project.Scope, project.LocalPath), _ => CreateForWorkspace(project.LocalPath, workspaceContext));

        var normalized = _pathNormalizer.Normalize(workspaceContext.WorkspacePath!);
        if (string.Equals(normalized, _primaryWorkspacePath, StringComparison.OrdinalIgnoreCase))
            return _primaryService;

        return _cache.GetOrAdd(normalized, _ => CreateForWorkspace(normalized, workspaceContext));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var svc in _cache.Values.Concat(_projectServices.Values))
        {
            if (svc is IDisposable d)
                d.Dispose();
        }

        _cache.Clear();
        _projectServices.Clear();
    }

    private ITodoService CreateForWorkspace(string workspacePath, WorkspaceContext ctx)
    {
        return _todoServiceFactory.CreateForWorkspace(workspacePath, ctx);
    }
}
