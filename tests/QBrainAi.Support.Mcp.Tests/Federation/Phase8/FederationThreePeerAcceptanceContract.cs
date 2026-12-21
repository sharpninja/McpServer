using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Shared mock and native assertions for isolated three-peer acceptance.</summary>
/// <remarks>
/// 2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence, FR-MCP-186
/// ac-RealHostAcceptanceMatrix, TR-MCP-FEDERATION-005/013 and TEST-MCP-226/234.
/// Share the mock-validated assertions with the native harness, which supplies its own dispatch identities.
/// </remarks>
internal static class FederationThreePeerAcceptanceContract
{
    /// <summary>Checks workflow evidence, merge parents, and converged peer state.</summary>
    internal static void AssertConvergence(ConvergenceReadback result, FixtureRun expectedRun, IReadOnlyDictionary<string, WorkflowWitness> expectedWitnesses)
    {
        AssertWorkflowEvidence(result.Workflows, expectedRun, expectedWitnesses);
        AssertConvergedPeers(result.FirstMergeParents, result.SecondMergeParents, result.Peers);
    }

    /// <summary>Checks the exact parents, ancestry, heads, and typed values from all three peers.</summary>
    internal static void AssertConvergedPeers(string[] firstParents, string[] secondParents, PeerReadback[] peers)
    {
        Assert.Equal(new[] { "A1", "B1" }, firstParents.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "H1", "M1" }, secondParents.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "FED-ATLAS-A", "FED-ATLAS-B", "FED-ATLAS-H" },
            peers.Select(peer => peer.Name).Order(StringComparer.Ordinal));

        foreach (var peer in peers)
        {
            Assert.Equal("M2", peer.Head);
            Assert.Equal(new[] { "A1", "B1", "H1" }, peer.WriterAncestors.Order(StringComparer.Ordinal));
            Assert.Equal("A", peer.TodoTitle);
            Assert.Equal("B", peer.TodoDescription);
            Assert.Equal("high", peer.SecondTodoPriority);
        }
    }

    /// <summary>Checks that an explicit first feature share is either fully accepted or ready to retry.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177, TR-MCP-FEDERATION-004 and TEST-MCP-225
    /// ac-Phase8FirstFeatureShareThroughWorker. A receipt is read from the durable hub store.</remarks>
    internal static void AssertFirstFeatureShare(string baseline, string firstFeature, Guid requestId,
        FirstFeatureShareReadback observation, bool published)
    {
        Assert.Equal(firstFeature, observation.LocalFeature);
        Assert.Equal(new[] { baseline, baseline, baseline, baseline }, observation.MainHeads);
        if (published)
        {
            Assert.Equal(firstFeature, observation.PublicFeature);
            Assert.Equal(requestId, observation.RequestId);
            Assert.NotNull(observation.ReceiptId);
            Assert.NotEqual(Guid.Empty, observation.ReceiptId);
            Assert.Equal(1, observation.DurableReceiptCount);
        }
        else
        {
            Assert.Null(observation.PublicFeature);
            Assert.Null(observation.RequestId);
            Assert.Null(observation.ReceiptId);
            Assert.Equal(0, observation.DurableReceiptCount);
        }
    }

    /// <summary>Requires an acknowledged first share to return the same durable receipt on replay.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal static void AssertFirstFeatureReplay(string baseline, string firstFeature, Guid requestId,
        FirstFeatureShareReadback accepted, FirstFeatureShareReadback replay)
    {
        AssertFirstFeatureShare(baseline, firstFeature, requestId, accepted, published: true);
        AssertFirstFeatureShare(baseline, firstFeature, requestId, replay, published: true);
        Assert.Equal(accepted.ReceiptId, replay.ReceiptId);
    }

    /// <summary>Observes local and public refs, all four main heads, and the durable first-share receipt.</summary>
    internal sealed record FirstFeatureShareReadback(string LocalFeature, string? PublicFeature, string[] MainHeads,
        Guid? RequestId, Guid? ReceiptId, int DurableReceiptCount);

    /// <summary>Checks the observed first native share at the injected failure and after the worker retries.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
    /// Independently pin the first-share request, upload slot, refs and receipt across both interruptions.</remarks>
    internal static void AssertFirstFeatureShareInterruption(string baseline, string firstFeature, Guid requestId,
        string expectedPrivateSlot, FirstFeatureShareInterruptionReadback observation, bool acceptedBeforeInterruption)
    {
        Assert.False(string.IsNullOrWhiteSpace(expectedPrivateSlot));
        Assert.Equal(requestId, observation.PreparedRequest);
        Assert.Equal(firstFeature, observation.PreparedCandidate);
        Assert.Equal(expectedPrivateSlot, observation.UploadedPrivateSlot);
        Assert.Equal(firstFeature, observation.UploadedPrivateHead);
        Assert.True(observation.FaultObserved);
        Assert.Equal(!acceptedBeforeInterruption, observation.PendingAtInterruption);
        Assert.False(observation.PendingAfterRetry);
        Assert.Equal(requestId, observation.RetryRequest);
        AssertFirstFeatureShare(baseline, firstFeature, requestId, observation.AtInterruption, acceptedBeforeInterruption);
        AssertFirstFeatureShare(baseline, firstFeature, requestId, observation.AfterRetry, published: true);
        Assert.Equal(observation.AfterRetry.ReceiptId, observation.RetryReceipt);
        if (acceptedBeforeInterruption)
            AssertFirstFeatureReplay(baseline, firstFeature, requestId, observation.AtInterruption, observation.AfterRetry);
    }

    /// <summary>Captures the observed native upload, first-share fault boundary and ordinary retry result.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal sealed record FirstFeatureShareInterruptionReadback(
        Guid PreparedRequest, string PreparedCandidate, string UploadedPrivateSlot, string UploadedPrivateHead,
        bool FaultObserved, Guid RetryRequest,
        Guid? RetryReceipt, FirstFeatureShareReadback AtInterruption, FirstFeatureShareReadback AfterRetry,
        bool PendingAtInterruption, bool PendingAfterRetry);

    /// <summary>Checks U08 branch isolation, deliberate merge ancestry, and all peer readbacks.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged
    /// and ac-BranchMergeRequiresExpectedHeads, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
    internal static void AssertFeatureWorkflow(FeatureWorkflowReadback result)
    {
        var heads = new[] { result.Baseline, result.FirstFeature, result.SecondFeature, result.MainMerge };
        Assert.All(heads, head => Assert.False(string.IsNullOrWhiteSpace(head)));
        Assert.Equal(heads.Length, heads.Distinct(StringComparer.Ordinal).Count());

        Assert.Equal(result.FirstFeature, result.PublicFeatureAfterFirst);
        Assert.Equal(result.FirstFeature, result.SecondWriterStartingHead);
        Assert.Equal(result.SecondFeature, result.PublicFeatureBeforeMerge);
        Assert.Equal(409, result.StaleMergeStatus);
        Assert.Equal("head_changed", result.StaleMergeCode);
        Assert.Equal(result.Baseline, result.PublicMainBeforeMerge);
        Assert.Equal(result.MainMerge, result.PublicMainAfterMerge);
        Assert.Equal(new[] { result.Baseline, result.SecondFeature }, result.MainMergeParents);
        Assert.Contains(result.FirstFeature, result.MainMergeAncestors);

        Assert.Equal(new[] { "FED-ATLAS-A", "FED-ATLAS-B", "FED-ATLAS-H" },
            result.Peers.Select(peer => peer.Name).Order(StringComparer.Ordinal));
        foreach (var peer in result.Peers)
        {
            Assert.Equal(result.Baseline, peer.MainAfterFeaturePublication);
            Assert.Equal(result.MainMerge, peer.MainAfterExplicitMerge);
        }

        Assert.Equal("feature/search", result.EditSessionBranch);
        Assert.Equal("main", result.OtherSessionBranch);
        Assert.Equal(result.SecondFeature, result.HubReviewedFeatureHead);
    }

    /// <summary>Observed public refs, native ancestry, session selection, and three peer heads for U08.</summary>
    internal sealed record FeatureWorkflowReadback(string Baseline, string FirstFeature, string SecondFeature, string MainMerge,
        string PublicFeatureAfterFirst, string PublicFeatureBeforeMerge, string PublicMainBeforeMerge, string PublicMainAfterMerge,
        string[] MainMergeParents, string[] MainMergeAncestors, FeaturePeerReadback[] Peers,
        string EditSessionBranch, string OtherSessionBranch, string HubReviewedFeatureHead,
        string SecondWriterStartingHead, int StaleMergeStatus, string StaleMergeCode);

    /// <summary>One peer's native main head before and after the explicit feature merge.</summary>
    internal sealed record FeaturePeerReadback(string Name, string MainAfterFeaturePublication, string MainAfterExplicitMerge);

    /// <summary>Observed workflow and peer results from one fixture.</summary>
    internal sealed record ConvergenceReadback(string[] FirstMergeParents, string[] SecondMergeParents,
        PeerReadback[] Peers, WorkflowReadback[] Workflows);

    /// <summary>One peer head, writer ancestry, and project data.</summary>
    internal sealed record PeerReadback(string Name, string Head, string[] WriterAncestors,
        string TodoTitle, string TodoDescription, string SecondTodoPriority);

    /// <summary>Requires every approved workflow and matches its readback to the canonical fixture expectations.</summary>
    private static void AssertWorkflowEvidence(WorkflowReadback[] observed, FixtureRun expectedRun, IReadOnlyDictionary<string, WorkflowWitness> expectedWitnesses)
    {
        WorkflowContract[] expected =
        [
            new("U01", ["project=Atlas", "peer-tags=H:LA,A:LG,B:PB", "clone-heads=A:C0,B:C0", "subscriptions=A,B", "existing-source=retained"]),
            new("U02", ["draft-after-restart=present", "remote-before-commit=C0", "sync-before-commit=false", "explicit-commit=A1", "accepted-heads=H:A1,B:A1"]),
            new("U03", ["hub-draft-during-peer-publication=retained", "peer-publication-not-blocked=true", "hub-commit=H1", "accepted-heads=A:H1,B:H1"]),
            new("U04", ["published-heads=A1,M1,M2", "stale-expectation=head_changed", "force-push=false", "accepted-heads=H:M2,A:M2,B:M2"]),
            new("U05", ["public-during-conflict=A1", "local-during-conflict=B1", "review-input=base,local,incoming", "stale-resolution-accepted=false", "reviewed-merge=M1:A1,B1"]),
            new("U06", ["local-offline-commits=H1,A1,B1", "node-publication-before-reconnect=pending", "merge-parents=M1:H1,A1;M2:M1,B1", "accepted-heads=H:M2,A:M2,B:M2"]),
            new("U07", ["fetched-head=A1", "reported-status=waiting_local_work", "draft-during-fetch=retained", "draft-commit=B1:explicit"]),
            new("U08", ["shared-feature=feature/search:F1,F2", "main-before-explicit-merge=C0", "main-after-explicit-merge=M1", "branch-selection=session"]),
            new("U09", ["retry-publication=A1:same-request,same-receipt", "new-history-count=0", "business-effect-repeated=false", "stale-report=stale_worker_epoch", "desired-after-earlier-report=g+1"]),
            new("U10", ["sources=sqlite,postgresql,sqlserver", "seed=C0:single-root", "reviewed-join=M1:J1,C0", "audit-backfill=verified", "source-on-verify-failure=active"]),
            new("U11", ["older-worker=incompatible_schema", "preflight-unattested=maintenance_not_ready", "upgrade-merge=M1:B1,S1", "feature-reopen=after-validation", "startup-ef-migration=false"]),
            new("U12", ["write-boundary=editing-lease-owner", "preview=expected-working-set", "takeover-draft=preserved", "reconnect=lease-revalidated"]),
            new("U13", ["origin-audit=E1:one", "hub-audit=E1:one", "retry=hash-bound-receipt", "head-and-remote=C0", "draft=preserved"]),
            new("U14", ["aliases=LAB:TODO-7,LEGION:TODO-91", "historical-references=unchanged", "reservation=one-owner,human_id_reserved", "unqualified-ambiguous-id=ambiguous_legacy_id"]),
            new("U15", ["restored-head=C0", "retained-node-head=A1", "stale-epoch-report=hub_epoch_changed", "corrected-public-head=A1:E2", "audit=independent-reconciliation"]),
        ];

        Assert.Equal(expected.Select(item => item.Workflow), observed.Select(item => item.Workflow).Order(StringComparer.Ordinal));
        foreach (var contract in expected)
        {
            var readback = Assert.Single(observed, item => item.Workflow == contract.Workflow);
            Assert.Equal(expectedRun, readback.Origin);
            var witness = expectedWitnesses[contract.Workflow];
            Assert.Equal(witness.Request, readback.Request);
            Assert.Equal(witness.Receipt, readback.Receipt);
            Assert.Equal(contract.Observations.Order(StringComparer.Ordinal), readback.Observations.Order(StringComparer.Ordinal));
        }
    }

    /// <summary>Identity of the accepted candidate and isolated logical-peer fixture run.</summary>
    internal sealed record FixtureRun(string Candidate, string RunId);

    /// <summary>The approved workflow identifier and its expected observable outcomes.</summary>
    private sealed record WorkflowContract(string Workflow, string[] Observations);

    /// <summary>Request and receipt identities independently pinned by the fixture runner.</summary>
    internal sealed record WorkflowWitness(string Request, string Receipt);

    /// <summary>Independent workflow observations attached to one candidate, request, and receipt.</summary>
    internal sealed record WorkflowReadback(string Workflow, FixtureRun Origin, string Request, string Receipt,
        string[] Observations);
}
