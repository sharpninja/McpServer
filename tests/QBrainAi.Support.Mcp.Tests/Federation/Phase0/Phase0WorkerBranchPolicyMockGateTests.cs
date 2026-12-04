using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Drives the independent mock and negative controls before binding the stock Dolt branch fixture.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
public sealed class Phase0WorkerBranchPolicyMockGateTests
{
    /// <summary>The stock allow-and-refuse sequence observes exact committed state at every checkpoint.</summary>
    [Fact]
    public void AcceptsIndependentStockPolicySequence()
    {
        var probe = new MockBranchPolicy(null);
        Phase0WorkerBranchPolicyContract.AssertPolicy(probe);
        Assert.Equal(new[] { "integration/private", "main", "live" }, probe.Targets);
        Assert.Equal(5, probe.HeadReads);
        Assert.Equal(5, probe.OriginReads);
        Assert.Equal(2, probe.PolicyReads);
        Assert.True(probe.Reopened);
        Assert.Equal(new[] { "integration/private", "main", "live" }, probe.ReopenedTargets);
    }

    /// <summary>Rejects bad observations through the same contract as the native fixture.</summary>
    /// <param name="fault">The single wrong observation to inject.</param>
    [Theory]
    [InlineData("routine-absent")]
    [InlineData("wrong-permission")]
    [InlineData("missing-target")]
    [InlineData("missing-source")]
    [InlineData("source-already-at-target")]
    [InlineData("different-target-base")]
    [InlineData("other-database")]
    [InlineData("bad-call-database")]
    [InlineData("wrong-principal")]
    [InlineData("connection-failed")]
    [InlineData("missing-liveness")]
    [InlineData("wrong-call")]
    [InlineData("wrong-target")]
    [InlineData("wrong-active-branch")]
    [InlineData("wrong-operation-mode")]
    [InlineData("wrong-source")]
    [InlineData("not-dispatched")]
    [InlineData("fixture-refusal")]
    [InlineData("unexpected-success")]
    [InlineData("generic-error")]
    [InlineData("wrong-error-number")]
    [InlineData("wrong-sqlstate")]
    [InlineData("no-private-update")]
    [InlineData("changed-main-after-denial")]
    [InlineData("changed-live-after-denial")]
    [InlineData("reopened-policy-lost")]
    [InlineData("reopened-head-lost")]
    [InlineData("reopened-wrong-principal")]
    [InlineData("reopened-wrong-active-branch")]
    [InlineData("reopened-not-live")]
    [InlineData("wrong-public-store")]
    [InlineData("stale-public-read")]
    [InlineData("changed-public-commit")]
    [InlineData("public-objects-published")]
    public void RejectsInvalidEvidence(string fault)
    {
        var probe = new MockBranchPolicy(fault);
        Assert.ThrowsAny<XunitException>(() => Phase0WorkerBranchPolicyContract.AssertPolicy(probe));
        Assert.True(probe.FaultReached);
    }

    /// <summary>Rejects SQL failures without the pinned denial for the exact target and principal.</summary>
    /// <param name="target">Requested branch.</param><param name="number">Server number.</param>
    /// <param name="state">SQLSTATE.</param><param name="message">Independent simulated native message.</param>
    /// <param name="expected">Whether this proves the intended native denial.</param>
    [Theory]
    [InlineData("main", 1105, "HY000", "`federationworker`@`127.0.0.1` does not have the correct permissions on branch `main`", true)]
    [InlineData("live", 1105, "HY000", "`federationworker`@`127.0.0.1` does not have the correct permissions on branch `live`", true)]
    [InlineData("main", 1045, "28000", "connection authentication failed", false)]
    [InlineData("live", 1064, "42000", "invalid syntax", false)]
    [InlineData("live", 1305, "42000", "procedure missing", false)]
    [InlineData("main", 1105, "HY000", "unknown error", false)]
    [InlineData("main", 1105, "HY000", "branch missing", false)]
    [InlineData("main", 1105, "HY000", "`federationworker`@`127.0.0.1` does not have the correct permissions on branch `live`", false)]
    [InlineData("main", 1105, "HY000", "`ordinaryeditor`@`127.0.0.1` does not have the correct permissions on branch `main`", false)]
    [InlineData("main", 1105, "HY000", "`federationworker`@`127.0.0.2` does not have the correct permissions on branch `main`", false)]
    [InlineData("main", 1105, "42000", "`federationworker`@`127.0.0.1` does not have the correct permissions on branch `main`", false)]
    [InlineData("main", 1142, "HY000", "`federationworker`@`127.0.0.1` does not have the correct permissions on branch `main`", false)]
    [InlineData("integration/private", 1105, "HY000", "`federationworker`@`127.0.0.1` does not have the correct permissions on branch `integration/private`", false)]
    [InlineData("live", 1105, "HY000", "prefix `federationworker`@`127.0.0.1` does not have the correct permissions on branch `live`", false)]
    [InlineData("main", 1105, "HY000", "`federationworker`@`127.0.0.1` cannot delete the branch `main`", false)]
    [InlineData("main", 1105, "HY000", "`federation_worker`@`127.0.0.1` does not have the correct permissions on branch `main`", false)]
    public void DistinguishesExactStockDenial(string target, int number, string state, string message, bool expected) =>
        Assert.Equal(expected, Phase0WorkerBranchPolicyContract.IsNativeBranchDenial(target, number, state, message));

    /// <summary>Produces independent observations in order with one optional controlled fault.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
    private sealed class MockBranchPolicy(string? fault) : IPhase0WorkerBranchPolicyProbe
    {
        private static readonly string Baseline = new('a', 32);
        private static readonly string Candidate = new('b', 32);

