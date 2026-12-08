using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Metadata;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Selects one permanently identified local session from the approved frozen source.</summary>
/// <param name="SourceType">Original agent source type.</param>
/// <param name="SessionId">Original logical session key.</param>
/// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
internal sealed record FederationPromotedSessionSelection(string SourceType, string SessionId);

/// <summary>Manifest evidence for one selected, sanitized and complete graph.</summary>
/// <param name="OriginNodeId">Original host identity.</param>
/// <param name="SourceType">Original agent source type.</param>
/// <param name="SessionId">Original logical session ID.</param>
/// <param name="Rows">Root plus all native child rows in the snapshot.</param>
/// <param name="PayloadHash">SHA-256 of the sanitized deterministic payload.</param>
/// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
internal sealed record FederationPromotedSessionReceipt(
    string OriginNodeId, string SourceType, string SessionId, long Rows, string PayloadHash);

/// <summary>Holds an explicitly promoted session graph in the project schema.</summary>
/// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; FR-MCP-187
/// ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-011/014; TEST-MCP-232/235.</remarks>
internal sealed class FederationPromotedSession
{
    /// <summary>Authored snapshot table, separate from automatic session capture.</summary>
    internal const string TableName = "PromotedSessionSnapshots";

    /// <summary>Immutable project discriminator.</summary>
    public string WorkspaceId { get; set; } = string.Empty;

    /// <summary>Node that originally recorded the session.</summary>
    public string OriginNodeId { get; set; } = string.Empty;

    /// <summary>Original type in the session's durable logical key.</summary>
    public string SourceType { get; set; } = string.Empty;

    /// <summary>Original session key within the origin and agent type.</summary>
    public string SessionId { get; set; } = string.Empty;

    /// <summary>Total number of verified graph rows, including the root.</summary>
    public long Rows { get; set; }

    /// <summary>SHA-256 of the sanitized payload.</summary>
    public string PayloadHash { get; set; } = string.Empty;

    /// <summary>Typed sanitized graph ordered by table and original primary key.</summary>
    public byte[] Payload { get; set; } = [];
}

/// <summary>Assembles the full explicitly selected graph within the migration's read-only transaction.</summary>
/// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TR-MCP-FEDERATION-011;
/// TR-MCP-FED-SESSIONLOG-001; TEST-MCP-232. Preserves original surrogate IDs and foreign keys as evidence.</remarks>
internal static class FederationPromotedSessionReader
{
    private static readonly Type[] s_graphTypes =
    [
        typeof(SessionLogEntity), typeof(SessionLogTurnEntity), typeof(SessionLogActionEntity),
        typeof(SessionLogCommitEntity), typeof(SessionLogCommitFileEntity), typeof(SessionLogProcessingDialogEntity),
        typeof(SessionLogTagEntity), typeof(SessionLogTurnContextEntity), typeof(SessionLogTurnStringListEntity),
        typeof(SessionLogTurnTagEntity),
    ];

    private static readonly HashSet<string> s_originalIdentity = new(StringComparer.Ordinal)
    {
        nameof(SessionLogEntity.SourceType), nameof(SessionLogEntity.SessionId),
        nameof(SessionLogTurnEntity.RequestId), nameof(SessionLogTurnEntity.TodoId),
    };

    private static readonly HashSet<string> s_hostOnly = new(StringComparer.Ordinal)
    {
        nameof(SessionLogEntity.AgentDefinitionId), nameof(SessionLogEntity.AgentExecutablePath),
        nameof(SessionLogEntity.AgentSessionTranscriptFile), nameof(SessionLogEntity.SourceFilePath),
        nameof(SessionLogEntity.WorkspaceId),
    };

