using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore.Metadata;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Physical source tables and column rules reconciled with the approved Dolt project model.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and FR-MCP-FED-BACKFILL-001
/// review20261110-1; TR-MCP-FEDERATION-014 and TR-MCP-FED-BACKFILL-001; TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.
/// Uses the authored project model established in Phase 2 and the accepted B2 source catalog.</remarks>
internal static class FederationSeedModelCatalog
{
    private static readonly FederationMigrationPolicy s_project =
        new(FederationMigrationDisposition.Project, "Authored project columns in the Dolt project model");
    private static readonly FederationMigrationPolicy s_operational =
        new(FederationMigrationDisposition.Operational, "Retained with the legacy host state");
    private static readonly FederationMigrationPolicy s_audit =
        new(FederationMigrationDisposition.Audit, "Retained historical audit with separate audit backfill");
    private static readonly FederationMigrationPolicy s_derived =
        new(FederationMigrationDisposition.Derived, "Derived memory index rebuilt from accepted project data");
    private static readonly FederationMigrationPolicy s_schemaHistory =
        new(FederationMigrationDisposition.Excluded, "Preserved source migration history with a separate target schema");

    private static readonly HashSet<Type> s_operationalTypes =
    [
        typeof(AgentDefinitionEntity),
        typeof(AgentDefinitionModelEntity),
        typeof(AgentEventLogEntity),
        typeof(AgentWorkspaceEntity),
        typeof(AgentWorkspaceListItemEntity),
        typeof(BrainSlotDefinitionEntity),
        typeof(BrainSlotInvocationEntity),
        typeof(ContextChunkEntity),
        typeof(ContextDocumentEntity),
        typeof(FederationConflictEntity),
        typeof(FederationOperationEntity),
        typeof(FederationOutboxEntity),
        typeof(FederationProxyEntity),
        typeof(FederationWorkspaceEntity),
        typeof(GraphEntityEntity),
        typeof(GraphRelationshipEntity),
        typeof(HandoffDiagnosticEntity),
        typeof(HandoffIngestionRunEntity),
        typeof(HostileReviewArtifactLinkEntity),
        typeof(HostileReviewDiagnosticEntity),
        typeof(HostileReviewExecutionEntity),
        typeof(HostileReviewFindingEntity),
        typeof(HostileReviewRequestEntity),
        typeof(ProductEntity),
        typeof(ProductWorkspaceMembershipEntity),
        typeof(RequirementsRecoveryRunEntity),
        typeof(SessionLogActionEntity),
        typeof(SessionLogCommitEntity),
        typeof(SessionLogCommitFileEntity),
        typeof(SessionLogEntity),
        typeof(SessionLogProcessingDialogEntity),
        typeof(SessionLogTagEntity),
        typeof(SessionLogTurnContextEntity),
        typeof(SessionLogTurnEntity),
        typeof(SessionLogTurnStringListEntity),
        typeof(SessionLogTurnTagEntity),
        typeof(ToolBucketEntity),
        typeof(ToolDefinitionEntity),
        typeof(ToolDefinitionTagEntity),
        typeof(TriageGroupEntity),
        typeof(TriageReportEntity),
        typeof(TriageReportListItemEntity),
        typeof(TriageResearchRunEntity),
        typeof(WorkspaceEntity),
    ];

    /// <summary>Resolves exact physical and logical table shapes from both installed model definitions.</summary>
    /// <param name="source">Legacy provider relational model.</param>
    /// <param name="project">The role-specific Dolt project model.</param>
    /// <param name="provider">Legacy provider used for physical schema names.</param>
    /// <returns>Policies and projections indexed by physical source table identity.</returns>
    /// <exception cref="InvalidOperationException">A table or column has no approved disposition.</exception>
    internal static ImmutableDictionary<string, FederationSeedTableRule> Create(
        IRelationalModel source, IRelationalModel project, McpDatabaseProviderKind provider)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(project);
        var schema = provider switch
        {
            McpDatabaseProviderKind.Sqlite => "",
            McpDatabaseProviderKind.PostgreSql => "public",
            McpDatabaseProviderKind.SqlServer => "dbo",
            _ => throw new InvalidOperationException("unsupported_provider"),
        };
        var authored = project.Tables.ToDictionary(table => table.Name, StringComparer.Ordinal);
        // 2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.
        // This target is synthesized from a selected graph across the operational source families.
        authored.Remove(FederationPromotedSession.TableName);
        var rules = ImmutableDictionary.CreateBuilder<string, FederationSeedTableRule>(StringComparer.Ordinal);
        foreach (var sourceTable in source.Tables)
        {
            var name = new FederationMigrationTableName(sourceTable.Schema ?? schema, sourceTable.Name);
            var actualColumns = sourceTable.Columns.Select(column => column.Name).Order(StringComparer.Ordinal).ToImmutableArray();
            var type = sourceTable.EntityTypeMappings.Single().TypeBase.ClrType;
            if (authored.Remove(sourceTable.Name, out var targetTable))
            {
                var columns = targetTable.Columns.OrderBy(column => column.Name, StringComparer.Ordinal)
                    .Select(column => BindColumn(sourceTable, column.Name)).ToImmutableArray();
                rules.Add(name.QualifiedName, new(s_project, actualColumns, columns, CreateProjection(sourceTable, type, columns)));
                continue;
            }

            var policy = type switch
            {
                _ when type == typeof(TodoAuditHistoryEntity) || type == typeof(DataAuditLogEntity) => s_audit,
                _ when type == typeof(MemoryIndexEntity) => s_derived,
                _ when s_operationalTypes.Contains(type) => s_operational,
                _ => throw new InvalidOperationException($"Unclassified migration table '{name.QualifiedName}'."),
            };
            var admittedColumns = policy == s_audit
                ? actualColumns.Select(column => BindColumn(sourceTable, column)).ToImmutableArray()
                : [];
            var projection = policy == s_audit ? CreateProjection(sourceTable, type, admittedColumns) : null;
            rules.Add(name.QualifiedName, new(policy, actualColumns, admittedColumns, projection)
            {
                // 2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.
                // These local review entities exist in the EF model but may not be installed on a legacy source.
                MayBeAbsent = type == typeof(HostileReviewArtifactLinkEntity) ||
                    type == typeof(HostileReviewDiagnosticEntity) || type == typeof(HostileReviewExecutionEntity) ||
                    type == typeof(HostileReviewFindingEntity) || type == typeof(HostileReviewRequestEntity),
            });
        }

