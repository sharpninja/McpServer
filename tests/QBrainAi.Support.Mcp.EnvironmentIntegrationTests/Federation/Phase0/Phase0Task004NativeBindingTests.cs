using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Replays the Task004 B4 fixture inputs and shared assertions against the disposable native grammar.</summary>
/// <remarks>2026-11-24: FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid, TR-MCP-FEDERATION-009,
/// TEST-MCP-230. The BDPv4 mock gate retains the same assertion and fixture definitions and their negative controls.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeBindingTests
{
    private static readonly IPhase0IdentityGrammarProbe Grammar = new GrammarProbe();

    /// <summary>Checks formatting and all parsed fields against each pinned canonical fixture.</summary>
    /// <param name="family">The registered semantic family.</param>
    /// <param name="tag">The input creator tag.</param>
    /// <param name="sequence">The literal sequence.</param>
    /// <param name="expected">The canonical string supplied by the pinned fixture.</param>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarMockGateTests.ValidInputs), MemberType = typeof(Phase0IdentityGrammarMockGateTests))]
    public void ParsesAndFormatsCanonicalIdentity(string family, string tag, long sequence, string expected)
        => Phase0IdentityGrammarContract.AssertValid(Grammar, family, tag, sequence, expected);

    /// <summary>Checks rejection of malformed, unregistered and legacy text as generated identity input.</summary>
    /// <param name="input">The exact text supplied by the pinned fixture.</param>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarMockGateTests.InvalidInputs), MemberType = typeof(Phase0IdentityGrammarMockGateTests))]
    public void RejectsInvalidGeneratedIdentity(string? input)
        => Phase0IdentityGrammarContract.AssertRejected(Grammar, input);

    /// <summary>Checks rejection of formatter inputs outside the proposed grammar and fixture registry.</summary>
    /// <param name="family">The input family.</param>
    /// <param name="tag">The input creator tag.</param>
    /// <param name="sequence">The input numeric sequence.</param>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarMockGateTests.InvalidFormatInputs), MemberType = typeof(Phase0IdentityGrammarMockGateTests))]
    public void RejectsInvalidFormatterInput(string family, string tag, long sequence)
        => Phase0IdentityGrammarContract.AssertInvalidFormat(Grammar, family, tag, sequence);

    /// <summary>Checks scoped numeric ordering preserves canonical text, duplicates and the caller's input.</summary>
    /// <param name="family">The registered semantic family.</param>
    /// <param name="tag">The input creator tag.</param>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarMockGateTests.SortInputs), MemberType = typeof(Phase0IdentityGrammarMockGateTests))]
    public void SortsCanonicalIdentitiesNumerically(string family, string tag)
        => Phase0IdentityGrammarContract.AssertNumericOrder(Grammar, family, tag);

    /// <summary>Maps native outputs into the exact observation shape checked by the pinned mock assertions.</summary>
    private sealed class GrammarProbe : IPhase0IdentityGrammarProbe
    {
        private readonly Phase0Task004NativeGrammar _grammar = new(
            Phase0IdentityGrammarMockGateTests.ValidInputs.Select(row => (string)row[0]).Distinct(StringComparer.Ordinal));

        /// <inheritdoc />
        public string? Format(string family, string tag, long sequence) => _grammar.Format(family, tag, sequence);

        /// <inheritdoc />
        public Phase0ParsedGeneratedId Parse(string? text) => _grammar.Parse(text) is { } parsed
            ? new Phase0ParsedGeneratedId(true, text, parsed.Family, parsed.Tag, parsed.Sequence)
            : new Phase0ParsedGeneratedId(false, null, null, null, null);

        /// <inheritdoc />
        public IReadOnlyList<string>? Sort(IReadOnlyList<string> identities) => _grammar.Sort(identities);
    }
}