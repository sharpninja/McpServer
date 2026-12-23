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


    /// <summary>Requires an independent service witness at the actual preflight, including refusal for transient changes.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.</remarks>
    [Theory]
    [InlineData("complete")]
    [InlineData("missing-in-flight")]
    [InlineData("restart")]
    [InlineData("replacement")]
    [InlineData("reconfiguration")]
    [InlineData("wrong-request")]
    public void NukeRefusalCapturesLiveInstanceAndConfigurationAtPreflight(string state)
    {
        var requestId = Guid.Parse("32648059-5b4b-4d45-be79-c76a6a906ff9");
        var witness = LifecycleProof(requestId);
        var live = witness.Before;
        witness = state switch
        {
            "complete" => witness,
            "missing-in-flight" => witness with { InFlight = null },
            "restart" => witness with { InFlight = live with { Starts = 2, Stops = 1 } },
            "replacement" => witness with { InFlight = live with { InstanceId = Guid.Parse("4d2e57f3-386c-46fa-8210-c76c0e225e18") } },
            "reconfiguration" => witness with { InFlight = live with { Configuration = "changed installation" } },
            "wrong-request" => witness with { RequestId = Guid.Parse("6fe074d7-26e5-4674-a358-7eca5d234c83") },
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };

        if (state == "complete")
            Phase8DeploymentPreflightContract.AssertDeploymentLifecycle(requestId, witness);
        else
            Assert.ThrowsAny<XunitException>(() => Phase8DeploymentPreflightContract.AssertDeploymentLifecycle(requestId, witness));
    }

    /// <summary>Rejects substitutions and missing lifecycle evidence even when the raw test receipt passed.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    [Theory]
    [InlineData("complete")]
    [InlineData("terminal-only")]
    [InlineData("logging-test")]
    [InlineData("wrong-u12-outcome")]
    [InlineData("missing-execution-id")]
    [InlineData("wrong-host")]
    [InlineData("wrong-candidate")]
    [InlineData("wrong-scenario-status")]
    public void Phase8ExitRejectsMissingInWindowWitnessAndWrongWorkflowTest(string state)
    {
        const string candidate = "independent-exact-candidate";
        const string host = "LAB-OMARCHY";
        var requestId = Guid.Parse("b9f0fb7d-f5b5-472b-9a9d-c21e6553c124");
        var witness = LifecycleProof(requestId);
        Phase8ExitEvidenceContract.DeploymentWitness[] deployment =
            [new("ready", 200, requestId, witness), new("unattested", 409, requestId, witness), new("dirty", 409, requestId, witness)];
        var deploymentReceipt = new Phase8ExitCaseReadback(host, "deployment/preflight", candidate,
            "NukeDeploymentRefusesDirtyOrUnattestedFixtureBeforeAnyMutation", "Passed", new string('A', 64), "original deployment TRX")
            { ExecutionId = Guid.Parse("79502736-80f5-4d01-bcf2-566bd98456cf") };
        var ownershipReceipt = new Phase8ExitCaseReadback(host, "workflow/U12", candidate,
            "QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2.FederationLocalExecutionBindingTests.NativeBranchAdmissionMatchesContract(scenario: \"other-owner-commit\")",
            "Passed", new string('B', 64), "original ownership TRX")
            { ExecutionId = Guid.Parse("ea1ab109-51d7-49d8-b2fb-1116eba82735") };
        const string expectedOutcome = "other-owner-commit-refused; original-draft-preserved";
        var outcome = state == "wrong-u12-outcome" ? "agent log written" : expectedOutcome;

        ownershipReceipt = state switch
        {
            "logging-test" => ownershipReceipt with { TestName = "SecondAgentActionPersistsWithoutAcquiringBranchLease" },
            "missing-execution-id" => ownershipReceipt with { ExecutionId = Guid.Empty },
            "wrong-host" => ownershipReceipt with { Host = "PAYTON-LEGION2" },
            "wrong-candidate" => ownershipReceipt with { Candidate = "different-candidate" },
            _ => ownershipReceipt,
        };
        if (state == "terminal-only")
            deployment[2] = deployment[2] with { Witness = witness with { InFlight = null } };
        if (state == "wrong-scenario-status")
            deployment[0] = deployment[0] with { ReadinessStatus = 409 };

        void Verify() => Phase8ExitEvidenceContract.AssertDeploymentAndOwnershipEvidence(
            candidate, host, deploymentReceipt, deployment, ownershipReceipt, outcome);
        if (state == "complete")
            Verify();
        else
            Assert.ThrowsAny<XunitException>(Verify);
    }

    /// <summary>Detects a restored configuration and a hidden reservation change independently of request outcome.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.</remarks>
    [Theory]
    [InlineData("unchanged")]
    [InlineData("transient-configuration")]
    [InlineData("reservation-without-begin")]
    [InlineData("missing-before-reservation")]
    [InlineData("missing-after-reservation")]
    [InlineData("middleware-only")]
    [InlineData("wrong-request")]
    public void NukeRefusalRejectsTransientConfigurationAndReservationSideEffects(string outcome)
    {
        var request = Guid.Parse("efc80649-ad17-4229-94fb-e3b6ada8ec0a");
        var lifecycle = LifecycleProof(request);
        Phase8DeploymentPreflightContract.AssertDeploymentLifecycle(request, lifecycle);

        var dispatch = new Phase8DeploymentPreflightContract.DispatchWitness(request, true, 7, 7, "empty", "empty");
        dispatch = outcome switch
        {
            "unchanged" => dispatch,
            "transient-configuration" => dispatch with { ConfigurationRevisionAfter = 9 },
            "reservation-without-begin" => dispatch with { ReservationAfter = "reserved-by-tampering-control" },
            "missing-before-reservation" => dispatch with { ReservationBefore = null },
            "missing-after-reservation" => dispatch with { ReservationAfter = null },
            "middleware-only" => dispatch with { ObservedTypedDispatch = false },
            "wrong-request" => dispatch with { RequestId = Guid.Parse("92d91369-6407-4113-805c-33ed7ba0c426") },
            _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
        };

        void Verify() => Phase8DeploymentPreflightContract.AssertDispatchPreserved(request, dispatch);
        if (outcome == "unchanged")
            Verify();
        else
            Assert.ThrowsAny<XunitException>(Verify);
    }

    /// <summary>Provides an authored lifecycle fixture independent of the native service.</summary>
    private static Phase8DeploymentPreflightContract.LifecycleWitness LifecycleProof(Guid requestId)
    {
        var identity = new Phase8DeploymentPreflightContract.ServiceIdentity("http://disposable.example:23456",
            Guid.Parse("0f33aa4c-b317-4433-b6d2-2f34458006da"), 1, 0, "fixed installation");
        return new(requestId, identity, identity, identity);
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
