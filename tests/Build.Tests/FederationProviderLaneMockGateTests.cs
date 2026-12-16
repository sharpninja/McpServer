using static NukeBuild.Tests.FederationProviderLaneContract;

namespace NukeBuild.Tests;

/// <summary>Proves the provider lane assertions against a scripted host and against deliberately wrong observations.</summary>
/// <remarks>2026-12-04, TASK-FEDPH1-003, FR-MCP-186 FourProvidersResolve, TR-MCP-FEDERATION-013,
/// TEST-MCP-234: cover preflight refusals, exact class and case selection, and exclusive lane ownership.</remarks>
public sealed class FederationProviderLaneMockGateTests
{
    /// <summary>The caller-supplied test artifact run identity used by the mock.</summary>
    private const string RunId = "ph1-providers";

    /// <summary>One non-provider test with a matching simple class name. The full identity disambiguates it.</summary>
    private static readonly TestCase Other = new("Foreign.Tests.DoltRemoteAuthorizationTests", "ItIsNotProviderOwned");

    /// <summary>Exercises the same lane contract against separate host identities and fixture digests.</summary>
    /// <param name="host">Mock fixture host.</param>
    [Theory]
    [InlineData("PAYTON-LEGION2")]
    [InlineData("LAB-OMARCHY")]
    public void HealthyHost_AdmitsExactlyTheDiscoveredProviderCases(string host)
        => AssertAccepted(host, RunId, ExpectedPins(host), Observe(host, Roster));

    /// <summary>Accepts the exact provider set in a different CLI order and records canonical order.</summary>
    [Fact]
    public void ReorderedRoster_RecordsCanonicalProviders()
    {
        const string host = "LAB-OMARCHY";
        AssertAccepted(host, RunId, ExpectedPins(host), Observe(host, "dolt,sqlserver,postgresql,sqlite"));
    }

    /// <summary>Checks the preflight failure boundary before any test execution.</summary>
    /// <param name="roster">The requested provider roster.</param>
    /// <param name="fault">The fixture or discovery fault injected by the host.</param>
    /// <param name="diagnostic">Expected concrete refusal diagnostic.</param>
    /// <param name="lastStage">The last stage allowed to run, or an empty value for CLI validation.</param>
    [Theory]
    [InlineData("", "", "providers", "")]
    [InlineData("sqlite,postgresql,sqlserver", "", "providers", "")]
    [InlineData("sqlite,postgresql,sqlserver,dolt,dolt", "", "providers", "")]
    [InlineData("sqlite,postgresql,sqlserver,mysql", "", "providers", "")]
    [InlineData(Roster, "missing", "postgresql is missing", "fixtures")]
    [InlineData(Roster, "unhealthy", "sqlserver is unhealthy", "fixtures")]
    [InlineData(Roster, "wrong-pin", "dolt identity differs", "fixtures")]
    [InlineData(Roster, "missing-class", "DoltRemoteAuthorizationTests", "discovery")]
    [InlineData(Roster, "empty-discovery", "no provider cases", "discovery")]
    [InlineData(Roster, "wrong-selection", "provider discovery mismatch", "discovery")]
    public void FailedPreflight_ReportsFailureWithoutExecuting(
        string roster, string fault, string diagnostic, string lastStage)
    {
        string[] stages = lastStage switch
        {
            "fixtures" => ["fixtures"],
            "discovery" => ["fixtures", "discovery"],
            _ => [],
        };
        AssertRefused(diagnostic, stages, Observe("PAYTON-LEGION2", roster, fault));
    }