    /// <summary>Finds approved roots, then enumerates all children by typed parent key in dependency order.</summary>
    /// <param name="source">Read transaction shared with the seed manifest.</param>
    /// <param name="model">Legacy provider's source model.</param>
    /// <param name="input">Trusted selectors, sanitizer and frozen workspace scope.</param>
    /// <param name="cancellationToken">Cancels snapshot reads.</param>
    /// <returns>Sanitized project snapshots ready for exact durable staging.</returns>
    /// <exception cref="InvalidOperationException">A selected session or required relationship is missing or unsafe.</exception>
    internal static async Task<ImmutableArray<FederationPromotedSession>> ReadAsync(
        FederationFrozenMigrationSource source, IRelationalModel model, FederationMigrationPlanInput input,
        CancellationToken cancellationToken)
    {
        if (input.PromotedSessions.IsEmpty)
            return [];
        if (input.TargetSchema != FederationProjectRoute.SeedRecoverySchema ||
            input.SanitizePortableText is not { } sanitize || input.SanitizePortableJson is not { } sanitizeJson ||
            input.SourceOriginNodeId is not { } origin)
            throw new InvalidOperationException("invalid_migration_scope");

        var wanted = input.PromotedSessions.ToHashSet();
        if (wanted.Count != input.PromotedSessions.Length || wanted.Any(key =>
            string.IsNullOrWhiteSpace(key.SourceType) || string.IsNullOrWhiteSpace(key.SessionId)))
            throw new InvalidOperationException("invalid_migration_scope");

        var sourceTables = model.Tables.ToDictionary(table => table.EntityTypeMappings.Single().TypeBase.ClrType);
        var roots = new Dictionary<long, Snapshot>();
        var memberships = new Dictionary<ITable, Dictionary<long, long>>();
        foreach (var family in s_graphTypes)
        {
            var table = sourceTables[family];
            var physical = new FederationMigrationTableName(table.Schema ?? SourceSchema(source.Provider), table.Name);
            var columns = table.Columns.OrderBy(column => column.Name, StringComparer.Ordinal)
                .Select(column => FederationSeedModelCatalog.BindColumn(table, column.Name)).ToImmutableArray();
            var indexes = columns.Select((column, index) => (column.Name, Index: index))
                .ToDictionary(item => item.Name, item => item.Index, StringComparer.Ordinal);
            var idIndex = indexes["Id"];
            var workspaceIndex = indexes["WorkspaceId"];
            var members = new Dictionary<long, long>();
            memberships.Add(table, members);
            var parent = table.ForeignKeyConstraints.SingleOrDefault(key => memberships.ContainsKey(key.PrincipalTable) &&
                !ReferenceEquals(key.PrincipalTable, table));
            if (family == typeof(SessionLogEntity))
            {
                var scope = new FederationMigrationSourceScope("WorkspaceId", input.SourceWorkspaceId);
                await foreach (var row in source.ReadRowsAsync(physical, columns, scope, cancellationToken).ConfigureAwait(false))
                {
                    var key = new FederationPromotedSessionSelection((string)row[indexes["SourceType"]]!, (string)row[indexes["SessionId"]]!);
                    if (!wanted.Remove(key))
                        continue;
                    var id = (long)row[idIndex]!;
                    var snapshot = new Snapshot(key, []);
                    snapshot.Rows.Add(MapRow(table.Name, id, null, columns, row, sanitize, sanitizeJson));
                    roots.Add(id, snapshot);
                    members.Add(id, id);
                }
                if (wanted.Count != 0)
                    throw new InvalidOperationException("migration_verification_failed");
                continue;
            }

            if (parent is null)
                throw new InvalidOperationException("incompatible_schema");
            var parentColumn = parent.Columns.Single().Name;
            var parentIndex = indexes[parentColumn];
            var parents = memberships[parent.PrincipalTable];
            foreach (var ids in parents.Keys.Order().Chunk(128))
            {
                var keys = new FederationMigrationParentKeys(parentColumn, ids);
                await foreach (var row in source.ReadRowsAsync(physical, columns, null, cancellationToken, parents: keys).ConfigureAwait(false))
                {
                    var id = (long)row[idIndex]!;
                    var parentId = (long)row[parentIndex]!;
                    if (!Equals(row[workspaceIndex], input.SourceWorkspaceId) || !parents.TryGetValue(parentId, out var root))
                        throw new InvalidOperationException("migration_verification_failed");
                    members.Add(id, root);
                    roots[root].Rows.Add(MapRow(table.Name, id, parentId, columns, row, sanitize, sanitizeJson));
                }
            }
        }

        return [.. roots.Values.OrderBy(snapshot => snapshot.Key.SourceType, StringComparer.Ordinal)
            .ThenBy(snapshot => snapshot.Key.SessionId, StringComparer.Ordinal)
            .Select(snapshot => Build(input.ProjectId, origin, snapshot))];
    }

    /// <summary>Preserves stable graph identities and applies the configured sanitizer to portable text.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    private static SnapshotRow MapRow(string table, long id, long? parentId,
        ImmutableArray<FederationMigrationColumn> columns, object?[] row, Func<string?, string?> sanitize,
        Func<string, string> sanitizeJson)
    {
        var fields = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        for (var index = 0; index < row.Length; index++)
        {
            var name = columns[index].Name;
            if (s_hostOnly.Contains(name))
                continue;

            var value = row[index];
            if (value is string text)
            {
                try
                {
                    value = name is nameof(SessionLogTurnEntity.RawContextJson) or nameof(SessionLogTurnEntity.OriginalEntryJson)
                        ? sanitizeJson(text)
                        : sanitize(text);
                }
                catch (Exception exception) when (exception is JsonException or ArgumentException)
                {
                    throw new InvalidOperationException("migration_verification_failed", exception);
                }
                if (s_originalIdentity.Contains(name) && !Equals(value, text))
                    throw new InvalidOperationException("migration_verification_failed");
            }
            fields.Add(name, value);
        }
        return new(table, id, parentId, fields);
    }

    /// <summary>Pins the canonical sanitized graph bytes and exact row count.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    private static FederationPromotedSession Build(Guid project, string origin, Snapshot snapshot)
    {
        var graph = snapshot.Rows.OrderBy(row => row.Table, StringComparer.Ordinal).ThenBy(row => row.Id);
        var payload = JsonSerializer.SerializeToUtf8Bytes(graph, JsonSerializerOptions.Web);
        return new()
        {
            WorkspaceId = project.ToString("D"),
            OriginNodeId = origin,
            SourceType = snapshot.Key.SourceType,
            SessionId = snapshot.Key.SessionId,
            Rows = snapshot.Rows.Count,
            PayloadHash = Convert.ToHexString(SHA256.HashData(payload)),
            Payload = payload,
        };
    }

    /// <summary>Maps the native default schema used by the approved legacy providers.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TEST-MCP-235.</remarks>
    private static string SourceSchema(McpDatabaseProviderKind provider) => provider switch
    {
        McpDatabaseProviderKind.PostgreSql => "public",
        McpDatabaseProviderKind.SqlServer => "dbo",
        _ => "",
    };

    /// <summary>Selected graph and its canonical row inventory.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    private sealed record Snapshot(FederationPromotedSessionSelection Key, List<SnapshotRow> Rows);

    /// <summary>Typed row with stable parent linkage and independently checked scalar fields.</summary>
    /// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.</remarks>
    private sealed record SnapshotRow(string Table, long Id, long? ParentId, SortedDictionary<string, object?> Fields);
}
