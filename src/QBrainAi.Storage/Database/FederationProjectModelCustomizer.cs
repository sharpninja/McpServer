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
    internal static void SelectEntities(ModelBuilder modelBuilder)
    {
        var operationalTypes = modelBuilder.Model.GetEntityTypes()
            .Select(entity => entity.ClrType)
            .Where(type => !s_projectTypes.Contains(type))
            .Distinct()
            .ToArray();

        foreach (var type in operationalTypes)
            modelBuilder.Ignore(type);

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
