using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Data.Common;
using System.Text.Json;
using QBrainAi.Common.AgentCli;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage;

/// <summary>
/// TR-PLANNED-CORE-013: EF Core DbContext for MCP metadata and chunks.
/// FR-SUPPORT-010: SQLite storage for local MCP server.
/// TR-MCP-MT-003: Global query filter on WorkspaceId for multi-tenant data isolation.
/// </summary>
public sealed class McpDbContext : DbContext
{
    private readonly FederationProjectWriteJournal? _projectJournal;
    private readonly string _projectActor;
    private readonly FederationBranchEditToken? _projectEditToken;
    private string _workspaceId;

    /// <summary>TR-PLANNED-CORE-013: Constructor for DI with workspace context.</summary>
    [RequiresUnreferencedCode("EF Core DbContext construction is not trim-safe upstream; trimmed hosts must preserve the storage model or avoid EF-backed storage.")]
    public McpDbContext(
        DbContextOptions<McpDbContext> options, WorkspaceContext? workspaceContext = null,
        FederationProjectWriteJournal? projectJournal = null)
        : base(ApplyMigrationWarningPolicy(options))
    {
        ProjectRoute = workspaceContext?.ProjectRoute;
        _projectJournal = projectJournal;
        _projectActor = workspaceContext?.ProjectActor ?? nameof(McpDbContext);
        _projectEditToken = workspaceContext?.ProjectEditToken;
        _workspaceId = ProjectRoute?.ProjectId.ToString("D")
            ?? WorkspaceIdentity.CanonicalizeWorkspaceId(workspaceContext?.WorkspacePath);
        RegisterSqliteSessionLogHeaderDdl();
    }

