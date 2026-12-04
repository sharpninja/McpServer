namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Scripted correct and faulty replies validate the B4 grammar assertions without implementing a parser.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-004; FR-MCP-182 ac-TwoNodesCreateDistinctIds, ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230. Registry entries are from the B4 design proposal. LA/LG and other tags are fixtures,
/// not enrollment. Existing human/legacy IDs are rejected only by this generated-ID parser; the alias resolver remains separate.</remarks>
public sealed class Phase0IdentityGrammarMockGateTests
{
    /// <inheritdoc cref="Phase0IdentityGrammarInputs.ValidInputs" />
    public static IEnumerable<object[]> ValidInputs => Phase0IdentityGrammarInputs.ValidInputs;

    /// <summary>Gets individual formatter and parser-result corruptions over every valid fixture.</summary>
    public static IEnumerable<object[]> WrongResults
    {
        get
        {
            foreach (var row in ValidInputs)
                foreach (var fault in new[] { "FormatMissing", "FormatChanged", "ParseMissing", "ParseRejected", "CanonicalId", "Family", "Tag", "Sequence" })
                    yield return [row[0], row[1], row[2], row[3], fault];
        }
    }

    /// <inheritdoc cref="Phase0IdentityGrammarInputs.InvalidInputs" />
    public static IEnumerable<object?[]> InvalidInputs => Phase0IdentityGrammarInputs.InvalidInputs;

    /// <inheritdoc cref="Phase0IdentityGrammarInputs.InvalidFormatInputs" />
    public static IEnumerable<object[]> InvalidFormatInputs => Phase0IdentityGrammarInputs.InvalidFormatInputs;

    /// <inheritdoc cref="Phase0IdentityGrammarInputs.SortInputs" />
    public static IEnumerable<object[]> SortInputs => Phase0IdentityGrammarInputs.SortInputs;

    /// <summary>Gets individual missing, reordered, dropped, added and rewritten sorting outcomes.</summary>
    public static IEnumerable<object[]> WrongSortResults => SortInputs.SelectMany(row =>
        new[] { "Missing", "Lexical", "Reverse", "Drop", "Extra", "Rewrite" }.Select(fault => new[] { row[0], row[1], fault }));

    /// <summary>Proves canonical formatting and parsed metadata accept all independently supplied correct replies.</summary>
    /// <param name="family">Registry entry.</param><param name="tag">Tag.</param><param name="sequence">Value.</param><param name="expected">Literal ID.</param>
    [Theory, MemberData(nameof(ValidInputs))]
    public void CorrectGrammarPasses(string family, string tag, long sequence, string expected)
    {
        var probe = new GrammarScript(family, tag, sequence, expected);
        Phase0IdentityGrammarContract.AssertValid(probe, family, tag, sequence, expected);
        Assert.Equal(new[] { "format", "parse" }, probe.Calls);
    }

    /// <summary>Proves each corrupt formatter or parsed field is rejected across the complete valid fixture set.</summary>
    /// <param name="family">Family.</param><param name="tag">Tag.</param><param name="sequence">Value.</param>
    /// <param name="expected">Literal ID.</param><param name="fault">Single independent defect.</param>
    [Theory, MemberData(nameof(WrongResults))]
    public void WrongGrammarIsRejected(string family, string tag, long sequence, string expected, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IdentityGrammarContract.AssertValid(
            new GrammarScript(family, tag, sequence, expected, fault), family, tag, sequence, expected));

    /// <summary>Proves explicit generated-ID rejection is accepted, including legacy strings that belong to alias resolution.</summary>
    /// <param name="input">Exact malformed or legacy input.</param>
    [Theory, MemberData(nameof(InvalidInputs))]
    public void CorrectInvalidInputRejectionPasses(string? input)
    {
        var probe = new RejectionScript(input, false);
        Phase0IdentityGrammarContract.AssertRejected(probe, input);
        Assert.Equal(1, probe.Reads);
    }

