using System.Globalization;
using System.Text.RegularExpressions;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>
/// EF-backed implementation of <see cref="IMemoryService"/>.
/// </summary>
public sealed partial class MemoryService : IMemoryService
{
    private static readonly string[] AllQueryFilters = ["Workspace", "SoftDelete"];

    private readonly McpDbContext _db;
    private readonly ILogger<MemoryService> _logger;

    /// <summary>Opens a project scope independently of the host context used by operational memory services.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite.</remarks>
    private readonly IServiceScopeFactory? _scopeFactory;

    /// <summary>FR-MCP-MEMORY-001: the clock that stamps a memory's creation, update and removal times.</summary>
    /// <remarks>2026-11-05, FR-MCP-MEMORY-001; TR-MCP-USECASE-018 AC-006: this entry documents the field, added on 2026-11-03 with the constructor that takes a clock (the sibling sweep of hostile validation round 10 finding R10-F3), because the ninth holistic read before hostile validation round 13 (finding e1; MEMORY-FACT-008) found it without XML documentation.</remarks>
    private readonly TimeProvider _timeProvider;

    /// <summary>Initializes a new instance of the <see cref="MemoryService"/> class that stamps times from the system clock.</summary>
    /// <param name="db">The database context.</param>
    /// <param name="logger">The logger.</param>
    /// <remarks>2026-11-03, FR-MCP-MEMORY-001 (criterion "A memory record has ... created/updated timestamps"); TR-MCP-USECASE-018 AC-006 (appended): now delegates to the constructor that takes a clock, passing the system clock, so existing callers keep their behavior.</remarks>
    public MemoryService(McpDbContext db, ILogger<MemoryService> logger)
        : this(db, logger, TimeProvider.System)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MemoryService"/> class that stamps times from <paramref name="timeProvider"/>.</summary>
    /// <param name="db">The database context.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock that stamps a memory's creation, update and removal times.</param>
    /// <param name="scopeFactory">A scope factory for authored requests from the enrolled host.</param>
    /// <remarks>
    /// <list type="table">
    /// <listheader><term>Date</term><description>Requirements; AC; change and reason</description></listheader>
    /// <item><term>2026-11-03</term><description>FR-MCP-MEMORY-001 (criterion "A memory record has ... created/updated timestamps"); FR-MCP-MEMORY-002 (criteria "Add creates a memory and returns ... timestamps" and "Update replaces raw text, increments version"); TR-MCP-USECASE-018 AC-006 (appended "This covers every recorded time a unit test checks, including the creation and update times a service stamps on a record it stores"): added, so a unit test can supply scripted times instead of sleeping to separate two stamps, because the sibling sweep before round 11 of hostile validation round 10 finding R10-F3 found MemoryModelTests.Timestamps_CreateAndUpdate sleeping (operator 2026-11-03: "don't gate on me between rounds").</description></item>
    /// </list>
    /// </remarks>
    public MemoryService(McpDbContext db, ILogger<MemoryService> logger, TimeProvider timeProvider, IServiceScopeFactory? scopeFactory = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _db = db;
        _logger = logger;
        _timeProvider = timeProvider;
        _scopeFactory = scopeFactory;
    }

