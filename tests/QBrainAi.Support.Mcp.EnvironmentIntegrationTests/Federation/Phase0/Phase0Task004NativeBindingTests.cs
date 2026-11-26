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
    [MemberData(nameof(Phase0IdentityGrammarInputs.ValidInputs), MemberType = typeof(Phase0IdentityGrammarInputs))]
    public void ParsesAndFormatsCanonicalIdentity(string family, string tag, long sequence, string expected)
        => Phase0IdentityGrammarContract.AssertValid(Grammar, family, tag, sequence, expected);

    /// <summary>Checks rejection of malformed, unregistered and legacy text as generated identity input.</summary>
    /// <param name="input">The exact text supplied by the pinned fixture.</param>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarInputs.InvalidInputs), MemberType = typeof(Phase0IdentityGrammarInputs))]
    public void RejectsInvalidGeneratedIdentity(string? input)
        => Phase0IdentityGrammarContract.AssertRejected(Grammar, input);

    /// <summary>Checks rejection of formatter inputs outside the proposed grammar and fixture registry.</summary>
    /// <param name="family">The input family.</param>
    /// <param name="tag">The input creator tag.</param>
    /// <param name="sequence">The input numeric sequence.</param>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarInputs.InvalidFormatInputs), MemberType = typeof(Phase0IdentityGrammarInputs))]
    public void RejectsInvalidFormatterInput(string family, string tag, long sequence)
        => Phase0IdentityGrammarContract.AssertInvalidFormat(Grammar, family, tag, sequence);

    /// <summary>Checks scoped numeric ordering preserves canonical text, duplicates and the caller's input.</summary>
    /// <param name="family">The registered semantic family.</param>
    /// <param name="tag">The input creator tag.</param>
    [Theory]
    [MemberData(nameof(Phase0IdentityGrammarInputs.SortInputs), MemberType = typeof(Phase0IdentityGrammarInputs))]
    public void SortsCanonicalIdentitiesNumerically(string family, string tag)
        => Phase0IdentityGrammarContract.AssertNumericOrder(Grammar, family, tag);

    /// <summary>Maps native outputs into the exact observation shape checked by the pinned mock assertions.</summary>
    private sealed class GrammarProbe : IPhase0IdentityGrammarProbe
    {
        private readonly Phase0Task004NativeGrammar _grammar = new(
            Phase0IdentityGrammarInputs.ValidInputs.Select(row => (string)row[0]).Distinct(StringComparer.Ordinal));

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

/// <summary>Proves the complete Task004 mapped reference graph against run-owned native stores.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B2/B3; FR-MCP-182 ac-LegacyIdsRemainValid and FR-MCP-184
/// ac-BackgroundWritersDoNotDirtyVersionedBranch; TR-MCP-FEDERATION-009/011; TEST-MCP-230/232.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeReferenceTests(ITestOutputHelper output)
{
    /// <summary>Runs all 258 original/translated reference observations using the pinned contract and fresh readers.</summary>
    [Fact]
    public void ReviewedGraphSurvivesNativeStoreReopen()
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt test instance first.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        output.WriteLine("Task004 retained control store directory: " + stores.ControlRoot);
        Phase0ReferenceManifestContract.AssertComplete(new Phase0Task004NativeFixture(stores));
    }

    /// <summary>Proves a real SQLite control parent from another project cannot create a Dolt project reference.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-004 B3; FR-MCP-182 ac-LegacyIdsRemainValid;
    /// TR-MCP-FEDERATION-009/011; TEST-MCP-230/232. The shared assertion independently reopens both stores.</remarks>
    [Fact]
    public void WrongProjectParentIsRejectedBeforeNativeInsert()
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt test instance first.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        output.WriteLine("Task004 retained control store directory: " + stores.ControlRoot);
        Phase0ReferenceManifestContract.AssertWrongProjectRejected(new Phase0Task004NativeFixture(stores));
        output.WriteLine("Task004 wrong-project Actor-to-Workspace scope rejected; reopened graph unchanged.");
    }
}

/// <summary>Runs the eight selected background writers through actual hosted operational storage.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B2; FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch;
/// TR-MCP-FEDERATION-011; TEST-MCP-232. The independent readers observe the Dolt main/working/staged roots
/// and the unversioned editing lease and durable operational rows.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeOperationalTests(ITestOutputHelper output)
{
    /// <summary>Checks every selected hosted operation persists separately while the real Dolt branch remains clean.</summary>
    [Fact]
    public void HostedOperationalWritesLeaveVersionedMainClean()
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt test instance first.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        using var probe = new Phase0Task004OperationalProbe(stores);
        Phase0IdentityIsolationContract.AssertBackgroundIsolation(probe);
        output.WriteLine("Task004 retained control store directory: " + stores.ControlRoot);
        output.WriteLine("Task004 clean Dolt working/staged root hashes: " + probe.ReadWorkingSetFingerprint());
        output.WriteLine("Task004 independently reread operational rows: " + probe.ReadOperationalRows().Count);
    }
}

/// <summary>Runs the 15 named Task004 automatic operations through a disposable hosted writer.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B2/B3; FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch
/// and ac-SecondAgentLoggingNeedsNoLease; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeAutomaticWriterTests(ITestOutputHelper output)
{
    /// <summary>Checks authored branch, peer, unrelated store, and editing lease across reopened writer operations.</summary>
    /// <param name="owned">Whether an existing author holds the editing lease in the fixture.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostedNamedDispatchesLeaveAuthoredBranchAndLeaseStable(bool owned)
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt test instance first.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        using var probe = new Phase0Task004NativeAutomaticWriterProbe(stores);
        Phase0AutomaticWriterContract.AssertIsolation(owned, probe);
        var trace = probe.ReadTrace();
        output.WriteLine($"Task004 lease owned initially: {owned}");
        output.WriteLine($"Task004 completed hosted dispatches: {trace.Completed?.Length}");
        output.WriteLine($"Task004 independent host reopens: {trace.Reopens}");
        output.WriteLine("Task004 retained control store directory: " + stores.ControlRoot);
    }
}
