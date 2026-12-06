using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Binds the accepted Phase 0 grammar assertions and inputs to the runtime identity parser.</summary>
/// <remarks>2026-12-06: FR-MCP-182 ac-TwoNodesCreateDistinctIds, ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
public sealed class NodeTaggedIdentityTests
{
    private static readonly RuntimeGrammarProbe s_probe = new();

    /// <summary>Verifies canonical generated IDs using the independent fixed fixture inputs.</summary>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarInputs.ValidInputs), MemberType = typeof(Phase0IdentityGrammarInputs))]
    public void CanonicalIdsArePreserved(string family, string tag, long sequence, string expected) =>
        Phase0IdentityGrammarContract.AssertValid(s_probe, family, tag, sequence, expected);

    /// <summary>Rejects every invalid and legacy spelling as a generated ID.</summary>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarInputs.InvalidInputs), MemberType = typeof(Phase0IdentityGrammarInputs))]
    public void InvalidOrLegacyGeneratedIdsAreRejected(string? input) =>
        Phase0IdentityGrammarContract.AssertRejected(s_probe, input);

    /// <summary>Rejects formatting unregistered families, invalid tags, and nonpositive sequences.</summary>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarInputs.InvalidFormatInputs), MemberType = typeof(Phase0IdentityGrammarInputs))]
    public void NoncanonicalFormatsAreRejected(string family, string tag, long sequence) =>
        Phase0IdentityGrammarContract.AssertInvalidFormat(s_probe, family, tag, sequence);

    /// <summary>Orders sequences numerically within the same origin and family.</summary>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarInputs.SortInputs), MemberType = typeof(Phase0IdentityGrammarInputs))]
    public void SequenceOrderingIsNumeric(string family, string tag) =>
        Phase0IdentityGrammarContract.AssertNumericOrder(s_probe, family, tag);

    /// <summary>Adapts the actual sorted identity, parser, and formatter without deriving expected values.</summary>
    private sealed class RuntimeGrammarProbe : IPhase0IdentityGrammarProbe
    {
        /// <inheritdoc />
        public string? Format(string family, string tag, long sequence) =>
            new FederationGeneratedIdentity(family, tag, sequence).Format();

        /// <inheritdoc />
        public Phase0ParsedGeneratedId Parse(string? text) =>
            FederationGeneratedIdentity.TryParse(text, out var id)
                ? new(true, id.Format(), id.Family, id.CreatorTag, id.Sequence)
                : new(false, null, null, null, null);

        /// <inheritdoc />
        public IReadOnlyList<string> Sort(IReadOnlyList<string> identities) => identities
            .OrderBy(text => FederationGeneratedIdentity.TryParse(text, out var identity)
                ? identity : throw new InvalidDataException("Expected canonical generated identity."))
            .ToArray();
    }
}
