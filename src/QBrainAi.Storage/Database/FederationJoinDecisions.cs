using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Records one explicit choice for exact legacy and seed row versions.</summary>
/// <param name="Table">The authored target table from the scoped join plan.</param>
/// <param name="KeyHash">The mapped primary-key digest returned by that plan.</param>
/// <param name="SourceHash">The exact reviewed legacy row digest.</param>
/// <param name="SeedHash">The exact reviewed seed row digest.</param>
/// <param name="ReviewId">Stable identifier of the authorized decision.</param>
/// <param name="Choice">One of keep, take or manual.</param>
/// <param name="ManualValues">Typed values for named non-key columns. Unspecified values are taken from the seed.</param>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
public sealed record FederationJoinDecision(string Table, string KeyHash, string SourceHash, string SeedHash,
    Guid ReviewId, string Choice, ImmutableDictionary<string, JsonElement>? ManualValues = null)
{
    /// <summary>Checks whether all identity fields address this exact reviewed row.</summary>
    internal bool Matches(FederationJoinRow row) =>
        string.Equals(Table, row.Table, StringComparison.Ordinal) &&
        string.Equals(KeyHash, row.KeyHash, StringComparison.Ordinal) &&
        string.Equals(SeedHash, row.SeedHash, StringComparison.Ordinal) &&
        string.Equals(SourceHash, row.SourceHash, StringComparison.Ordinal);
}

/// <summary>Applies a reviewed choice to canonically normalized data before any join writes.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class FederationJoinDecisions
{
    /// <summary>Resolves exactly one version-bound choice and protects its canonical primary key.</summary>
    internal static object?[] Select(FederationJoinDecision decision, FederationJoinRow row,
        FederationSeedProjectTable table, object?[] seed, object?[] source)
    {
        if (!row.RequiresReview || !decision.Matches(row) || decision.ReviewId == Guid.Empty)
            throw new InvalidOperationException("migration_review_changed");

        return decision.Choice switch
        {
            "keep" when decision.ManualValues is null or { Count: 0 } => seed,
            "take" when decision.ManualValues is null or { Count: 0 } => source,
            "manual" when decision.ManualValues is { Count: > 0 } values => ApplyManual(table, seed, values),
            _ => throw new InvalidOperationException("invalid_migration_review"),
        };
    }

    /// <summary>Sets only named authored non-key fields, starting with the same verified seed row.</summary>
    private static object?[] ApplyManual(FederationSeedProjectTable table, object?[] seed,
        ImmutableDictionary<string, JsonElement> values)
    {
        var projection = table.Plan.Table.Projection!;
        var result = (object?[])seed.Clone();
        var assigned = 0;
        for (var index = 0; index < projection.Columns.Length; index++)
        {
            var column = projection.Columns[index];
            if (!values.TryGetValue(column.Name, out var value))
                continue;

            if (table.KeyIndexes.Contains(index) || column.Name == "WorkspaceId")
                throw new InvalidOperationException("invalid_migration_review");

            result[index] = Decode(column.ValueKind, value);
            assigned++;
        }

        if (assigned != values.Count)
            throw new InvalidOperationException("invalid_migration_review");

        return result;
    }

    /// <summary>Decodes lossless JSON representations into the same logical values as frozen provider reads.</summary>
    private static object? Decode(FederationMigrationValueKind kind, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
            return null;

        return (kind, value.ValueKind) switch
        {
            (FederationMigrationValueKind.Text, JsonValueKind.String) => value.GetString(),
            (FederationMigrationValueKind.Bytes, JsonValueKind.String) when value.TryGetBytesFromBase64(out var bytes) => bytes,
            (FederationMigrationValueKind.Boolean, JsonValueKind.True or JsonValueKind.False) => value.GetBoolean(),
            (FederationMigrationValueKind.Int32, JsonValueKind.Number) when value.TryGetInt32(out var integer) => integer,
            (FederationMigrationValueKind.Int64, JsonValueKind.Number) when value.TryGetInt64(out var longInteger) => longInteger,
            (FederationMigrationValueKind.Double, JsonValueKind.Number) when value.TryGetDouble(out var number) &&
                double.IsFinite(number) => number,
            (FederationMigrationValueKind.Decimal, JsonValueKind.Number) when value.TryGetDecimal(out var amount) => amount,
            (FederationMigrationValueKind.UtcInstant, JsonValueKind.String) when DateTimeOffset.TryParseExact(value.GetString(),
                ["O", "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
                out var instant) => instant.ToUniversalTime(),
            _ => throw new InvalidOperationException("invalid_migration_review"),
        };
    }
}