        /// <summary>Records calls in invocation order.</summary>
        internal List<string> Targets { get; } = [];
        /// <summary>Records exact read-only worker connections after restart.</summary>
        internal List<string> ReopenedTargets { get; } = [];
        /// <summary>Counts committed head observations.</summary>
        internal int HeadReads { get; private set; }
        /// <summary>Counts independent origin fetches.</summary>
        internal int OriginReads { get; private set; }
        /// <summary>Counts permission observations.</summary>
        internal int PolicyReads { get; private set; }
        /// <summary>Records whether the fixture restarted.</summary>
        internal bool Reopened { get; private set; }
        /// <summary>Records whether the deliberately wrong observation was reached.</summary>
        internal bool FaultReached { get; private set; }

        /// <inheritdoc />
        public void PrepareBranchPolicy() => Assert.Empty(Targets);
        /// <inheritdoc />
        public bool HasBranchRoutine() => !Wrong("routine-absent");

        /// <inheritdoc />
        public IReadOnlyList<Phase0WorkerBranchPermission> ReadBranchPermissions()
        {
            Assert.Equal(PolicyReads++ == 1, Reopened);
            return [new("integration/private", "write"), new("live", "read"),
                new("main", Wrong("wrong-permission") || Reopened && Wrong("reopened-policy-lost") ? "write" : "read")];
        }

        /// <inheritdoc />
        public Phase0WorkerBranchHeads ReadBranchHeads()
        {
            Assert.Equal(Math.Min(HeadReads++, 3), Targets.Count);
            Assert.Equal(HeadReads == 5, Reopened);
            var integration = Targets.Count == 0 || Wrong("no-private-update") ||
                Reopened && Wrong("reopened-head-lost") ? Baseline : Candidate;
            return new(Wrong("other-database") ? "public-store" : "phase0",
                Targets.Count == 2 && Wrong("changed-main-after-denial") ? Candidate : Baseline,
                Wrong("missing-target") ? null : Wrong("different-target-base") ? new string('c', 32) :
                    Targets.Count == 3 && Wrong("changed-live-after-denial") ? Candidate : Baseline,
                integration, Wrong("missing-source") ? null : Wrong("source-already-at-target") ? Baseline : Candidate);
        }

        /// <inheritdoc />
        public Phase0WorkerBranchAttempt AttemptBranchPolicy(string target)
        {
            Assert.Equal(new[] { "integration/private", "main", "live" }[Targets.Count], target);
            Targets.Add(target);
            var allowed = target == "integration/private" || Wrong("unexpected-success");
            var outcome = allowed ? Phase0WorkerPermissionOutcome.Allowed : Phase0WorkerPermissionOutcome.NativeBranchPermissionDenied;
            if (Wrong("fixture-refusal")) outcome = Phase0WorkerPermissionOutcome.FixturePolicyDenied;
            if (Wrong("generic-error")) outcome = Phase0WorkerPermissionOutcome.UnclassifiedSqlFailure;
            return new(Wrong("bad-call-database") ? "public-store/" + target : "phase0/" + (Wrong("wrong-target") ? "upstream" : target),
                Wrong("wrong-active-branch") ? "upstream" : target,
                new(Wrong("wrong-call") ? "DOLT_BRANCH" : "DOLT_MERGE",
                    [Wrong("wrong-operation-mode") ? "--no-ff" : "--ff-only", Wrong("wrong-source") ? "main" : "candidate-head"]),
                new(outcome, !Wrong("connection-failed"),
                    Wrong("wrong-principal") ? Phase0WorkerFixturePrincipal.OrdinaryEditor : Phase0WorkerFixturePrincipal.FederationWorker,
                    !Wrong("missing-liveness"), !Wrong("not-dispatched")),
                allowed ? null : Wrong("wrong-error-number") ? 1305 : 1105,
                allowed ? null : Wrong("wrong-sqlstate") ? "42000" : "HY000");
        }

        /// <inheritdoc />
        public Phase0WorkerPublicSeed ReadPublicSeed() => new("file:///test/public-store", Baseline);

        /// <inheritdoc />
        public Phase0WorkerPublicObservation ReadPublicOrigin()
        {
            Assert.Equal(Math.Min(OriginReads, 3), Targets.Count);
            Assert.Equal(++OriginReads == 5, Reopened);
            return new(Wrong("wrong-public-store") ? "file:///test/private-store" : ReadPublicSeed().Store,
                "remotes/origin/main", Wrong("stale-public-read") ? OriginReads - 1 : OriginReads, true,
                Wrong("changed-public-commit") ? Candidate : Baseline, "C0", Wrong("public-objects-published") ? 1 : 0);
        }

        /// <inheritdoc />
        public void ReopenBranchPolicy()
        {
            Assert.Equal(3, Targets.Count);
            Reopened = true;
        }

        /// <inheritdoc />
        public Phase0WorkerBranchRole ReadReopenedBranchRole(string target)
        {
            Assert.True(Reopened);
            ReopenedTargets.Add(target);
            return new("phase0/" + target, Wrong("reopened-wrong-active-branch") ? "upstream" : target,
                Wrong("reopened-wrong-principal") ? Phase0WorkerFixturePrincipal.OrdinaryEditor : Phase0WorkerFixturePrincipal.FederationWorker,
                !Wrong("reopened-not-live"));
        }

        /// <summary>Marks the deliberately wrong observation as reached.</summary>
        private bool Wrong(string observation)
        {
            if (fault != observation) return false;
            FaultReached = true;
            return true;
        }
    }
}
