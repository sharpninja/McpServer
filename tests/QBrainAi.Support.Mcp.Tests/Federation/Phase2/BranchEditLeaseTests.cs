using Xunit;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Validates single-owner admission and monotonic fencing across an in-flight write.</summary>
/// <remarks>
/// 2026-12-06: TASK-FEDPH2-004; FR-MCP-189 ac-CommitCannotCaptureOtherAgentDraft,
/// ac-ExpiredLeaseFenced, ac-LeaseLostDuringWriteRejected; TR-MCP-FEDERATION-016; TEST-MCP-237.
/// </remarks>
public sealed class BranchEditLeaseTests
{
    /// <summary>Runs the original Scenario observations and scope checks against the test-owned coordinator.</summary>
    [Theory]
    [InlineData("other-owner-commit")]
    [InlineData("stale-fence")]
    [InlineData("admitted-before-expiry")]
    public Task LeaseContractAcceptsExpectedBehavior(string scenario) =>
        BranchEditLeaseContract.AssertScenarioAsync(scenario, new ScriptedBranchLease());

    /// <summary>Each wrong receipt or retained state is rejected by the same assertions.</summary>
    [Theory]
    [InlineData("other-owner-commit", "wrong refusal")]
    [InlineData("other-owner-commit", "commit other draft")]
    [InlineData("other-owner-commit", "discard other draft")]
    [InlineData("stale-fence", "reused fence")]
    [InlineData("stale-fence", "stale admitted")]
    [InlineData("stale-fence", "stale mutation")]
    [InlineData("admitted-before-expiry", "takeover outruns admission")]
    [InlineData("admitted-before-expiry", "admitted commit lost")]
    [InlineData("admitted-before-expiry", "old owner wins")]
    [InlineData("admitted-before-expiry", "stale mutation")]
    public Task LeaseContractRejectsCorruptedBehavior(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() =>
            BranchEditLeaseContract.AssertScenarioAsync(scenario, new ScriptedBranchLease(fault)));

    /// <summary>Scripted state and steps for an isolated branch and separately observed draft.</summary>
    private sealed class ScriptedBranchLease(string fault = "") : IBranchEditLeaseProbe
    {
        private BranchReadback state = new("agent1", 4, "C0", "agent1 draft", 0);
        private bool expired;
        private bool holding;

        /// <inheritdoc />
        public Task<BranchReadback> ReadAsync() => Task.FromResult(state);

        /// <inheritdoc />
        public Task<LeaseReply> CommitAsync(string actor, long fence, string expectedHead)
        {
            Assert.Equal("agent2", actor);
            Assert.Equal(4L, fence);
            Assert.Equal("C0", expectedHead);
            if (fault == "commit other draft")
                state = state with { Head = "C1" };
            if (fault == "discard other draft")
                state = state with { Draft = "" };
            return Task.FromResult(new LeaseReply(409, fault == "wrong refusal" ? "lease_lost" : "branch_busy"));
        }

        /// <inheritdoc />
        public Task AdmitHeldWriteAsync(string actor, long fence, string value)
        {
            Assert.Equal("agent1", actor);
            Assert.Equal(state.Fence, fence);
            Assert.Equal("admitted edit", value);
            Assert.False(expired);
            holding = true;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public void AdvancePastExpiry() => expired = true;

        /// <inheritdoc />
        public Task<bool> RequestAuthorizedTakeoverAsync(string actor)
        {
            Assert.Equal("agent2", actor);
            Assert.True(expired);
            if (!holding || fault == "takeover outruns admission")
            {
                state = state with { Owner = actor, Fence = fault == "reused fence" ? 4 : 5 };
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }

        /// <inheritdoc />
        public Task ReleaseAndObserveTakeoverAsync()
        {
            Assert.True(holding);
            holding = false;
            if (fault != "admitted commit lost")
                state = state with { Draft = "admitted edit", Writes = 1 };
            state = state with { Owner = fault == "old owner wins" ? "agent1" : "agent2", Fence = 5 };
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<LeaseReply> EditAsync(string actor, long fence, string value)
        {
            Assert.Equal("agent1", actor);
            Assert.Equal(4L, fence);
            Assert.Equal("stale value", value);
            if (fault is "stale admitted" or "stale mutation")
                state = state with { Draft = value, Writes = state.Writes + 1 };
            return Task.FromResult(fault == "stale admitted" ? new LeaseReply(200, null) : new LeaseReply(409, "lease_lost"));
        }
    }
}