    /// <summary>Proves accepting an invalid generated ID cannot pass the rejection assertion.</summary>
    /// <param name="input">Exact malformed or legacy input.</param>
    [Theory, MemberData(nameof(InvalidInputs))]
    public void WrongInvalidInputAcceptanceIsRejected(string? input)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IdentityGrammarContract.AssertRejected(new RejectionScript(input, true), input));

    /// <summary>A missing parse reply is not evidence of explicit rejection.</summary>
    [Fact]
    public void MissingRejectionObservationIsRejected()
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IdentityGrammarContract.AssertRejected(new RejectionScript(null, false, true), null));

    /// <summary>Proves formatter refusal accepts correct null replies for all malformed parameter fixtures.</summary>
    /// <param name="family">Family.</param><param name="tag">Tag.</param><param name="sequence">Number.</param>
    [Theory, MemberData(nameof(InvalidFormatInputs))]
    public void CorrectInvalidFormatRefusalPasses(string family, string tag, long sequence)
        => Phase0IdentityGrammarContract.AssertInvalidFormat(new GrammarScript(family, tag, sequence, null), family, tag, sequence);

    /// <summary>Proves emitting an identity for malformed formatter inputs fails the contract.</summary>
    /// <param name="family">Family.</param><param name="tag">Tag.</param><param name="sequence">Number.</param>
    [Theory, MemberData(nameof(InvalidFormatInputs))]
    public void WrongInvalidFormatAcceptanceIsRejected(string family, string tag, long sequence)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IdentityGrammarContract.AssertInvalidFormat(
            new GrammarScript(family, tag, sequence, "incorrectly-created"), family, tag, sequence));

    /// <summary>Checks numeric presentation order, duplicate preservation and unchanged caller input.</summary>
    /// <param name="family">Family.</param><param name="tag">Tag.</param>
    [Theory, MemberData(nameof(SortInputs))]
    public void CorrectNumericOrderPasses(string family, string tag)
        => Phase0IdentityGrammarContract.AssertNumericOrder(new OrderScript(family, tag), family, tag);

    /// <summary>Proves lexical order, silent deduplication, lost rows and altered IDs are rejected.</summary>
    /// <param name="family">Family.</param><param name="tag">Tag.</param><param name="fault">Independent faulty reply.</param>
    [Theory, MemberData(nameof(WrongSortResults))]
    public void WrongNumericOrderIsRejected(string family, string tag, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IdentityGrammarContract.AssertNumericOrder(new OrderScript(family, tag, fault), family, tag));

    /// <summary>Exact scripted observation, with no implementation of formatting, registry validation or parsing.</summary>
    private sealed class GrammarScript(string family, string tag, long sequence, string? expected, string fault = "") : IPhase0IdentityGrammarProbe
    {
        /// <summary>Gets observed boundary calls.</summary>
        internal List<string> Calls { get; } = [];
        /// <inheritdoc />
        public string? Format(string actualFamily, string actualTag, long actualSequence)
        {
            Calls.Add("format");
            Assert.Equal(family, actualFamily); Assert.Equal(tag, actualTag); Assert.Equal(sequence, actualSequence);
            return fault switch { "FormatMissing" => null, "FormatChanged" => expected + "0", _ => expected };
        }
        /// <inheritdoc />
        public Phase0ParsedGeneratedId? Parse(string? text)
        {
            Calls.Add("parse"); Assert.Equal(expected, text);
            var correct = new Phase0ParsedGeneratedId(true, expected, family, tag, sequence);
            return fault switch
            {
                "ParseMissing" => null, "ParseRejected" => correct with { Accepted = false },
                "CanonicalId" => correct with { CanonicalId = expected + "0" }, "Family" => correct with { Family = "OTHER" },
                "Tag" => correct with { Tag = tag == "LA" ? "LG" : "LA" }, "Sequence" => correct with { Sequence = sequence == long.MaxValue ? 1 : sequence + 1 },
                _ => correct
            };
        }
        /// <inheritdoc />
        public IReadOnlyList<string>? Sort(IReadOnlyList<string> identities) => throw new InvalidOperationException("Unexpected sort call.");
    }

    /// <summary>Independent malformed-input reply; never examines input syntax to choose its answer.</summary>
    private sealed class RejectionScript(string? expected, bool accepted, bool missing = false) : IPhase0IdentityGrammarProbe
    {
        /// <summary>Gets parser calls.</summary>
        internal int Reads { get; private set; }
        /// <inheritdoc />
        public Phase0ParsedGeneratedId? Parse(string? text)
        {
            Reads++; Assert.Equal(expected, text);
            return missing ? null : new(accepted, null, null, null, null);
        }
        /// <inheritdoc />
        public string? Format(string family, string tag, long sequence) => throw new InvalidOperationException("Unexpected format call.");
        /// <inheritdoc />
        public IReadOnlyList<string>? Sort(IReadOnlyList<string> identities) => throw new InvalidOperationException("Unexpected sort call.");
    }

    /// <summary>Literal order script; it does not parse IDs or sort numeric suffixes.</summary>
    private sealed class OrderScript(string family, string tag, string fault = "") : IPhase0IdentityGrammarProbe
    {
        /// <inheritdoc />
        public IReadOnlyList<string>? Sort(IReadOnlyList<string> identities)
        {
            var p = family + "-" + tag + "-";
            Assert.Equal(new[] { p + "1000", p + "042", p + "9223372036854775807", p + "001", p + "999", p + "042" }, identities);
            string[] correct = [p + "001", p + "042", p + "042", p + "999", p + "1000", p + "9223372036854775807"];
            return fault switch
            {
                "Missing" => null, "Lexical" => [p + "001", p + "042", p + "042", p + "1000", p + "9223372036854775807", p + "999"],
                "Reverse" => correct.Reverse().ToArray(), "Drop" => correct.Where((_, index) => index != 2).ToArray(),
                "Extra" => [.. correct, p + "001"], "Rewrite" => correct.Select(id => id.Replace("-042", "-42", StringComparison.Ordinal)).ToArray(), _ => correct
            };
        }
        /// <inheritdoc />
        public string? Format(string actualFamily, string actualTag, long sequence) => throw new InvalidOperationException("Unexpected format call.");
        /// <inheritdoc />
        public Phase0ParsedGeneratedId? Parse(string? text) => throw new InvalidOperationException("Unexpected parse call.");
    }
}
