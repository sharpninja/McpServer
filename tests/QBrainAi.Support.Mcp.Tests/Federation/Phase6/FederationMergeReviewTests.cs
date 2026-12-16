using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Validates the incoming integration assertions with independent observations before production binding.</summary>
/// <remarks>2026-12-10, TASK-FEDPH6-001. TEST-MCP-226, TEST-MCP-228, TEST-MCP-237 and the
/// ThreeWriterCleanConvergence, CleanMergeCanFailDomainValidation and IncomingMergeCannotRaceAdmittedEdit criteria.</remarks>
public sealed partial class FederationMergeReviewTests
{
    /// <summary>Asserts exact parent sets, accepted head, ancestry and rows on each peer.</summary>
    [Fact]
    public Task ThreeWriterCleanConvergence() => VerifyThreeWriterConvergenceAsync(new ScriptedIntegration());

    /// <summary>Rejects discarded writes, reduced ancestry and partial convergence.</summary>
    [Theory]
    [InlineData("first-parent-lost")]
    [InlineData("second-parent-lost")]
    [InlineData("peer-missing")]
    [InlineData("head-diverged")]
    [InlineData("ancestry-shortened")]
    [InlineData("title-lost")]
    [InlineData("description-lost")]
    [InlineData("priority-lost")]
    public Task IncorrectConvergenceIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyThreeWriterConvergenceAsync(new ScriptedIntegration(fault)));

    /// <summary>Asserts a relationally clean candidate is blocked by domain validation with no live head move.</summary>
    [Fact]
    public Task CleanMergeCanFailDomainValidation() => VerifyDependencyCycleAsync(new ScriptedIntegration());

    /// <summary>Rejects the wrong reason, a missing dependency and any live or public head change.</summary>
    [Theory]
    [InlineData("unexpected-cell-conflict")]
    [InlineData("missing-dependency")]
    [InlineData("wrong-diagnostic")]
    [InlineData("live-head-moved")]
    [InlineData("public-head-moved")]
    [InlineData("head-write-hidden")]
    public Task IncorrectDependencyDecisionIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyDependencyCycleAsync(new ScriptedIntegration(fault)));

    /// <summary>Asserts a waiting merge revalidates the fingerprint after the admitted edit releases its gate.</summary>
    [Fact]
    public Task IncomingMergeCannotRaceAdmittedEdit() => VerifyAdmittedEditAsync(new ScriptedIntegration());

    /// <summary>Rejects missing or misordered gate checks, early updates and lost draft values.</summary>
    [Theory]
    [InlineData("no-gate-wait")]
    [InlineData("fingerprint-too-early")]
    [InlineData("head-moved-during-edit")]
    [InlineData("fingerprint-reused")]
    [InlineData("wrong-diagnostic")]
    [InlineData("live-head-moved")]
    [InlineData("draft-overwritten")]
    [InlineData("draft-title-lost")]
    [InlineData("head-write-hidden")]
    public Task IncorrectAdmittedEditOutcomeIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyAdmittedEditAsync(new ScriptedIntegration(fault)));

    /// <summary>Checks request inputs and supplies separate scripted history, rows and gate observations.</summary>
    private sealed class ScriptedIntegration(string? fault = null) : IMergeReviewProbe
    {
        public Task<ThreeWriterObservation> MergeThreeWritersAsync(ThreeWriterInput input)
        {
            Assert.Equal(new BranchKey("Atlas", "main"), input.Target);
            Assert.Equal("C0", input.Baseline);
            Assert.Equal(new TodoValues("old", "old", "low"), input.BaselineValues);
            Assert.Equal(new WriterChange("A1", "T1.title", "A"), input.First);
            Assert.Equal(new WriterChange("B1", "T1.description", "B"), input.Second);
            Assert.Equal(new WriterChange("H1", "T2.priority", "high"), input.Hub);

            var first = new MergeCommit("M1", fault == "first-parent-lost" ? ["B1"] : ["A1", "B1"]);
            var second = new MergeCommit("M2", fault == "second-parent-lost" ? ["M1"] : ["M1", "H1"]);
            var values = new TodoValues("A", "B", "high");
            IReadOnlyList<string> ancestry = ["C0", "A1", "B1", "H1", "M1"];
            var retainedValues = fault switch
            {
                "title-lost" => values with { Title = "old" },
                "description-lost" => values with { Description = "old" },
                "priority-lost" => values with { Priority = "low" },
                _ => values,
            };
            List<PeerHead> peers =
            [
                new("A", "M2", values, ancestry),
                new("B", fault == "head-diverged" ? "B1" : "M2", retainedValues,
                    fault == "ancestry-shortened" ? ["C0", "A1", "B1", "M1"] : ancestry),
            ];
            if (fault != "peer-missing")
            {
                peers.Add(new PeerHead("H", "M2", values, ancestry));
            }

            return Task.FromResult(new ThreeWriterObservation(first, second, peers));
        }

        public Task<DependencyObservation> MergeDependenciesAsync(DependencyInput input)
        {
            Assert.Equal(new DependencyInput(new BranchKey("Atlas", "main"), "C0", "B1", "A1",
                new DependencyEdge("T1", "T2"), new DependencyEdge("T2", "T1")), input);
            var first = new DependencyEdge("T1", "T2");
            var second = new DependencyEdge("T2", "T1");
            return Task.FromResult(new DependencyObservation(
                fault == "unexpected-cell-conflict" ? ["T1.dependsOn"] : [],
                fault == "missing-dependency" ? [first] : [first, second],
                fault == "wrong-diagnostic" ? "needs_review" : "dependency_cycle",
                "B1", fault == "live-head-moved" ? "M1" : "B1",
                fault == "public-head-moved" ? "M1" : "B1",
                fault == "head-write-hidden" ? 1 : 0));
        }

        public Task<AdmittedEditObservation> IntegrateDuringEditAsync(AdmittedEditInput input)
        {
            Assert.Equal(new AdmittedEditInput(new BranchKey("Atlas", "main"), "B1", "A1",
                "clean-root", "draft-root", "changed"), input);
            IReadOnlyList<string> events = fault switch
            {
                "no-gate-wait" => ["edit-admitted", "edit-released", "fingerprint-reread"],
                "fingerprint-too-early" => ["edit-admitted", "integration-waiting", "fingerprint-reread", "edit-released"],
                _ => ["edit-admitted", "integration-waiting", "edit-released", "fingerprint-reread"],
            };
            return Task.FromResult(new AdmittedEditObservation(events,
                fault == "head-moved-during-edit" ? "M1" : "B1",
                "clean-root", fault == "fingerprint-reused" ? "clean-root" : "draft-root",
                fault == "wrong-diagnostic" ? "applied" : "waiting_local_work",
                fault == "live-head-moved" ? "M1" : "B1",
                fault == "draft-overwritten" ? "clean-root" : "draft-root",
                fault == "draft-title-lost" ? "old" : "changed",
                fault == "head-write-hidden" ? 1 : 0));
        }
    }
}
