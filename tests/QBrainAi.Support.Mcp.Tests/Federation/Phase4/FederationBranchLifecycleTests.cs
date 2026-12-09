using static QBrainAi.Support.Mcp.Tests.Federation.Phase4.FederationBranchContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase4;

/// <summary>Proves branch lifecycle assertions against a test-owned branch and publication adapter.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged and
/// ac-BranchMergeRequiresExpectedHeads, FR-MCP-183 ac-StaleBranchReportedNotDeleted.
/// TR-MCP-FEDERATION-004/010 and TEST-MCP-225/231.</remarks>
public sealed class FederationBranchLifecycleTests
{
    /// <summary>Checks feature publication, stale merge refusal and nondestructive staleness reporting.</summary>
    /// <param name="scenario">The shared walkthrough exercised by the adapter.</param>
    [Theory]
    [InlineData("publish")]
    [InlineData("merge")]
    [InlineData("stale")]
    public Task CorrectBranchBehavior(string scenario) => AssertScenarioAsync(scenario, new ScriptedBranchProbe());

    /// <summary>Verifies the shared checks reject the wrong ref, a stale merge and destructive stale cleanup.</summary>
    /// <param name="scenario">The shared walkthrough consuming the wrong observation.</param>
    /// <param name="fault">The bad response or branch readback.</param>
    [Theory]
    [InlineData("publish", "local-main-moved")]
    [InlineData("publish", "published-main-moved")]
    [InlineData("publish", "feature-not-published")]
    [InlineData("publish", "other-session-changed")]
    [InlineData("merge", "stale-head-accepted")]
    [InlineData("merge", "rejected-but-committed")]
    [InlineData("merge", "feature-reset")]
    [InlineData("stale", "stale-unreported")]
    [InlineData("stale", "observation-refreshed")]
    [InlineData("stale", "branch-deleted")]
    [InlineData("stale", "draft-lost")]
    public Task IncorrectBranchBehaviorIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => AssertScenarioAsync(scenario, new ScriptedBranchProbe(fault)));

    private sealed class ScriptedBranchProbe(string fault = "") : IFederationBranchProbe
    {
        private string? _feature;
        private string? _published;
        private string? _selectedSession;
        private DateTimeOffset? _observedAt;

        public Task CreateFeatureAsync()
        {
            _feature = "F1";
            return Task.CompletedTask;
        }

        public Task SelectFeatureAsync(string sessionId)
        {
            Assert.NotNull(_feature);
            _selectedSession = sessionId;
            return Task.CompletedTask;
        }

        public Task<string> ReadSelectionAsync(string sessionId) =>
            Task.FromResult(sessionId == _selectedSession || fault == "other-session-changed" ? "feature/search" : "main");

        public Task PublishFeatureAsync(string expectedHead)
        {
            Assert.Equal(_feature, expectedHead);
            _published = fault == "feature-not-published" ? null : expectedHead;
            return Task.CompletedTask;
        }

        public Task<BranchMergeHeads> PreviewMergeAsync() => Task.FromResult(new BranchMergeHeads("C0", "F1"));

        public Task AdvanceFeatureAsync()
        {
            _feature = "F2";
            return Task.CompletedTask;
        }

        public Task<BranchMergeReply> MergeAsync(BranchMergeHeads heads)
        {
            Assert.Equal("C0", heads.Main);
            Assert.Equal("F1", heads.Feature);
            Assert.Equal("F2", _feature);
            return Task.FromResult(fault == "stale-head-accepted"
                ? new BranchMergeReply(201, "committed_locally") : new BranchMergeReply(409, "head_changed"));
        }

        public Task ExpireObservationAsync(DateTimeOffset observedAt)
        {
            _observedAt = observedAt;
            return Task.CompletedTask;
        }

        public Task<BranchObservation> GetFeatureStatusAsync(DateTimeOffset now)
        {
            var observedAt = _observedAt ?? throw new InvalidOperationException("Observation was not initialized.");
            Assert.True(now - observedAt > TimeSpan.FromHours(24));
            return Task.FromResult(new BranchObservation(
                fault != "stale-unreported", fault == "observation-refreshed" ? now : observedAt));
        }

        public Task<BranchContractState> ReadAsync()
        {
            var feature = fault switch
            {
                "branch-deleted" => null,
                "feature-reset" => "F1",
                _ => _feature
            };
            return Task.FromResult(new BranchContractState(
                fault == "local-main-moved" ? "F1" : "C0", fault == "published-main-moved" ? "F1" : "C0",
                feature, _published, _observedAt.HasValue && fault != "draft-lost" ? "offline feature draft" : null,
                fault == "rejected-but-committed" ? 1 : 0));
        }
    }
}
