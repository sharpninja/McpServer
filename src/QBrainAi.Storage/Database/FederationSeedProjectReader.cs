using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Metadata;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Model-bound addresses and source/target projections for one admitted authored table.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-ResumeAfterBatchCommit;
/// FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
internal sealed record FederationSeedProjectTable(
    FederationMigrationTableName Source, FederationMigrationTablePlan Plan, ITable Target,
    ImmutableArray<FederationMigrationColumn> Keys, ImmutableArray<int> KeyIndexes,
    ImmutableHashSet<string> DateTimeColumns);

/// <summary>Reads approved legacy values in dependency and stable source-key order for the Dolt seed.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-ResumeAfterBatchCommit;
/// FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
internal sealed class FederationSeedProjectReader
{
    /// <summary>Prepares the exact approved source audit roster in the separate origin ledger.</summary>
    /// <remarks>2026-12-08: FR-MCP-AUDIT-001, FR-MCP-FED-BACKFILL-001 review20261110-2;
    /// TR-MCP-AUDIT-004 and TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
    internal Task<FederationHistoricalAuditPreparation> PrepareHistoricalAuditAsync(
        FederationAuditLedger ledger, CancellationToken cancellationToken) =>
        FederationSeedHistoricalAudit.PrepareAsync(_source, _manifest, ledger, cancellationToken);

