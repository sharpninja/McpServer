using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Proves that enrollment assertions discriminate correct server replies and persisted state.</summary>
/// <remarks>2026-12-08: TASK-FEDPH5-001, TR-MCP-FEDERATION-003/012, TEST-MCP-224/233.</remarks>
public sealed class FederationEnrollmentTests
{
    /// <summary>Executes each scenario with scripted observations derived from the requirement.</summary>
    [Theory]
    [InlineData(nameof(EnrollmentScenario.AuthorizedEnrollment))]
    [InlineData(nameof(EnrollmentScenario.NonemptyClone))]
    [InlineData(nameof(EnrollmentScenario.UnauthorizedProject))]
    [InlineData(nameof(EnrollmentScenario.ForeignProjectFetch))]
    [InlineData(nameof(EnrollmentScenario.RevokedPublication))]
    public Task ScriptedEnrollmentSatisfiesContract(string scenario)
    {
        var test = Enum.Parse<EnrollmentScenario>(scenario);
        return AssertScenarioAsync(test, new EnrollmentProbe(test));
    }

    /// <summary>Rejects the corresponding wrong status, resource disclosure, target mutation or receipt.</summary>
    [Theory]
    [InlineData(nameof(EnrollmentScenario.AuthorizedEnrollment), "duplicate-enrollment")]
    [InlineData(nameof(EnrollmentScenario.AuthorizedEnrollment), "missing-subscription")]
    [InlineData(nameof(EnrollmentScenario.AuthorizedEnrollment), "new-replay-identity")]
    [InlineData(nameof(EnrollmentScenario.NonemptyClone), "overwritten-target")]
    [InlineData(nameof(EnrollmentScenario.NonemptyClone), "wrong-conflict")]
    [InlineData(nameof(EnrollmentScenario.UnauthorizedProject), "disclosed-existence")]
    [InlineData(nameof(EnrollmentScenario.UnauthorizedProject), "created-enrollment")]
    [InlineData(nameof(EnrollmentScenario.ForeignProjectFetch), "leaked-object")]
    [InlineData(nameof(EnrollmentScenario.ForeignProjectFetch), "wrong-native-status")]
    [InlineData(nameof(EnrollmentScenario.ForeignProjectFetch), "transferred-object")]
    [InlineData(nameof(EnrollmentScenario.RevokedPublication), "accepted-revoked")]
    [InlineData(nameof(EnrollmentScenario.RevokedPublication), "advanced-public-head")]
    public Task IncorrectEnrollmentIsRejected(string scenario, string fault)
    {
        var test = Enum.Parse<EnrollmentScenario>(scenario);
        return Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => AssertScenarioAsync(test, new EnrollmentProbe(test, fault)));
    }

    /// <summary>Returns independent fixture response and storage views, including one selected corrupt observation.</summary>
    private sealed class EnrollmentProbe(EnrollmentScenario scenario, string? fault = null) : IEnrollmentProbe
    {
        private readonly EnrollmentRequest _known =
            new(EnrollmentRequestId, Atlas, "node-a", "owner-a", "feature/search", "schema1");
        private int _enrollmentCalls;
        private bool _attempted;
        private bool _revoked;

        public Task<EnrollmentResponse> EnrollAsync(EnrollmentRequest request)
        {
            _attempted = true;
            if (scenario == EnrollmentScenario.AuthorizedEnrollment)
            {
                Assert.Equal(_known, request);
                var status = ++_enrollmentCalls == 1 ? 201 : 200;
                var record = fault == "new-replay-identity" && status == 200 ? _known with { RequestId = Guid.Empty } : _known;
                return Task.FromResult(new EnrollmentResponse(status, null, record, 0, []));
            }

            Assert.Equal(EnrollmentScenario.UnauthorizedProject, scenario);
            Assert.NotEqual(Atlas, request.ProjectId);
            return ReplyAsync(403, "unauthorized_project", projectDetails: fault == "disclosed-existence" && request.ProjectId == Secret);
        }

        public Task<EnrollmentResponse> CloneAsync(Guid project)
        {
            _attempted = true;
            if (scenario == EnrollmentScenario.NonemptyClone)
            {
                Assert.Equal(Atlas, project);
                return fault == "wrong-conflict" ? ReplyAsync(409, "branch_busy") : ReplyAsync(409, "target_not_empty");
            }

            Assert.Equal(EnrollmentScenario.UnauthorizedProject, scenario);
            Assert.NotEqual(Atlas, project);
            return ReplyAsync(403, "unauthorized_project");
        }

        public Task<EnrollmentResponse> FetchAsync(Guid project, bool native)
        {
            _attempted = true;
            Assert.Equal(EnrollmentScenario.ForeignProjectFetch, scenario);
            Assert.NotEqual(Atlas, project);
            if (!native)
                return ReplyAsync(403, "unauthorized_project", objects: fault == "leaked-object" ? 1 : 0);

            var status = fault == "wrong-native-status" ? "NotFound" : "PermissionDenied";
            return Task.FromResult(new EnrollmentResponse(200, "unauthorized_project", null, 0, [], status));
        }

        public Task RevokeNodeAsync(string node)
        {
            Assert.Equal("node-a", node);
            _revoked = true;
            return Task.CompletedTask;
        }

        public Task<EnrollmentResponse> PublishAsync(Guid project, string branch, string expectedHead, string candidate)
        {
            Assert.True(_revoked);
            Assert.Equal((Atlas, "main", "C0", "A1"), (project, branch, expectedHead, candidate));
            _attempted = true;
            return fault == "accepted-revoked" ? ReplyAsync(200, null) : ReplyAsync(401, "invalid_token");
        }

        public Task<EnrollmentState> ReadAsync()
        {
            string[] target = scenario == EnrollmentScenario.NonemptyClone ? ["Todo:X", "file:hold-note"] : [];
            if (!_attempted)
                return Task.FromResult(new EnrollmentState(target, "C0", [], [], 0));

            EnrollmentRequest[] enrollments = scenario == EnrollmentScenario.AuthorizedEnrollment ? [_known] : [];
            if (fault is "duplicate-enrollment" or "created-enrollment")
                enrollments = [..enrollments, _known];

            string[] subscriptions = scenario == EnrollmentScenario.AuthorizedEnrollment && fault != "missing-subscription"
                ? ["node-a/feature/search"] : [];
            return Task.FromResult(new EnrollmentState(fault == "overwritten-target" ? ["file:hold-note"] : target,
                fault == "advanced-public-head" ? "A1" : "C0", enrollments, subscriptions, fault == "transferred-object" ? 1 : 0));
        }

        private static Task<EnrollmentResponse> ReplyAsync(int status, string? code, bool projectDetails = false, int objects = 0) =>
            Task.FromResult(new EnrollmentResponse(status, code, null, objects, projectDetails ? ["exists:SecretProject"] : []));
    }
}