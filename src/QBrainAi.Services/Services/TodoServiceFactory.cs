using QBrainAi.Support.Mcp.Ingestion;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Notifications;
using QBrainAi.Support.Mcp.Storage.Database;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>
/// Factory for constructing TODO service implementations from configured storage provider settings.
/// </summary>
/// <remarks>
/// TR-MCP-TODO-005 (provider-agnostic): the database is the sole TODO provider. The legacy
/// <c>sqlite</c> value is aliased to <c>database</c> (see <c>McpInstanceResolver.ValidateTodoStorage</c>)
/// so it flows through <c>McpDbContext</c> + <c>McpDatabaseProviderFactory</c> (TR-MCP-CFG-007).
/// The removed <c>yaml</c> provider is rejected; <c>TODO.yaml</c> is now only a read-only projection.
/// </remarks>
internal sealed class TodoServiceFactory : ITodoServiceFactory
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<IngestionOptions> _ingestionOptions;
    private readonly IOptions<TodoStorageOptions> _storageOptions;
    private readonly IWriteAuditLog _auditLog;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IChangeEventBus? _eventBus;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly FederationProjectCatalog? _projects;

    /// <summary>
    /// Initializes a new instance of the <see cref="TodoServiceFactory"/> class.
    /// </summary>
    public TodoServiceFactory(
        IServiceScopeFactory scopeFactory,
        IOptions<IngestionOptions> ingestionOptions,
        IOptions<TodoStorageOptions> storageOptions,
        IWriteAuditLog auditLog,
        ILoggerFactory loggerFactory,
        IChangeEventBus? eventBus = null,
        IHttpContextAccessor? httpContextAccessor = null,
        FederationProjectCatalog? projects = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _ingestionOptions = ingestionOptions ?? throw new ArgumentNullException(nameof(ingestionOptions));
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _eventBus = eventBus;
        _httpContextAccessor = httpContextAccessor;
        _projects = projects;
    }

    /// <summary>TR-MCP-FED-PATH-001: canonical workspace root (default "." for the primary store).</summary>
    internal static string NormalizeWorkspaceRoot(string? workspacePath, QBrainAi.Client.IWorkspacePathNormalizer normalizer) =>
        normalizer.Normalize(string.IsNullOrWhiteSpace(workspacePath) ? "." : workspacePath);

    /// <inheritdoc />
    public ITodoService CreatePrimary()
    {
        EnsureDatabaseProvider();
        return BuildEfTodoService(NormalizeWorkspaceRoot(_ingestionOptions.Value.RepoRoot, QBrainAi.Client.WorkspacePathNormalizer.Process));
    }

    /// <inheritdoc />
    public ITodoService CreateForWorkspace(string workspacePath, WorkspaceContext workspaceContext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);
        ArgumentNullException.ThrowIfNull(workspaceContext);

        EnsureDatabaseProvider();

        var normalized = NormalizeWorkspaceRoot(workspacePath, QBrainAi.Client.WorkspacePathNormalizer.Process);
        // 2026-12-06: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch; TR-MCP-FEDERATION-004.
        // 2026-12-08: TASK-FEDPH4-002, TEST-MCP-225. Keep the factory's route consistent with the branch-scoped cache key.
        return BuildEfTodoService(normalized, workspaceContext.ProjectRoute ??
            FederationProjectRequest.SelectFor(_projects?.Find(normalized)));
    }

    /// <summary>Creates the existing TODO domain service with the selected storage scope.</summary>
    /// <remarks>2026-12-06: FR-MCP-174 ac-NodeWorksWithHubUnavailable; TR-MCP-FEDERATION-001.</remarks>
    private EfTodoService BuildEfTodoService(string workspacePath, FederationProjectRoute? project = null) => new(
        _scopeFactory,
        _ingestionOptions,
        _storageOptions,
        _auditLog,
        _loggerFactory.CreateLogger<EfTodoService>(),
        _eventBus,
        _httpContextAccessor,
        workspacePath,
        project);

    private void EnsureDatabaseProvider()
    {
        var raw = (_storageOptions.Value.Provider ?? TodoStorageOptions.DatabaseProvider).Trim().ToUpperInvariant();
        if (raw == "YAML")
            throw new InvalidOperationException(
                "Mcp:TodoStorage:Provider='yaml' has been removed; the database is the sole source of truth and " +
                "TODO.yaml is a read-only projection. Set Mcp:TodoStorage:Provider='database'.");
    }
}
