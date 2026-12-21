using Xunit.Sdk;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase8.FederationThreePeerAcceptanceContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Proves the assertions that will validate native three-writer convergence.</summary>
/// <remarks>
/// 2026-12-10: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence, FR-MCP-186
/// ac-RealHostAcceptanceMatrix, TR-MCP-FEDERATION-005 and TR-MCP-FEDERATION-013,
/// TEST-MCP-226 and TEST-MCP-234. Exercise deterministic readbacks before binding the native peers.
/// 2026-12-11: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence, FR-MCP-186
/// ac-RealHostAcceptanceMatrix, TR-MCP-FEDERATION-005/013 and TEST-MCP-226/234.
/// Read the existing U01 through U15 workflow outcomes from one candidate and fixture run.
/// Apply the same convergence assertions and reject missing, duplicate, or incorrect readbacks.
/// 2026-12-20: Share the unchanged observable outcomes with the native fixture contract.
/// </remarks>
public sealed class FederationThreePeerAcceptanceTests
{
    private static readonly FixtureRun ExpectedRun = new("mock-integration-candidate", "fixture-three-peer-acceptance");

    /// <summary>Checks the exact merge parents, ancestry, public heads, and typed data at every peer.</summary>
    [Fact]
    public void ConvergedPeersPreserveAllThreeWriters()
    {
        AssertConvergence(ReadScriptedScenario());
    }

    /// <summary>Proves each invalid witness prevents the same convergence assertion from passing.</summary>
    /// <param name="fault">A single mutation of a valid readback.</param>
    [Theory]
    [InlineData("missing-peer")]
    [InlineData("duplicate-peer")]
    [InlineData("divergent-head")]
    [InlineData("first-writer-lost")]
    [InlineData("hub-parent-omitted")]
    [InlineData("ancestry-truncated")]
    [InlineData("title-reverted")]
    [InlineData("description-reverted")]
    [InlineData("priority-reverted")]
    public void ConvergenceAssertionsRejectIncorrectReadback(string fault)
    {
        var valid = ReadScriptedScenario();
        var first = valid.Peers[0];
        var invalid = fault switch
        {
            "missing-peer" => valid with { Peers = valid.Peers[..^1] },
            "duplicate-peer" => valid with { Peers = [first, first, valid.Peers[2]] },
            "divergent-head" => ReplaceFirst(valid, first with { Head = "M1" }),
            "first-writer-lost" => valid with { FirstMergeParents = ["B1", "C0"] },
            "hub-parent-omitted" => valid with { SecondMergeParents = ["M1", "C0"] },
            "ancestry-truncated" => ReplaceFirst(valid, first with { WriterAncestors = ["A1", "H1"] }),
            "title-reverted" => ReplaceFirst(valid, first with { TodoTitle = "old" }),
            "description-reverted" => ReplaceFirst(valid, first with { TodoDescription = "old" }),
            "priority-reverted" => ReplaceFirst(valid, first with { SecondTodoPriority = "low" }),
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown convergence fault."),
        };

        Assert.ThrowsAny<XunitException>(() => AssertConvergence(invalid));
        if (fault == "missing-peer")
        {
            Assert.ThrowsAny<XunitException>(() => AssertConvergence(valid with { Workflows = valid.Workflows[..^1] }));
        }
        else if (fault == "duplicate-peer")
        {
            Assert.ThrowsAny<XunitException>(() => AssertConvergence(ReplaceWorkflow(valid, 1, valid.Workflows[0])));
        }
        else if (fault == "divergent-head")
        {
            AssertWorkflowReadbackRejections(valid);
        }
    }

