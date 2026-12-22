using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Supplies discriminating fixtures to the Phase 8 group-exit inventory assertion.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-001/002/004/006/007, FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
public sealed class Phase8ExitEvidenceContractTests
{
    private const string Candidate = "1234567890abcdef1234567890abcdef12345678";
    private static readonly Phase8ExitRoster Roster = new(Candidate,
        [
            new("PAYTON-LEGION2", "restart/worker/report", "Fixture.WorkerReport"),
            new("LAB-OMARCHY", "restart/worker/report", "Fixture.WorkerReport"),
            new("LAB-OMARCHY", "provider/sqlserver", "Fixture.SqlServer"),
            new("PAYTON-LEGION2", "recovery/archive", "Fixture.Archive"),
        ],
        [
            new("FR-MCP-186", "ac-RealHostAcceptanceMatrix", "Require an exact matrix with every observed row."),
            new("TEST-MCP-234", "ac-DoltRegistryLockDetectsAbandonedOwner", "Report the abandoned owner without deleting it."),
        ]);

    /// <summary>Checks that the normal pre-test accepts a fully populated mock and rejects each independent evidence gap.</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("missing-route")]
    [InlineData("missing-provider")]
    [InlineData("missing-recovery")]
    [InlineData("duplicate")]
    [InlineData("wrong-host")]
    [InlineData("wrong-candidate")]
    [InlineData("wrong-test")]
    [InlineData("skipped")]
    [InlineData("missing-hash")]
    [InlineData("missing-observation")]
    [InlineData("missing-criterion")]
    [InlineData("criterion-truncated")]
    public void Phase8ExitRejectsAnIncompleteObservationOrCriterionRoster(string change)
    {
        const string digest = "CE2DC268A5219C01B5CC8E2D10005A383B67CFA024E1FFACC18EECF05D98FDC2";
        Phase8ExitCaseReadback route = new("PAYTON-LEGION2", "restart/worker/report", Candidate, "Fixture.WorkerReport",
            "Passed", digest, "Receipt R2, same accepted head after process replacement.");
        Phase8ExitCaseReadback peer = new("LAB-OMARCHY", "restart/worker/report", Candidate, "Fixture.WorkerReport",
            "Passed", digest, "Receipt L2 read after reconnect, stale report refused.");
        Phase8ExitCaseReadback provider = new("LAB-OMARCHY", "provider/sqlserver", Candidate, "Fixture.SqlServer",
            "Passed", digest, "Known source K1 yielded expected imported A1.");
        Phase8ExitCaseReadback archive = new("PAYTON-LEGION2", "recovery/archive", Candidate, "Fixture.Archive",
            "Passed", digest, "Reopened archive retained main and unpublished feature.");
        Phase8ExitReadback complete = new(Candidate, [route, peer, provider, archive],
            [
                new("FR-MCP-186", "ac-RealHostAcceptanceMatrix", "Require an exact matrix with every observed row."),
                new("TEST-MCP-234", "ac-DoltRegistryLockDetectsAbandonedOwner", "Report the abandoned owner without deleting it."),
            ]);

        if (change == "complete")
        {
            Phase8ExitEvidenceContract.AssertComplete(Roster, complete);
            return;
        }

        var invalid = change switch
        {
            "missing-route" => complete with { Rows = [peer, provider, archive] },
            "missing-provider" => complete with { Rows = [route, peer, archive] },
            "missing-recovery" => complete with { Rows = [route, peer, provider] },
            "duplicate" => complete with { Rows = [route, route, provider, archive] },
            "wrong-host" => complete with { Rows = [route with { Host = "other-machine" }, peer, provider, archive] },
            "wrong-candidate" => complete with { Rows = [route with { Candidate = "other-candidate" }, peer, provider, archive] },
            "wrong-test" => complete with { Rows = [route with { TestName = "Fixture.Unrelated" }, peer, provider, archive] },
            "skipped" => complete with { Rows = [route with { Outcome = "NotExecuted" }, peer, provider, archive] },
            "missing-hash" => complete with { Rows = [route with { TrxSha256 = "" }, peer, provider, archive] },
            "missing-observation" => complete with { Rows = [route with { Observation = "" }, peer, provider, archive] },
            "missing-criterion" => complete with { Criteria = [complete.Criteria[0]] },
            "criterion-truncated" => complete with { Criteria = [complete.Criteria[0], complete.Criteria[1] with { Text = "Report the abandoned owner" }] },
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        Assert.ThrowsAny<XunitException>(() => Phase8ExitEvidenceContract.AssertComplete(Roster, invalid));
    }

    /// <summary>Requires a current passing fixture receipt and rejects an audit failure even alongside an earlier pass.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    [Fact]
    public void Phase8ExitRejectsNestedFixtureAuditFailure()
    {
        const string priorCandidate = "9876543210abcdef9876543210abcdef98765432";
        const string digest = "CE2DC268A5219C01B5CC8E2D10005A383B67CFA024E1FFACC18EECF05D98FDC2";
        const string test = "Fixture.ApplicationReplacementPreservesTheExactHeldReport";
        const string host = "LAB-OMARCHY";
        const string scenario = "restart/application/report";
        Phase8ExitCriterion criterion = new("TEST-MCP-234", "ac-RealHostAcceptanceMatrix",
            "A clean audited nested build is required before the fault observation.");
        Phase8ExitRoster roster = new(Candidate, [new(host, scenario, test)], [criterion]);
        Phase8ExitCaseReadback current = new(host, scenario, Candidate, test, "Passed", digest,
            "Native fixture started and the exact held report reconciled after replacement.");
        Phase8ExitReadback successful = new(Candidate, [current], [criterion]);
        Phase8ExitEvidenceContract.AssertComplete(roster, successful);

        var auditFailure = current with
        {
            Outcome = "Failed",
            Observation = "Native Nuke start failed. Nested restore reported NU1903 before any peer was ready.",
        };
        var earlierPass = current with { Candidate = priorCandidate };
        Assert.ThrowsAny<XunitException>(() => Phase8ExitEvidenceContract.AssertComplete(roster,
            successful with { Rows = [auditFailure] }));
        Assert.ThrowsAny<XunitException>(() => Phase8ExitEvidenceContract.AssertComplete(roster,
            successful with { Rows = [earlierPass] }));
        Assert.ThrowsAny<XunitException>(() => Phase8ExitEvidenceContract.AssertComplete(roster,
            successful with { Rows = [auditFailure, earlierPass] }));
    }

    /// <summary>Verifies the projected migration body has one exact match before the acceptance heading.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Verify body extraction independently of native receipt I/O.</remarks>
    [Theory]
    [InlineData("complete")]
    [InlineData("missing-body")]
    [InlineData("duplicate-body")]
    [InlineData("missing-heading")]
    public void Phase8ExitRequiresExactlyOneProjectedMigrationBody(string scenario)
    {
        const string expected = "The isolated migration preserves the original source data.";
        string[] section = scenario switch
        {
            "complete" => ["", "Status: Pending", expected, "", "**Acceptance Criteria:**", "This is below the body."],
            "missing-body" => ["", "Status: Pending", "**Acceptance Criteria:**", expected],
            "duplicate-body" => ["Status: Pending", expected, "Another candidate body.", "**Acceptance Criteria:**"],
            "missing-heading" => ["Status: Pending", expected],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        Func<string[], string> readBody = Phase8ExitEvidenceContract.ReadMigrationProjectionBody;
        if (scenario == "complete")
        {
            Assert.Equal(expected, readBody(section));
            Assert.ThrowsAny<XunitException>(() => Assert.Equal(expected, "Altered projection."));
            return;
        }

        Assert.ThrowsAny<XunitException>(() => readBody(section));
        Assert.ThrowsAny<XunitException>(() => Assert.ThrowsAny<XunitException>(() => expected));
    }
}
