using System.Text.Json;
using System.Text.Json.Nodes;
using QBrainAi.Client;
using QBrainAi.Support.Mcp.Models;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>
/// FR-MCP-009 / TR-MCP-DB-001: Workspace CRUD backed first by the canonical
/// database workspace registry. <c>Mcp:Workspaces</c> is a bootstrap fallback
/// and informational projection.
/// </summary>
public sealed class WorkspaceService : IWorkspaceService
{
    private static readonly SemaphoreSlim s_writeLock = new(1, 1);
    private const string DefaultTodoPath = "docs/todo.yaml";

    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _env;
    private readonly IProcessRunner _processRunner;
    private readonly McpDbContext? _db;
    private readonly IWorkspaceProjectionWriter? _projectionWriter;
    private readonly IChangeEventBus? _eventBus;
    private readonly IWikiDumpService? _wikiDumpService;
    private readonly ILogger<WorkspaceService> _logger;
    private readonly IWorkspacePathNormalizer _pathNormalizer;
    private readonly bool _canBootstrapWorkspaceRegistry = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkspaceService"/> class. TR-MCP-FED-PATH-001:
    /// workspace paths are normalized by their own syntax through the path normalizer, which
    /// defaults to the running process host.
    /// </summary>
    public WorkspaceService(IConfiguration configuration, IHostEnvironment env, IProcessRunner processRunner, ILogger<WorkspaceService> logger, IChangeEventBus? eventBus = null, IWikiDumpService? wikiDumpService = null, IWorkspacePathNormalizer? pathNormalizer = null)
    {
        _pathNormalizer = pathNormalizer ?? WorkspacePathNormalizer.Process;
        _configuration = configuration;
        _env = env;
        _processRunner = processRunner;
        _eventBus = eventBus;
        _logger = logger;
        _wikiDumpService = wikiDumpService;
    }

    /// <summary>Initializes a new database-authoritative instance of the <see cref="WorkspaceService"/> class.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234. Registry reads cannot seed an enrolled database.</remarks>
    public WorkspaceService(
        IConfiguration configuration,
        IHostEnvironment env,
        IProcessRunner processRunner,
        McpDbContext db,
        IWorkspaceProjectionWriter projectionWriter,
        ILogger<WorkspaceService> logger,
        IChangeEventBus? eventBus = null,
        IWikiDumpService? wikiDumpService = null,
        IWorkspacePathNormalizer? pathNormalizer = null,
        McpDatabaseRuntimeOptions? databaseRuntime = null)
        : this(configuration, env, processRunner, logger, eventBus, wikiDumpService, pathNormalizer)
    {
        _db = db;
        _projectionWriter = projectionWriter;
        _canBootstrapWorkspaceRegistry = databaseRuntime?.StartupOwnsSchema != false;
    }

    /// <inheritdoc />
    public async Task<WorkspaceListResult> ListAsync(CancellationToken ct = default)
    {
        if (_db is not null)
        {
            await EnsureBootstrappedAsync(ct).ConfigureAwait(false);
            var rows = await _db.Workspaces
                .AsNoTracking()
                .Include(w => w.BannedItems)
                .OrderBy(w => w.Name)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            var dbDtos = new List<WorkspaceDto>(rows.Count);
            foreach (var row in rows)
            {
                dbDtos.Add(await ToDtoAsync(row, ct).ConfigureAwait(false));
            }

            return new WorkspaceListResult(dbDtos, dbDtos.Count);
        }

        var all = ReadAll();
        var dtos = new List<WorkspaceDto>(all.Count);
        foreach (var entry in all.OrderBy(w => w.Name))
        {
            dtos.Add(await ToDtoAsync(entry, ct).ConfigureAwait(false));
        }
        return new WorkspaceListResult(dtos, dtos.Count);
    }