    /// <summary>Demonstrates that discovery supplies the denominator, including a newly discovered theory row.</summary>
    [Fact]
    public void AdditionalTheoryRow_RequiresItsOwnExecutedResult()
    {
        const string host = "LAB-OMARCHY";
        var original = Observe(host, Roster);
        var extra = new TestCase(Classes[2], "Boundary(outcome: \"new-row\")");
        var grown = original with
        {
            Available = [.. original.Available, extra],
            Selected = [.. original.Selected, extra],
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertAccepted(host, RunId, ExpectedPins(host), grown));
        AssertAccepted(host, RunId, ExpectedPins(host), grown with { Results = [.. grown.Results, new(extra, "Passed")] });
    }
    /// <summary>Rejects omitting one incoming-owner case or its full class from the provider lane.</summary>
    /// <remarks>2026-12-16, TASK-FEDPH6-006, FR-MCP-180 ac-SameCellConflictNeedsReview, FR-MCP-181
    /// ac-DirtyBranchDefersApply, FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-007/008/013 and TEST-MCP-228/229/234.</remarks>
    [Fact]
    public void MissingIncomingCaseOrClass_IsRejected()
    {
        const string host = "LAB-OMARCHY";
        var observed = Observe(host, Roster);
        var incomingClass = Project + ".Federation.Phase6.FederationIncomingOwnerApplyTests";
        var incoming = Assert.Single(observed.Selected, test =>
            test.Class == incomingClass && test.Identity.Contains("older-to-newer", StringComparison.Ordinal));
        AssertAccepted(host, RunId, ExpectedPins(host), observed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertAccepted(host, RunId, ExpectedPins(host), observed with
        {
            Selected = observed.Selected.Where(test => test != incoming).ToArray(),
        }));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertAccepted(host, RunId, ExpectedPins(host), observed with
        {
            Available = observed.Available.Where(test => test.Class != incomingClass).ToArray(),
            Selected = observed.Selected.Where(test => test.Class != incomingClass).ToArray(),
            Results = observed.Results.Where(result => result.Case.Class != incomingClass).ToArray(),
        }));
    }

    /// <summary>Proves the assertions detect incorrect selection, fixture evidence, execution and results.</summary>
    /// <param name="fault">One corruption applied to a healthy observation.</param>
    [Theory]
    [InlineData("wrong-host")]
    [InlineData("wrong-run-id")]
    [InlineData("silent-error")]
    [InlineData("wrong-digest")]
    [InlineData("foreign-fixture-host")]
    [InlineData("unhealthy-fixture")]
    [InlineData("blank-evidence")]
    [InlineData("wrong-project")]
    [InlineData("wrong-category")]
    [InlineData("same-count-substitution")]
    [InlineData("duplicate-discovery")]
    [InlineData("unit-leak")]
    [InlineData("migration-leak")]
    [InlineData("duplicate-execution")]
    [InlineData("execute-before-discovery")]
    [InlineData("duplicate-result")]
    [InlineData("skipped-result")]
    [InlineData("failed-result")]
    public void WrongSuccessObservation_IsRejected(string fault)
    {
        const string host = "PAYTON-LEGION2";
        var observed = Corrupt(Observe(host, Roster), fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertAccepted(host, RunId, ExpectedPins(host), observed));
    }

    /// <summary>Proves a failing command cannot treat an unhealthy fixture as a skipped run and advance.</summary>
    [Fact]
    public void UnhealthyFixtureFollowedByExecution_IsRejected()
    {
        var unhealthy = Observe("PAYTON-LEGION2", Roster, "unhealthy");
        var wrong = unhealthy with { Stages = ["fixtures", "execute"], Results = [new(Other, "Skipped")] };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(
            () => AssertRefused("sqlserver is unhealthy", ["fixtures"], wrong));
    }

    /// <summary>Builds stub expectations for the host. These identifiers are deliberately not deployable digests.</summary>
    private static Pin[] ExpectedPins(string host)
    {
        var platform = host == "PAYTON-LEGION2" ? "windows" : "linux";
        return
        [
            new("sqlite", "mock-sqlite", platform + "-sqlite-package"),
            new("postgresql", "mock-postgresql", platform + "-postgresql-image"),
            new("sqlserver", "mock-sqlserver", platform + "-sqlserver-image"),
            new("dolt", "mock-dolt", platform + "-dolt-fixture"),
        ];
    }

    /// <summary>Projects the scripted command boundary for a supplied roster and a given stub host fault.</summary>
    private static Observation Observe(string host, string roster, string fault = "")
    {
        const string project = "QBrainAi.Support.Mcp.EnvironmentIntegrationTests";
        const string prefix = project + ".Federation.Phase1.";
        string[] provided = roster.Split(',');
        string[] canonical = ["sqlite", "postgresql", "sqlserver", "dolt"];
        var initial = new Observation(host, RunId, canonical, null, [], [], project, "FederationProviders",
            [], [], [Other], [Other], []);
        if (!provided.Order(StringComparer.Ordinal).SequenceEqual(canonical.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            return initial with { Error = "--providers must name the four supported providers once each." };

        var fixtures = ExpectedPins(host).Select(pin => new Fixture(host, pin, true, RunId + "/" + pin.Provider)).ToArray();
        var preflight = initial with { Stages = ["fixtures"], Fixtures = fixtures };
        switch (fault)
        {
            case "missing":
                return preflight with { Error = "postgresql is missing", Fixtures = [fixtures[0], fixtures[2], fixtures[3]] };
            case "unhealthy":
                fixtures[2] = fixtures[2] with { Ready = false, ReadinessEvidence = "" };
                return preflight with { Error = "sqlserver is unhealthy" };
            case "wrong-pin":
                fixtures[3] = fixtures[3] with { Pin = fixtures[3].Pin with { ImmutableIdentity = "foreign-digest" } };
                return preflight with { Error = "dolt identity differs" };
        }

        TestCase[] cases =
        [
            new(prefix + "DoltProviderCompatibilityTests", "RoundTrip"),
            new(prefix + "DoltBranchIsolationTests", "PooledBranch"),
            new(prefix + "DoltCommitBoundaryTests", "Boundary(outcome: \"rollback\")"),
            new(prefix + "DoltCommitBoundaryTests", "Boundary(outcome: \"dolt-commit\")"),
            new(project + ".Federation.Phase5.FederationHubPublicRepositoryBindingTests", "ReadsPublishedRepository"),
            new(project + ".Federation.Phase5.FederationHubIdentityBindingTests", "RejectsRevokedIdentity"),
            new(project + ".Federation.Phase6.FederationIncomingOwnerApplyTests", "ThreeWritersConvergeOnBothValidatedMerges"),
            new(project + ".Federation.Phase6.FederationIncomingOwnerApplyTests", "MixedSchemaCandidatePreservesExactNativeEffect(scenario: \"older-to-newer\")"),
            new(prefix + "DoltRemoteAuthorizationTests", "GuardedRoute"),
        ];
        return fault switch
        {
            "wrong-selection" => preflight with
            {
                Stages = ["fixtures", "discovery"], Error = "provider discovery mismatch",
                Available = [.. cases, Other], Selected = [.. cases[..^1], Other],
            },
            "empty-discovery" => preflight with { Stages = ["fixtures", "discovery"], Error = "no provider cases" },
            "missing-class" => preflight with
            {
                Stages = ["fixtures", "discovery"], Error = "DoltRemoteAuthorizationTests was not discovered",
                Available = [.. cases[..^1], Other],
            },
            _ => preflight with
            {
                Stages = ["fixtures", "discovery", "execute"],
                Available = [.. cases, Other],
                Selected = cases,
                Results = cases.Select(test => new ProviderCaseResult(test, "Passed")).ToArray(),
            },
        };
    }

    /// <summary>Changes one part of a successful observation so a contract assertion must fail.</summary>
    private static Observation Corrupt(Observation observed, string fault)
    {
        var fixture = observed.Fixtures[0];
        var result = observed.Results[0];
        return fault switch
        {
            "wrong-host" => observed with { Host = "LAB-OMARCHY" },
            "wrong-run-id" => observed with { RunId = "other-provider-run" },
            "silent-error" => observed with { Error = "provider fixture failed" },
            "wrong-digest" => observed with
            {
                Fixtures = [fixture with { Pin = fixture.Pin with { ImmutableIdentity = "other-package" } }, .. observed.Fixtures[1..]],
            },
            "foreign-fixture-host" => observed with { Fixtures = [fixture with { Host = "LAB-OMARCHY" }, .. observed.Fixtures[1..]] },
            "unhealthy-fixture" => observed with { Fixtures = [fixture with { Ready = false }, .. observed.Fixtures[1..]] },
            "blank-evidence" => observed with { Fixtures = [fixture with { ReadinessEvidence = " " }, .. observed.Fixtures[1..]] },
            "wrong-project" => observed with { ProjectName = "Foreign.Tests" },
            "wrong-category" => observed with { ProviderCategory = "Integration" },
            "same-count-substitution" => observed with { Selected = [.. observed.Selected[..^1], Other] },
            "duplicate-discovery" => observed with { Available = [.. observed.Available, observed.Selected[0]] },
            "unit-leak" => observed with { Unit = [.. observed.Unit, observed.Selected[1]] },
            "migration-leak" => observed with { Migration = [.. observed.Migration, observed.Selected[2]] },
            "duplicate-execution" => observed with { Stages = [.. observed.Stages, "execute"] },
            "execute-before-discovery" => observed with { Stages = ["fixtures", "execute", "discovery"] },
            "duplicate-result" => observed with { Results = [result, result, .. observed.Results[2..]] },
            "skipped-result" => observed with { Results = [result with { Outcome = "Skipped" }, .. observed.Results[1..]] },
            "failed-result" => observed with { Results = [result with { Outcome = "Failed" }, .. observed.Results[1..]] },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown test fault."),
        };
    }
}