    /// <inheritdoc />
    /// <remarks>2026-11-03, FR-MCP-MEMORY-002 (criterion "Add creates a memory and returns ... timestamps"); TR-MCP-USECASE-018 AC-006 (appended): the creation and update times come from one reading of the service's clock instead of DateTimeOffset.UtcNow (sibling sweep before round 11 of hostile validation round 10 finding R10-F3).</remarks>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite and TR-MCP-FEDERATION-011.
    /// Store portable memory with its version under the admitted project lease and log activity to control storage.</remarks>
    public async Task<MemoryMutationResult> AddAsync(MemoryAddRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var category = NormalizeCategory(request.Category);
        if (category is null)
            return Validation("Memory category is required.");

        if (string.IsNullOrWhiteSpace(request.Text) && string.IsNullOrWhiteSpace(request.Content))
            return Validation("Memory text is required.");

        if (!Enum.IsDefined(request.Scope))
            return Validation("Memory scope must be Global or Workspace.");

        var content = string.IsNullOrWhiteSpace(request.Content) ? request.Text : request.Content;
        if (MemoryPolicy.RejectsSecrets(content) || MemoryPolicy.RejectsSecrets(request.Text))
            return Validation("Memory content matches a rejected secret pattern.");

        if (request.Title is { Length: > MemoryLimits.MaxTitleLength })
            return Validation("Title exceeds the configured maximum length.");
        if (content.Length > MemoryLimits.MaxContentLength)
            return Validation("Content exceeds the configured maximum length.");
        if (request.Tags is not null && request.Tags.Any(tag => tag is { Length: > MemoryLimits.MaxTagLength }))
            return Validation("Tag exceeds the configured maximum length.");
        if (request.Confidence is < 0 or > 1)
            return Validation("Confidence must be in [0,1].");
        if (!string.IsNullOrWhiteSpace(request.Type)
            && !MemoryLimits.AllowedTypes.Contains(request.Type.Trim()))
        {
            return Validation("Type is not an allowed memory type.");
        }

        await using var projectScope = OpenProjectScope();
        var projectDb = projectScope?.ServiceProvider.GetRequiredService<McpDbContext>();
        var db = request.Scope == MemoryScope.Workspace ? projectDb ?? _db : _db;
        var workspaceId = ResolveWorkspaceId(request.Scope, db);
        if (request.Scope == MemoryScope.Workspace && workspaceId is null)
            return Validation("Workspace memory requires an active workspace.");

        var id = string.IsNullOrWhiteSpace(request.Id)
            ? await GenerateNextIdAsync(category, projectDb, cancellationToken).ConfigureAwait(false)
            : NormalizeId(request.Id);
        if (!IsValidMemoryId(id))
            return Validation("Memory id must match MEMORY-{CATEGORY}-{NNN}.");

        var duplicate = await _db.Memories
            .IgnoreQueryFilters()
            .AnyAsync(memory => memory.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (!duplicate && projectDb is not null)
            duplicate = await projectDb.Memories.IgnoreQueryFilters().AnyAsync(memory => memory.Id == id, cancellationToken).ConfigureAwait(false);
        if (duplicate)
            return new MemoryMutationResult(false, $"Memory '{id}' already exists.", FailureKind: MemoryMutationFailureKind.Conflict);

        var now = _timeProvider.GetUtcNow();
        var entity = new MemoryEntity
        {
            Id = id,
            Category = category,
            Scope = ToEntityScope(request.Scope),
            WorkspaceId = workspaceId,
            Text = string.IsNullOrWhiteSpace(request.Text) ? content : request.Text,
            Version = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            UpdatedBy = NormalizeOptional(request.UpdatedBy),
            Title = NormalizeOptional(request.Title),
            Summary = NormalizeOptional(request.Summary),
            Content = content,
            Type = NormalizeOptional(request.Type),
            Tags = MemoryLayerMapper.SerializeTags(request.Tags),
            Confidence = request.Confidence ?? MemoryLimits.DefaultConfidence,
            SourceKind = NormalizeOptional(request.SourceKind),
            SourceRef = NormalizeOptional(request.SourceRef),
            CreatedBy = NormalizeOptional(request.CreatedBy),
            EmbeddingStatus = "pending",
        };

        db.Memories.Add(entity);
        await SaveMemoryAsync(db, entity, recordVersion: true, cancellationToken).ConfigureAwait(false);
        await MemorySessionLogHook.TryAppendAsync(_db, entity.Id, "memory_add", cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Memory created: {MemoryId} ({Scope})", entity.Id, entity.Scope);
        return new MemoryMutationResult(true, Memory: MemoryLayerMapper.ToItem(entity));
    }

    /// <inheritdoc />
    public async Task<MemoryQueryResult> ListAsync(MemoryListRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var projectScope = OpenProjectScope();
        var projectDb = projectScope?.ServiceProvider.GetRequiredService<McpDbContext>();
        var category = NormalizeCategory(request.Category);
        var rows = projectDb is null
            ? await QueryMemories(_db, request.Scope, category).ToListAsync(cancellationToken).ConfigureAwait(false)
            : await ListEnrolledMemoriesAsync(projectDb, request.Scope, category, cancellationToken).ConfigureAwait(false);

        var keyword = NormalizeOptional(request.Keyword);

        if (keyword is not null)
        {
            var lowered = keyword.ToLowerInvariant();
            rows = rows.Where(memory =>
                    memory.Id.ToLowerInvariant().Contains(lowered, StringComparison.Ordinal)
                    || memory.Category.ToLowerInvariant().Contains(lowered, StringComparison.Ordinal)
                    || memory.Text.ToLowerInvariant().Contains(lowered, StringComparison.Ordinal)
                    || (memory.Title ?? string.Empty).ToLowerInvariant().Contains(lowered, StringComparison.Ordinal)
                    || MemoryLayerMapper.EffectiveContent(memory).ToLowerInvariant().Contains(lowered, StringComparison.Ordinal))
                .ToList();
        }

        var items = rows.Select(MemoryLayerMapper.ToItem).ToList();
        return new MemoryQueryResult(items, items.Count);
    }

    /// <inheritdoc />
    public async Task<MemoryItem?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var normalizedId = NormalizeId(id);
        if (!IsValidMemoryId(normalizedId))
            return null;

        await using var projectScope = OpenProjectScope();
        var projectDb = projectScope?.ServiceProvider.GetRequiredService<McpDbContext>();
        var (_, entity) = await FindVisibleMemoryAsync(projectDb, normalizedId, asTracking: false, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : MemoryLayerMapper.ToItem(entity);
    }

    /// <inheritdoc />
    /// <remarks>2026-11-03, FR-MCP-MEMORY-002 (criterion "Update replaces raw text, increments version"); TR-MCP-USECASE-018 AC-006 (appended): the update time comes from the service's clock instead of DateTimeOffset.UtcNow, and the creation time is kept (sibling sweep before round 11 of hostile validation round 10 finding R10-F3).</remarks>
    public async Task<MemoryMutationResult> UpdateAsync(string id, MemoryUpdateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedId = NormalizeId(id);
        if (!IsValidMemoryId(normalizedId))
            return Validation("Memory id must match MEMORY-{CATEGORY}-{NNN}.");

        await using var projectScope = OpenProjectScope();
        var projectDb = projectScope?.ServiceProvider.GetRequiredService<McpDbContext>();
        var (db, entity) = await FindVisibleMemoryAsync(projectDb, normalizedId, asTracking: true, cancellationToken).ConfigureAwait(false);
        if (entity is null)
            return new MemoryMutationResult(false, $"Memory '{normalizedId}' not found.", FailureKind: MemoryMutationFailureKind.NotFound);

        if (projectDb is not null && request.Scope is { } requestedScope && Enum.IsDefined(requestedScope) &&
            entity.Scope != ToEntityScope(requestedScope))
        {
            return Validation("Memory scope cannot change across the enrolled project and host stores.");
        }

        if (request.Category is not null)
        {
            var category = NormalizeCategory(request.Category);
            if (category is null)
                return Validation("Memory category cannot be empty.");
            entity.Category = category;
        }

        if (request.Scope is not null)
        {
            if (!Enum.IsDefined(request.Scope.Value))
                return Validation("Memory scope must be Global or Workspace.");

            var workspaceId = ResolveWorkspaceId(request.Scope.Value, db);
            if (request.Scope.Value == MemoryScope.Workspace && workspaceId is null)
                return Validation("Workspace memory requires an active workspace.");

            entity.Scope = ToEntityScope(request.Scope.Value);
            entity.WorkspaceId = workspaceId;
        }

        var contentChanged = false;
        if (request.Text is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Text))
                return Validation("Memory text cannot be empty.");
            if (MemoryPolicy.RejectsSecrets(request.Text))
                return Validation("Memory content matches a rejected secret pattern.");
            entity.Text = request.Text;
            entity.Content = request.Text;
            contentChanged = true;
        }

        if (request.Content is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Content))
                return Validation("Memory content cannot be empty.");
            if (MemoryPolicy.RejectsSecrets(request.Content))
                return Validation("Memory content matches a rejected secret pattern.");
            entity.Content = request.Content;
            entity.Text = request.Content;
            contentChanged = true;
        }

        if (request.Title is not null)
        {
            if (request.Title.Length > MemoryLimits.MaxTitleLength)
                return Validation("Title exceeds the configured maximum length.");
            entity.Title = NormalizeOptional(request.Title);
        }

        if (request.Summary is not null)
            entity.Summary = NormalizeOptional(request.Summary);

        if (request.Type is not null)
        {
            if (!MemoryLimits.AllowedTypes.Contains(request.Type.Trim()))
                return Validation("Type is not an allowed memory type.");
            entity.Type = NormalizeOptional(request.Type);
        }

        if (request.Tags is not null)
        {
            if (request.Tags.Any(tag => tag is { Length: > MemoryLimits.MaxTagLength }))
                return Validation("Tag exceeds the configured maximum length.");
            entity.Tags = MemoryLayerMapper.SerializeTags(request.Tags);
        }

        if (request.Confidence is not null)
        {
            if (request.Confidence is < 0 or > 1)
                return Validation("Confidence must be in [0,1].");
            entity.Confidence = request.Confidence;
        }

        if (request.SourceKind is not null)
            entity.SourceKind = NormalizeOptional(request.SourceKind);
        if (request.SourceRef is not null)
            entity.SourceRef = NormalizeOptional(request.SourceRef);

        entity.Version++;
        entity.UpdatedAtUtc = _timeProvider.GetUtcNow();
        if (request.UpdatedBy is not null)
            entity.UpdatedBy = NormalizeOptional(request.UpdatedBy);
        if (contentChanged)
            entity.EmbeddingStatus = "pending";

        await SaveMemoryAsync(db, entity, recordVersion: contentChanged, cancellationToken).ConfigureAwait(false);
        await MemorySessionLogHook.TryAppendAsync(_db, entity.Id, "memory_update", cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Memory updated: {MemoryId}", entity.Id);
        return new MemoryMutationResult(true, Memory: MemoryLayerMapper.ToItem(entity));
    }

    /// <inheritdoc />
    /// <remarks>2026-11-03, FR-MCP-MEMORY-002 (criterion "Remove soft-deletes a memory by ID"); TR-MCP-USECASE-018 AC-006 (appended): the removal time comes from the service's clock instead of DateTimeOffset.UtcNow, the same clock as the creation and update times (sibling sweep before round 11 of hostile validation round 10 finding R10-F3).</remarks>
    public async Task<MemoryMutationResult> RemoveAsync(string id, CancellationToken cancellationToken = default)
    {
        var normalizedId = NormalizeId(id);
        if (!IsValidMemoryId(normalizedId))
            return Validation("Memory id must match MEMORY-{CATEGORY}-{NNN}.");

        await using var projectScope = OpenProjectScope();
        var projectDb = projectScope?.ServiceProvider.GetRequiredService<McpDbContext>();
        var (db, entity) = await FindVisibleMemoryAsync(projectDb, normalizedId, asTracking: true, cancellationToken).ConfigureAwait(false);
        if (entity is null)
            return new MemoryMutationResult(false, $"Memory '{normalizedId}' not found.", FailureKind: MemoryMutationFailureKind.NotFound);

        var item = MemoryLayerMapper.ToItem(entity);
        var entry = db.Entry(entity);
        entry.Property<bool>("IsDeleted").CurrentValue = true;
        entry.Property<DateTimeOffset?>("DeletedAtUtc").CurrentValue = _timeProvider.GetUtcNow();
        entry.Property<string?>("DeletedBy").CurrentValue = "MemoryService";
        entry.Property<string?>("DeleteReason").CurrentValue = "memory_remove";
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await MemorySessionLogHook.TryAppendAsync(_db, entity.Id, "memory_remove", cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Memory removed: {MemoryId}", entity.Id);
        return new MemoryMutationResult(true, Memory: item);
    }

    /// <summary>Lists the active project's workspace memories alongside the host's global memories.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, TR-MCP-FEDERATION-011.</remarks>
    private async Task<List<MemoryEntity>> ListEnrolledMemoriesAsync(
        McpDbContext projectDb, MemoryScope? scope, string? category, CancellationToken cancellationToken)
    {
        var rows = new List<MemoryEntity>();
        if (scope is null or MemoryScope.Global)
            rows.AddRange(await QueryMemories(_db, MemoryScope.Global, category).ToListAsync(cancellationToken).ConfigureAwait(false));
        if (scope is null or MemoryScope.Workspace)
            rows.AddRange(await QueryMemories(projectDb, MemoryScope.Workspace, category).ToListAsync(cancellationToken).ConfigureAwait(false));
        return rows;
    }

    /// <summary>Applies the existing category, scope, and ordering to a single memory store.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, TR-MCP-FEDERATION-011.</remarks>
    private static IQueryable<MemoryEntity> QueryMemories(McpDbContext db, MemoryScope? scope, string? category)
    {
        var query = db.Memories.AsNoTracking();
        if (scope is not null)
        {
            var value = ToEntityScope(scope.Value);
            query = query.Where(memory => memory.Scope == value);
        }
        if (category is not null)
            query = query.Where(memory => memory.Category == category);
        return query.OrderBy(memory => memory.Scope == MemoryEntity.GlobalScope ? 0 : 1).ThenBy(memory => memory.Id);
    }

    /// <summary>Finds an authored record and its owning database, falling back to globally visible control memory.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, TR-MCP-FEDERATION-011.</remarks>
    private async Task<(McpDbContext Database, MemoryEntity? Memory)> FindVisibleMemoryAsync(
        McpDbContext? projectDb, string id, bool asTracking, CancellationToken cancellationToken)
    {
        IQueryable<MemoryEntity> control = asTracking ? _db.Memories : _db.Memories.AsNoTracking();
        if (projectDb is not null)
        {
            IQueryable<MemoryEntity> project = asTracking ? projectDb.Memories : projectDb.Memories.AsNoTracking();
            var local = await project.FirstOrDefaultAsync(memory => memory.Id == id &&
                memory.Scope == MemoryEntity.WorkspaceScope, cancellationToken).ConfigureAwait(false);
            if (local is not null)
                return (projectDb, local);
            control = control.Where(memory => memory.Scope == MemoryEntity.GlobalScope);
        }
        return (_db, await control.FirstOrDefaultAsync(memory => memory.Id == id, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Finds the next globally reserved ID for the category.</summary>
    /// <param name="category">The normalized category token.</param>
    /// <param name="projectDb">The enrolled project store when both namespaces are visible.</param>
    /// <param name="cancellationToken">The cancellation token for the database lookup.</param>
    /// <returns>The category-prefixed ID with at least three suffix digits.</returns>
    /// <remarks>2026-11-26, TR-MCP-MEMORY-003 (globally unique category IDs) and TEST-MCP-MEMORY-003:
    /// scan the fixed ASCII suffix grammar without a wall-clock deadline while retaining legacy reservations.</remarks>
    private async Task<string> GenerateNextIdAsync(string category, McpDbContext? projectDb, CancellationToken cancellationToken)
    {
        var prefix = $"MEMORY-{category}-";
        var ids = await _db.Memories
            .IgnoreQueryFilters(AllQueryFilters)
            .Where(memory => memory.Id.StartsWith(prefix))
            .Select(memory => memory.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (projectDb is not null)
        {
            ids.AddRange(await projectDb.Memories.IgnoreQueryFilters(AllQueryFilters)
                .Where(memory => memory.Id.StartsWith(prefix)).Select(memory => memory.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        var maximum = 0;
        foreach (var id in ids)
        {
            if (!id.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            var suffix = id.AsSpan(prefix.Length);
            // The previous end anchor also accepted a single final line feed on legacy IDs.
            if (!suffix.IsEmpty && suffix[^1] == '\n')
                suffix = suffix[..^1];

            if (suffix.IsEmpty || suffix.IndexOfAnyExceptInRange('0', '9') >= 0)
                continue;

            var reservation = int.Parse(suffix, NumberStyles.None, CultureInfo.InvariantCulture);
            maximum = Math.Max(maximum, reservation);
        }

        return $"{prefix}{maximum + 1:000}";
    }

    /// <summary>
    /// FR-MCP-MEMORY-001: Global memories have no workspace owner, including when the active
    /// context is empty or is the configured default workspace. Workspace memories use that context.
    /// </summary>
    private static string? ResolveWorkspaceId(MemoryScope scope, McpDbContext db)
    {
        return scope == MemoryScope.Global
            ? null
            : NormalizeOptional(db.CurrentWorkspaceId);
    }

    /// <summary>Creates a database scope only for a verified enrolled invocation.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite.</remarks>
    private AsyncServiceScope? OpenProjectScope()
    {
        if (FederationProjectRequest.Current is not { } request)
            return null;

        var scope = (_scopeFactory ?? throw new InvalidOperationException("The enrolled memory service requires a scope factory."))
            .CreateAsyncScope();
        request.Bind(scope.ServiceProvider.GetRequiredService<WorkspaceContext>());
        return scope;
    }

    /// <summary>Atomically saves project data and its authored history, preserving the standalone save order.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, TR-MCP-FEDERATION-011.</remarks>
    private static async Task SaveMemoryAsync(McpDbContext db, MemoryEntity entity, bool recordVersion, CancellationToken cancellationToken)
    {
        if (db.ProjectRoute is not null && recordVersion)
            await new MemoryCompetitiveOperations(db).TrackVersionAsync(entity, cancellationToken).ConfigureAwait(false);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (db.ProjectRoute is null && recordVersion)
            await new MemoryCompetitiveOperations(db).AppendVersionAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    private static MemoryMutationResult Validation(string error)
    {
        return new MemoryMutationResult(false, error, FailureKind: MemoryMutationFailureKind.Validation);
    }

    private static string NormalizeId(string? id)
    {
        return (id ?? string.Empty).Trim().ToUpperInvariant();
    }

    private static bool IsValidMemoryId(string id)
    {
        return MemoryIdRegex().IsMatch(id);
    }

    private static string? NormalizeCategory(string? category)
    {
        var trimmed = NormalizeOptional(category);
        if (trimmed is null)
            return null;

        var normalized = CategoryUnsafeCharactersRegex().Replace(trimmed.ToUpperInvariant(), "-").Trim('-');
        normalized = RepeatedHyphenRegex().Replace(normalized, "-");
        return normalized.Length == 0 ? null : normalized;
    }

    private static string? NormalizeOptional(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string ToEntityScope(MemoryScope scope)
    {
        return scope == MemoryScope.Global ? MemoryEntity.GlobalScope : MemoryEntity.WorkspaceScope;
    }

    private static MemoryItem ToItem(MemoryEntity entity) => MemoryLayerMapper.ToItem(entity);

    [GeneratedRegex("[^A-Z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex CategoryUnsafeCharactersRegex();

    [GeneratedRegex("-+", RegexOptions.CultureInvariant)]
    private static partial Regex RepeatedHyphenRegex();

    [GeneratedRegex("^MEMORY-[A-Z0-9]+(?:-[A-Z0-9]+)*-[0-9]{3,}$", RegexOptions.CultureInvariant)]
    private static partial Regex MemoryIdRegex();
}
