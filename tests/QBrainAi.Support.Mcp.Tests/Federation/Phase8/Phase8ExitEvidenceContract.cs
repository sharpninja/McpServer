namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Verifies that Phase 8 exit evidence matches an independently specified roster.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-001/002/004/006/007, FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
internal static class Phase8ExitEvidenceContract
{
    /// <summary>Reads the only migration requirement body before its acceptance criteria heading.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Ignore the status line and reject a missing heading, missing body, or ambiguous projection.</remarks>
    /// <param name="section">The projected migration requirement section, excluding its title.</param>
    /// <returns>The exact projected body line for comparison to the canonical requirement.</returns>
    internal static string ReadMigrationProjectionBody(string[] section)
    {
        const string acceptanceHeading = "**Acceptance Criteria:**";
        Assert.Contains(acceptanceHeading, section);
        return Assert.Single(section.TakeWhile(line => line != acceptanceHeading), line =>
            !string.IsNullOrWhiteSpace(line) && !line.StartsWith("Status: ", StringComparison.Ordinal));
    }

    /// <summary>Requires both native hosts’ deployment and routing assertions and the current checked-in requirement body.</summary>
    /// <remarks>2026-12-21: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-RealHostAcceptanceMatrix. A passed test title alone cannot supply its missing boundary observations.</remarks>
    internal static void AssertCompleteWorkflowProof(string[] requiredHosts, WorkflowProof[] observed,
        string canonicalMigrationBody, string checkedInMigrationBody)
    {
        Assert.Equal(2, requiredHosts.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(requiredHosts.Length, observed.Length);
        Assert.False(string.IsNullOrWhiteSpace(canonicalMigrationBody));
        Assert.Equal(canonicalMigrationBody, checkedInMigrationBody);

        foreach (var host in requiredHosts)
        {
            var row = Assert.Single(observed, item => item.Host == host);
            Assert.True(row.ServiceInstanceAndLifecycleObserved);
            Assert.True(row.FullBranchSchemaObserved);
            Assert.True(row.IncompleteAdmissionRefused);
            Assert.True(row.SourceRoutePreservedAndTargetWritesRefused);
        }
    }


    /// <summary>The exact native other-owner commit case for workflow U12.</summary>
    internal const string OwnershipTest =
        "QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2.FederationLocalExecutionBindingTests.NativeBranchAdmissionMatchesContract(scenario: \"other-owner-commit\")";

    /// <summary>Requires an independent in-flight witness for each readiness outcome and the original U12 refusal result.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    internal static void AssertDeploymentAndOwnershipEvidence(string candidate, string host, Phase8ExitCaseReadback deployment,
        DeploymentWitness[] lifecycle, Phase8ExitCaseReadback ownership, string ownershipOutcome)
    {
        Assert.Equal(3, lifecycle.Length);
        Assert.Equal("deployment/preflight", deployment.CaseId);
        Assert.Equal("workflow/U12", ownership.CaseId);
        foreach (var row in new[] { deployment, ownership })
        {
            Assert.Equal(candidate, row.Candidate);
            Assert.Equal(host, row.Host);
            Assert.NotEqual(Guid.Empty, row.ExecutionId);
            Assert.Equal("Passed", row.Outcome);
        }

        Assert.Equal(OwnershipTest, ownership.TestName);
        Assert.Equal("other-owner-commit-refused; original-draft-preserved", ownershipOutcome);
        foreach (var scenario in new[] { "ready", "unattested", "dirty" })
        {
            var row = Assert.Single(lifecycle, item => item.Scenario == scenario);
            Assert.Equal(scenario == "ready" ? 200 : 409, row.ReadinessStatus);
            Phase8DeploymentPreflightContract.AssertDeploymentLifecycle(row.RequestId, row.Witness);
        }
    }

    /// <summary>Associates a readiness outcome with the corresponding three service observations.</summary>
    internal sealed record DeploymentWitness(string Scenario, int ReadinessStatus, Guid RequestId,
        Phase8DeploymentPreflightContract.LifecycleWitness Witness);
    /// <summary>Names the observations retained by the native deployment and incomplete recovery assertions on one host.</summary>
    internal sealed record WorkflowProof(string Host, bool ServiceInstanceAndLifecycleObserved,
        bool FullBranchSchemaObserved, bool IncompleteAdmissionRefused, bool SourceRoutePreservedAndTargetWritesRefused);

    /// <summary>Requires each roster key once, an exact successful test and an observation for that key, and every current criterion.</summary>
    internal static void AssertComplete(Phase8ExitRoster roster, Phase8ExitReadback evidence)
    {
        Assert.NotEmpty(roster.Rows);
        Assert.NotEmpty(roster.Criteria);
        Assert.Equal(roster.Candidate, evidence.Candidate);
        Assert.Equal(roster.Rows.Length, evidence.Rows.Length);
        Assert.Equal(roster.Criteria.Length, evidence.Criteria.Length);

        var rows = evidence.Rows.ToLookup(row => (row.Host, row.CaseId));
        foreach (var required in roster.Rows)
        {
            var actual = Assert.Single(rows[(required.Host, required.CaseId)]);
            Assert.Equal(roster.Candidate, actual.Candidate);
            Assert.Equal(required.TestName, actual.TestName);
            Assert.Equal("Passed", actual.Outcome);
            Assert.Matches("^[0-9A-F]{64}$", actual.TrxSha256);
            Assert.False(string.IsNullOrWhiteSpace(actual.Observation), "The bound case has no retained observation.");
        }

        var criteria = evidence.Criteria.ToLookup(row => (row.RequirementId, row.CriterionId));
        foreach (var required in roster.Criteria)
        {
            var actual = Assert.Single(criteria[(required.RequirementId, required.CriterionId)]);
            Assert.False(string.IsNullOrWhiteSpace(required.Text), "Canonical criterion text is missing.");
            Assert.Equal(required.Text, actual.Text);
        }
    }
}

/// <summary>Specifies the immutable candidate and the independently expected case and criterion rosters.</summary>
internal sealed record Phase8ExitRoster(string Candidate, Phase8ExitCase[] Rows, Phase8ExitCriterion[] Criteria);

/// <summary>Names the exact test that proves a scenario on one host.</summary>
internal sealed record Phase8ExitCase(string Host, string CaseId, string TestName);

/// <summary>Identifies one canonical criterion and its full resolved text.</summary>
internal sealed record Phase8ExitCriterion(string RequirementId, string CriterionId, string Text);

/// <summary>Collects observed evidence read from the two hosts and the candidate's exported requirements.</summary>
internal sealed record Phase8ExitReadback(string Candidate, Phase8ExitCaseReadback[] Rows, Phase8ExitCriterion[] Criteria);

/// <summary>Links an observed scenario to its precise test result in a byte-pinned TRX.</summary>
internal sealed record Phase8ExitCaseReadback(string Host, string CaseId, string Candidate, string TestName,
    string Outcome, string TrxSha256, string Observation)
{
    /// <summary>Identifies the original execution entry in the pinned TRX.</summary>
    internal Guid ExecutionId { get; init; }
}