    /// <summary>Rereads prepared history against the authorized frozen source without appending to the ledger.</summary>
    /// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    internal Task<FederationHistoricalAuditPreparation> VerifyHistoricalAuditAsync(
        FederationAuditLedger ledger, CancellationToken cancellationToken) =>
        FederationSeedHistoricalAudit.PrepareAsync(_source, _manifest, ledger, cancellationToken, verifyOnly: true);

    private readonly FederationFrozenMigrationSource _source;
    private readonly FederationMigrationManifest _manifest;
    private readonly FederationMigrationIdentityMap _aliases;
    private readonly ImmutableArray<FederationSeedProjectTable> _tables;
    private readonly ImmutableDictionary<FederationMigrationTableName, ImmutableArray<object?[]>> _selectedRows;

    private FederationSeedProjectReader(FederationFrozenMigrationSource source, FederationMigrationManifest manifest,
        ImmutableArray<FederationSeedProjectTable> tables,
        ImmutableDictionary<FederationMigrationTableName, ImmutableArray<object?[]>> memories)
    {
        _source = source;
        _manifest = manifest;
        _aliases = new FederationMigrationIdentityMap(manifest);
        _tables = tables;
        _selectedRows = memories;
    }

    /// <summary>Checks both model rosters and captures inherited memory ownership on the same read transaction.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<FederationSeedProjectReader> CreateAsync(
        FederationFrozenMigrationSource source, FederationMigrationManifest manifest, IRelationalModel sourceModel,
        IRelationalModel targetModel, Func<string, string, bool>? isPortableMemoryValue,
        Func<string?, string?>? sanitizePortableText, ImmutableArray<FederationPromotedSession> snapshots,
        CancellationToken cancellationToken)
    {
        var sourceSchema = source.Provider switch
        {
            McpDatabaseProviderKind.PostgreSql => "public",
            McpDatabaseProviderKind.SqlServer => "dbo",
            _ => "",
        };
        var sources = sourceModel.Tables.ToDictionary(
            table => new FederationMigrationTableName(table.Schema ?? sourceSchema, table.Name).QualifiedName,
            StringComparer.Ordinal);
        var targets = targetModel.Tables.ToDictionary(table => table.Name, StringComparer.Ordinal);
        var admitted = new Dictionary<string, FederationSeedProjectTable>(StringComparer.Ordinal);
        foreach (var plan in manifest.Tables.Where(table => table.Policy.Disposition == FederationMigrationDisposition.Project))
        {
            if (!sources.TryGetValue(plan.Table.Name, out var legacy) ||
                !targets.TryGetValue(legacy.Name, out var target) ||
                legacy.PrimaryKey is not { } primaryKey || plan.Table.Projection is not { } projection ||
                !projection.Columns.Select(column => column.Name).ToHashSet(StringComparer.Ordinal)
                    .SetEquals(target.Columns.Select(column => column.Name)))
                throw new InvalidOperationException("incompatible_schema");

            var keyIndexes = primaryKey.Columns.Select(column =>
                IndexOf(projection, column.Name)).ToImmutableArray();
            var keys = keyIndexes.Select(index => projection.Columns[index]).ToImmutableArray();
            var dates = target.Columns.Where(column => column.PropertyMappings.Any(mapping =>
                (Nullable.GetUnderlyingType(mapping.Property.ClrType) ?? mapping.Property.ClrType) == typeof(DateTime)))
                .Select(column => column.Name).ToImmutableHashSet(StringComparer.Ordinal);
            admitted.Add(target.Name, new(new(legacy.Schema ?? sourceSchema, legacy.Name), plan,
                target, keys, keyIndexes, dates));
        }

        var hasPromotedTable = targets.TryGetValue(FederationPromotedSession.TableName, out var promotedTable);
        if (admitted.Count + (hasPromotedTable ? 1 : 0) != targets.Count || (!hasPromotedTable && !snapshots.IsEmpty))
            throw new InvalidOperationException("incompatible_schema");

        var memoryTables = admitted.Values.Where(table =>
            table.Plan.Table.Projection!.RowScope != FederationMigrationRowScope.Workspace).ToDictionary(
            table => table.Plan.Table.Projection!.RowScope, table => (table.Source, table.Plan.Table.Projection!));
        var memoryRows = ImmutableDictionary<FederationMigrationTableName, ImmutableArray<object?[]>>.Empty;
        if (memoryTables.Count != 0)
        {
            if (isPortableMemoryValue is null)
                throw new InvalidOperationException("The seed requires a reviewed memory portability policy.");

            memoryRows = await FederationSeedMemoryScope.ReadAsync(source, memoryTables,
                manifest.SourceWorkspaceId, isPortableMemoryValue, cancellationToken).ConfigureAwait(false);
        }

        if (admitted.TryGetValue(FederationPortableWorkspace.TableName, out var workspace))
        {
            // 2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-3; TEST-MCP-235.
            var selected = await FederationPortableWorkspace.ReadAsync(source, workspace.Source,
                workspace.Plan.Table.Projection!, manifest.SourceWorkspaceId, sanitizePortableText, cancellationToken).ConfigureAwait(false);
            memoryRows = memoryRows.Add(workspace.Source, selected);
        }

        if (promotedTable is not null)
        {
            var (table, rows) = BindPromotedSnapshots(promotedTable, snapshots);
            admitted.Add(table.Target.Name, table);
            memoryRows = memoryRows.Add(table.Source, rows);
        }

        return new(source, manifest, OrderByDependencies(admitted), memoryRows);
    }

    /// <summary>Binds explicit sanitized snapshots to the ordinary transactional seed writer.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    private static (FederationSeedProjectTable Table, ImmutableArray<object?[]> Rows) BindPromotedSnapshots(
        ITable target, ImmutableArray<FederationPromotedSession> snapshots)
    {
        var columns = target.Columns.OrderBy(column => column.Name, StringComparer.Ordinal)
            .Select(column => FederationSeedModelCatalog.BindColumn(target, column.Name)).ToImmutableArray();
        var projection = new FederationMigrationProjection("phase3-promoted-session-v1", columns, nameof(FederationPromotedSession.WorkspaceId));
        var keys = target.PrimaryKey ?? throw new InvalidOperationException("incompatible_schema");
        var indexes = keys.Columns.Select(column => IndexOf(projection, column.Name)).ToImmutableArray();
        var selected = snapshots.Select(snapshot => columns.Select(column => column.Name switch
        {
            nameof(FederationPromotedSession.WorkspaceId) => (object?)snapshot.WorkspaceId,
            nameof(FederationPromotedSession.OriginNodeId) => snapshot.OriginNodeId,
            nameof(FederationPromotedSession.SourceType) => snapshot.SourceType,
            nameof(FederationPromotedSession.SessionId) => snapshot.SessionId,
            nameof(FederationPromotedSession.Rows) => snapshot.Rows,
            nameof(FederationPromotedSession.PayloadHash) => snapshot.PayloadHash,
            nameof(FederationPromotedSession.Payload) => snapshot.Payload,
            _ => throw new InvalidOperationException("incompatible_schema"),
        }).ToArray()).ToImmutableArray();
        var digest = FederationMigrationRowDigest.HashTable(selected.Select(
            row => FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, row)));
        var plan = new FederationMigrationTablePlan(
            new(target.Name, selected.Length, selected.Length, digest, projection),
            new(FederationMigrationDisposition.Project, "Explicitly promoted sanitized session graph"));
        return (new(new("", target.Name), plan, target, [.. indexes.Select(index => columns[index])], indexes, []), selected);
    }

    /// <summary>Returns authored target tables in stable parent-before-child order, including empty tables.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal ImmutableArray<FederationSeedProjectTable> Tables => _tables;

    /// <summary>Yields finite pages keyed by the original source, with reviewed relationships mapped to destination identities.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; FR-MCP-182 ac-LegacyCollisionPreservesReferences;
    /// TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
    internal async IAsyncEnumerable<FederationSeedBatch> ReadBatchesAsync(
        FederationSeedProjectTable table, int size, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        var projection = table.Plan.Table.Projection!;
        if (_selectedRows.TryGetValue(table.Source, out var admitted))
        {
            // These related rows were admitted as a complete family in the frozen transaction.
            foreach (var rows in admitted.OrderBy(row => KeyHash(table, GetKey(table, row)), StringComparer.Ordinal).Chunk(size))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return MapBatch(table, projection, rows);
            }

            yield break;
        }

        var projectColumn = projection.ProjectColumn ?? throw new InvalidOperationException("incompatible_schema");
        var scope = new FederationMigrationSourceScope(projectColumn, _manifest.SourceWorkspaceId);
        var cursor = new FederationMigrationKeyset(table.Keys, [], size);
        while (true)
        {
            var rows = new List<object?[]>(size);
            await foreach (var row in _source.ReadRowsAsync(table.Source, projection.Columns, scope, cancellationToken, cursor)
                .ConfigureAwait(false))
                rows.Add(row);

            if (rows.Count == 0)
                yield break;

            cursor = cursor with { After = GetKey(table, rows[^1]) };
            yield return MapBatch(table, projection, rows);
            if (rows.Count < size)
                yield break;
        }
    }

    /// <summary>Produces target values while retaining the original batch bounds for reliable replays.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; FR-MCP-187 ac-ResumeAfterBatchCommit;
    /// TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
    private FederationSeedBatch MapBatch(FederationSeedProjectTable table, FederationMigrationProjection projection, IReadOnlyList<object?[]> rows)
    {
        var first = KeyHash(table, GetKey(table, rows[0]));
        var last = KeyHash(table, GetKey(table, rows[^1]));
        var mapped = rows.Select(row => MapRow(table.Target.Name, projection, row)).ToImmutableArray();
        return new(table.Target.Name, projection, first, last, mapped) { DateTimeColumns = table.DateTimeColumns };
    }

    /// <summary>Changes only workspace keys and approved identity or relationship columns.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private object?[] MapRow(string table, FederationMigrationProjection projection, object?[] source)
    {
        var origin = _manifest.SourceOriginNodeId ?? throw new InvalidOperationException("invalid_migration_scope");
        var mapped = source.ToArray();
        for (var index = 0; index < mapped.Length; index++)
        {
            var column = projection.Columns[index].Name;
            if (column == "WorkspaceId")
                mapped[index] = _manifest.ProjectId.ToString("D");
            else if (source[index] is string legacy && AliasFamily(table, column, projection, source) is { } family)
                mapped[index] = _aliases.Resolve(origin, family, legacy);
        }

        return mapped;
    }

    /// <summary>Identifies reference columns, including kind-discriminated requirement and TODO links.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static string? AliasFamily(string table, string column, FederationMigrationProjection projection, object?[] row) =>
        (table, column) switch
        {
            ("TodoItems", "Id") or (_, "TodoId") => "EXEC-TODO",
            ("TodoItemListItems", "Value") when Equals(row[IndexOf(projection, "ListType")], "DependsOn") => "EXEC-TODO",
            ("Requirements", "Id") => RequirementFamily(row[IndexOf(projection, "Kind")]),
            ("RequirementAcceptanceCriteria", "RequirementId") => RequirementFamily(row[IndexOf(projection, "RequirementKind")]),
            ("RequirementAcceptanceCriteria", "CriterionId") => "REQ-AC",
            ("TodoRequirementLinks", "RequirementId") => RequirementFamily(row[IndexOf(projection, "RequirementKind")]),
            ("RequirementTraceabilityLinks", "FrId") => RequirementFamily(row[IndexOf(projection, "SourceKind")]),
            ("RequirementTraceabilityLinks", "TargetId") => RequirementFamily(row[IndexOf(projection, "TargetKind")]),
            ("UseCaseFrLinks", "FrId") => RequirementFamily(row[IndexOf(projection, "FrKind")]),
            _ => null,
        };

    /// <summary>Maps the requirement kind used by existing project relationships to its identity family.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static string? RequirementFamily(object? kind) => kind switch
    {
        "fr" => "FR-MCP",
        "tr" => "TR-MCP",
        "test" => "TEST-MCP",
        _ => null,
    };

    /// <summary>Orders the admitted tables by physical and modeled memory dependencies.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static ImmutableArray<FederationSeedProjectTable> OrderByDependencies(
        Dictionary<string, FederationSeedProjectTable> tables)
    {
        var ordered = ImmutableArray.CreateBuilder<FederationSeedProjectTable>(tables.Count);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in tables.Keys.Order(StringComparer.Ordinal))
            Visit(name);

        return ordered.MoveToImmutable();

        void Visit(string name)
        {
            if (visited.Contains(name))
                return;
            if (!visiting.Add(name))
                throw new InvalidOperationException("incompatible_schema");

            var table = tables[name];
            var parents = table.Target.ForeignKeyConstraints.Select(key => key.PrincipalTable.Name)
                .Where(parent => !string.Equals(name, parent, StringComparison.Ordinal)).ToList();
            if (name is "MemoryVersions" or "MemoryEdges")
                parents.Add("Memories");

            foreach (var parent in parents.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                if (!tables.ContainsKey(parent))
                    throw new InvalidOperationException("incompatible_schema");

                Visit(parent);
            }

            visiting.Remove(name);
            visited.Add(name);
            ordered.Add(table);
        }
    }

    /// <summary>Finds an exact logical column in its reviewed ordered projection.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static int IndexOf(FederationMigrationProjection projection, string name)
    {
        for (var index = 0; index < projection.Columns.Length; index++)
        {
            if (projection.Columns[index].Name == name)
                return index;
        }

        throw new InvalidOperationException("incompatible_schema");
    }

    /// <summary>Reads the complete original primary key of a selected row.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static ImmutableArray<object?> GetKey(FederationSeedProjectTable table, object?[] row) =>
        [.. table.KeyIndexes.Select(index => row[index] ?? throw new InvalidOperationException("incompatible_schema"))];

    /// <summary>Forms a length-framed key digest without exposing source text in journal bounds.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static string KeyHash(FederationSeedProjectTable table, ImmutableArray<object?> key) =>
        FederationMigrationRowDigest.HashRow(table.Target.Name + ":source-key", key);
}
