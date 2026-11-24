using System.Globalization;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Holds the fields parsed from a canonical Task004 B4 generated identity.</summary>
/// <param name="Family">The registered semantic identity family.</param>
/// <param name="Tag">The two-character creator tag.</param>
/// <param name="Sequence">The positive allocator sequence.</param>
/// <remarks>2026-11-24: FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid, TR-MCP-FEDERATION-009,
/// TEST-MCP-230. Exposes parsed fixture fields to the shared grammar assertions.</remarks>
internal readonly record struct Phase0Task004GeneratedIdentity(string Family, string Tag, long Sequence);

/// <summary>Formats, parses, and orders canonical identities for the disposable Task004 B4 fixture.</summary>
/// <remarks>2026-11-24: FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid, TR-MCP-FEDERATION-009,
/// TEST-MCP-230. Applies the proposed grammar to the explicitly supplied fixture registry without enrolling nodes,
/// allocating identities, or interpreting legacy IDs.</remarks>
internal sealed class Phase0Task004NativeGrammar(IEnumerable<string> families)
{
    private readonly HashSet<string> _families = new(families, StringComparer.Ordinal);

    /// <summary>Formats a generated identity when the family, creator tag and sequence satisfy the grammar.</summary>
    /// <param name="family">The proposed semantic family.</param>
    /// <param name="tag">The proposed creator tag.</param>
    /// <param name="sequence">The proposed positive sequence.</param>
    /// <returns>Canonical generated text, or null when any input is invalid.</returns>
    internal string? Format(string family, string tag, long sequence)
        => _families.Contains(family) && IsTag(tag) && sequence > 0
            ? string.Concat(family, "-", tag, "-", sequence.ToString("D3", CultureInfo.InvariantCulture))
            : null;

    /// <summary>Parses a canonical generated identity in the fixture registry.</summary>
    /// <param name="text">The exact input text.</param>
    /// <returns>Its parsed fields, or null for malformed, unregistered or legacy text.</returns>
    internal Phase0Task004GeneratedIdentity? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // Families may contain hyphens. Read the tag and decimal sequence from the right.
        var sequenceSeparator = text.LastIndexOf('-');
        if (sequenceSeparator < 4 || text[sequenceSeparator - 3] != '-')
        {
            return null;
        }

        var family = text[..(sequenceSeparator - 3)];
        var tag = text.Substring(sequenceSeparator - 2, 2);
        if (!long.TryParse(text.AsSpan(sequenceSeparator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            || !string.Equals(text, Format(family, tag, sequence), StringComparison.Ordinal))
        {
            return null;
        }

        return new Phase0Task004GeneratedIdentity(family, tag, sequence);
    }

    /// <summary>Orders one family and creator's identities by numeric sequence.</summary>
    /// <param name="identities">The original generated strings in caller order.</param>
    /// <returns>A separate ordered array, or null when the inputs violate the scoped sort contract.</returns>
    internal IReadOnlyList<string>? Sort(IReadOnlyList<string> identities)
    {
        var entries = new (string Text, long Sequence)[identities.Count];
        Phase0Task004GeneratedIdentity? first = null;
        for (var index = 0; index < entries.Length; index++)
        {
            var text = identities[index];
            if (Parse(text) is not { } parsed)
            {
                return null;
            }

            first ??= parsed;
            if (!string.Equals(first.Value.Family, parsed.Family, StringComparison.Ordinal)
                || !string.Equals(first.Value.Tag, parsed.Tag, StringComparison.Ordinal))
            {
                return null;
            }

            entries[index] = (text, parsed.Sequence);
        }

        return entries.OrderBy(entry => entry.Sequence).Select(entry => entry.Text).ToArray();
    }

    /// <summary>Checks the exact creator tag alphabet and width.</summary>
    /// <param name="tag">The proposed creator tag.</param>
    /// <returns>Whether the input is two uppercase ASCII letters or digits.</returns>
    private static bool IsTag(string tag)
        => tag.Length == 2 && tag.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character));
}