    /// <summary>Validates first-share refusal, interruption, successful retry and receipt reuse.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    [Theory]
    [InlineData("denied")]
    [InlineData("interrupted-before-acceptance")]
    [InlineData("interrupted-after-acceptance")]
    public void FirstFeatureShareIsAtomicAndRetryKeepsTheReceipt(string outcome)
    {
        var requestId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var receiptId = Guid.Parse("10000000-0000-0000-0000-000000000002");
        var before = new FirstFeatureShareReadback("F1", null, ["C0", "C0", "C0", "C0"], null, null, 0);
        var after = new FirstFeatureShareReadback("F1", "F1", ["C0", "C0", "C0", "C0"], requestId, receiptId, 1);
        var acceptedBeforeReply = outcome == "interrupted-after-acceptance";

        AssertFirstFeatureShare("C0", "F1", requestId, acceptedBeforeReply ? after : before, acceptedBeforeReply);
        if (outcome != "denied")
        {
            AssertFirstFeatureShare("C0", "F1", requestId, after, published: true);
            AssertFirstFeatureReplay("C0", "F1", requestId, after, after with { MainHeads = ["C0", "C0", "C0", "C0"] });
            Assert.ThrowsAny<XunitException>(() => AssertFirstFeatureReplay("C0", "F1", requestId, after,
                after with { ReceiptId = Guid.Parse("10000000-0000-0000-0000-000000000003") }));
        }
    }

    /// <summary>Proves the assertion accepts the two independent first-share interruption fixtures.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
    /// Models failure before native acceptance and loss of the first durable reply.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstFeatureShareRetainsItsSingleReceiptAcrossNativeInterruptions(bool acceptedBeforeInterruption)
    {
        var (request, observation) = ScriptFirstShareInterruption(acceptedBeforeInterruption);
        AssertFirstFeatureShareInterruption("C0", "F1", request, "private-fixture-slot", observation, acceptedBeforeInterruption);
    }

    /// <summary>Proves that missing or substituted observations fail the first-share acceptance assertion.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    [Theory]
    [InlineData("wrong-prepared-request", false)]
    [InlineData("wrong-candidate", false)]
    [InlineData("wrong-upload-slot", false)]
    [InlineData("wrong-uploaded-head", true)]
    [InlineData("missing-fault", false)]
    [InlineData("missing-pending-reservation", false)]
    [InlineData("active-after-acceptance", true)]
    [InlineData("active-after-retry", false)]
    [InlineData("wrong-retry-request", true)]
    [InlineData("wrong-retry-receipt", true)]
    [InlineData("earlier-ref-move", false)]
    [InlineData("missing-durable-receipt", true)]
    [InlineData("different-durable-receipt", true)]
    [InlineData("duplicated-receipt", true)]
    [InlineData("main-moved", false)]
    [InlineData("local-feature-lost", true)]
    public void FirstFeatureShareInterruptionRejectsIncorrectEvidence(string fault, bool acceptedBeforeInterruption)
    {
        var (request, valid) = ScriptFirstShareInterruption(acceptedBeforeInterruption);
        var invalid = fault switch
        {
            "wrong-prepared-request" => valid with { PreparedRequest = Guid.Empty },
            "wrong-candidate" => valid with { PreparedCandidate = "F2" },
            "wrong-upload-slot" => valid with { UploadedPrivateSlot = "unrelated-fixture-slot" },
            "wrong-uploaded-head" => valid with { UploadedPrivateHead = "F2" },
            "missing-fault" => valid with { FaultObserved = false },
            "missing-pending-reservation" => valid with { PendingAtInterruption = false },
            "active-after-acceptance" => valid with { PendingAtInterruption = true },
            "active-after-retry" => valid with { PendingAfterRetry = true },
            "wrong-retry-request" => valid with { RetryRequest = Guid.Empty },
            "wrong-retry-receipt" => valid with { RetryReceipt = Guid.Empty },
            "earlier-ref-move" => valid with { AtInterruption = valid.AtInterruption with { PublicFeature = "F1" } },
            "missing-durable-receipt" => valid with { AtInterruption = valid.AtInterruption with { ReceiptId = null } },
            "different-durable-receipt" => valid with
            {
                AtInterruption = valid.AtInterruption with
                {
                    ReceiptId = Guid.Parse("10000000-0000-0000-0000-000000000003"),
                },
            },
            "duplicated-receipt" => valid with { AfterRetry = valid.AfterRetry with { DurableReceiptCount = 2 } },
            "main-moved" => valid with { AtInterruption = valid.AtInterruption with { MainHeads = ["C0", "C0", "C0", "F1"] } },
            "local-feature-lost" => valid with { AtInterruption = valid.AtInterruption with { LocalFeature = "C0" } },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.ThrowsAny<XunitException>(() =>
            AssertFirstFeatureShareInterruption("C0", "F1", request, "private-fixture-slot", invalid, acceptedBeforeInterruption));
    }

    /// <summary>Supplies the first-share observation independently of the worker and native transport.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    private static (Guid Request, FirstFeatureShareInterruptionReadback Observation) ScriptFirstShareInterruption(
        bool acceptedBeforeInterruption)
    {
        var request = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var receipt = Guid.Parse("10000000-0000-0000-0000-000000000002");
        var accepted = new FirstFeatureShareReadback("F1", "F1", ["C0", "C0", "C0", "C0"], request, receipt, 1);
        var beforeAcceptance = new FirstFeatureShareReadback("F1", null, ["C0", "C0", "C0", "C0"], null, null, 0);
        return (request, new(request, "F1", "private-fixture-slot", "F1", true, request, receipt,
            acceptedBeforeInterruption ? accepted : beforeAcceptance, accepted,
             PendingAtInterruption: !acceptedBeforeInterruption, PendingAfterRetry: false));
    }

