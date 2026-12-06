using System.Collections.Frozen;
using System.Globalization;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Immutable parsed identity for a registered authored project entity family.</summary>
/// <param name="Family">Semantic entity family approved for generated IDs.</param>
/// <param name="CreatorTag">Permanent two-character creator tag.</param>
/// <param name="Sequence">Positive branch-independent sequence.</param>
/// <remarks>2026-12-06: FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009, TEST-MCP-230. Implements the Phase 0 canonical grammar.</remarks>
public readonly record struct FederationGeneratedIdentity(string Family, string CreatorTag, long Sequence)
    : IComparable<FederationGeneratedIdentity>
{
    private static readonly FrozenSet<string> s_families = new[]
    {
        "EXEC-TODO", "BUG-TRIAGE", "IMPL-UNITGREEN", "FR-MCP", "TR-MCP", "TEST-MCP", "REQ-AC",
        "MEMORY-FACT", "MEMORY-VERSION", "MEMORY-EDGE", "UC", "ACTOR", "UC-FLOW", "UC-STEP", "UC-EXTENSION",
        "UC-SPECIAL", "UC-FR-LINK", "TODO-LIST", "TODO-TASK", "TODO-NOTE", "TODO-COMPLETED-GROUP",
        "TODO-COMPLETED-ITEM", "PROJECT-BANNED", "SESSION-SNAPSHOT",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Formats a valid registered identity. Unsupported families and noncanonical tags are refused.</summary>
    public string? Format() =>
        s_families.Contains(Family) && IsCreatorTag(CreatorTag) && Sequence > 0
            ? string.Concat(Family, "-", CreatorTag, "-", Sequence.ToString("D3", CultureInfo.InvariantCulture))
            : null;

    /// <summary>Sorts the canonical family and tag ordinally and the sequence numerically.</summary>
    public int CompareTo(FederationGeneratedIdentity other)
    {
        var family = string.CompareOrdinal(Family, other.Family);
        if (family != 0)
            return family;

        var creator = string.CompareOrdinal(CreatorTag, other.CreatorTag);
        return creator == 0 ? Sequence.CompareTo(other.Sequence) : creator;
    }

    /// <summary>Parses only canonical new identities, leaving legacy IDs for the permanent alias resolver.</summary>
    public static bool TryParse(string? text, out FederationGeneratedIdentity identity)
    {
        identity = default;
        if (string.IsNullOrEmpty(text))
            return false;

        var sequenceDelimiter = text.LastIndexOf('-');
        var tagDelimiter = sequenceDelimiter - 3;
        if (tagDelimiter <= 0 || text[tagDelimiter] != '-' ||
            !long.TryParse(text.AsSpan(sequenceDelimiter + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var sequence))
            return false;

        var parsed = new FederationGeneratedIdentity(text[..tagDelimiter], text[(tagDelimiter + 1)..sequenceDelimiter], sequence);
        if (!string.Equals(text, parsed.Format(), StringComparison.Ordinal))
            return false;

        identity = parsed;
        return true;
    }

    /// <summary>Checks the exact ASCII tag alphabet fixed in Phase 0.</summary>
    public static bool IsCreatorTag(string? value) =>
        value is { Length: 2 } && IsTagCharacter(value[0]) && IsTagCharacter(value[1]);

    /// <summary>Matches uppercase ASCII and decimal ASCII only.</summary>
    private static bool IsTagCharacter(char value) => char.IsAsciiLetterUpper(value) || char.IsAsciiDigit(value);
}
