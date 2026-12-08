using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Builds the authored Dolt model independently of the standalone and host control models.</summary>
/// <remarks>
/// 2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets and ac-BackgroundWritersDoNotDirtyVersionedBranch,
/// TR-MCP-FEDERATION-011, TEST-MCP-232. Applies the Ph0 table, column, and relationship classification.
/// </remarks>
internal static class FederationProjectModelCustomizer
{
    /// <summary>The entity types admitted by the Ph0 authored project storage classification.</summary>
    private static readonly HashSet<Type> s_projectTypes =
    [
        typeof(ActorEntity),
        typeof(MemoryEdgeEntity),
        typeof(MemoryEntity),
        typeof(MemoryVersionEntity),
        typeof(RequirementAcceptanceCriterionEntity),
        typeof(RequirementEntity),
        typeof(RequirementScopeLayerEntity),
        typeof(RequirementTraceabilityLinkEntity),
        typeof(TodoCompletedGroupEntity),
        typeof(TodoCompletedItemEntity),
        typeof(TodoDocumentMetadataEntity),
        typeof(TodoDocumentNoteEntity),
        typeof(TodoItemEntity),
        typeof(TodoItemListItemEntity),
        typeof(TodoItemTaskEntity),
        typeof(TodoRequirementLinkEntity),
        typeof(UseCaseActorEntity),
        typeof(UseCaseEntity),
        typeof(UseCaseExtensionPointEntity),
        typeof(UseCaseFlowEntity),
        typeof(UseCaseFrLinkEntity),
        typeof(UseCaseSpecialRequirementEntity),
        typeof(UseCaseStepEntity),
        typeof(WorkspaceBannedItemEntity),
    ];

    /// <summary>Restricts the authored project model before applying Dolt physical mappings.</summary>
    /// <param name="modelBuilder">The project context's model builder.</param>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    /// <param name="schemaVersion">Enrolled schema selecting its supported authored domains.</param>
    internal static void SelectEntities(ModelBuilder modelBuilder, string schemaVersion)
    {
        var operationalTypes = modelBuilder.Model.GetEntityTypes()
            .Select(entity => entity.ClrType)
            .Where(type => !s_projectTypes.Contains(type))
            .Distinct()
            .ToArray();

        foreach (var type in operationalTypes)
            modelBuilder.Ignore(type);

        if (schemaVersion == FederationProjectRoute.SeedRecoverySchema)
        {
            // 2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-1/2/3;
            // FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.
            var workspace = modelBuilder.Entity<FederationPortableWorkspace>().ToTable(FederationPortableWorkspace.TableName);
            workspace.HasKey(row => row.WorkspaceId);
            workspace.Property(row => row.WorkspaceId).HasMaxLength(36);
            workspace.Property(row => row.Name).HasMaxLength(512).IsRequired();

            // 2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.
            var promoted = modelBuilder.Entity<FederationPromotedSession>().ToTable(FederationPromotedSession.TableName);
            promoted.HasKey(row => new { row.WorkspaceId, row.OriginNodeId, row.SourceType, row.SessionId });
            promoted.Property(row => row.WorkspaceId).HasMaxLength(36);
            promoted.Property(row => row.OriginNodeId).HasMaxLength(16);
            promoted.Property(row => row.SourceType).HasMaxLength(64);
            promoted.Property(row => row.SessionId).HasMaxLength(256);
            promoted.Property(row => row.PayloadHash).HasMaxLength(64).IsRequired();
            promoted.Property(row => row.Payload).IsRequired();
        }

        // WorkspaceId remains the authoritative project key. Its host-workspace row
        // and navigations are present only in the control model.
        modelBuilder.Entity<MemoryEntity>().Ignore(entity => entity.EmbeddingStatus);
        modelBuilder.Entity<TodoItemEntity>().Ignore(entity => entity.IdempotencyKey);
        modelBuilder.Entity<TodoDocumentMetadataEntity>()
            .Ignore(entity => entity.LastImportedFromYamlUtc)
            .Ignore(entity => entity.LastProjectedToYamlUtc)
            .Ignore(entity => entity.LastProjectionFailureUtc)
            .Ignore(entity => entity.LastProjectionFailureMessage);
    }
}
