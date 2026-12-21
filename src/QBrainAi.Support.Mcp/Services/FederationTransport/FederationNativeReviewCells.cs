using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Reads immutable row alternatives from the native conflict tables before publication or resolution.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
/// TR-MCP-FEDERATION-007 and TEST-MCP-228.
/// 2026-12-20: TASK-FEDPH8-001, TEST-MCP-228/ac-SameCellConflictNeedsReview. Read only named primary-index
/// rows from the native key catalog because Dolt can return secondary indexes even with a SHOW KEYS predicate.</remarks>
internal static class FederationNativeReviewCells
{
    /// <summary>Retrieves complete native alternatives including SQL nulls and dropped rows.</summary>
    internal static async Task<IReadOnlyList<FederationReviewRow>?> ReadAsync(MySqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT `table` FROM dolt_conflicts ORDER BY `table`";
        var tables = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                tables.Add(reader.GetString(0));
        }

        var rows = new List<FederationReviewRow>();
        foreach (var table in tables)
        {
            command.CommandText = "SHOW KEYS FROM " + QuoteIdentifier(table);
            var keyColumns = new List<string>();
            await using (var keys = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                var keyName = keys.GetOrdinal("Key_name");
                var columnName = keys.GetOrdinal("Column_name");
                while (await keys.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (string.Equals(keys.GetString(keyName), "PRIMARY", StringComparison.OrdinalIgnoreCase))
                        keyColumns.Add(keys.GetString(columnName));
                }
            }

            command.CommandText = "SELECT * FROM " + QuoteIdentifier("dolt_conflicts_" + table);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var baseFields = ReadSide(reader, "base_");
                var localFields = ReadSide(reader, "our_");
                var incomingFields = ReadSide(reader, "their_");
                var identity = baseFields ?? localFields ?? incomingFields;
                var key = identity is null || keyColumns.Count == 0 || !keyColumns.All(identity.ContainsKey) ? null : keyColumns
                    .ToDictionary(column => column, column => identity[column], StringComparer.Ordinal);
                rows.Add(new(table, baseFields, localFields, incomingFields, key));
            }
        }
        return rows.Count == 0 ? null : rows;
    }

    /// <summary>Separates native row absence from a present row that contains individual null fields.</summary>
    private static IReadOnlyDictionary<string, JsonElement>? ReadSide(MySqlDataReader reader, string prefix)
    {
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var hasValue = false;
        for (var index = 0; index < reader.FieldCount; index++)
        {
            var name = reader.GetName(index);
            if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
                (prefix is "our_" or "their_" && name.AsSpan(prefix.Length).SequenceEqual("diff_type")))
                continue;
            var field = reader.GetValue(index);
            hasValue |= field is not DBNull;
            fields.Add(name[prefix.Length..], JsonSerializer.SerializeToElement(field is DBNull ? null : field));
        }
        return hasValue ? fields : null;
    }

    /// <summary>Quotes the native catalog's identifier and escapes embedded delimiters.</summary>
    private static string QuoteIdentifier(string identifier) => "`" + identifier.Replace("`", "``", StringComparison.Ordinal) + "`";
}

/// <summary>Native row alternatives with null representing an absent side and JSON null representing a null column.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228.</remarks>
internal sealed record FederationReviewRow(string Table, IReadOnlyDictionary<string, JsonElement>? Base,
    IReadOnlyDictionary<string, JsonElement>? Local, IReadOnlyDictionary<string, JsonElement>? Incoming,
    IReadOnlyDictionary<string, JsonElement>? RowKey = null)
{
    /// <summary>Projects the conflicting cells while retaining the underlying native row and its deletion markers.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal IEnumerable<FederationReviewCell> ReadCells()
    {
        var columns = (Base?.Keys ?? []).Union(Local?.Keys ?? [], StringComparer.Ordinal)
            .Union(Incoming?.Keys ?? [], StringComparer.Ordinal);
        foreach (var column in columns)
        {
            var baseline = ReadValue(Base, column);
            var local = ReadValue(Local, column);
            var incoming = ReadValue(Incoming, column);
            var deletion = Base is not null && (Local is null) != (Incoming is null);
            var disputed = deletion
                ? !SameValue(baseline, Local is null ? incoming : local)
                : !SameValue(local, incoming) && !SameValue(baseline, local) && !SameValue(baseline, incoming);
            if (disputed)
            {
                yield return new(Table, RowKey, column, new(Base is null, baseline), new(Local is null, local),
                    new(Incoming is null, incoming));
            }
        }
    }

    /// <summary>Reads a present field and distinguishes it from one absent on that native side.</summary>
    private static JsonElement? ReadValue(IReadOnlyDictionary<string, JsonElement>? fields, string column) =>
        fields?.TryGetValue(column, out var value) is true ? value : null;

    /// <summary>Compares native JSON values independently of their serialized representation.</summary>
    private static bool SameValue(JsonElement? left, JsonElement? right) =>
        left is { } lhs && right is { } rhs ? JsonElement.DeepEquals(lhs, rhs) : left.HasValue == right.HasValue;
}

/// <summary>One independently identified conflicting cell with all three native alternatives.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228.</remarks>
internal sealed record FederationReviewCell(string Table, IReadOnlyDictionary<string, JsonElement>? RowKey,
    string Column, FederationReviewCellSide Base, FederationReviewCellSide Local, FederationReviewCellSide Incoming);

/// <summary>Distinguishes an absent row from a present row whose field contains SQL null.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-DeleteUpdateNeedsReview, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed record FederationReviewCellSide(bool Deleted, JsonElement? Value);