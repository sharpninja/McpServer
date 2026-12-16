using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Exercises the frozen-source join outcomes against independent observations.</summary>
/// <remarks>2026-12-16. FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview.
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. Reuses the approved B8 observation contract before production join binding.</remarks>
public sealed partial class MigrationJoinTests
{
    /// <summary>Checks both the pending-review and authorized common-ancestor outcomes.</summary>
    /// <param name="scenario">Approved B8 join fixture.</param>
    [Theory]
    [InlineData("b8-join-review-required")]
    [InlineData("b8-join-reviewed")]
    public void ApprovedJoinObservationPasses(string scenario)
    {
        var probe = new Phase0Task006SupplementMockGateTests.Probe(scenario, reverse: false);
        Phase0Task006SupplementContract.AssertScenario(scenario, probe);
        Assert.Equal(new[] { "prepare", "execute", "read", "reopen" }, probe.Calls);
    }

    /// <summary>Rejects wrong ancestry, lost source accounting or a main move before row review.</summary>
    /// <param name="scenario">Approved B8 join fixture.</param>
    /// <param name="fact">Observation changed by the independent fixture.</param>
    [Theory]
    [InlineData("b8-join-reviewed", "seed.commonRoot")]
    [InlineData("b8-join-reviewed", "join.ancestors")]
    [InlineData("b8-join-reviewed", "join.sourceAccounting")]
    [InlineData("b8-join-review-required", "join.import")]
    [InlineData("b8-join-review-required", "final.main")]
    public void WrongJoinObservationIsRejected(string scenario, string fact)
    {
        var probe = new Phase0Task006SupplementMockGateTests.Probe(
            scenario, reverse: false, wrongBoundary: 2, wrongPath: fact, mutation: "value");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0Task006SupplementContract.AssertScenario(scenario, probe));
        Assert.True(probe.FaultInjected);
    }
}

/// <summary>Checks the requirement for a reviewed and validated main before cutover readiness.</summary>
/// <remarks>2026-12-16. FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, TR-MCP-FEDERATION-014 and TEST-MCP-235.
/// Uses the B8 mock observer and keeps pending and valid review outcomes independently distinguishable.</remarks>
public sealed class MigrationCutoverTests
{
    /// <summary>Accepts the expected refusal while main awaits review and the expected verified result after review.</summary>
    /// <param name="scenario">Approved B8 cutover fixture.</param>
    [Theory]
    [InlineData("b8-join-cutover-unresolved")]
    [InlineData("b8-join-reviewed")]
    public void ApprovedCutoverObservationPasses(string scenario)
    {
        var probe = new Phase0Task006SupplementMockGateTests.Probe(scenario, reverse: true);
        Phase0Task006SupplementContract.AssertScenario(scenario, probe);
        Assert.Equal(new[] { "prepare", "execute", "read", "reopen" }, probe.Calls);
    }

    /// <summary>Rejects a missing review decision, unverified domain state or incorrect readiness result.</summary>
    /// <param name="scenario">Approved B8 cutover fixture.</param>
    /// <param name="fact">Observation omitted by the independent fixture.</param>
    [Theory]
    [InlineData("b8-join-reviewed", "final.domainValidation")]
    [InlineData("b8-join-reviewed", "review.decision")]
    [InlineData("b8-join-cutover-unresolved", "verification.outcome")]
    [InlineData("b8-join-cutover-unresolved", "target.writeOpen")]
    public void WrongCutoverObservationIsRejected(string scenario, string fact)
    {
        var probe = new Phase0Task006SupplementMockGateTests.Probe(
            scenario, reverse: false, wrongBoundary: 2, wrongPath: fact, mutation: "omit");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0Task006SupplementContract.AssertScenario(scenario, probe));
        Assert.True(probe.FaultInjected);
    }
}