    /// <summary>TR-MCP-TRIAGESCHEMA-001: registers Sqlite header-column ADD helper used by 20260818205751.</summary>
    private void RegisterSqliteSessionLogHeaderDdl()
    {
        var provider = Database.ProviderName ?? string.Empty;
        if (!provider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
            return;
        if (Database.GetDbConnection() is not SqliteConnection sqlite)
            return;
        SqliteSessionLogHeaderDdl.Register(sqlite);
    }

    /// <summary>The project and branch bound when the domain context was created.</summary>
    /// <remarks>2026-12-06: FR-MCP-174 ac-NodeWorksWithHubUnavailable; TR-MCP-FEDERATION-001.</remarks>
    public FederationProjectRoute? ProjectRoute { get; }

    /// <summary>TR-MCP-MT-003: Gets the current workspace discriminator applied to this context instance.</summary>
    public string CurrentWorkspaceId => _workspaceId;

    /// <summary>TR-MCP-MT-001: Overrides the workspace ID for this context instance (e.g. from an MCP tool parameter).</summary>
    public void OverrideWorkspaceId(string workspaceId)
    {
        var canonicalId = WorkspaceIdentity.CanonicalizeWorkspaceId(workspaceId);
        if (ProjectRoute is not null && !string.Equals(canonicalId, _workspaceId, StringComparison.Ordinal))
            throw new InvalidOperationException("A project context cannot change its workspace discriminator.");
        _workspaceId = canonicalId;
    }

    /// <summary>
    /// TR-HANDOFF-SURFACE-001: Pushes a workspace id and restores the previous value when disposed.
    /// </summary>
    /// <param name="workspaceId">Workspace discriminator to apply for the duration of the scope.</param>
    /// <returns>A scope that restores the prior workspace id.</returns>
    public IDisposable PushWorkspaceId(string workspaceId)
    {
        var previous = _workspaceId;
        OverrideWorkspaceId(workspaceId);
        return new WorkspaceIdScope(this, previous);
    }

    private sealed class WorkspaceIdScope : IDisposable
    {
        private readonly McpDbContext _context;
        private readonly string _previous;
        private bool _disposed;

        public WorkspaceIdScope(McpDbContext context, string previous)
        {
            _context = context;
            _previous = previous;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _context._workspaceId = _previous;
        }
    }

    /// <summary>TR-MCP-DB-001: Canonical database-authoritative workspace registry.</summary>
    public DbSet<WorkspaceEntity> Workspaces => Set<WorkspaceEntity>();

    /// <summary>FR-MCP-105: 4NF workspace banned-policy list items (licenses, countries, organizations, individuals).</summary>
    public DbSet<WorkspaceBannedItemEntity> WorkspaceBannedItems => Set<WorkspaceBannedItemEntity>();

    /// <summary>TR-MCP-DB-004: Generic append-only mutable-entity audit ledger.</summary>
    public DbSet<DataAuditLogEntity> DataAuditLogs => Set<DataAuditLogEntity>();

    /// <summary>TR-PLANNED-CORE-013: Indexed documents.</summary>
    public DbSet<ContextDocumentEntity> Documents => Set<ContextDocumentEntity>();

    /// <summary>TR-PLANNED-CORE-013: Indexed chunks.</summary>
    public DbSet<ContextChunkEntity> Chunks => Set<ContextChunkEntity>();

    /// <summary>TR-PLANNED-CORE-013: Session logs (MVP-SUPPORT-011).</summary>
    public DbSet<SessionLogEntity> SessionLogs => Set<SessionLogEntity>();

    /// <summary>TR-PLANNED-CORE-013: Session log turns (MVP-SUPPORT-011).</summary>
    public DbSet<SessionLogTurnEntity> SessionLogTurns => Set<SessionLogTurnEntity>();

    /// <summary>TR-PLANNED-CORE-013: Session log turn actions (MVP-SUPPORT-011).</summary>
    public DbSet<SessionLogActionEntity> SessionLogActions => Set<SessionLogActionEntity>();

    /// <summary>TR-PLANNED-CORE-013: Session log turn tags (MVP-SUPPORT-011).</summary>
    public DbSet<SessionLogTurnTagEntity> SessionLogTurnTags => Set<SessionLogTurnTagEntity>();

    /// <summary>FR-MCP-TRIAGESTORE-001: Session-scoped tags.</summary>
    public DbSet<SessionLogTagEntity> SessionLogTags => Set<SessionLogTagEntity>();

    /// <summary>TR-PLANNED-CORE-013: Session log turn context items (MVP-SUPPORT-011).</summary>
    public DbSet<SessionLogTurnContextEntity> SessionLogTurnContexts => Set<SessionLogTurnContextEntity>();

    /// <summary>TR-PLANNED-CORE-013: Session log turn processing dialog items (MVP-SUPPORT-011).</summary>
    public DbSet<SessionLogProcessingDialogEntity> SessionLogProcessingDialogs => Set<SessionLogProcessingDialogEntity>();

    /// <summary>TR-PLANNED-CORE-013: Session log turn commits.</summary>
    public DbSet<SessionLogCommitEntity> SessionLogCommits => Set<SessionLogCommitEntity>();

    /// <summary>TR-PLANNED-CORE-013: 4NF changed-file rows for session log commits.</summary>
    public DbSet<SessionLogCommitFileEntity> SessionLogCommitFiles => Set<SessionLogCommitFileEntity>();

    /// <summary>TR-PLANNED-CORE-013: Session log turn string-list items (design decisions, requirements, files modified, blockers).</summary>
    public DbSet<SessionLogTurnStringListEntity> SessionLogTurnStringLists => Set<SessionLogTurnStringListEntity>();

    /// <summary>Tool definitions discoverable by keyword search.</summary>
    public DbSet<ToolDefinitionEntity> ToolDefinitions => Set<ToolDefinitionEntity>();

    /// <summary>Keyword tags for tool definitions.</summary>
    public DbSet<ToolDefinitionTagEntity> ToolDefinitionTags => Set<ToolDefinitionTagEntity>();

    /// <summary>Tool bucket repositories (GitHub-backed manifest sources).</summary>
    public DbSet<ToolBucketEntity> ToolBuckets => Set<ToolBucketEntity>();

    /// <summary>Agent type definitions (built-in and custom).</summary>
    public DbSet<AgentDefinitionEntity> AgentDefinitions => Set<AgentDefinitionEntity>();

    /// <summary>4NF default-model rows for agent definitions.</summary>
    public DbSet<AgentDefinitionModelEntity> AgentDefinitionModels => Set<AgentDefinitionModelEntity>();

    /// <summary>Per-workspace agent configurations.</summary>
    public DbSet<AgentWorkspaceEntity> AgentWorkspaces => Set<AgentWorkspaceEntity>();

    /// <summary>4NF override-list rows for per-workspace agent configurations.</summary>
    public DbSet<AgentWorkspaceListItemEntity> AgentWorkspaceListItems => Set<AgentWorkspaceListItemEntity>();

    /// <summary>Agent lifecycle event audit log.</summary>
    public DbSet<AgentEventLogEntity> AgentEventLogs => Set<AgentEventLogEntity>();

    /// <summary>FR-MCP-079: Explicit graph entity nodes.</summary>
    public DbSet<GraphEntityEntity> GraphEntities => Set<GraphEntityEntity>();

    /// <summary>FR-MCP-079: Explicit graph relationship edges.</summary>
    public DbSet<GraphRelationshipEntity> GraphRelationships => Set<GraphRelationshipEntity>();

    /// <summary>TR-MCP-TODO-005 (provider-agnostic): Authoritative TODO items.</summary>
    public DbSet<TodoItemEntity> TodoItems => Set<TodoItemEntity>();

    /// <summary>TR-MCP-TODO-005: 4NF TODO string-list items (description, technical details, depends-on, FR/TR raw ids).</summary>
    public DbSet<TodoItemListItemEntity> TodoItemListItems => Set<TodoItemListItemEntity>();

    /// <summary>TR-MCP-TODO-005: 4NF TODO implementation sub-task rows.</summary>
    public DbSet<TodoItemTaskEntity> TodoItemTasks => Set<TodoItemTaskEntity>();

    /// <summary>TR-MCP-DB-005: Normalized TODO-to-requirement link rows.</summary>
    public DbSet<TodoRequirementLinkEntity> TodoRequirementLinks => Set<TodoRequirementLinkEntity>();

    /// <summary>TR-MCP-TODO-005 (provider-agnostic): Append-only TODO audit rows.</summary>
    public DbSet<TodoAuditHistoryEntity> TodoAuditHistory => Set<TodoAuditHistoryEntity>();

    /// <summary>TR-MCP-TODO-005 / TR-MCP-TODO-006 (provider-agnostic): Singleton TODO document metadata.</summary>
    public DbSet<TodoDocumentMetadataEntity> TodoDocumentMetadata => Set<TodoDocumentMetadataEntity>();

    /// <summary>TR-MCP-TODO-005: 4NF top-level TODO document notes.</summary>
    public DbSet<TodoDocumentNoteEntity> TodoDocumentNotes => Set<TodoDocumentNoteEntity>();

    /// <summary>TR-MCP-TODO-005: 4NF completed-archive groups.</summary>
    public DbSet<TodoCompletedGroupEntity> TodoCompletedGroups => Set<TodoCompletedGroupEntity>();

    /// <summary>TR-MCP-TODO-005: 4NF completed-archive items.</summary>
    public DbSet<TodoCompletedItemEntity> TodoCompletedItems => Set<TodoCompletedItemEntity>();

    /// <summary>Authoritative workspace-scoped FR/TR/TEST requirements.</summary>
    public DbSet<RequirementEntity> Requirements => Set<RequirementEntity>();

    /// <summary>FR-MCP-REQRECOVERY-001: idempotent requirements recovery runs, unique on (WorkspaceId, IdempotencyKey).</summary>
    public DbSet<RequirementsRecoveryRunEntity> RequirementsRecoveryRuns => Set<RequirementsRecoveryRunEntity>();

    /// <summary>TR-MCP-REQAC-001: 4NF acceptance-criteria rows for requirements.</summary>
    public DbSet<RequirementAcceptanceCriterionEntity> RequirementAcceptanceCriteria => Set<RequirementAcceptanceCriterionEntity>();

    /// <summary>FR-MCP-REQSCOPE-001: workspace-scoped requirement scope layers.</summary>
    public DbSet<RequirementScopeLayerEntity> RequirementScopeLayers => Set<RequirementScopeLayerEntity>();

    /// <summary>Authoritative workspace-scoped FR-to-TR/TEST traceability links.</summary>
    public DbSet<RequirementTraceabilityLinkEntity> RequirementTraceabilityLinks => Set<RequirementTraceabilityLinkEntity>();

    /// <summary>TR-MCP-MEMORY-001: Authoritative raw-text MCP memories.</summary>
    public DbSet<MemoryEntity> Memories => Set<MemoryEntity>();

    /// <summary>FR-MCP-MEMORY-014 / TR-MCP-MEMORY-MODEL-002: Append-only memory version snapshots.</summary>
    public DbSet<MemoryVersionEntity> MemoryVersions => Set<MemoryVersionEntity>();

    /// <summary>TR-MCP-MEMORY-MODEL-002: Directed memory edges unique on (From, To, EdgeType).</summary>
    public DbSet<MemoryEdgeEntity> MemoryEdges => Set<MemoryEdgeEntity>();

    /// <summary>TR-MCP-MEMORY-SEARCH-002: Dedicated memory ANN/FTS side table.</summary>
    public DbSet<MemoryIndexEntity> MemoryIndexes => Set<MemoryIndexEntity>();

    /// <summary>FR-MCP-USECASE-001 / TR-MCP-USECASE-001: Use case headers.</summary>
    public DbSet<UseCaseEntity> UseCases => Set<UseCaseEntity>();

    /// <summary>FR-MCP-USECASE-002 / TR-MCP-USECASE-001: Use case actors.</summary>
    public DbSet<ActorEntity> Actors => Set<ActorEntity>();

    /// <summary>FR-MCP-USECASE-002 / TR-MCP-USECASE-001: Use case to actor joins.</summary>
    public DbSet<UseCaseActorEntity> UseCaseActors => Set<UseCaseActorEntity>();

    /// <summary>FR-MCP-USECASE-002 / TR-MCP-USECASE-001: Use case flows.</summary>
    public DbSet<UseCaseFlowEntity> UseCaseFlows => Set<UseCaseFlowEntity>();

    /// <summary>FR-MCP-USECASE-002 / TR-MCP-USECASE-001: Use case steps.</summary>
    public DbSet<UseCaseStepEntity> UseCaseSteps => Set<UseCaseStepEntity>();

    /// <summary>FR-MCP-USECASE-001 / TR-MCP-USECASE-001: Use case special requirements.</summary>
    public DbSet<UseCaseSpecialRequirementEntity> UseCaseSpecialRequirements => Set<UseCaseSpecialRequirementEntity>();

    /// <summary>FR-MCP-USECASE-001 / TR-MCP-USECASE-001: Use case extension points.</summary>
    public DbSet<UseCaseExtensionPointEntity> UseCaseExtensionPoints => Set<UseCaseExtensionPointEntity>();

    /// <summary>FR-MCP-USECASE-003 / TR-MCP-USECASE-001: Use case to FR links.</summary>
    public DbSet<UseCaseFrLinkEntity> UseCaseFrLinks => Set<UseCaseFrLinkEntity>();

    /// <summary>TR-MCP-QUAD-001: Durable external brain-slot definitions.</summary>
    public DbSet<BrainSlotDefinitionEntity> BrainSlotDefinitions => Set<BrainSlotDefinitionEntity>();

    /// <summary>TR-MCP-QUAD-001: Durable external brain-slot invocation audit rows.</summary>
    public DbSet<BrainSlotInvocationEntity> BrainSlotInvocations => Set<BrainSlotInvocationEntity>();

    /// <summary>TR-MCP-TRIAGE-001: Durable incidental bug triage reports.</summary>
    public DbSet<TriageReportEntity> TriageReports => Set<TriageReportEntity>();

    /// <summary>TR-MCP-TRIAGE-001: 4NF triage report list items (affected paths/symbols, reproduction hints, tags).</summary>
    public DbSet<TriageReportListItemEntity> TriageReportListItems => Set<TriageReportListItemEntity>();

    /// <summary>TR-MCP-TRIAGE-001: Durable deterministic triage report groups.</summary>
    public DbSet<TriageGroupEntity> TriageGroups => Set<TriageGroupEntity>();

    /// <summary>TR-MCP-TRIAGE-001: Durable triage research run audit rows.</summary>
    public DbSet<TriageResearchRunEntity> TriageResearchRuns => Set<TriageResearchRunEntity>();

    /// <summary>FR-MCP-103: Enrolled local federation proxies known by the hub.</summary>
    public DbSet<FederationProxyEntity> FederationProxies => Set<FederationProxyEntity>();

    /// <summary>FR-MCP-103: Workspaces hosted by local federation proxies.</summary>
    public DbSet<FederationWorkspaceEntity> FederationWorkspaces => Set<FederationWorkspaceEntity>();

    /// <summary>FR-MCP-103: Queued, replayed, and acknowledged federation operations.</summary>
    public DbSet<FederationOperationEntity> FederationOperations => Set<FederationOperationEntity>();

    /// <summary>FR-MCP-103: Hub fanout rows waiting for proxy acknowledgement.</summary>
    public DbSet<FederationOutboxEntity> FederationOutbox => Set<FederationOutboxEntity>();

    /// <summary>FR-MCP-103: Conflicts created by stale proxy writes.</summary>
    public DbSet<FederationConflictEntity> FederationConflicts => Set<FederationConflictEntity>();

    /// <summary>TR-HANDOFF-AUDIT-001: Normalized handoff ingestion runs.</summary>
    public DbSet<HandoffIngestionRunEntity> HandoffIngestionRuns => Set<HandoffIngestionRunEntity>();

    /// <summary>TR-HANDOFF-AUDIT-001: Normalized handoff diagnostics.</summary>
    public DbSet<HandoffDiagnosticEntity> HandoffDiagnostics => Set<HandoffDiagnosticEntity>();

    /// <summary>TR-MCP-PRODUCT-MODEL-001: Host-global products. No workspace query filter.</summary>
    public DbSet<ProductEntity> Products => Set<ProductEntity>();

    /// <summary>TR-MCP-PRODUCT-MODEL-001: Host-global product memberships. No workspace query filter.</summary>
    public DbSet<ProductWorkspaceMembershipEntity> ProductWorkspaceMemberships => Set<ProductWorkspaceMembershipEntity>();

    /// <summary>TR-MCP-HOSTILEREVIEW-001: Hostile-review requests.</summary>
    public DbSet<HostileReviewRequestEntity> HostileReviewRequests => Set<HostileReviewRequestEntity>();

    /// <summary>TR-MCP-HOSTILEREVIEW-002: Hostile-review artifact identities.</summary>
    public DbSet<HostileReviewArtifactLinkEntity> HostileReviewArtifactLinks => Set<HostileReviewArtifactLinkEntity>();

    /// <summary>TR-MCP-HOSTILEREVIEW-003: Hostile-review executions.</summary>
    public DbSet<HostileReviewExecutionEntity> HostileReviewExecutions => Set<HostileReviewExecutionEntity>();

    /// <summary>TR-MCP-HOSTILEREVIEW-004: Hostile-review findings.</summary>
    public DbSet<HostileReviewFindingEntity> HostileReviewFindings => Set<HostileReviewFindingEntity>();

    /// <summary>TR-MCP-HOSTILEREVIEW-002: Hostile-review diagnostics.</summary>
    public DbSet<HostileReviewDiagnosticEntity> HostileReviewDiagnostics => Set<HostileReviewDiagnosticEntity>();

    /// <summary>Applies the migration snapshot warning policy before EF Core caches the context options.</summary>
    /// <param name="options">The caller's configured provider, migrations and other context options.</param>
    /// <returns>Context options with the existing migration snapshot warning policy.</returns>
    /// <remarks>2026-12-11: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Finalize options before construction so the runtime and design-time factory checks do not
    /// register a second EF service provider when resolving the database for SQLite header DDL.</remarks>
    private static DbContextOptions<McpDbContext> ApplyMigrationWarningPolicy(DbContextOptions<McpDbContext> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var configured = new DbContextOptionsBuilder<McpDbContext>(options)
            .ConfigureWarnings(warnings =>
                warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
            .Options;
        if (options.IsFrozen)
            configured.Freeze();
        return configured;
    }

    /// <summary>
    /// TR-MCP-DB-DTO-001: store every DateTimeOffset as a UTC DateTime so the SQLite provider
    /// can translate timestamp predicates and ordering to SQL (it cannot translate
    /// DateTimeOffset). All timestamps in this schema are UTC, so the conversion is lossless.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<DateTimeOffsetToUtcDateTimeConverter>();
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<WorkspaceEntity>(e =>
        {
            e.HasKey(x => x.WorkspaceId);
            e.HasIndex(x => x.WorkspacePath).IsUnique();
            e.HasIndex(x => x.IsPrimary);
            e.HasIndex(x => x.IsEnabled);
            e.HasIndex(x => x.IsDeleted);
            e.HasData(new WorkspaceEntity
            {
                WorkspaceId = string.Empty,
                WorkspacePath = string.Empty,
                Name = "global",
                TodoPath = "docs/todo.yaml",
                IsEnabled = true,
                CurrentRequirementLayerKey = "layer-1",
                DateTimeCreated = DateTimeOffset.UnixEpoch,
                DateTimeModified = DateTimeOffset.UnixEpoch,
            });
        });

        modelBuilder.Entity<WorkspaceBannedItemEntity>(e =>
        {
            e.HasOne(x => x.Workspace)
                .WithMany(x => x.BannedItems)
                .HasForeignKey(x => x.WorkspaceId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.WorkspaceId, x.Category, x.Ordinal });
        });

        modelBuilder.Entity<DataAuditLogEntity>(e =>
        {
            e.HasKey(x => x.AuditId);
            e.Property(x => x.PreviousSnapshotJsonLegacy).HasColumnName("PreviousSnapshotJson");
            e.Property(x => x.CurrentSnapshotJsonLegacy).HasColumnName("CurrentSnapshotJson");
            e.Property(x => x.DiffJsonLegacy).HasColumnName("DiffJson");
            e.Property(x => x.MetadataJsonLegacy).HasColumnName("MetadataJson");
            e.HasIndex(x => new { x.WorkspaceId, x.EntityKind, x.EntityKey });
            e.HasIndex(x => x.Action);
            e.HasIndex(x => x.OccurredAtUtc);
            e.HasIndex(x => x.CorrelationId);
            e.HasIndex(x => x.FederationOperationId);
        });

        modelBuilder.Entity<ContextDocumentEntity>(e =>
        {
            e.HasIndex(x => x.SourceType);
            e.HasIndex(x => x.SourceKey);
            e.HasIndex(x => x.IngestedAt);
            e.HasIndex(x => new { x.SourceType, x.SourceKey });
        });
        modelBuilder.Entity<ContextChunkEntity>(e =>
        {
            e.HasIndex(x => x.DocumentId);
            e.HasIndex(x => new { x.DocumentId, x.ChunkIndex });
            e.HasOne(x => x.Document)
                .WithMany(x => x.Chunks)
                .HasForeignKey(x => x.DocumentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SessionLogEntity>(e =>
        {
            e.HasIndex(x => new { x.WorkspaceId, x.SourceType, x.SessionId }).IsUnique();
            e.HasIndex(x => x.SourceType);
            e.HasIndex(x => x.Started);
            e.HasIndex(x => x.LastUpdated);
            e.HasIndex(x => x.AgentDefinitionId);
            e.HasOne(x => x.AgentDefinition)
                .WithMany()
                .HasForeignKey(x => x.AgentDefinitionId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<SessionLogTurnEntity>(e =>
        {
            e.HasIndex(x => new { x.SessionLogId, x.RequestId }).IsUnique();
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.PlanFile);
            e.HasIndex(x => x.TodoId);
            e.HasOne(x => x.SessionLog)
                .WithMany(x => x.Turns)
                .HasForeignKey(x => x.SessionLogId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SessionLogActionEntity>(e =>
        {
            e.HasIndex(x => new { x.SessionLogTurnId, x.Order });
            e.HasOne(x => x.SessionLogTurn)
                .WithMany(x => x.Actions)
                .HasForeignKey(x => x.SessionLogTurnId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SessionLogTurnTagEntity>(e =>
        {
            e.HasOne(x => x.SessionLogTurn)
                .WithMany(x => x.Tags)
                .HasForeignKey(x => x.SessionLogTurnId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SessionLogTagEntity>(e =>
        {
            e.HasIndex(x => new { x.SessionLogId, x.Tag }).IsUnique();
            e.HasOne(x => x.SessionLog)
                .WithMany(x => x.Tags)
                .HasForeignKey(x => x.SessionLogId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SessionLogTurnContextEntity>(e =>
        {
            e.HasOne(x => x.SessionLogTurn)
                .WithMany(x => x.ContextItems)
                .HasForeignKey(x => x.SessionLogTurnId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SessionLogProcessingDialogEntity>(e =>
        {
            e.HasOne(x => x.SessionLogTurn)
                .WithMany(x => x.ProcessingDialog)
                .HasForeignKey(x => x.SessionLogTurnId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SessionLogCommitEntity>(e =>
        {
            e.HasOne(x => x.SessionLogTurn)
                .WithMany(x => x.Commits)
                .HasForeignKey(x => x.SessionLogTurnId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SessionLogCommitFileEntity>(e =>
        {
            e.HasOne(x => x.SessionLogCommit)
                .WithMany(x => x.Files)
                .HasForeignKey(x => x.SessionLogCommitId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SessionLogCommitId, x.Ordinal });
        });

        modelBuilder.Entity<SessionLogTurnStringListEntity>(e =>
        {
            e.HasOne(x => x.SessionLogTurn)
                .WithMany(x => x.StringListItems)
                .HasForeignKey(x => x.SessionLogTurnId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SessionLogTurnId, x.ListType });
        });

        modelBuilder.Entity<ToolDefinitionEntity>(e =>
        {
            e.HasIndex(x => new { x.Name, x.WorkspacePath }).IsUnique();
            e.HasIndex(x => x.WorkspacePath);
            e.HasIndex(x => x.BucketName);
        });

        modelBuilder.Entity<ToolDefinitionTagEntity>(e =>
        {
            e.HasIndex(x => x.Tag);
            e.HasIndex(x => new { x.ToolDefinitionId, x.Tag }).IsUnique();
            e.HasOne(x => x.ToolDefinition)
                .WithMany(x => x.Tags)
                .HasForeignKey(x => x.ToolDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ToolBucketEntity>(e =>
        {
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<AgentDefinitionEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IsBuiltIn);
            e.HasIndex(x => x.DisplayName);
        });

        modelBuilder.Entity<AgentWorkspaceEntity>(e =>
        {
            e.HasIndex(x => new { x.AgentDefinitionId, x.WorkspacePath }).IsUnique();
            e.HasIndex(x => x.WorkspacePath);
            e.HasOne(x => x.AgentDefinition)
                .WithMany(x => x.WorkspaceConfigs)
                .HasForeignKey(x => x.AgentDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AgentDefinitionModelEntity>(e =>
        {
            e.HasOne(x => x.AgentDefinition)
                .WithMany(x => x.Models)
                .HasForeignKey(x => x.AgentDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.AgentDefinitionId, x.Ordinal });
        });
        modelBuilder.Entity<AgentDefinitionEntity>()
            .Navigation(x => x.Models)
            .AutoInclude();

        modelBuilder.Entity<AgentWorkspaceListItemEntity>(e =>
        {
            e.HasOne(x => x.AgentWorkspace)
                .WithMany(x => x.ListItems)
                .HasForeignKey(x => x.AgentWorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.AgentWorkspaceId, x.ListType, x.Ordinal });
        });
        modelBuilder.Entity<AgentWorkspaceEntity>()
            .Navigation(x => x.ListItems)
            .AutoInclude();

        modelBuilder.Entity<AgentEventLogEntity>(e =>
        {
            e.HasIndex(x => x.AgentId);
            e.HasIndex(x => x.WorkspacePath);
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.EventType);
            e.HasIndex(x => new { x.WorkspacePath, x.AgentId, x.Timestamp });
            e.HasOne<AgentDefinitionEntity>()
                .WithMany()
                .HasForeignKey(x => x.AgentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GraphEntityEntity>(e =>
        {
            e.HasIndex(x => x.Name);
            e.HasIndex(x => x.EntityType);
            e.HasIndex(x => x.CreatedAtUtc);
        });

        modelBuilder.Entity<GraphRelationshipEntity>(e =>
        {
            e.HasIndex(x => x.SourceEntityId);
            e.HasIndex(x => x.TargetEntityId);
            e.HasIndex(x => x.RelationshipType);
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasOne(x => x.SourceEntity)
                .WithMany(x => x.SourceRelationships)
                .HasForeignKey(x => x.SourceEntityId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.TargetEntity)
                .WithMany(x => x.TargetRelationships)
                .HasForeignKey(x => x.TargetEntityId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TodoItemEntity>(e =>
        {
            // TR-MCP-TODO-008: composite PK (WorkspaceId, Id) so the same canonical
            // TODO id may coexist across workspaces. Matches TR-MCP-MT-003 pattern.
            e.HasKey(x => new { x.WorkspaceId, x.Id });
            e.HasIndex(x => x.Section);
            e.HasIndex(x => x.Priority);
            e.HasIndex(x => x.Done);
            e.HasIndex(x => x.SectionOrder);
            e.HasIndex(x => x.ItemOrder);
        });

        modelBuilder.Entity<TodoItemListItemEntity>(e =>
        {
            e.HasOne(x => x.TodoItem)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.TodoId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.WorkspaceId, x.TodoId, x.ListType, x.Ordinal });
        });

        modelBuilder.Entity<TodoItemTaskEntity>(e =>
        {
            e.HasOne(x => x.TodoItem)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.TodoId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.WorkspaceId, x.TodoId, x.Ordinal });
        });

        modelBuilder.Entity<TodoRequirementLinkEntity>(e =>
        {
            e.HasKey(x => new { x.WorkspaceId, x.TodoId, x.RequirementKind, x.RequirementId });
            e.HasIndex(x => new { x.WorkspaceId, x.RequirementKind, x.RequirementId });
            e.HasOne(x => x.TodoItem)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.TodoId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Requirement)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.RequirementKind, x.RequirementId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TodoAuditHistoryEntity>(e =>
        {
            // TR-MCP-TODO-008: unique monotonic (TodoId, Version) scoped per workspace.
            e.HasIndex(x => new { x.WorkspaceId, x.TodoId, x.Version }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.TodoId, x.RecordedAtUtc });
            e.HasIndex(x => x.Action);
        });

        modelBuilder.Entity<TodoDocumentMetadataEntity>(e =>
        {
            // TR-MCP-TODO-008: composite PK (WorkspaceId, SingletonId). Check constraint
            // becomes per-workspace (SingletonId = 1 for every workspace's singleton).
            //
            // Singleton pattern: SingletonId is a fixed sentinel (= 1), never auto-assigned.
            // Without ValueGeneratedNever(), SQL Server treats int PKs as IDENTITY and rejects
            // explicit-value inserts (error 544); SQLite silently accepts them so unit tests
            // against SQLite miss this. LegacyTodoSqliteMigrator (TR-MCP-TODO-007) inserts with
            // SingletonId = 1 explicitly, so this is required for cross-provider correctness.
            e.HasKey(x => new { x.WorkspaceId, x.SingletonId });
            e.Property(x => x.SingletonId).ValueGeneratedNever();
            // 2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-UnsupportedSchemaRejected;
            // TR-MCP-FEDERATION-013, TEST-MCP-234. Dolt's default SQL mode treats double quotes as strings.
            e.ToTable(t => t.HasCheckConstraint(
                "CK_TodoDocumentMetadata_Singleton",
                Database.IsMySql() ? "SingletonId = 1" : "\"SingletonId\" = 1"));
        });

        modelBuilder.Entity<TodoDocumentNoteEntity>(e =>
        {
            e.HasOne(x => x.DocumentMetadata)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.SingletonId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.WorkspaceId, x.SingletonId, x.Ordinal });
        });

        modelBuilder.Entity<TodoCompletedGroupEntity>(e =>
        {
            e.HasOne(x => x.DocumentMetadata)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.SingletonId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.WorkspaceId, x.SingletonId, x.Ordinal });
        });

        modelBuilder.Entity<TodoCompletedItemEntity>(e =>
        {
            e.HasOne(x => x.Group)
                .WithMany(x => x.Items)
                .HasForeignKey(x => x.GroupId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.GroupId, x.Ordinal });
        });

        modelBuilder.Entity<RequirementEntity>(e =>
        {
            e.HasKey(x => new { x.WorkspaceId, x.Kind, x.Id });
            e.HasIndex(x => new { x.WorkspaceId, x.Id });
            e.HasIndex(x => x.Kind);
            e.HasIndex(x => new { x.WorkspaceId, x.ScopeStartLayerKey });
            e.HasIndex(x => new { x.WorkspaceId, x.ScopeEndLayerKey });
            e.Property(x => x.Priority).HasDefaultValue("medium");
            e.Property(x => x.Status).HasDefaultValue("pending");
            e.Property(x => x.ScopeStartLayerKey).HasDefaultValue("layer-1");
        });

        modelBuilder.Entity<RequirementsRecoveryRunEntity>(e =>
        {
            e.HasKey(x => new { x.WorkspaceId, x.IdempotencyKey });
            e.Property(x => x.Status).HasDefaultValue("applied");
        });

        modelBuilder.Entity<RequirementAcceptanceCriterionEntity>(e =>
        {
            e.HasOne(x => x.Requirement)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.RequirementKind, x.RequirementId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.WorkspaceId, x.RequirementKind, x.RequirementId, x.Ordinal });
        });

        modelBuilder.Entity<RequirementScopeLayerEntity>(e =>
        {
            e.HasKey(x => new { x.WorkspaceId, x.Key });
            e.HasIndex(x => new { x.WorkspaceId, x.Order }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.ScopeEndLayerKey });
        });

        modelBuilder.Entity<RequirementTraceabilityLinkEntity>(e =>
        {
            e.HasKey(x => new { x.WorkspaceId, x.FrId, x.TargetKind, x.TargetId });
            e.HasIndex(x => new { x.WorkspaceId, x.TargetKind, x.TargetId });
            e.Property(x => x.SourceKind).HasDefaultValue("fr");
            e.HasOne(x => x.SourceRequirement)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.SourceKind, x.FrId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.TargetRequirement)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.TargetKind, x.TargetId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MemoryEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Category);
            e.HasIndex(x => new { x.Scope, x.WorkspaceId, x.Category });
            e.HasIndex(x => x.UpdatedAtUtc);
            e.HasIndex(x => new { x.WorkspaceId, x.Scope });
            e.HasIndex(x => x.EmbeddingStatus);
            e.Property(x => x.Title).HasMaxLength(256);
            e.Property(x => x.Type).HasMaxLength(64);
            e.Property(x => x.SourceKind).HasMaxLength(64);
            e.Property(x => x.SourceRef).HasMaxLength(1024);
            e.Property(x => x.CreatedBy).HasMaxLength(256);
            e.Property(x => x.EmbeddingStatus).HasMaxLength(32);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MemoryVersionEntity>(e =>
        {
            e.HasKey(x => x.VersionRowId);
            e.HasIndex(x => new { x.MemoryId, x.VersionNumber }).IsUnique();
            e.HasOne<MemoryEntity>()
                .WithMany()
                .HasForeignKey(x => x.MemoryId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MemoryEdgeEntity>(e =>
        {
            e.HasKey(x => x.EdgeRowId);
            e.HasIndex(x => new { x.FromMemoryId, x.ToMemoryId, x.EdgeType }).IsUnique();
        });

        modelBuilder.Entity<MemoryIndexEntity>(e =>
        {
            e.HasKey(x => x.MemoryId);
            e.HasIndex(x => x.WorkspaceId);
            e.HasIndex(x => x.ContentHash);
            e.Property(x => x.ContentHash).HasMaxLength(64);
            e.HasOne<MemoryEntity>()
                .WithMany()
                .HasForeignKey(x => x.MemoryId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UseCaseEntity>(e =>
        {
            e.HasKey(x => x.UseCaseId);
            e.HasIndex(x => x.WorkspaceId);
            e.HasIndex(x => new { x.WorkspaceId, x.Title });
            e.HasIndex(x => new { x.WorkspaceId, x.ProductKey });
            e.Property(x => x.VersionNumber).HasDefaultValue(1);
            e.Property(x => x.ApprovalStatus).HasDefaultValue("Draft");
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ActorEntity>(e =>
        {
            e.HasKey(x => x.ActorId);
            e.HasIndex(x => x.WorkspaceId);
            e.HasIndex(x => new { x.WorkspaceId, x.Name });
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UseCaseActorEntity>(e =>
        {
            e.HasKey(x => new { x.WorkspaceId, x.UseCaseId, x.ActorId });
            e.HasOne(x => x.UseCase)
                .WithMany(x => x.UseCaseActors)
                .HasForeignKey(x => x.UseCaseId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Actor)
                .WithMany(x => x.UseCaseActors)
                .HasForeignKey(x => x.ActorId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UseCaseFlowEntity>(e =>
        {
            e.HasKey(x => x.FlowId);
            e.HasIndex(x => new { x.WorkspaceId, x.UseCaseId, x.SequenceNumber });
            e.HasOne(x => x.UseCase)
                .WithMany(x => x.Flows)
                .HasForeignKey(x => x.UseCaseId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UseCaseStepEntity>(e =>
        {
            e.HasKey(x => x.StepId);
            e.HasIndex(x => new { x.WorkspaceId, x.FlowId, x.StepNumber });
            e.HasOne(x => x.Flow)
                .WithMany(x => x.Steps)
                .HasForeignKey(x => x.FlowId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Actor)
                .WithMany()
                .HasForeignKey(x => x.ActorId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UseCaseSpecialRequirementEntity>(e =>
        {
            e.HasKey(x => x.SpecialReqId);
            e.HasIndex(x => new { x.WorkspaceId, x.UseCaseId });
            e.HasOne(x => x.UseCase)
                .WithMany(x => x.SpecialRequirements)
                .HasForeignKey(x => x.UseCaseId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UseCaseExtensionPointEntity>(e =>
        {
            e.HasKey(x => x.ExtensionPointId);
            e.HasIndex(x => new { x.WorkspaceId, x.UseCaseId });
            e.HasOne(x => x.UseCase)
                .WithMany(x => x.ExtensionPoints)
                .HasForeignKey(x => x.UseCaseId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UseCaseFrLinkEntity>(e =>
        {
            e.HasKey(x => x.LinkId);
            e.HasIndex(x => new { x.WorkspaceId, x.UseCaseId, x.FrId }).IsUnique();
            e.Property(x => x.FrKind).HasDefaultValue("fr");
            e.Property(x => x.LinkType).HasDefaultValue("Realizes");
            e.HasOne(x => x.UseCase)
                .WithMany(x => x.FrLinks)
                .HasForeignKey(x => x.UseCaseId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.FunctionalRequirement)
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.FrKind, x.FrId })
                .HasPrincipalKey(x => new { x.WorkspaceId, x.Kind, x.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<BrainSlotDefinitionEntity>(e =>
        {
            e.HasKey(x => new { x.WorkspaceId, x.SlotId });
            e.HasIndex(x => new { x.WorkspaceId, x.Role, x.Enabled });
            e.HasIndex(x => new { x.WorkspaceId, x.Role })
                .IsUnique()
                .HasFilter(BrainSlotEnabledUniqueIndexFilter());
            e.HasIndex(x => new { x.WorkspaceId, x.PartyId });
        });

        modelBuilder.Entity<BrainSlotInvocationEntity>(e =>
        {
            e.HasIndex(x => new { x.WorkspaceId, x.SlotId, x.StartedAtUtc });
            e.HasIndex(x => new { x.WorkspaceId, x.TransactionId });
            e.HasOne<BrainSlotDefinitionEntity>()
                .WithMany()
                .HasForeignKey(x => new { x.WorkspaceId, x.SlotId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TriageReportEntity>(e =>
        {
            e.HasIndex(x => new { x.WorkspaceId, x.GroupId });
            e.HasIndex(x => new { x.WorkspaceId, x.Fingerprint });
            e.HasIndex(x => new { x.WorkspaceId, x.IdempotencyKey })
                .IsUnique()
                .HasFilter(TriageNullableUniqueIndexFilter(nameof(TriageReportEntity.IdempotencyKey)));
            e.HasIndex(x => x.CreatedUtc);
            e.HasOne<TriageGroupEntity>()
                .WithMany()
                .HasForeignKey(x => x.GroupId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TriageReportListItemEntity>(e =>
        {
            e.HasOne(x => x.TriageReport)
                .WithMany(x => x.ListItems)
                .HasForeignKey(x => x.ReportId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ReportId, x.ListType, x.Ordinal });
        });

        modelBuilder.Entity<TriageGroupEntity>(e =>
        {
            e.HasIndex(x => new { x.WorkspaceId, x.GroupKey }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.Status, x.QuietDeadlineUtc });
            e.HasIndex(x => x.CreatedTodoId);
        });

        modelBuilder.Entity<TriageResearchRunEntity>(e =>
        {
            e.HasIndex(x => new { x.WorkspaceId, x.GroupId, x.StartedUtc });
            e.HasIndex(x => x.Status);
            e.HasOne<TriageGroupEntity>()
                .WithMany()
                .HasForeignKey(x => x.GroupId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FederationProxyEntity>(e =>
        {
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.LastHeartbeatUtc);
        });

        modelBuilder.Entity<FederationWorkspaceEntity>(e =>
        {
            e.HasIndex(x => x.GlobalWorkspaceId).IsUnique();
            e.HasIndex(x => new { x.ProxyId, x.WorkspacePath }).IsUnique();
            e.HasIndex(x => x.CanonicalWorkspaceId);
            e.HasIndex(x => x.ProxyId);
            e.HasOne(x => x.CanonicalWorkspace)
                .WithMany()
                .HasForeignKey(x => x.CanonicalWorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<FederationProxyEntity>()
                .WithMany()
                .HasForeignKey(x => x.ProxyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FederationOperationEntity>(e =>
        {
            e.HasIndex(x => new { x.ProxyId, x.Status });
            e.HasIndex(x => new { x.ProxyId, x.Status, x.AttemptCount, x.CreatedAtUtc });
            e.HasIndex(x => x.SourceOperationId);
            e.HasIndex(x => new { x.Domain, x.ResourceId });
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasOne<FederationProxyEntity>()
                .WithMany()
                .HasForeignKey(x => x.ProxyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FederationOutboxEntity>(e =>
        {
            e.HasIndex(x => new { x.ProxyId, x.Sequence });
            e.HasIndex(x => new { x.ProxyId, x.AcknowledgedAtUtc });
            e.HasIndex(x => x.OperationId);
            e.HasOne<FederationProxyEntity>()
                .WithMany()
                .HasForeignKey(x => x.ProxyId)
                .OnDelete(DeleteBehavior.NoAction);
            e.HasOne<FederationOperationEntity>()
                .WithMany()
                .HasForeignKey(x => x.OperationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FederationConflictEntity>(e =>
        {
            e.HasIndex(x => new { x.ProxyId, x.ResolutionStatus });
            e.HasIndex(x => x.OperationId);
            e.HasIndex(x => new { x.Domain, x.ResourceId });
            e.HasOne<FederationOperationEntity>()
                .WithMany()
                .HasForeignKey(x => x.OperationId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<FederationProxyEntity>()
                .WithMany()
                .HasForeignKey(x => x.ProxyId)
                .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<HandoffIngestionRunEntity>(e =>
        {
            e.HasKey(x => x.RunId);
            e.HasIndex(x => x.ReplayIdentity).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.ContentSha256, x.PromptVersion });
            e.HasIndex(x => x.CreatedTodoId);
            e.HasMany(x => x.Diagnostics)
                .WithOne(x => x.Run)
                .HasForeignKey(x => x.RunId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<HandoffDiagnosticEntity>(e =>
        {
            e.HasKey(x => x.DiagnosticId);
            e.HasIndex(x => new { x.RunId, x.Ordinal });
        });

        modelBuilder.Entity<HostileReviewRequestEntity>(e =>
        {
            e.HasKey(x => x.RequestId);
            e.HasIndex(x => new { x.WorkspaceId, x.CreatedUtc });
            e.HasMany(x => x.Links)
                .WithOne(x => x.Request)
                .HasForeignKey(x => x.RequestId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Executions)
                .WithOne(x => x.Request)
                .HasForeignKey(x => x.RequestId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Findings)
                .WithOne(x => x.Request)
                .HasForeignKey(x => x.RequestId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Diagnostics)
                .WithOne(x => x.Request)
                .HasForeignKey(x => x.RequestId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<HostileReviewArtifactLinkEntity>(e =>
        {
            e.HasKey(x => x.LinkId);
            e.HasIndex(x => new { x.RequestId, x.ArtifactType, x.ArtifactId });
        });

        modelBuilder.Entity<HostileReviewExecutionEntity>(e =>
        {
            e.HasKey(x => x.ExecutionId);
            e.HasIndex(x => new { x.RequestId, x.Model, x.Effort });
        });

        modelBuilder.Entity<HostileReviewFindingEntity>(e =>
        {
            e.HasKey(x => x.FindingId);
            e.HasIndex(x => new { x.RequestId, x.Category, x.Severity });
        });

        modelBuilder.Entity<HostileReviewDiagnosticEntity>(e =>
        {
            e.HasKey(x => x.DiagnosticId);
            e.HasIndex(x => x.RequestId);
        });

        modelBuilder.Entity<ProductEntity>(e =>
        {
            e.HasKey(x => x.ProductId);
            e.HasIndex(x => x.Key)
                .IsUnique()
                .HasFilter(ProductKeyUniqueIndexFilter());
            e.HasIndex(x => x.OwnerWorkspaceId);
            e.HasOne<WorkspaceEntity>()
                .WithMany()
                .HasForeignKey(x => x.OwnerWorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Memberships)
                .WithOne(x => x.Product)
                .HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductWorkspaceMembershipEntity>(e =>
        {
            e.HasKey(x => new { x.ProductId, x.WorkspaceId });
            e.HasIndex(x => x.WorkspaceId);
        });

        modelBuilder.Entity<ContextDocumentEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<ContextChunkEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<SessionLogEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        // BUG-SESSIONLOG-WS-001..004: session-log CHILD entities carry no workspace
        // query filter. Children are only reachable through their (filtered) parent
        // session; filtering them independently let stamping drift hide rows from
        // the EF graph, producing duplicate-key inserts on upsert, severed required
        // associations on bare submits, and corrupted turn counts. Direct child-set
        // queries must add an explicit parent-workspace predicate (see
        // AppendProcessingDialogAsync and TodoExecutionService turn lookups).
        modelBuilder.Entity<ToolDefinitionEntity>().HasQueryFilter("Workspace", e => e.WorkspaceId == string.Empty || (!string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId));
        modelBuilder.Entity<ToolDefinitionTagEntity>().HasQueryFilter("Workspace", e => e.WorkspaceId == string.Empty || (!string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId));
        modelBuilder.Entity<ToolBucketEntity>().HasQueryFilter("Workspace", e => e.WorkspaceId == string.Empty || (!string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId));
        modelBuilder.Entity<AgentDefinitionEntity>().HasQueryFilter("Workspace", e => e.WorkspaceId == string.Empty || (!string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId));
        modelBuilder.Entity<AgentWorkspaceEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<AgentEventLogEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<GraphEntityEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<GraphRelationshipEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);

        // TR-MCP-TODO-008: workspace-scoped TODO storage. Same pattern as the
        // other multi-tenant entities: never cross workspaces on reads, updates, deletes.
        modelBuilder.Entity<TodoItemEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<TodoAuditHistoryEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<TodoDocumentMetadataEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<RequirementEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<RequirementsRecoveryRunEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<RequirementScopeLayerEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<RequirementTraceabilityLinkEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<MemoryEntity>().HasQueryFilter("Workspace", e =>
            e.Scope == MemoryEntity.GlobalScope
            || (!string.IsNullOrEmpty(_workspaceId)
                && e.Scope == MemoryEntity.WorkspaceScope
                && e.WorkspaceId == _workspaceId));
        modelBuilder.Entity<MemoryIndexEntity>().HasQueryFilter("Workspace", e =>
            e.WorkspaceId == null
            || (!string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId));
        modelBuilder.Entity<UseCaseEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<ActorEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<UseCaseActorEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<UseCaseFlowEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<UseCaseStepEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<UseCaseSpecialRequirementEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<UseCaseExtensionPointEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<UseCaseFrLinkEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<TriageReportEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<TriageGroupEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<TriageResearchRunEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<HandoffIngestionRunEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<HandoffDiagnosticEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<HostileReviewRequestEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<HostileReviewArtifactLinkEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<HostileReviewExecutionEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<HostileReviewFindingEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        modelBuilder.Entity<HostileReviewDiagnosticEntity>().HasQueryFilter("Workspace", e => !string.IsNullOrEmpty(_workspaceId) && e.WorkspaceId == _workspaceId);
        // TR-MCP-QUAD-001: the QuadBrain subsystem is GLOBAL (one quad shared by every workspace and session).
        // Brain-slot definitions and their invocation audit rows are stored under the global workspace
        // (WorkspaceId == "") and visible in every workspace context; the per-session dimension is carried by the
        // invocation's TurnId/metadata, not the workspace. Invocations FK to definitions on (WorkspaceId, SlotId),
        // so both must share the same (global) workspace id.
        modelBuilder.Entity<BrainSlotDefinitionEntity>().HasQueryFilter("Workspace", e => e.WorkspaceId == string.Empty);
        modelBuilder.Entity<BrainSlotInvocationEntity>().HasQueryFilter("Workspace", e => e.WorkspaceId == string.Empty);

        modelBuilder.Entity<ContextDocumentEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<ContextChunkEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<SessionLogEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<SessionLogTurnEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<SessionLogActionEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<SessionLogTurnTagEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<SessionLogTagEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<SessionLogTurnContextEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<SessionLogProcessingDialogEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<ToolDefinitionEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<ToolDefinitionTagEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<ToolBucketEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<AgentDefinitionEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<AgentWorkspaceEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<AgentEventLogEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<GraphEntityEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<GraphRelationshipEntity>().HasIndex(e => e.WorkspaceId);

        // TR-MCP-TODO-008: WorkspaceId indexes on Todo entities. The composite PK
        // on TodoItemEntity / TodoDocumentMetadataEntity already indexes WorkspaceId
        // as leading key; we add a standalone index only on TodoAuditHistoryEntity
        // because its PK is AuditId (identity) and the unique (WorkspaceId, TodoId,
        // Version) index already covers the common filter paths.
        modelBuilder.Entity<TodoAuditHistoryEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<RequirementEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<RequirementsRecoveryRunEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<RequirementScopeLayerEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<RequirementTraceabilityLinkEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<MemoryEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<BrainSlotInvocationEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<TriageReportEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<TriageGroupEntity>().HasIndex(e => e.WorkspaceId);
        modelBuilder.Entity<TriageResearchRunEntity>().HasIndex(e => e.WorkspaceId);

        ApplyDbFkConventions(modelBuilder);
        WorkspaceKeyConversion.Apply(modelBuilder);
    }

    /// <inheritdoc />
    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    /// <inheritdoc />
    /// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Route synchronous Dolt writes through the same transaction guard as asynchronous writes.</remarks>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (Database.IsMySql())
            return SaveChangesAsync(acceptAllChangesOnSuccess, CancellationToken.None).GetAwaiter().GetResult();

        PrepareDbFkChangesAsync(CancellationToken.None).GetAwaiter().GetResult();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    /// <inheritdoc />
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    /// <inheritdoc />
    /// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Verify the active Dolt schema within the write transaction before executing EF mutations.</remarks>
    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        await PrepareDbFkChangesAsync(cancellationToken).ConfigureAwait(false);
        if (ProjectRoute is { } project)
        {
            // 2026-12-06: FR-MCP-184 ac-AuditReachesHub; TR-MCP-AUDIT-004.
            var journal = _projectJournal ?? throw new InvalidOperationException(
                "A project write requires an unversioned audit journal.");
            return await journal.SaveAsync(this, project, _projectActor, _projectEditToken, base.SaveChangesAsync,
                acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        }

        if (Database.IsMySql())
        {
            return await QBrainAi.Support.Mcp.Storage.Database.DoltSchemaWriteGuard.SaveAsync(
                this, base.SaveChangesAsync, acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        }

        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
    }

    private static void ApplyDbFkConventions(ModelBuilder modelBuilder)
    {
        ApplyWorkspaceForeignKeys(modelBuilder);
        ApplySoftDeleteMetadata(modelBuilder);
        ApplySoftDeleteQueryFilters(modelBuilder);
    }

    private string ProductKeyUniqueIndexFilter()
    {
        var providerName = Database.ProviderName ?? string.Empty;
        if (providerName.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            return "\"IsDeleted\" = FALSE";
        if (providerName.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
            return "[IsDeleted] = 0";
        return "\"IsDeleted\" = 0";
    }

    private string BrainSlotEnabledUniqueIndexFilter()
    {
        var providerName = Database.ProviderName ?? string.Empty;
        if (providerName.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            return "\"Enabled\" = TRUE AND \"IsDeleted\" = FALSE";
        if (providerName.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
            return "[Enabled] = 1 AND [IsDeleted] = 0";
        return "\"Enabled\" = 1 AND \"IsDeleted\" = 0";
    }

    private string TriageNullableUniqueIndexFilter(string propertyName)
    {
        var providerName = Database.ProviderName ?? string.Empty;
        if (providerName.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
            return $"[{propertyName}] IS NOT NULL";
        return $"\"{propertyName}\" IS NOT NULL";
    }

    private static void ApplyWorkspaceForeignKeys(ModelBuilder modelBuilder)
    {
        var workspaceClrType = typeof(WorkspaceEntity);
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToArray())
        {
            if (entityType.ClrType == workspaceClrType)
                continue;

            if (entityType.ClrType == typeof(MemoryEntity)
                || entityType.ClrType == typeof(MemoryIndexEntity))
                continue;

            // WorkspaceBannedItemEntity's WorkspaceId IS its parent foreign key; it is configured
            // explicitly (with the WorkspaceEntity.BannedItems inverse navigation) so the generic
            // convention must not add a second, navigation-less relationship on the same column.
            if (entityType.ClrType == typeof(WorkspaceBannedItemEntity))
                continue;

            if (entityType.FindProperty(nameof(WorkspaceEntity.WorkspaceId)) is null)
                continue;

            modelBuilder.Entity(entityType.ClrType)
                .HasOne(workspaceClrType)
                .WithMany()
                .HasForeignKey(nameof(WorkspaceEntity.WorkspaceId))
                .IsRequired()
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    private static void ApplySoftDeleteMetadata(ModelBuilder modelBuilder)
    {
        foreach (var entityType in DurableEntityTypes(modelBuilder).ToArray())
        {
            var builder = modelBuilder.Entity(entityType.ClrType);
            builder.Property<bool>("IsDeleted").HasDefaultValue(false);
            builder.Property<DateTimeOffset?>("DeletedAtUtc");
            builder.Property<string?>("DeletedBy").HasMaxLength(256);
            builder.Property<string?>("DeleteReason").HasMaxLength(1024);
        }
    }

    private static void ApplySoftDeleteQueryFilters(ModelBuilder modelBuilder)
    {
        foreach (var entityType in DurableEntityTypes(modelBuilder).ToArray())
        {
            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var softDeleteFilter = Expression.Equal(
                Expression.Call(
                    typeof(EF),
                    nameof(EF.Property),
                    [typeof(bool)],
                    parameter,
                    Expression.Constant("IsDeleted")),
                Expression.Constant(false));

            modelBuilder.Entity(entityType.ClrType)
                .HasQueryFilter("SoftDelete", Expression.Lambda(softDeleteFilter, parameter));
        }
    }

    private static IEnumerable<Microsoft.EntityFrameworkCore.Metadata.IMutableEntityType> DurableEntityTypes(ModelBuilder modelBuilder)
    {
        return modelBuilder.Model.GetEntityTypes()
            .Where(e => e.ClrType != typeof(DataAuditLogEntity))
            .Where(e => e.GetTableName() is not null)
            .Where(e => e.ClrType.Name.EndsWith("Entity", StringComparison.Ordinal));
    }

    /// <summary>
    /// Prepares tracked changes and honors caller cancellation before SaveChanges work begins.
    /// </summary>
    private Task PrepareDbFkChangesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PrepareDbFkChanges();
        return Task.CompletedTask;
    }

    private void PrepareDbFkChanges()
    {
        StampWorkspaceId();
        WorkspaceKeyConversion.CanonicalizeTrackedValues(ChangeTracker.Entries());
        ApplySoftDeletes();
        BlockPhysicalDeletes();
        BlockAuditRowUpdates();
        // 2026-12-06: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch, TR-MCP-FEDERATION-011.
        // Only the standalone/control model owns these tables.
        if (ProjectRoute is null)
        {
            EnsureWorkspaceRows();
            AppendAuditRows();
            EnsureWorkspaceRows();
        }
        else
        {
            VerifyProjectDiscriminator();
        }
        SanitizeStrings();
    }

    /// <summary>Rejects writes outside the bound project, including snapshots whose parent is outside it.</summary>
    /// <remarks>
    /// 2026-12-06: FR-MCP-176 ac-DifferentHostPathsSameProject; TR-MCP-FEDERATION-003.
    /// 2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite.
    /// An append-only memory snapshot inherits ownership through its existing parent foreign key.
    /// </remarks>
    private void VerifyProjectDiscriminator()
    {
        foreach (var entry in ChangeTracker.Entries().Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            var workspaceId = TryGetWorkspaceId(entry);
            if (entry is { State: EntityState.Added, Entity: MemoryVersionEntity version })
            {
                var parent = Memories.Local.FindEntry(version.MemoryId);
                if (parent?.Entity.Scope == MemoryEntity.WorkspaceScope)
                    workspaceId = TryGetWorkspaceId(parent);
            }

            if (!string.Equals(workspaceId, _workspaceId, StringComparison.Ordinal))
                throw new InvalidOperationException("A project write requires the bound immutable project ID.");
        }
    }

    private void ApplySoftDeletes()
    {
        var now = DateTimeOffset.UtcNow;
        var softDeletedEntries = ChangeTracker.Entries()
                     .Where(e => e.State == EntityState.Deleted && IsDurableAuditableEntry(e))
                     .ToArray();

        foreach (var entry in softDeletedEntries)
        {
            entry.State = EntityState.Modified;
            SetShadowValue(entry, "IsDeleted", true);
            SetShadowValue(entry, "DeletedAtUtc", now);
            SetShadowValue(entry, "DeletedBy", "McpDbContext");
            SetShadowValue(entry, "DeleteReason", "soft_delete");
        }

        SoftDeleteGraphRelationshipsForDeletedEntities(softDeletedEntries, now);
    }

    private void BlockAuditRowUpdates()
    {
        var modifiedAuditKinds = ChangeTracker.Entries()
            .Where(entry => entry.Entity is DataAuditLogEntity or TodoAuditHistoryEntity)
            .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            .Select(entry => entry.Metadata.ClrType.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (modifiedAuditKinds.Length > 0)
            throw new InvalidOperationException(
                "Audit rows are append-only and cannot be updated or deleted. Entities: "
                + string.Join(", ", modifiedAuditKinds));
    }

    private void BlockPhysicalDeletes()
    {
        var physicalDeletes = ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Deleted && IsPersistentEntityEntry(e))
            .Select(e => e.Metadata.ClrType.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        if (physicalDeletes.Length == 0)
            return;

        throw new InvalidOperationException(
            "Physical deletes are blocked for persistent MCP data. Use soft-delete metadata instead. Entities: "
            + string.Join(", ", physicalDeletes));
    }

    private void SoftDeleteGraphRelationshipsForDeletedEntities(
        IReadOnlyCollection<Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry> softDeletedEntries,
        DateTimeOffset now)
    {
        var graphEntityIds = softDeletedEntries
            .Select(e => e.Entity)
            .OfType<GraphEntityEntity>()
            .Select(e => e.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (graphEntityIds.Length == 0)
            return;

        var relationships = GraphRelationships
            .IgnoreQueryFilters()
            .Where(r => graphEntityIds.Contains(r.SourceEntityId) || graphEntityIds.Contains(r.TargetEntityId))
            .ToArray();

        foreach (var relationship in relationships)
        {
            var entry = Entry(relationship);
            if (TryGetSoftDeleteValue(entry))
                continue;

            entry.State = EntityState.Modified;
            SetShadowValue(entry, "IsDeleted", true);
            SetShadowValue(entry, "DeletedAtUtc", now);
            SetShadowValue(entry, "DeletedBy", "McpDbContext");
            SetShadowValue(entry, "DeleteReason", "parent_graph_entity_soft_delete");
        }
    }

    private void EnsureWorkspaceRows()
    {
        var workspaceIds = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(e => e.Entity is not WorkspaceEntity)
            .Select(e => TryGetWorkspaceId(e))
            .Where(id => id is not null)
            .Select(id => WorkspaceIdentity.CanonicalizeWorkspaceId(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var workspaceId in workspaceIds)
        {
            if (Workspaces.Local.Any(w => string.Equals(WorkspaceIdentity.CanonicalizeWorkspaceId(w.WorkspaceId), workspaceId, StringComparison.OrdinalIgnoreCase)))
                continue;

            try
            {
                if (Workspaces.IgnoreQueryFilters().Any(w => w.WorkspaceId == workspaceId))
                    continue;
            }
            catch (DbException ex) when (IsWorkspaceBootstrapSchemaUnavailable(ex))
            {
                continue;
            }

            Workspaces.Add(CreateImplicitWorkspace(workspaceId));
        }
    }

    private static bool IsWorkspaceBootstrapSchemaUnavailable(DbException exception)
    {
        return exception.Message.Contains("Workspaces", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("WorkspaceId", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase);
    }

    private static WorkspaceEntity CreateImplicitWorkspace(string workspaceId)
    {
        var now = DateTimeOffset.UtcNow;
        var path = workspaceId;
        var name = string.IsNullOrWhiteSpace(path)
            ? "global"
            : Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        return new WorkspaceEntity
        {
            WorkspaceId = workspaceId,
            WorkspacePath = path,
            Name = string.IsNullOrWhiteSpace(name) ? "workspace" : name,
            TodoPath = "docs/todo.yaml",
            IsEnabled = true,
            DateTimeCreated = now,
            DateTimeModified = now,
        };
    }

    private void AppendAuditRows()
    {
        if (!IsAuditTableAvailable())
            return;

        var now = DateTimeOffset.UtcNow;
        var auditRows = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(IsDurableAuditableEntry)
            .Select(e => CreateAuditRow(e, now))
            .Where(e => e is not null)
            .Select(e => e!)
            .ToArray();

        if (auditRows.Length == 0)
            return;

        DataAuditLogs.AddRange(auditRows);
    }

    private bool IsAuditTableAvailable()
    {
        try
        {
            _ = DataAuditLogs.IgnoreQueryFilters().Any();
            return true;
        }
        catch (DbException ex) when (IsWorkspaceBootstrapSchemaUnavailable(ex))
        {
            return false;
        }
    }

    private static DataAuditLogEntity? CreateAuditRow(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, DateTimeOffset now)
    {
        var action = entry.State switch
        {
            EntityState.Added => "create",
            EntityState.Deleted => "delete",
            EntityState.Modified when TryGetSoftDeleteValue(entry) => "delete",
            EntityState.Modified => "update",
            _ => null,
        };

        if (action is null)
            return null;

        return new DataAuditLogEntity
        {
            AuditId = Guid.NewGuid().ToString("N"),
            WorkspaceId = TryGetWorkspaceId(entry) ?? string.Empty,
            EntityKind = entry.Metadata.ClrType.Name,
            EntityKey = BuildEntityKey(entry),
            Action = action,
            Actor = "McpDbContext",
            SourceType = "McpDbContext",
            OccurredAtUtc = now,
            PreviousSnapshotJson = entry.State == EntityState.Added ? null : SnapshotJson(entry, originalValues: true),
            CurrentSnapshotJson = entry.State == EntityState.Deleted ? null : SnapshotJson(entry, originalValues: false),
        };
    }

    private static string BuildEntityKey(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry)
    {
        var key = entry.Metadata.FindPrimaryKey();
        var properties = key?.Properties.Count > 0 ? key.Properties : entry.Properties.Select(p => p.Metadata).ToList();
        return string.Join("|", properties.Select(p =>
        {
            var value = entry.Property(p.Name).CurrentValue ?? entry.Property(p.Name).OriginalValue;
            return $"{p.Name}={value}";
        }));
    }

    private static string SnapshotJson(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, bool originalValues)
    {
        var snapshot = entry.Properties
            .OrderBy(p => p.Metadata.Name, StringComparer.Ordinal)
            .ToDictionary(
                p => p.Metadata.Name,
                p => SanitizeAuditValue(p.Metadata.Name, originalValues ? p.OriginalValue : p.CurrentValue));

        return JsonSerializer.Serialize(snapshot, StorageAuditJsonContext.Default.DictionaryStringObject);
    }

    private static object? SanitizeAuditValue(string name, object? value)
    {
        if (value is null)
            return null;

        if (name.Contains("Token", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Secret", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Password", StringComparison.OrdinalIgnoreCase)
            || name.Contains("ApiKey", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Key", StringComparison.OrdinalIgnoreCase))
        {
            return "[redacted]";
        }

        return value;
    }

    private static string? TryGetWorkspaceId(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry)
    {
        var property = entry.Properties.FirstOrDefault(p => p.Metadata.Name == nameof(WorkspaceEntity.WorkspaceId));
        return property?.CurrentValue as string ?? property?.OriginalValue as string;
    }

    private static bool TryGetSoftDeleteValue(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry)
    {
        var property = entry.Properties.FirstOrDefault(p => p.Metadata.Name == "IsDeleted");
        return property?.CurrentValue is true;
    }

    private static bool IsDurableAuditableEntry(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry)
    {
        return entry.Entity is not DataAuditLogEntity
            && entry.Entity is not WorkspaceEntity { WorkspaceId: "" }
            && entry.Metadata.GetTableName() is not null
            && entry.Metadata.ClrType.Name.EndsWith("Entity", StringComparison.Ordinal)
            && entry.Properties.Any(p => p.Metadata.Name == "IsDeleted");
    }

    private static bool IsPersistentEntityEntry(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry)
    {
        return entry.Metadata.GetTableName() is not null
            && entry.Metadata.ClrType.Name.EndsWith("Entity", StringComparison.Ordinal);
    }

    private static void SetShadowValue(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, string propertyName, object? value)
    {
        var property = entry.Properties.FirstOrDefault(p => p.Metadata.Name == propertyName);
        if (property is not null)
            property.CurrentValue = value;
    }

    private void StampWorkspaceId()
    {
        foreach (var entry in ChangeTracker.Entries()
                     .Where(e => e.State == EntityState.Added))
        {
            var prop = entry.Properties
                .FirstOrDefault(p => p.Metadata.Name == nameof(ContextDocumentEntity.WorkspaceId));
            if (prop is not null && prop.CurrentValue is string val && val.Length == 0)
            {
                var resolvedWorkspaceId = ResolveWorkspaceIdForAddedEntity(entry.Entity);
                if (resolvedWorkspaceId is not null)
                    prop.CurrentValue = WorkspaceIdentity.CanonicalizeWorkspaceId(resolvedWorkspaceId);
            }
        }
    }

    private string? ResolveWorkspaceIdForAddedEntity(object entity)
    {
        return entity switch
        {
            ToolDefinitionEntity toolDefinition => toolDefinition.WorkspacePath ?? string.Empty,
            ToolDefinitionTagEntity toolDefinitionTag => ResolveToolDefinitionTagWorkspaceId(toolDefinitionTag),
            // TR-MCP-QUAD-001: QuadBrain brain-slot definitions and invocation rows are global; always stamp "".
            BrainSlotDefinitionEntity => string.Empty,
            BrainSlotInvocationEntity => string.Empty,
            // BUG-SESSIONLOG-WS-002: session-log children always inherit the parent
            // graph's stamp so a single session never holds mixed WorkspaceIds.
            SessionLogTurnEntity turn => FirstNonEmpty(turn.SessionLog?.WorkspaceId),
            SessionLogActionEntity child => FirstNonEmpty(child.SessionLogTurn?.WorkspaceId, child.SessionLogTurn?.SessionLog?.WorkspaceId),
            SessionLogTurnTagEntity child => FirstNonEmpty(child.SessionLogTurn?.WorkspaceId, child.SessionLogTurn?.SessionLog?.WorkspaceId),
            SessionLogTagEntity child => FirstNonEmpty(child.SessionLog?.WorkspaceId),
            SessionLogTurnContextEntity child => FirstNonEmpty(child.SessionLogTurn?.WorkspaceId, child.SessionLogTurn?.SessionLog?.WorkspaceId),
            SessionLogProcessingDialogEntity child => FirstNonEmpty(child.SessionLogTurn?.WorkspaceId, child.SessionLogTurn?.SessionLog?.WorkspaceId),
            SessionLogCommitEntity child => FirstNonEmpty(child.SessionLogTurn?.WorkspaceId, child.SessionLogTurn?.SessionLog?.WorkspaceId),
            SessionLogCommitFileEntity child => FirstNonEmpty(child.SessionLogCommit?.WorkspaceId, child.SessionLogCommit?.SessionLogTurn?.WorkspaceId, child.SessionLogCommit?.SessionLogTurn?.SessionLog?.WorkspaceId),
            // Agent child rows inherit the parent's workspace so global ("") built-in definitions
            // never get stamped with the ambient workspace.
            AgentDefinitionModelEntity child when child.AgentDefinition is not null => child.AgentDefinition.WorkspaceId,
            AgentWorkspaceListItemEntity child when child.AgentWorkspace is not null => child.AgentWorkspace.WorkspaceId,
            SessionLogTurnStringListEntity child => FirstNonEmpty(child.SessionLogTurn?.WorkspaceId, child.SessionLogTurn?.SessionLog?.WorkspaceId),
            _ when _workspaceId.Length > 0 => _workspaceId,
            _ => null,
        };

        string? FirstNonEmpty(params string?[] candidates)
        {
            foreach (var candidate in candidates)
            {
                if (!string.IsNullOrEmpty(candidate))
                    return candidate;
            }

            return _workspaceId.Length > 0 ? _workspaceId : null;
        }
    }

    private string ResolveToolDefinitionTagWorkspaceId(ToolDefinitionTagEntity toolDefinitionTag)
    {
        if (toolDefinitionTag.ToolDefinition is not null)
            return toolDefinitionTag.ToolDefinition.WorkspaceId;

        return _workspaceId;
    }

    private void SanitizeStrings()
    {
        foreach (var entry in ChangeTracker.Entries()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            foreach (var prop in entry.Properties)
            {
                if (prop.Metadata.ClrType != typeof(string)) continue;
                if (prop.CurrentValue is not string s || s.Length == 0) continue;

                var sanitized = LineSanitizer.Sanitize(s);
                if (!ReferenceEquals(sanitized, s))
                    prop.CurrentValue = sanitized;
            }
        }
    }
}