    /// <inheritdoc />
    public async Task<WorkspaceDto?> GetAsync(string workspacePath, CancellationToken ct = default)
    {
        var normalized = NormalizePath(workspacePath);
        if (_db is not null)
        {
            await EnsureBootstrappedAsync(ct).ConfigureAwait(false);
            var row = await FindActiveWorkspaceAsync(normalized, ct).ConfigureAwait(false);
            return row is null ? null : await ToDtoAsync(row, ct).ConfigureAwait(false);
        }

        var entry = ReadAll().FirstOrDefault(w => NormalizePath(w.WorkspacePath) == normalized);
        return entry is null ? null : await ToDtoAsync(entry, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<WorkspaceMutationResult> CreateAsync(WorkspaceCreateRequest request, CancellationToken ct = default)
    {
        if (_db is not null)
            return await CreateDatabaseAsync(request, ct).ConfigureAwait(false);

        var normalized = NormalizePath(request.WorkspacePath);
        if (string.IsNullOrWhiteSpace(normalized))
            return new WorkspaceMutationResult(false, "WorkspacePath is required.");

        await s_writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = ReadAll();
            if (all.Any(w => NormalizePath(w.WorkspacePath) == normalized))
                return new WorkspaceMutationResult(false, $"Workspace already registered: {normalized}");

            var now = DateTimeOffset.UtcNow;
            var entry = new WorkspaceConfigEntry
            {
                WorkspacePath = normalized,
                Name = !string.IsNullOrWhiteSpace(request.Name) ? request.Name.Trim() : DeriveNameFromPath(normalized),
                TodoPath = !string.IsNullOrWhiteSpace(request.TodoPath) ? request.TodoPath.Trim() : DefaultTodoPath,
                DataDirectory = NormalizeOptionalPath(request.DataDirectory),
                TunnelProvider = string.IsNullOrWhiteSpace(request.TunnelProvider) ? null : request.TunnelProvider.Trim(),
                RunAs = string.IsNullOrWhiteSpace(request.RunAs) ? null : request.RunAs.Trim(),
                PromptTemplate = string.IsNullOrWhiteSpace(request.PromptTemplate) ? null : request.PromptTemplate.Trim(),
                StatusPrompt = StripIfDefault(nameof(TodoPromptDefaults.StatusPrompt), request.StatusPrompt),
                ImplementPrompt = StripIfDefault(nameof(TodoPromptDefaults.ImplementPrompt), request.ImplementPrompt),
                PlanPrompt = StripIfDefault(nameof(TodoPromptDefaults.PlanPrompt), request.PlanPrompt),
                BannedLicenses = NormalizePolicyList(request.BannedLicenses),
                BannedCountriesOfOrigin = NormalizePolicyList(request.BannedCountriesOfOrigin, toUpperInvariant: true),
                BannedOrganizations = NormalizePolicyList(request.BannedOrganizations),
                BannedIndividuals = NormalizePolicyList(request.BannedIndividuals),
                IsPrimary = request.IsPrimary,
                IsEnabled = request.IsEnabled,
                DateTimeCreated = now,
                DateTimeModified = now,
            };
            var yamlImportFailure = await TryImportDumpAsync(request.DumpPath, normalized, ct).ConfigureAwait(false);
            if (yamlImportFailure is not null)
                return yamlImportFailure;

            all.Add(entry);
            await WriteAllAsync(all, ct).ConfigureAwait(false);

            _logger.LogInformation("Workspace created: {Name} at {Path}", entry.Name, entry.WorkspacePath);
            await PublishChangeSafeAsync(ChangeEventActions.Created, normalized, ct).ConfigureAwait(false);
            return new WorkspaceMutationResult(true, Workspace: await ToDtoAsync(entry, ct).ConfigureAwait(false));
        }
        finally
        {
            s_writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<WorkspaceMutationResult> UpdateAsync(string workspacePath, WorkspaceUpdateRequest request, CancellationToken ct = default)
    {
        if (_db is not null)
            return await UpdateDatabaseAsync(workspacePath, request, ct).ConfigureAwait(false);

        var normalized = NormalizePath(workspacePath);
        await s_writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = ReadAll();
            var entry = all.FirstOrDefault(w => NormalizePath(w.WorkspacePath) == normalized);
            if (entry is null)
                return new WorkspaceMutationResult(false, $"Workspace not found: {normalized}");

            if (request.Name is not null)
                entry.Name = string.IsNullOrWhiteSpace(request.Name) ? DeriveNameFromPath(normalized) : request.Name.Trim();
            if (request.TodoPath is not null)
                entry.TodoPath = string.IsNullOrWhiteSpace(request.TodoPath) ? DefaultTodoPath : request.TodoPath.Trim();
            if (request.TunnelProvider is not null)
                entry.TunnelProvider = string.IsNullOrWhiteSpace(request.TunnelProvider) ? null : request.TunnelProvider.Trim();
            if (request.RunAs is not null)
                entry.RunAs = string.IsNullOrWhiteSpace(request.RunAs) ? null : request.RunAs.Trim();
            if (request.DataDirectory is not null)
                entry.DataDirectory = NormalizeOptionalPath(request.DataDirectory);
            if (request.IsPrimary is not null)
                entry.IsPrimary = request.IsPrimary.Value;
            if (request.IsEnabled is not null)
                entry.IsEnabled = request.IsEnabled.Value;
            if (request.PromptTemplate is not null)
                entry.PromptTemplate = string.IsNullOrWhiteSpace(request.PromptTemplate) ? null : request.PromptTemplate.Trim();
            if (request.StatusPrompt is not null)
                entry.StatusPrompt = StripIfDefault(nameof(TodoPromptDefaults.StatusPrompt), request.StatusPrompt);
            if (request.ImplementPrompt is not null)
                entry.ImplementPrompt = StripIfDefault(nameof(TodoPromptDefaults.ImplementPrompt), request.ImplementPrompt);
            if (request.PlanPrompt is not null)
                entry.PlanPrompt = StripIfDefault(nameof(TodoPromptDefaults.PlanPrompt), request.PlanPrompt);
            if (request.BannedLicenses is not null)
                entry.BannedLicenses = NormalizePolicyList(request.BannedLicenses);
            if (request.BannedCountriesOfOrigin is not null)
                entry.BannedCountriesOfOrigin = NormalizePolicyList(request.BannedCountriesOfOrigin, toUpperInvariant: true);
            if (request.BannedOrganizations is not null)
                entry.BannedOrganizations = NormalizePolicyList(request.BannedOrganizations);
            if (request.BannedIndividuals is not null)
                entry.BannedIndividuals = NormalizePolicyList(request.BannedIndividuals);
            entry.DateTimeModified = DateTimeOffset.UtcNow;

            await WriteAllAsync(all, ct).ConfigureAwait(false);
            _logger.LogInformation("Workspace updated: {Name} at {Path}", entry.Name, entry.WorkspacePath);
            await PublishChangeSafeAsync(ChangeEventActions.Updated, normalized, ct).ConfigureAwait(false);
            return new WorkspaceMutationResult(true, Workspace: await ToDtoAsync(entry, ct).ConfigureAwait(false));
        }
        finally
        {
            s_writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<WorkspaceMutationResult> DeleteAsync(string workspacePath, CancellationToken ct = default)
    {
        if (_db is not null)
            return await DeleteDatabaseAsync(workspacePath, ct).ConfigureAwait(false);

        var normalized = NormalizePath(workspacePath);
        await s_writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = ReadAll();
            var entry = all.FirstOrDefault(w => NormalizePath(w.WorkspacePath) == normalized);
            if (entry is null)
                return new WorkspaceMutationResult(false, $"Workspace not found: {normalized}");
            var dto = await ToDtoAsync(entry, ct).ConfigureAwait(false);
            all.Remove(entry);
            await WriteAllAsync(all, ct).ConfigureAwait(false);
            _logger.LogInformation("Workspace deleted: {Name} at {Path}", dto.Name, dto.WorkspacePath);
            await PublishChangeSafeAsync(ChangeEventActions.Deleted, normalized, ct).ConfigureAwait(false);
            return new WorkspaceMutationResult(true, Workspace: dto);
        }
        finally
        {
            s_writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<WorkspaceInitResult> InitAsync(string workspacePath, CancellationToken ct = default)
    {
        var normalized = NormalizePath(workspacePath);
        WorkspaceConfigEntry? entry;
        if (_db is not null)
        {
            await EnsureBootstrappedAsync(ct).ConfigureAwait(false);
            var row = await FindActiveWorkspaceAsync(normalized, ct).ConfigureAwait(false);
            entry = row is null ? null : ToConfigEntry(row);
        }
        else
        {
            entry = ReadAll().FirstOrDefault(w => NormalizePath(w.WorkspacePath) == normalized);
        }

        if (entry is null)
            return new WorkspaceInitResult(false, $"Workspace not found: {normalized}");

        // FR-MCP-FED-PATH-001-AC4: a foreign-platform workspace (e.g. a Windows proxy's path on a
        // Linux hub) is an identity only; creating it here would invent a host directory.
        if (!_pathNormalizer.IsHostNative(normalized))
            return new WorkspaceInitResult(false, $"Workspace path is not accessible on this host: {normalized}");

        var filesCreated = new List<string>();
        try
        {
            if (!Directory.Exists(normalized))
            {
                Directory.CreateDirectory(normalized);
                filesCreated.Add(normalized);
            }
            var todoFullPath = Path.GetFullPath(Path.Combine(normalized, entry.TodoPath));
            var todoDir = Path.GetDirectoryName(todoFullPath);
            if (!string.IsNullOrEmpty(todoDir) && !Directory.Exists(todoDir))
            {
                Directory.CreateDirectory(todoDir);
                filesCreated.Add(todoDir);
            }
            if (!File.Exists(todoFullPath))
            {
                await File.WriteAllTextAsync(todoFullPath, "# TODO items for this workspace\n", ct).ConfigureAwait(false);
                filesCreated.Add(todoFullPath);
            }
            var dataDir = string.IsNullOrWhiteSpace(entry.DataDirectory) ? normalized : Path.GetFullPath(entry.DataDirectory);
            if (!Directory.Exists(dataDir))
                Directory.CreateDirectory(dataDir);
            var dbPath = Path.Combine(dataDir, "mcp.db");
            if (!File.Exists(dbPath))
            {
                await File.WriteAllBytesAsync(dbPath, [], ct).ConfigureAwait(false);
                filesCreated.Add(dbPath);
            }
            _logger.LogInformation("Workspace initialized: {Path}, {Count} files created", normalized, filesCreated.Count);
            await PublishChangeSafeAsync(ChangeEventActions.Updated, normalized, ct).ConfigureAwait(false);
            return new WorkspaceInitResult(true, FilesCreated: filesCreated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Failed to initialize workspace: {Path}", normalized);
            return new WorkspaceInitResult(false, ex.Message, filesCreated);
        }
    }

    private async Task<WorkspaceMutationResult> CreateDatabaseAsync(WorkspaceCreateRequest request, CancellationToken ct)
    {
        var normalized = NormalizePath(request.WorkspacePath);
        if (string.IsNullOrWhiteSpace(normalized))
            return new WorkspaceMutationResult(false, "WorkspacePath is required.");

        await s_writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureBootstrappedAsync(ct).ConfigureAwait(false);
            var existing = await _db!.Workspaces
                .IgnoreQueryFilters()
                .Include(w => w.BannedItems)
                .SingleOrDefaultAsync(w => w.WorkspaceId == normalized || w.WorkspacePath == normalized, ct)
                .ConfigureAwait(false);

            if (existing is { IsDeleted: false })
                return new WorkspaceMutationResult(false, $"Workspace already registered: {normalized}");

            var entry = CreateConfigEntry(request, normalized);
            WorkspaceEntity entity;
            if (existing is null)
            {
                entity = ToEntity(entry);
                _db.Workspaces.Add(entity);
            }
            else
            {
                ApplyConfigEntry(existing, entry);
                existing.IsDeleted = false;
                existing.DeletedAtUtc = null;
                existing.DeletedBy = null;
                existing.DeleteReason = null;
                entity = existing;
            }

            await using var transaction = await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            try
            {
                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                var importFailure = await TryImportDumpAsync(request.DumpPath, normalized, ct).ConfigureAwait(false);
                if (importFailure is not null)
                {
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    _db.ChangeTracker.Clear();
                    return importFailure;
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                _db.ChangeTracker.Clear();
                throw;
            }

            await WriteProjectionFromDatabaseAsync(ct).ConfigureAwait(false);
            _logger.LogInformation("Workspace created: {Name} at {Path}", entity.Name, entity.WorkspacePath);
            await PublishChangeSafeAsync(ChangeEventActions.Created, normalized, ct).ConfigureAwait(false);
            return new WorkspaceMutationResult(true, Workspace: await ToDtoAsync(entity, ct).ConfigureAwait(false));
        }
        finally
        {
            s_writeLock.Release();
        }
    }

    /// <summary>FR-MCP-WIKIEXPORT-004: Import dump before the workspace create commits; null means no dump or success.</summary>
    private async Task<WorkspaceMutationResult?> TryImportDumpAsync(string? dumpPath, string destinationWorkspacePath, CancellationToken ct)
    {
        if (_wikiDumpService is null || string.IsNullOrWhiteSpace(dumpPath))
            return null;

        var imported = await _wikiDumpService.ImportAsync(new WikiDumpImportRequest
        {
            DumpPath = dumpPath,
            DestinationWorkspacePath = destinationWorkspacePath,
        }, ct).ConfigureAwait(false);
        if (imported.Success)
            return null;

        return new WorkspaceMutationResult(false, imported.Error ?? "Dump import failed.");
    }

    private async Task<WorkspaceMutationResult> UpdateDatabaseAsync(string workspacePath, WorkspaceUpdateRequest request, CancellationToken ct)
    {
        var normalized = NormalizePath(workspacePath);
        await s_writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureBootstrappedAsync(ct).ConfigureAwait(false);
            var entity = await FindActiveWorkspaceAsync(normalized, ct).ConfigureAwait(false);
            if (entity is null)
                return new WorkspaceMutationResult(false, $"Workspace not found: {normalized}");

            ApplyUpdate(entity, request, normalized);
            await _db!.SaveChangesAsync(ct).ConfigureAwait(false);
            await WriteProjectionFromDatabaseAsync(ct).ConfigureAwait(false);
            _logger.LogInformation("Workspace updated: {Name} at {Path}", entity.Name, entity.WorkspacePath);
            await PublishChangeSafeAsync(ChangeEventActions.Updated, normalized, ct).ConfigureAwait(false);
            return new WorkspaceMutationResult(true, Workspace: await ToDtoAsync(entity, ct).ConfigureAwait(false));
        }
        finally
        {
            s_writeLock.Release();
        }
    }

    private async Task<WorkspaceMutationResult> DeleteDatabaseAsync(string workspacePath, CancellationToken ct)
    {
        var normalized = NormalizePath(workspacePath);
        await s_writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureBootstrappedAsync(ct).ConfigureAwait(false);
            var entity = await FindActiveWorkspaceAsync(normalized, ct).ConfigureAwait(false);
            if (entity is null)
                return new WorkspaceMutationResult(false, $"Workspace not found: {normalized}");

            var dto = await ToDtoAsync(entity, ct).ConfigureAwait(false);
            entity.IsDeleted = true;
            entity.DeletedAtUtc = DateTimeOffset.UtcNow;
            entity.DeletedBy = nameof(WorkspaceService);
            entity.DeleteReason = "workspace_delete";
            entity.DateTimeModified = entity.DeletedAtUtc.Value;
            await _db!.SaveChangesAsync(ct).ConfigureAwait(false);
            await WriteProjectionFromDatabaseAsync(ct).ConfigureAwait(false);
            _logger.LogInformation("Workspace soft-deleted: {Name} at {Path}", dto.Name, dto.WorkspacePath);
            await PublishChangeSafeAsync(ChangeEventActions.Deleted, normalized, ct).ConfigureAwait(false);
            return new WorkspaceMutationResult(true, Workspace: dto);
        }
        finally
        {
            s_writeLock.Release();
        }
    }

    /// <summary>Materializes configuration fallback entries only in a registry that the host owns.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234. Startup and hosted workspace reads share this boundary.</remarks>
    private async Task EnsureBootstrappedAsync(CancellationToken ct)
    {
        if (_db is null || !_canBootstrapWorkspaceRegistry)
            return;

        if (!await _db.Workspaces.IgnoreQueryFilters().AnyAsync(w => w.WorkspaceId == string.Empty, ct).ConfigureAwait(false))
        {
            _db.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = string.Empty,
                WorkspacePath = string.Empty,
                Name = "global",
                TodoPath = DefaultTodoPath,
                IsEnabled = true,
                DateTimeCreated = DateTimeOffset.UtcNow,
                DateTimeModified = DateTimeOffset.UtcNow,
            });
        }

        if (await _db.Workspaces.AnyAsync(w => w.WorkspaceId != string.Empty, ct).ConfigureAwait(false))
        {
            if (_db.ChangeTracker.HasChanges())
                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        foreach (var entry in ReadAll())
        {
            var normalized = NormalizePath(entry.WorkspacePath);
            if (string.IsNullOrWhiteSpace(normalized))
                continue;

            if (_db.Workspaces.Local.Any(w => string.Equals(w.WorkspaceId, normalized, StringComparison.OrdinalIgnoreCase)))
                continue;

            entry.WorkspacePath = normalized;
            _db.Workspaces.Add(ToEntity(entry));
        }

        if (_db.ChangeTracker.HasChanges())
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            await WriteProjectionFromDatabaseAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task<WorkspaceEntity?> FindActiveWorkspaceAsync(string normalizedPath, CancellationToken ct)
    {
        return await _db!.Workspaces
            .Include(w => w.BannedItems)
            .SingleOrDefaultAsync(w => w.WorkspaceId == normalizedPath || w.WorkspacePath == normalizedPath, ct)
            .ConfigureAwait(false);
    }

    private async Task WriteProjectionFromDatabaseAsync(CancellationToken ct)
    {
        if (_projectionWriter is null || _db is null)
            return;

        var rows = await _db.Workspaces
            .AsNoTracking()
            .Include(w => w.BannedItems)
            .Where(w => w.WorkspaceId != string.Empty)
            .OrderBy(w => w.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var projection = rows.Select(ToConfigEntry).ToList();

        await _projectionWriter.WriteProjectionAsync(projection, ct).ConfigureAwait(false);
    }

    private List<WorkspaceConfigEntry> ReadAll()
    {
        var configured = McpInstanceResolver.BindEffectiveList<WorkspaceConfigEntry>(_configuration, "Workspaces");

        // TR-MCP-TODO-008: always consider the effective RepoRoot as an implicit workspace so
        // legacy deployments and integration-test fixtures (which set RepoRoot but not
        // Workspaces) still have a tenant identity. De-dup against configured entries.
        var repoRoot = McpInstanceResolver.GetEffectiveMcpValue(_configuration, instanceName: null, "RepoRoot");
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            // Resolve relative paths against ContentRoot (not CWD) so the synthesized
            // workspace path matches what token seeding (NormalizeWorkspacePathForToken)
            // stores. In test hosts CWD can diverge from ContentRoot.
            var absolute = ResolveRepoRootWorkspacePath(repoRoot, _env.ContentRootPath, _pathNormalizer);
            if (!configured.Any(w => string.Equals(NormalizePath(w.WorkspacePath), absolute, StringComparison.OrdinalIgnoreCase)))
            {
                var todoRel = McpInstanceResolver.GetEffectiveMcpValue(_configuration, instanceName: null, "TodoFilePath");
                configured.Insert(0, new WorkspaceConfigEntry
                {
                    WorkspacePath = absolute,
                    Name = DeriveNameFromPath(absolute),
                    TodoPath = string.IsNullOrWhiteSpace(todoRel) ? DefaultTodoPath : todoRel,
                    IsPrimary = true,
                    IsEnabled = true,
                });
            }
        }

        return configured;
    }

    private async Task WriteAllAsync(List<WorkspaceConfigEntry> workspaces, CancellationToken ct)
    {
        var path = ResolveAppsettingsPath();
        if (path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
        {
            await WriteAllYamlAsync(path, workspaces, ct).ConfigureAwait(false);
        }
        else
        {
            var jsonText = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            var doc = JsonNode.Parse(jsonText, new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
            var section = ProductSettingsDocument.SelectJsonSection(doc);
            section["Workspaces"] = JsonSerializer.SerializeToNode(workspaces, McpServicesJsonContext.Default.ListWorkspaceConfigEntry);
            await File.WriteAllTextAsync(path, doc.ToJsonString(s_jsonOptions), ct).ConfigureAwait(false);
        }

        if (_configuration is IConfigurationRoot root)
            root.Reload();
    }

    private static async Task WriteAllYamlAsync(string path, List<WorkspaceConfigEntry> workspaces, CancellationToken ct)
    {
        var yamlText = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
            .Build();

        var data = deserializer.Deserialize<Dictionary<string, object>>(yamlText) ?? new Dictionary<string, object>();
        var section = ProductSettingsDocument.SelectYamlSection(data);
        section["Workspaces"] = workspaces;
        var output = serializer.Serialize(data);
        await File.WriteAllTextAsync(path, output, ct).ConfigureAwait(false);
    }

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Resolves the path to <c>appsettings.yaml</c> or <c>appsettings.json</c>, preferring content-root
    /// configuration before falling back to the application base directory.
    /// </summary>
    internal string ResolveAppsettingsPath()
    {
        var contentRoot = _env.ContentRootPath;
        var baseDir = AppContext.BaseDirectory;

        var yamlContentRoot = Path.Combine(contentRoot, "appsettings.yaml");
        if (File.Exists(yamlContentRoot)) return yamlContentRoot;

        var jsonContentRoot = Path.Combine(contentRoot, "appsettings.json");
        if (File.Exists(jsonContentRoot)) return jsonContentRoot;

        var yamlBaseDir = Path.Combine(baseDir, "appsettings.yaml");
        if (File.Exists(yamlBaseDir)) return yamlBaseDir;

        var jsonBaseDir = Path.Combine(baseDir, "appsettings.json");
        if (File.Exists(jsonBaseDir)) return jsonBaseDir;

        return jsonContentRoot; // fallback — will throw a clear error on read
    }

    private string DeriveNameFromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "workspace";

        // TR-MCP-FED-PATH-001: split on the path's own separators; a bare root has no leaf.
        var name = _pathNormalizer.GetLeafName(path);
        return string.IsNullOrWhiteSpace(name) || name == _pathNormalizer.Normalize(path) ? "workspace" : name;
    }

    /// <summary>
    /// TR-MCP-FED-PATH-001: canonical workspace identity by path syntax. The result is always
    /// absolute: host-native paths are resolved against the host and foreign-platform paths are
    /// already absolute in their own syntax.
    /// </summary>
    private string NormalizePath(string path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : _pathNormalizer.Normalize(path);

    /// <summary>
    /// FR-MCP-PATHNORM-001 (plan P1.4d): canonical path of the implicit RepoRoot workspace. An absolute
    /// RepoRoot is used as given; a relative one resolves under the content root (not the process
    /// working directory), so it matches token seeding and configured entries.
    /// </summary>
    internal static string ResolveRepoRootWorkspacePath(
        string repoRoot,
        string contentRootPath,
        IWorkspacePathNormalizer normalizer)
    {
        ArgumentNullException.ThrowIfNull(normalizer);
        return normalizer.Combine(contentRootPath, repoRoot.Trim());
    }

    private string? NormalizeOptionalPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : _pathNormalizer.Normalize(path);

    /// <summary>Returns null when the prompt value is empty/whitespace or matches the built-in default.</summary>
    private static string? StripIfDefault(string promptName, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return TodoPromptDefaults.IsDefault(promptName, value) ? null : value.Trim();
    }

    private static List<string>? NormalizePolicyList(List<string>? source, bool toUpperInvariant = false)
    {
        if (source is null)
            return null;

        var comparer = toUpperInvariant ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var seen = new HashSet<string>(comparer);
        var normalized = new List<string>(source.Count);

        foreach (var value in source)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            var candidate = value.Trim();
            if (toUpperInvariant)
                candidate = candidate.ToUpperInvariant();

            if (seen.Add(candidate))
                normalized.Add(candidate);
        }

        return normalized;
    }

    private WorkspaceConfigEntry CreateConfigEntry(WorkspaceCreateRequest request, string normalized)
    {
        var now = DateTimeOffset.UtcNow;
        return new WorkspaceConfigEntry
        {
            WorkspacePath = normalized,
            Name = !string.IsNullOrWhiteSpace(request.Name) ? request.Name.Trim() : DeriveNameFromPath(normalized),
            TodoPath = !string.IsNullOrWhiteSpace(request.TodoPath) ? request.TodoPath.Trim() : DefaultTodoPath,
            DataDirectory = NormalizeOptionalPath(request.DataDirectory),
            TunnelProvider = string.IsNullOrWhiteSpace(request.TunnelProvider) ? null : request.TunnelProvider.Trim(),
            RunAs = string.IsNullOrWhiteSpace(request.RunAs) ? null : request.RunAs.Trim(),
            PromptTemplate = string.IsNullOrWhiteSpace(request.PromptTemplate) ? null : request.PromptTemplate.Trim(),
            StatusPrompt = StripIfDefault(nameof(TodoPromptDefaults.StatusPrompt), request.StatusPrompt),
            ImplementPrompt = StripIfDefault(nameof(TodoPromptDefaults.ImplementPrompt), request.ImplementPrompt),
            PlanPrompt = StripIfDefault(nameof(TodoPromptDefaults.PlanPrompt), request.PlanPrompt),
            BannedLicenses = NormalizePolicyList(request.BannedLicenses),
            BannedCountriesOfOrigin = NormalizePolicyList(request.BannedCountriesOfOrigin, toUpperInvariant: true),
            BannedOrganizations = NormalizePolicyList(request.BannedOrganizations),
            BannedIndividuals = NormalizePolicyList(request.BannedIndividuals),
            IsPrimary = request.IsPrimary,
            IsEnabled = request.IsEnabled,
            CurrentRequirementLayerKey = "layer-1",
            DateTimeCreated = now,
            DateTimeModified = now,
        };
    }

    private WorkspaceEntity ToEntity(WorkspaceConfigEntry entry)
    {
        var normalized = NormalizePath(entry.WorkspacePath);
        var created = entry.DateTimeCreated == default ? DateTimeOffset.UtcNow : entry.DateTimeCreated;
        var modified = entry.DateTimeModified == default ? created : entry.DateTimeModified;
        return new WorkspaceEntity
        {
            WorkspaceId = normalized,
            WorkspacePath = normalized,
            Name = string.IsNullOrWhiteSpace(entry.Name) ? DeriveNameFromPath(normalized) : entry.Name,
            TodoPath = string.IsNullOrWhiteSpace(entry.TodoPath) ? DefaultTodoPath : entry.TodoPath,
            DataDirectory = string.IsNullOrWhiteSpace(entry.DataDirectory) ? null : entry.DataDirectory,
            TunnelProvider = string.IsNullOrWhiteSpace(entry.TunnelProvider) ? null : entry.TunnelProvider,
            RunAs = string.IsNullOrWhiteSpace(entry.RunAs) ? null : entry.RunAs,
            IsPrimary = entry.IsPrimary,
            IsEnabled = entry.IsEnabled,
            PromptTemplate = string.IsNullOrWhiteSpace(entry.PromptTemplate) ? null : entry.PromptTemplate,
            StatusPrompt = string.IsNullOrWhiteSpace(entry.StatusPrompt) ? null : entry.StatusPrompt,
            ImplementPrompt = string.IsNullOrWhiteSpace(entry.ImplementPrompt) ? null : entry.ImplementPrompt,
            PlanPrompt = string.IsNullOrWhiteSpace(entry.PlanPrompt) ? null : entry.PlanPrompt,
            BannedItems = BuildBannedItems(
                normalized,
                entry.BannedLicenses,
                entry.BannedCountriesOfOrigin,
                entry.BannedOrganizations,
                entry.BannedIndividuals),
            AgentPath = string.IsNullOrWhiteSpace(entry.AgentPath) ? null : entry.AgentPath,
            CurrentRequirementLayerKey = string.IsNullOrWhiteSpace(entry.CurrentRequirementLayerKey) ? "layer-1" : entry.CurrentRequirementLayerKey,
            DateTimeCreated = created,
            DateTimeModified = modified,
        };
    }

    private static WorkspaceConfigEntry ToConfigEntry(WorkspaceEntity entity)
    {
        return new WorkspaceConfigEntry
        {
            WorkspacePath = entity.WorkspacePath,
            Name = entity.Name,
            TodoPath = entity.TodoPath,
            DataDirectory = entity.DataDirectory,
            TunnelProvider = entity.TunnelProvider,
            RunAs = entity.RunAs,
            IsPrimary = entity.IsPrimary,
            IsEnabled = entity.IsEnabled,
            PromptTemplate = entity.PromptTemplate,
            StatusPrompt = entity.StatusPrompt,
            ImplementPrompt = entity.ImplementPrompt,
            PlanPrompt = entity.PlanPrompt,
            BannedLicenses = GetBanned(entity, BannedLicenseCategory),
            BannedCountriesOfOrigin = GetBanned(entity, BannedCountryCategory),
            BannedOrganizations = GetBanned(entity, BannedOrganizationCategory),
            BannedIndividuals = GetBanned(entity, BannedIndividualCategory),
            AgentPath = entity.AgentPath,
            CurrentRequirementLayerKey = string.IsNullOrWhiteSpace(entity.CurrentRequirementLayerKey) ? "layer-1" : entity.CurrentRequirementLayerKey,
            DateTimeCreated = entity.DateTimeCreated,
            DateTimeModified = entity.DateTimeModified,
        };
    }

    private void ApplyConfigEntry(WorkspaceEntity entity, WorkspaceConfigEntry entry)
    {
        entity.WorkspaceId = NormalizePath(entry.WorkspacePath);
        entity.WorkspacePath = NormalizePath(entry.WorkspacePath);
        entity.Name = entry.Name;
        entity.TodoPath = entry.TodoPath;
        entity.DataDirectory = entry.DataDirectory;
        entity.TunnelProvider = entry.TunnelProvider;
        entity.RunAs = entry.RunAs;
        entity.IsPrimary = entry.IsPrimary;
        entity.IsEnabled = entry.IsEnabled;
        entity.PromptTemplate = entry.PromptTemplate;
        entity.StatusPrompt = entry.StatusPrompt;
        entity.ImplementPrompt = entry.ImplementPrompt;
        entity.PlanPrompt = entry.PlanPrompt;
        SetBanned(entity, BannedLicenseCategory, entry.BannedLicenses);
        SetBanned(entity, BannedCountryCategory, entry.BannedCountriesOfOrigin);
        SetBanned(entity, BannedOrganizationCategory, entry.BannedOrganizations);
        SetBanned(entity, BannedIndividualCategory, entry.BannedIndividuals);
        entity.AgentPath = entry.AgentPath;
        entity.CurrentRequirementLayerKey = string.IsNullOrWhiteSpace(entry.CurrentRequirementLayerKey) ? "layer-1" : entry.CurrentRequirementLayerKey;
        entity.DateTimeCreated = entry.DateTimeCreated == default ? entity.DateTimeCreated : entry.DateTimeCreated;
        entity.DateTimeModified = DateTimeOffset.UtcNow;
    }

    private void ApplyUpdate(WorkspaceEntity entity, WorkspaceUpdateRequest request, string normalized)
    {
        if (request.Name is not null)
            entity.Name = string.IsNullOrWhiteSpace(request.Name) ? DeriveNameFromPath(normalized) : request.Name.Trim();
        if (request.TodoPath is not null)
            entity.TodoPath = string.IsNullOrWhiteSpace(request.TodoPath) ? DefaultTodoPath : request.TodoPath.Trim();
        if (request.TunnelProvider is not null)
            entity.TunnelProvider = string.IsNullOrWhiteSpace(request.TunnelProvider) ? null : request.TunnelProvider.Trim();
        if (request.RunAs is not null)
            entity.RunAs = string.IsNullOrWhiteSpace(request.RunAs) ? null : request.RunAs.Trim();
        if (request.DataDirectory is not null)
            entity.DataDirectory = NormalizeOptionalPath(request.DataDirectory);
        if (request.IsPrimary is not null)
            entity.IsPrimary = request.IsPrimary.Value;
        if (request.IsEnabled is not null)
            entity.IsEnabled = request.IsEnabled.Value;
        if (request.PromptTemplate is not null)
            entity.PromptTemplate = string.IsNullOrWhiteSpace(request.PromptTemplate) ? null : request.PromptTemplate.Trim();
        if (request.StatusPrompt is not null)
            entity.StatusPrompt = StripIfDefault(nameof(TodoPromptDefaults.StatusPrompt), request.StatusPrompt);
        if (request.ImplementPrompt is not null)
            entity.ImplementPrompt = StripIfDefault(nameof(TodoPromptDefaults.ImplementPrompt), request.ImplementPrompt);
        if (request.PlanPrompt is not null)
            entity.PlanPrompt = StripIfDefault(nameof(TodoPromptDefaults.PlanPrompt), request.PlanPrompt);
        if (request.BannedLicenses is not null)
            SetBanned(entity, BannedLicenseCategory, NormalizePolicyList(request.BannedLicenses));
        if (request.BannedCountriesOfOrigin is not null)
            SetBanned(entity, BannedCountryCategory, NormalizePolicyList(request.BannedCountriesOfOrigin, toUpperInvariant: true));
        if (request.BannedOrganizations is not null)
            SetBanned(entity, BannedOrganizationCategory, NormalizePolicyList(request.BannedOrganizations));
        if (request.BannedIndividuals is not null)
            SetBanned(entity, BannedIndividualCategory, NormalizePolicyList(request.BannedIndividuals));

        entity.DateTimeModified = DateTimeOffset.UtcNow;
    }

    private const string BannedLicenseCategory = "License";
    private const string BannedCountryCategory = "Country";
    private const string BannedOrganizationCategory = "Organization";
    private const string BannedIndividualCategory = "Individual";

    private static List<WorkspaceBannedItemEntity> BuildBannedItems(
        string workspaceId,
        List<string>? licenses,
        List<string>? countries,
        List<string>? organizations,
        List<string>? individuals)
    {
        var items = new List<WorkspaceBannedItemEntity>();
        AddBanned(items, workspaceId, BannedLicenseCategory, licenses);
        AddBanned(items, workspaceId, BannedCountryCategory, countries);
        AddBanned(items, workspaceId, BannedOrganizationCategory, organizations);
        AddBanned(items, workspaceId, BannedIndividualCategory, individuals);
        return items;
    }

    private static void AddBanned(List<WorkspaceBannedItemEntity> items, string workspaceId, string category, List<string>? values)
    {
        if (values is null || values.Count == 0)
            return;
        for (var i = 0; i < values.Count; i++)
        {
            items.Add(new WorkspaceBannedItemEntity
            {
                WorkspaceId = workspaceId,
                Category = category,
                Ordinal = i,
                Value = values[i],
            });
        }
    }

    private static List<string>? GetBanned(WorkspaceEntity entity, string category)
    {
        var values = entity.BannedItems
            .Where(i => string.Equals(i.Category, category, StringComparison.Ordinal))
            .OrderBy(i => i.Ordinal)
            .Select(i => i.Value)
            .ToList();
        return values.Count > 0 ? values : null;
    }

    // Replaces the whole category: removes existing rows (EF deletes the orphans on a tracked,
    // Include-loaded entity) and re-adds the new values with fresh ordinals.
    private static void SetBanned(WorkspaceEntity entity, string category, List<string>? values)
    {
        entity.BannedItems.RemoveAll(i => string.Equals(i.Category, category, StringComparison.Ordinal));
        AddBanned(entity.BannedItems, entity.WorkspaceId, category, values);
    }

    private async Task<WorkspaceDto> ToDtoAsync(WorkspaceEntity entity, CancellationToken ct)
    {
        return await ToDtoAsync(ToConfigEntry(entity), ct).ConfigureAwait(false);
    }

    private async Task<WorkspaceDto> ToDtoAsync(WorkspaceConfigEntry e, CancellationToken ct)
    {
        var dto = new WorkspaceDto
        {
            WorkspacePath = e.WorkspacePath,
            Name = e.Name,
            TodoPath = e.TodoPath,
            DataDirectory = string.IsNullOrWhiteSpace(e.DataDirectory) ? null : e.DataDirectory,
            TunnelProvider = string.IsNullOrWhiteSpace(e.TunnelProvider) ? null : e.TunnelProvider,
            IsPrimary = e.IsPrimary,
            IsEnabled = e.IsEnabled,
            DateTimeCreated = e.DateTimeCreated,
            DateTimeModified = e.DateTimeModified,
            RunAs = string.IsNullOrWhiteSpace(e.RunAs) ? null : e.RunAs,
            PromptTemplate = string.IsNullOrWhiteSpace(e.PromptTemplate) ? null : e.PromptTemplate,
            StatusPrompt = e.StatusPrompt ?? TodoPromptDefaults.StatusPrompt,
            ImplementPrompt = e.ImplementPrompt ?? TodoPromptDefaults.ImplementPrompt,
            PlanPrompt = e.PlanPrompt ?? TodoPromptDefaults.PlanPrompt,
            BannedLicenses = NormalizePolicyList(e.BannedLicenses) ?? [],
            BannedCountriesOfOrigin = NormalizePolicyList(e.BannedCountriesOfOrigin, toUpperInvariant: true) ?? [],
            BannedOrganizations = NormalizePolicyList(e.BannedOrganizations) ?? [],
            BannedIndividuals = NormalizePolicyList(e.BannedIndividuals) ?? [],
            GitRemoteUrl = await GetGitRemoteUrlAsync(e.WorkspacePath, ct).ConfigureAwait(false),
            AgentPath = string.IsNullOrWhiteSpace(e.AgentPath) ? null : e.AgentPath,
            CurrentRequirementLayerKey = string.IsNullOrWhiteSpace(e.CurrentRequirementLayerKey) ? "layer-1" : e.CurrentRequirementLayerKey,
        };
        return dto;
    }

    private async Task<string?> GetGitRemoteUrlAsync(string workspacePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(workspacePath) || !Directory.Exists(workspacePath))
            return null;

        try
        {
            // Use IProcessRunner to call: git -C <path> config --get remote.origin.url
            var request = new ProcessRunRequest("git", $"-C \"{workspacePath}\" config --get remote.origin.url");

            var result = await _processRunner.RunAsync(request, ct).ConfigureAwait(false);
            if (result.ExitCode != 0)
                return null;

            return result.Stdout?.Trim();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to resolve git remote URL for workspace {Path}", workspacePath);
            return null;
        }
    }

    private async Task PublishChangeSafeAsync(string action, string entityId, CancellationToken ct)
    {
        if (_eventBus is null)
            return;

        try
        {
            await _eventBus.PublishAsync(
                new ChangeEvent
                {
                    Category = ChangeEventCategories.Workspace,
                    Action = action,
                    EntityId = entityId,
                    ResourceUri = $"mcp://workspace/workspace/{entityId}",
                },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed publishing workspace change event for {EntityId}", entityId);
        }
    }
}

/// <summary>Workspace entry as stored in <c>appsettings.json</c> under <c>Mcp:Workspaces</c>.</summary>
public sealed class WorkspaceConfigEntry
{
    /// <summary>Absolute path to the workspace root folder (primary key).</summary>
    public string WorkspacePath { get; set; } = string.Empty;

    /// <summary>Human-readable workspace name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Relative path to the todo file within the workspace.</summary>
    public string TodoPath { get; set; } = "docs/todo.yaml";

    /// <summary>
    /// Override directory for <c>mcp.db</c> and related data files.
    /// Null = <see cref="WorkspacePath"/> is used as the data directory.
    /// </summary>
    public string? DataDirectory { get; set; }

    /// <summary>Tunnel provider key (ngrok, cloudflare, frp) or null if disabled.</summary>
    public string? TunnelProvider { get; set; }

    /// <summary>Identity for child process (null = current Windows user).</summary>
    public string? RunAs { get; set; }

    /// <summary>
    /// GitHub personal access token or OAuth token passed as <c>GH_TOKEN</c> to
    /// the Copilot CLI process. Required when the service runs as a system account
    /// that cannot access the user's Windows keyring. Null = default auth discovery.
    /// </summary>
    public string? GitHubToken { get; set; }

    /// <summary>
    /// When true, this workspace is the primary instance — the host process serves it directly
    /// and no child app is spun up.
    /// </summary>
    public bool IsPrimary { get; set; }

    /// <summary>
    /// When false, the workspace is skipped during auto-start. Default: true.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Optional markdown prompt template appended to the global marker prompt for this workspace.
    /// Supports <c>{baseUrl}</c> placeholder. When <see langword="null"/>, only the global prompt is used.
    /// </summary>
    public string? PromptTemplate { get; set; }

    /// <summary>Override for the Copilot status prompt. Null = use built-in default.</summary>
    public string? StatusPrompt { get; set; }

    /// <summary>Override for the Copilot implement prompt. Null = use built-in default.</summary>
    public string? ImplementPrompt { get; set; }

    /// <summary>Override for the Copilot plan prompt. Null = use built-in default.</summary>
    public string? PlanPrompt { get; set; }

    /// <summary>SPDX license identifiers banned in this workspace (e.g. "GPL-3.0", "AGPL-3.0").</summary>
    public List<string>? BannedLicenses { get; set; }

    /// <summary>ISO 3166-1 alpha-2 country codes banned as dependency origin (e.g. "CN", "RU").</summary>
    public List<string>? BannedCountriesOfOrigin { get; set; }

    /// <summary>Organization/company names whose code and libraries are banned.</summary>
    public List<string>? BannedOrganizations { get; set; }

    /// <summary>Individual names/handles whose code and libraries are banned.</summary>
    public List<string>? BannedIndividuals { get; set; }

    /// <summary>
    /// Absolute path to the Copilot CLI agent executable.
    /// Null = use the default (<c>copilot</c>).
    /// </summary>
    public string? AgentPath { get; set; }

    /// <summary>FR-MCP-WORKSPACE-LAYER-001: current requirement scope layer key.</summary>
    public string CurrentRequirementLayerKey { get; set; } = "layer-1";

    /// <summary>When the workspace was registered.</summary>
    public DateTimeOffset DateTimeCreated { get; set; }

    /// <summary>When the workspace was last updated.</summary>
    public DateTimeOffset DateTimeModified { get; set; }
}
