using Xunit.Sdk;
using Admission = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8FullProjectRecoveryContract.IncompleteAdmission;
using RoutingBoundary = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8FullProjectRecoveryContract.RoutingBoundary;
using ServiceBoundary = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8DeploymentPreflightContract.ServiceBoundary;
using WorkflowProof = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8ExitEvidenceContract.WorkflowProof;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Exercises the additional observation requirements found in the Phase 8 group review.</summary>
/// <remarks>
/// 2026-12-21: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch
/// and ac-RealHostAcceptanceMatrix. FR-MCP-187, TR-MCP-FEDERATION-014 and TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains.
/// </remarks>
public sealed class Phase8ExitProofTests
{
    /// <summary>Accepts an unchanged service instance and complete branch schemas after refusal.</summary>
    [Fact]
    public void NukeRefusalPreservesObservedServiceInstanceAndLifecycle()
    {
        var before = RunningService();
        var after = RunningService();
        Phase8DeploymentPreflightContract.AssertObservedServiceInstance(before, after);
    }

    /// <summary>Rejects lifecycle, configuration and schema changes even when the endpoint is the same.</summary>
    [Theory]
    [InlineData("missing-instance")]
    [InlineData("replacement-at-same-endpoint")]
    [InlineData("extra-start")]
    [InlineData("stop")]
    [InlineData("reconfigured")]
    [InlineData("changed-second-branch-schema")]
    [InlineData("omitted-branch-schema")]
    public void UnprovenDeploymentPreservationIsRejected(string change)
    {
        var before = RunningService();
        var after = RunningService();
        (before, after) = change switch
        {
            "missing-instance" => (before with { InstanceId = Guid.Empty }, after with { InstanceId = Guid.Empty }),
            "replacement-at-same-endpoint" => (before, after with { InstanceId = Guid.Parse("aada2215-75f2-45cb-bb1c-bb4b25fd2484") }),
            "extra-start" => (before, after with { Starts = 2 }),
            "stop" => (before, after with { Stops = 1 }),
            "reconfigured" => (before, after with { Configuration = "different-installation" }),
            "changed-second-branch-schema" => (before, after with { BranchSchema = ["main:TodoItems(Id,Title)", "feature:TodoItems(Id)"] }),
            "omitted-branch-schema" => (before, after with { BranchSchema = ["main:TodoItems(Id,Title)"] }),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        Assert.ThrowsAny<XunitException>(() => Phase8DeploymentPreflightContract.AssertObservedServiceInstance(before, after));
    }

    /// <summary>Accepts the admission refusal only with observed source continuity and closed target writes.</summary>
    [Fact]
    public void IncompleteFixtureRecoveryCannotChangeVerifiedRouting()
    {
        Phase8FullProjectRecoveryContract.AssertIncompleteRestoreRefused(SourceRoute(), SourceRoute(), SourceRoute(),
            new Admission(true, "migration_verification_failed", false));
    }

    /// <summary>Rejects a missing admission attempt, changed route, lost source access or open target gate.</summary>
    [Theory]
    [InlineData("capture-only")]
    [InlineData("wrong-refusal")]
    [InlineData("incomplete-fixture-admitted")]
    [InlineData("invalid-initial-route")]
    [InlineData("route-switched")]
    [InlineData("source-data-different")]
    [InlineData("source-no-longer-writable")]
    [InlineData("target-writable")]
    public void UnprovenRoutingRefusalIsRejected(string change)
    {
        var before = SourceRoute();
        var after = SourceRoute();
        var refusal = new Admission(true, "migration_verification_failed", false);
        (before, after, refusal) = change switch
        {
            "capture-only" => (before, after, refusal with { AdmissionInvoked = false }),
            "wrong-refusal" => (before, after, refusal with { Code = "routing_unavailable" }),
            "incomplete-fixture-admitted" => (before, after, refusal with { IncompleteFixtureAdmitted = true }),
            "invalid-initial-route" => (before with { PersistedRoute = "dolt:feature:F1" }, after, refusal),
            "route-switched" => (before, after with { PersistedRoute = "dolt:feature:F1" }, refusal),
            "source-data-different" => (before, after with { SourceReadValue = "missing" }, refusal),
            "source-no-longer-writable" => (before, after with { SourceWriteSucceeded = false }, refusal),
            "target-writable" => (before, after with { TargetWriteSucceeded = true }, refusal),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        Assert.ThrowsAny<XunitException>(() =>
            Phase8FullProjectRecoveryContract.AssertIncompleteRestoreRefused(SourceRoute(), before, after, refusal));
    }

    /// <summary>Accepts a checked-in requirement body that matches the live body and two complete host observations.</summary>
    [Fact]
    public void Phase8ExitRejectsIncompleteObservationAndStaleRequirementBody()
    {
        const string canonical = "Restore independently authored known data in isolated provider fixtures.";
        string[] hosts = ["PAYTON-LEGION2", "LAB-OMARCHY"];
        Phase8ExitEvidenceContract.AssertCompleteWorkflowProof(hosts, HostProof(), canonical, canonical);
    }

    /// <summary>Rejects loss of any required host observation or drift in the requirement body.</summary>
    [Theory]
    [InlineData("missing-host")]
    [InlineData("duplicate-host")]
    [InlineData("missing-lifecycle")]
    [InlineData("missing-schema")]
    [InlineData("missing-admission")]
    [InlineData("missing-route-and-write-gate")]
    [InlineData("stale-body")]
    public void IncompleteEvidenceOrAnOutdatedBodyIsRejected(string change)
    {
        const string canonical = "Restore independently authored known data in isolated provider fixtures.";
        var rows = HostProof();
        var actual = change switch
        {
            "missing-host" => [rows[0]],
            "duplicate-host" => [rows[0], rows[0]],
            "missing-lifecycle" => [rows[0] with { ServiceInstanceAndLifecycleObserved = false }, rows[1]],
            "missing-schema" => [rows[0] with { FullBranchSchemaObserved = false }, rows[1]],
            "missing-admission" => [rows[0], rows[1] with { IncompleteAdmissionRefused = false }],
            "missing-route-and-write-gate" => [rows[0], rows[1] with { SourceRoutePreservedAndTargetWritesRefused = false }],
            "stale-body" => rows,
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        var checkedInBody = change == "stale-body" ? "Use SQLite for both original sources." : canonical;
        Assert.ThrowsAny<XunitException>(() => Phase8ExitEvidenceContract.AssertCompleteWorkflowProof(
            ["PAYTON-LEGION2", "LAB-OMARCHY"], actual, canonical, checkedInBody));
    }

    /// <summary>Provides a service instance and schema independently of the test assertion.</summary>
    private static ServiceBoundary RunningService() => new("http://disposable.example:23456",
        Guid.Parse("2dda3724-5649-4881-9fa4-104802084810"), 1, 0, "fixture-installation",
        ["main:TodoItems(Id,Title)", "feature:TodoItems(Id,Title)"]);

    /// <summary>Provides independently authored known routing and data for the fixture.</summary>
    private static RoutingBoundary SourceRoute() => new("sqlite:original-A1",
        "TODO-T1:source title", true, false);

    /// <summary>Provides the expected complete mock observations from each native host.</summary>
    private static WorkflowProof[] HostProof() =>
        [new("PAYTON-LEGION2", true, true, true, true), new("LAB-OMARCHY", true, true, true, true)];
}