    /// <summary>Requires the first-share assertions to reject partial or incorrectly scoped outcomes.</summary>
    [Theory]
    [InlineData("published-on-denial")]
    [InlineData("receipt-without-ref")]
    [InlineData("ref-without-receipt")]
    [InlineData("duplicate-receipt")]
    [InlineData("changed-main")]
    [InlineData("wrong-feature")]
    [InlineData("wrong-request")]
    [InlineData("local-commit-lost")]
    public void FirstFeatureShareRejectsIncorrectOutcomes(string fault)
    {
        var requestId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var receiptId = Guid.Parse("10000000-0000-0000-0000-000000000002");
        var accepted = new FirstFeatureShareReadback("F1", "F1", ["C0", "C0", "C0", "C0"], requestId, receiptId, 1);
        var invalid = fault switch
        {
            "published-on-denial" => accepted,
            "receipt-without-ref" => accepted with { PublicFeature = null },
            "ref-without-receipt" => accepted with { RequestId = null, ReceiptId = null, DurableReceiptCount = 0 },
            "duplicate-receipt" => accepted with { DurableReceiptCount = 2 },
            "changed-main" => accepted with { MainHeads = ["C0", "C0", "F1", "C0"] },
            "wrong-feature" => accepted with { PublicFeature = "F2" },
            "wrong-request" => accepted with { RequestId = Guid.Empty },
            "local-commit-lost" => accepted with { LocalFeature = "C0" },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.ThrowsAny<XunitException>(() => AssertFirstFeatureShare(
            "C0", "F1", requestId, invalid, published: fault != "published-on-denial"));
    }

    /// <summary>Proves that the U08 assertion accepts the approved feature-to-main progression.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged
    /// and ac-BranchMergeRequiresExpectedHeads, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
    [Fact]
    public void FeaturePublicationAndDeliberateMergePreserveBranchIsolation() =>
        AssertFeatureWorkflow(ReadScriptedFeatureWorkflow());

    /// <summary>Checks that incorrect ref, ancestry, and session observations fail the U08 assertion.</summary>
    [Theory]
    [InlineData("feature-not-shared")]
    [InlineData("second-write-lost")]
    [InlineData("second-writer-started-from-main")]
    [InlineData("stale-merge-accepted")]
    [InlineData("public-main-changed-early")]
    [InlineData("peer-main-changed-early")]
    [InlineData("merge-parent-lost")]
    [InlineData("first-change-lost")]
    [InlineData("session-selection-leaked")]
    [InlineData("hub-read-stale")]
    [InlineData("peer-missing")]
    [InlineData("peer-not-converged")]
    public void FeatureWorkflowRejectsIncorrectReadbacks(string fault)
    {
        var valid = ReadScriptedFeatureWorkflow();
        var invalid = fault switch
        {
            "feature-not-shared" => valid with { PublicFeatureAfterFirst = "C0" },
            "second-write-lost" => valid with { PublicFeatureBeforeMerge = "F1" },
            "second-writer-started-from-main" => valid with { SecondWriterStartingHead = "C0" },
            "stale-merge-accepted" => valid with { StaleMergeStatus = 201, StaleMergeCode = "" },
            "public-main-changed-early" => valid with { PublicMainBeforeMerge = "F1" },
            "peer-main-changed-early" => valid with
            {
                Peers = [valid.Peers[0] with { MainAfterFeaturePublication = "F1" }, .. valid.Peers[1..]],
            },
            "merge-parent-lost" => valid with { MainMergeParents = ["C0", "F1"] },
            "first-change-lost" => valid with { MainMergeAncestors = ["C0", "F2"] },
            "session-selection-leaked" => valid with { OtherSessionBranch = "feature/search" },
            "hub-read-stale" => valid with { HubReviewedFeatureHead = "F1" },
            "peer-missing" => valid with { Peers = valid.Peers[..^1] },
            "peer-not-converged" => valid with
            {
                Peers = [valid.Peers[0] with { MainAfterExplicitMerge = "C0" }, .. valid.Peers[1..]],
            },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.ThrowsAny<XunitException>(() => AssertFeatureWorkflow(invalid));
    }

    /// <summary>Supplies the approved independent U08 mock readback.</summary>
    private static FeatureWorkflowReadback ReadScriptedFeatureWorkflow() =>
        new("C0", "F1", "F2", "M1", "F1", "F2", "C0", "M1", ["C0", "F2"], ["C0", "F1", "F2"],
            [new("FED-ATLAS-A", "C0", "M1"), new("FED-ATLAS-B", "C0", "M1"), new("FED-ATLAS-H", "C0", "M1")],
            "feature/search", "main", "F2", "F1", 409, "head_changed");

    /// <summary>Rejects incorrect outcomes and substituted evidence using the existing divergence scenario.</summary>
    private static void AssertWorkflowReadbackRejections(ConvergenceReadback valid)
    {
        for (var index = 0; index < valid.Workflows.Length; index++)
        {
            var readback = valid.Workflows[index];
            var incorrect = readback with { Observations = ["incorrect-outcome", .. readback.Observations[1..]] };
            Assert.ThrowsAny<XunitException>(() => AssertConvergence(ReplaceWorkflow(valid, index, incorrect)));
        }

        var first = valid.Workflows[0];
        WorkflowReadback[] invalidEvidence =
        [
            first with { Origin = ExpectedRun with { Candidate = "previous-candidate" } },
            first with { Origin = ExpectedRun with { RunId = "different-fixture" } },
            first with { Request = valid.Workflows[1].Request },
            first with { Receipt = "" },
            first with { Receipt = valid.Workflows[1].Receipt },
        ];
        foreach (var readback in invalidEvidence)
        {
            Assert.ThrowsAny<XunitException>(() => AssertConvergence(ReplaceWorkflow(valid, 0, readback)));
        }
    }

    private static ConvergenceReadback ReadScriptedScenario() =>
        new(["A1", "B1"], ["M1", "H1"],
        [
            new("FED-ATLAS-H", "M2", ["A1", "B1", "H1"], "A", "B", "high"),
            new("FED-ATLAS-A", "M2", ["B1", "A1", "H1"], "A", "B", "high"),
            new("FED-ATLAS-B", "M2", ["H1", "B1", "A1"], "A", "B", "high"),
        ], ReadScriptedWorkflows());

    private static ConvergenceReadback ReplaceFirst(ConvergenceReadback result, PeerReadback first) =>
        result with { Peers = [first, .. result.Peers[1..]] };

    /// <summary>Replaces one independent workflow record without changing the remaining evidence.</summary>
    private static ConvergenceReadback ReplaceWorkflow(ConvergenceReadback result, int index, WorkflowReadback replacement)
    {
        var workflows = result.Workflows.ToArray();
        workflows[index] = replacement;
        return result with { Workflows = workflows };
    }

    /// <summary>Reads the existing U01 through U15 fixture at each workflow's approved observation boundary.</summary>
    private static WorkflowReadback[] ReadScriptedWorkflows() =>
    [
        ScriptedWorkflow("U01", ["existing-source=retained", "subscriptions=A,B", "clone-heads=A:C0,B:C0", "peer-tags=H:LA,A:LG,B:PB", "project=Atlas"]),
        ScriptedWorkflow("U02", ["accepted-heads=H:A1,B:A1", "explicit-commit=A1", "sync-before-commit=false", "remote-before-commit=C0", "draft-after-restart=present"]),
        ScriptedWorkflow("U03", ["accepted-heads=A:H1,B:H1", "hub-commit=H1", "peer-publication-not-blocked=true", "hub-draft-during-peer-publication=retained"]),
        ScriptedWorkflow("U04", ["accepted-heads=H:M2,A:M2,B:M2", "force-push=false", "stale-expectation=head_changed", "published-heads=A1,M1,M2"]),
        ScriptedWorkflow("U05", ["reviewed-merge=M1:A1,B1", "stale-resolution-accepted=false", "review-input=base,local,incoming", "local-during-conflict=B1", "public-during-conflict=A1"]),
        ScriptedWorkflow("U06", ["accepted-heads=H:M2,A:M2,B:M2", "merge-parents=M1:H1,A1;M2:M1,B1", "node-publication-before-reconnect=pending", "local-offline-commits=H1,A1,B1"]),
        ScriptedWorkflow("U07", ["draft-commit=B1:explicit", "draft-during-fetch=retained", "reported-status=waiting_local_work", "fetched-head=A1"]),
        ScriptedWorkflow("U08", ["branch-selection=session", "main-after-explicit-merge=M1", "main-before-explicit-merge=C0", "shared-feature=feature/search:F1,F2"]),
        ScriptedWorkflow("U09", ["desired-after-earlier-report=g+1", "stale-report=stale_worker_epoch", "business-effect-repeated=false", "new-history-count=0", "retry-publication=A1:same-request,same-receipt"]),
        ScriptedWorkflow("U10", ["source-on-verify-failure=active", "audit-backfill=verified", "reviewed-join=M1:J1,C0", "seed=C0:single-root", "sources=sqlite,postgresql,sqlserver"]),
        ScriptedWorkflow("U11", ["startup-ef-migration=false", "feature-reopen=after-validation", "upgrade-merge=M1:B1,S1", "preflight-unattested=maintenance_not_ready", "older-worker=incompatible_schema"]),
        ScriptedWorkflow("U12", ["reconnect=lease-revalidated", "takeover-draft=preserved", "preview=expected-working-set", "write-boundary=editing-lease-owner"]),
        ScriptedWorkflow("U13", ["draft=preserved", "head-and-remote=C0", "retry=hash-bound-receipt", "hub-audit=E1:one", "origin-audit=E1:one"]),
        ScriptedWorkflow("U14", ["unqualified-ambiguous-id=ambiguous_legacy_id", "reservation=one-owner,human_id_reserved", "historical-references=unchanged", "aliases=LAB:TODO-7,LEGION:TODO-91"]),
        ScriptedWorkflow("U15", ["audit=independent-reconciliation", "corrected-public-head=A1:E2", "stale-epoch-report=hub_epoch_changed", "retained-node-head=A1", "restored-head=C0"]),
    ];

    /// <summary>Supplies a workflow's independent fixture observations and its attributable request and receipt.</summary>
    private static WorkflowReadback ScriptedWorkflow(string workflow, string[] observations) =>
        new(workflow, ExpectedRun, "request-" + workflow, "fixture/receipt-" + workflow, observations);

    /// <summary>Runs the shared assertions with identities pinned before mock readback.</summary>
    private static void AssertConvergence(ConvergenceReadback observed)
    {
        var expectedWitnesses = Enumerable.Range(1, 15)
            .Select(index => FormattableString.Invariant($"U{index:00}"))
            .ToDictionary(workflow => workflow,
                workflow => new WorkflowWitness("request-" + workflow, "fixture/receipt-" + workflow),
                StringComparer.Ordinal);
        FederationThreePeerAcceptanceContract.AssertConvergence(observed, ExpectedRun, expectedWitnesses);
    }
}
