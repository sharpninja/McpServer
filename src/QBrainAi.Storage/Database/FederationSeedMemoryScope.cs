using System.Collections.Immutable;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Reads the B2-admitted memory graph from one frozen workspace.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, FR-MCP-MEMORY-008;
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. Retain nonportable memory history and learned co-retrieval
/// in the source while preserving each admitted memory's entire version history.</remarks>
internal static class FederationSeedMemoryScope
{
    /// <summary>Returns the exact admitted parents, versions and edges for the plan and seed reader.</summary>
    /// <param name="source">Read-only provider for the selected snapshot.</param>
    /// <param name="tables">Validated memory projections from the legacy model and project schema.</param>
    /// <param name="workspaceId">Exact source workspace key.</param>
    /// <param name="isPortableValue">The server's approved field-specific portability and sanitizer policy.</param>
    /// <param name="cancellationToken">Cancels inspection of the frozen source.</param>
    /// <returns>Independently scoped rows indexed by their exact source table.</returns>
    /// <exception cref="InvalidOperationException">A required relationship or model projection is missing.</exception>
    internal static async Task<ImmutableDictionary<FederationMigrationTableName, ImmutableArray<object?[]>>> ReadAsync(
        FederationFrozenMigrationSource source,
        IReadOnlyDictionary<FederationMigrationRowScope, (FederationMigrationTableName Table, FederationMigrationProjection Projection)> tables,
        string workspaceId, Func<string, string, bool> isPortableValue, CancellationToken cancellationToken)
    {
        var memories = RequireTable(tables, FederationMigrationRowScope.Memory, "Memories");
        var versions = RequireTable(tables, FederationMigrationRowScope.MemoryVersion, "MemoryVersions");
        var edges = RequireTable(tables, FederationMigrationRowScope.MemoryEdge, "MemoryEdges");
        var workspaceColumn = memories.Projection.ProjectColumn
            ?? throw new InvalidOperationException("The memory projection must identify the owning workspace.");
        var workspace = new FederationMigrationSourceScope(workspaceColumn, workspaceId);
        var memoryId = ColumnIndex(memories.Projection, nameof(MemoryEntity.Id));
        var memoryScope = ColumnIndex(memories.Projection, nameof(MemoryEntity.Scope));
        var approved = new Dictionary<string, object?[]>(StringComparer.Ordinal);

        await foreach (var row in source.ReadRowsAsync(memories.Table, memories.Projection.Columns, workspace, cancellationToken)
            .ConfigureAwait(false))
        {
            if (!string.Equals(row[memoryScope] as string, MemoryEntity.WorkspaceScope, StringComparison.Ordinal) ||
                !IsPortable(memories.Projection, row, isPortableValue))
                continue;

            var id = ReadKey(row, memoryId);
            if (!approved.TryAdd(id, row))
                throw new InvalidOperationException("Duplicate memory identity in the frozen source.");
        }

        var versionParent = ColumnIndex(versions.Projection, nameof(MemoryVersionEntity.MemoryId));
        var versionRows = new List<(string Parent, object?[] Row)>();
        await foreach (var row in source.ReadRowsAsync(versions.Table, versions.Projection.Columns, null, cancellationToken)
            .ConfigureAwait(false))
        {
            var parent = ReadKey(row, versionParent);
            if (!approved.ContainsKey(parent))
                continue;

            if (IsPortable(versions.Projection, row, isPortableValue))
                versionRows.Add((parent, row));
            else
                approved.Remove(parent);
        }

        var edgeSource = ColumnIndex(edges.Projection, nameof(MemoryEdgeEntity.FromMemoryId));
        var edgeTarget = ColumnIndex(edges.Projection, nameof(MemoryEdgeEntity.ToMemoryId));
        var edgeType = ColumnIndex(edges.Projection, nameof(MemoryEdgeEntity.EdgeType));
        var edgeRows = ImmutableArray.CreateBuilder<object?[]>();
        await foreach (var row in source.ReadRowsAsync(edges.Table, edges.Projection.Columns, null, cancellationToken)
            .ConfigureAwait(false))
        {
            if (approved.ContainsKey(ReadKey(row, edgeSource)) && approved.ContainsKey(ReadKey(row, edgeTarget)) &&
                !string.Equals(row[edgeType] as string, "co-retrieved", StringComparison.OrdinalIgnoreCase) &&
                IsPortable(edges.Projection, row, isPortableValue))
                edgeRows.Add(row);
        }

        return ImmutableDictionary<FederationMigrationTableName, ImmutableArray<object?[]>>.Empty
            .Add(memories.Table, [.. approved.Values])
            .Add(versions.Table, [.. versionRows.Where(row => approved.ContainsKey(row.Parent)).Select(row => row.Row)])
            .Add(edges.Table, edgeRows.ToImmutable());
    }

    private static (FederationMigrationTableName Table, FederationMigrationProjection Projection) RequireTable(
        IReadOnlyDictionary<FederationMigrationRowScope, (FederationMigrationTableName Table, FederationMigrationProjection Projection)> tables,
        FederationMigrationRowScope scope, string expectedName) =>
        tables.TryGetValue(scope, out var found) && found.Table.Table == expectedName
            ? found
            : throw new InvalidOperationException($"Missing approved memory projection for '{expectedName}'.");

    private static int ColumnIndex(FederationMigrationProjection projection, string name)
    {
        for (var index = 0; index < projection.Columns.Length; index++)
        {
            if (string.Equals(projection.Columns[index].Name, name, StringComparison.Ordinal))
                return index;
        }

        throw new InvalidOperationException($"Memory projection is missing relationship field '{name}'.");
    }

    private static string ReadKey(object?[] row, int index) =>
        row[index] is string value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException("Invalid memory relationship key in the frozen source.");

    private static bool IsPortable(
        FederationMigrationProjection projection, object?[] row, Func<string, string, bool> isPortableValue)
    {
        for (var index = 0; index < row.Length; index++)
        {
            var field = projection.Columns[index].Name;
            if (field != projection.ProjectColumn && row[index] is string value && !isPortableValue(field, value))
                return false;
        }

        return true;
    }
}
