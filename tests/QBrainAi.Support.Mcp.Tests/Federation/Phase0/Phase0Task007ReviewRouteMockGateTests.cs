namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Proves routing and fail-closed assertions before binding the existing unrelated-publication workflow.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B11; FR-MCP-180 ac-UnrelatedPublicationContinues;
/// TR-MCP-FEDERATION-007 and TEST-MCP-228. This mock opens no network or provider connection.</remarks>
public sealed class Phase0Task007ReviewRouteMockGateTests
{
    /// <summary>The two correctly oriented independent roles satisfy the original full assertion.</summary>
    [Fact]
    public void OrientedRoutesSatisfyTheUnchangedPublicationContract()
        => Phase0ReviewOperationsContract.AssertUnrelatedPublication(new MockPublisher());

    /// <summary>The unchanged contract detects route reversal, a wrong physical branch, and review loss after reopen.</summary>
    [Theory]
    [InlineData("swap-targets")]
    [InlineData("absolute-main")]
    [InlineData("lose-review")]
    public void OriginalAssertionRejectsCorruptOrientationOrReviewRetention(string fault)
    {
        var probe = new MockPublisher(fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0ReviewOperationsContract.AssertUnrelatedPublication(probe));
        Assert.True(probe.FaultApplied);
    }

    /// <summary>A scoped role cannot move a branch belonging to another project or an unapproved branch of its own project.</summary>
    [Theory]
    [InlineData("atlas-feature", "Other", "main", "X1")]
    [InlineData("other-main", "Atlas", "feature", "F2")]
    [InlineData("atlas-feature", "Atlas", "main", "F2")]
    [InlineData("other-main", "Other", "feature", "X1")]
    public void WrongProjectOrBranchIsRefusedBeforeIntentOrRefChange(string role, string project, string branch, string candidate)
    {
        var probe = new MockPublisher();
        probe.Prepare();
        var before = probe.ReadPublicationState();
        Assert.False(probe.Submit(role, project, branch, candidate));
        var after = probe.ReadPublicationState();
        Assert.Equal(before.LocalMain, after.LocalMain);
        Assert.Equal(before.ReviewId, after.ReviewId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.PublicRefs.OrderBy(item => item.Key), after.PublicRefs.OrderBy(item => item.Key));
        Assert.Empty(probe.IntentTargets);
    }

    /// <summary>Scripts native request boundaries and independent persisted projections without emulating Dolt or HTTP.</summary>
    private sealed class MockPublisher(string? fault = null) : IPhase0ReviewOperationsProbe
    {
        private static readonly Guid ReviewId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        private readonly Dictionary<string, string> refs = new(StringComparer.Ordinal);
        private readonly List<string> intentTargets = [];
        private string reviewState = "needs_review";

        /// <summary>Indicates the requested mock fault was actually exercised.</summary>
        internal bool FaultApplied { get; private set; }

        /// <summary>Separately retains the authorized target identities observed by the write path.</summary>
        internal IReadOnlyList<string> IntentTargets => intentTargets.AsReadOnly();

        /// <inheritdoc />
        public void Prepare()
        {
            refs.Add("Atlas/main", "A1");
            refs.Add("Atlas/feature", "F1");
            refs.Add("Other/main", "X0");
        }

        /// <inheritdoc />
        public bool Publish(string project, string branch, string head)
            => Submit(project == "Atlas" ? "atlas-feature" : "other-main", project, branch, head);

        /// <summary>Returns the fixed outcome for the observed authorization context and scoped immutable tuple.</summary>
        internal bool Submit(string role, string project, string branch, string candidate)
        {
            var outcome = (role, project, branch, candidate) switch
            {
                ("atlas-feature", "Atlas", "feature", "F2") => "Atlas/feature",
                ("other-main", "Other", "main", "X1") => "Other/main",
                _ => null
            };
            if (outcome is null)
                return false;

            intentTargets.Add(outcome);
            if (fault is "swap-targets" or "absolute-main")
            {
                FaultApplied = true;
                refs[fault == "swap-targets" ? "Other/main" : "Atlas/main"] = candidate;
            }
            else
                refs[outcome] = candidate;
            return true;
        }

        /// <inheritdoc />
        public Phase0ReviewPublicationState ReadPublicationState() => new("B1", new Dictionary<string, string>(refs), ReviewId, reviewState);

        /// <inheritdoc />
        public void Restart()
        {
            if (fault == "lose-review")
            {
                FaultApplied = true;
                reviewState = "resolved";
            }
        }

        /// <inheritdoc />
        public void AdvanceClock(long elapsedSeconds) => throw new NotSupportedException("This mock exercises publication only.");

        /// <inheritdoc />
        public Phase0ReviewVisibility? ReadVisibility() => throw new NotSupportedException("This mock exercises publication only.");
    }
}