        if (authored.Count != 0)
            throw new InvalidOperationException($"Legacy source mapping missing for '{authored.Keys.Order(StringComparer.Ordinal).First()}'.");

        var history = new FederationMigrationTableName(schema, "__EFMigrationsHistory");
        rules.Add(history.QualifiedName, new(s_schemaHistory, ["MigrationId", "ProductVersion"], []));
        if (provider == McpDatabaseProviderKind.Sqlite)
        {
            // 2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.
            // SQLite EF owns this optional migration guard. An active lock would violate quiescence.
            rules.Add("__EFMigrationsLock", new(
                new(FederationMigrationDisposition.Operational, "SQLite provider migration lock retained at source"),
                ["Id", "Timestamp"], []) { MayBeAbsent = true, MustBeEmpty = true });
        }

        return rules.ToImmutable();
    }

    /// <summary>Derives direct and inherited workspace scopes from the model and B2 dispositions.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// Memory versions and edges inherit scope through the admitted memory graph.</remarks>
    private static FederationMigrationProjection CreateProjection(
        ITable table, Type type, ImmutableArray<FederationMigrationColumn> columns)
    {
        var scope = type switch
        {
            _ when type == typeof(MemoryEntity) => FederationMigrationRowScope.Memory,
            _ when type == typeof(MemoryVersionEntity) => FederationMigrationRowScope.MemoryVersion,
            _ when type == typeof(MemoryEdgeEntity) => FederationMigrationRowScope.MemoryEdge,
            _ => FederationMigrationRowScope.Workspace,
        };
        var inherits = scope is FederationMigrationRowScope.MemoryVersion or FederationMigrationRowScope.MemoryEdge;
        var workspaceColumn = inherits
            ? null
            : table.FindColumn(nameof(WorkspaceEntity.WorkspaceId))?.Name
                ?? throw new InvalidOperationException($"No approved workspace key for '{table.Name}'.");
        return new($"phase3-seed:{table.Name}:1", columns, workspaceColumn) { RowScope = scope };
    }

    /// <summary>Binds an approved legacy property to its portable scalar type.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    internal static FederationMigrationColumn BindColumn(ITable table, string name)
    {
        var physical = table.FindColumn(name) ??
            throw new InvalidOperationException($"Legacy source mapping missing for '{table.Name}.{name}'.");
        var clrType = physical.PropertyMappings.Select(mapping => mapping.Property.ClrType).Distinct().Single();
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        var kind = Type.GetTypeCode(type) switch
        {
            TypeCode.String => FederationMigrationValueKind.Text,
            TypeCode.Boolean => FederationMigrationValueKind.Boolean,
            TypeCode.Int32 => FederationMigrationValueKind.Int32,
            TypeCode.Int64 => FederationMigrationValueKind.Int64,
            TypeCode.Double => FederationMigrationValueKind.Double,
            TypeCode.Decimal => FederationMigrationValueKind.Decimal,
            TypeCode.DateTime => FederationMigrationValueKind.UtcInstant,
            _ when type == typeof(DateTimeOffset) => FederationMigrationValueKind.UtcInstant,
            _ when type == typeof(byte[]) => FederationMigrationValueKind.Bytes,
            _ => throw new InvalidOperationException($"No approved seed type for '{table.Name}.{name}'."),
        };
        return new(name, kind);
    }
}

/// <summary>Approved source column census and selected data columns for a particular physical table.</summary>
/// <param name="Policy">Explicit migration treatment for the table.</param>
/// <param name="PhysicalColumns">All expected source columns, including excluded operational values.</param>
/// <param name="AdmittedColumns">Ordered project or audit columns eligible after applying the row scope.</param>
/// <param name="Projection">Approved column and workspace rule for an admitted domain.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and FR-MCP-FED-BACKFILL-001
/// review20261110-1; TR-MCP-FEDERATION-014 and TR-MCP-FED-BACKFILL-001; TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record FederationSeedTableRule(
    FederationMigrationPolicy Policy,
    ImmutableArray<string> PhysicalColumns,
    ImmutableArray<FederationMigrationColumn> AdmittedColumns,
    FederationMigrationProjection? Projection = null)
{
    /// <summary>Gets whether a provider-managed support table may be absent.</summary>
    internal bool MayBeAbsent { get; init; }

    /// <summary>Gets whether any row signals an active writer on the selected source.</summary>
    internal bool MustBeEmpty { get; init; }
}