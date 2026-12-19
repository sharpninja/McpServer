using System.Text.Json;
using System.Text.Json.Serialization;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Tests.Federation.Phase3;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Exercises the REST and MCP views of the shared typed Federation fixtures.</summary>
/// <remarks>2026-12-10, TASK-FEDPH7-002. FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010, TEST-MCP-231.
/// 2026-12-11: Verify the contract version, stale-error retryability, and the
/// initial-versus-replayed commit reply through each adapter.
/// 2026-12-19: Distinguish the durable action audit from the agent label in the reply, and reject audit drift independently.
/// </remarks>
public sealed class FederationMcpToolTests
{
    /// <summary>Checks stable IDs, independent accepted heads and agent attribution for both server routes.</summary>
    [Theory]
    [InlineData("rest", "commit")]
    [InlineData("rest", "commit-replay")]
    [InlineData("rest", "conflict")]
    [InlineData("rest", "migration")]
    [InlineData("mcp", "commit")]
    [InlineData("mcp", "commit-replay")]
    [InlineData("mcp", "conflict")]
    [InlineData("mcp", "migration")]
    public Task ServerEnvelopeMatchesTypedContract(string transport, string operation) =>
        FederationWorkflowFixture.VerifyMockAdapterAsync(transport, operation);

    /// <summary>Rejects missing identity, wrong status, hidden mutation and label mismatches.</summary>
    [Theory]
    [InlineData("rest", "commit", "wrong-head")]
    [InlineData("rest", "conflict", "wrong-status")]
    [InlineData("rest", "migration", "extra-mutation")]
    [InlineData("mcp", "commit", "wrong-agent")]
    [InlineData("mcp", "conflict", "wrong-request")]
    [InlineData("mcp", "migration", "wrong-branch")]
    [InlineData("rest", "commit", "both-wrong-version")]
    [InlineData("rest", "commit", "both-wrong-status")]
    [InlineData("rest", "conflict", "both-retryable")]
    [InlineData("mcp", "commit-replay", "extra-mutation")]
    [InlineData("mcp", "commit-replay", "both-wrong-status")]
    [InlineData("rest", "commit-replay", "wrong-audit-agent")]
    [InlineData("mcp", "conflict", "wrong-audit-request")]
    [InlineData("mcp", "migration", "missing-audit")]
    public Task IncorrectServerEnvelopeIsRejected(string transport, string operation, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            FederationWorkflowFixture.VerifyAsync(transport, operation, new FederationWorkflowFixture.ScriptedWorkflow(fault)));
}

/// <summary>Exercises the REPL view of the same typed Federation fixtures.</summary>
/// <remarks>2026-12-10, TASK-FEDPH7-002. FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010, TEST-MCP-231.</remarks>
public sealed class FederationReplContractTests
{
    /// <summary>Checks REPL transport parity for commit, replay, conflict, and migration.</summary>
    [Theory]
    [InlineData("commit")]
    [InlineData("commit-replay")]
    [InlineData("conflict")]
    [InlineData("migration")]
    public Task ReplEnvelopeMatchesTypedContract(string operation) =>
        FederationWorkflowFixture.VerifyMockAdapterAsync("repl", operation);

    /// <summary>Rejects omitted receipts, wrong diagnostic and attribution derived from the wrong session.</summary>
    [Theory]
    [InlineData("commit", "wrong-receipt")]
    [InlineData("conflict", "wrong-diagnostic")]
    [InlineData("migration", "wrong-agent")]
    [InlineData("conflict", "both-retryable")]
    [InlineData("commit-replay", "both-wrong-status")]
    [InlineData("conflict", "wrong-audit-agent")]
    [InlineData("migration", "missing-audit")]
    public async Task IncorrectReplEnvelopeIsRejected(string operation, string fault)
    {
        await AssertRejectedAsync(fault);
        if (fault == "wrong-agent")
        {
            var mismatch = await AssertRejectedAsync("wrong-session");
            Assert.Contains("session-B", mismatch.Message, StringComparison.Ordinal);
        }

        Task<Xunit.Sdk.XunitException> AssertRejectedAsync(string invalidObservation) =>
            Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
                FederationWorkflowFixture.VerifyAsync("repl", operation,
                    new FederationWorkflowFixture.ScriptedWorkflow(invalidObservation)));
    }
}

/// <summary>Provides common observable criteria independently of any serialized Federation envelope.</summary>
/// <remarks>2026-12-10, TEST-MCP-231 ac-EveryPluginUsesSameContract.
/// 2026-12-11: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010, TEST-MCP-231. Verify the adapter's observed session independently of the requested session.
/// 2026-12-11: FR-MCP-187 ac-ChangedSnapshotRejected, ac-DoltTodoExportPreservesNewWrites,
/// ac-FullProjectRecoveryPreservesAllDomains, TR-MCP-FEDERATION-010/014, TEST-MCP-231/235. Check administrative receipt and recovery parity.
/// 2026-12-11: TR-MCP-FEDERATION-010/014, TEST-MCP-231/235. Preserve complete scripted malformed and unsupported traces.
/// </remarks>
internal static class FederationWorkflowFixture
{
    /// <summary>Runs the existing envelope assertion and binds the review lifecycle to the same transport.</summary>
    internal static async Task VerifyMockAdapterAsync(string transport, string operation)
    {
        await VerifyAsync(transport, operation, new ScriptedWorkflow()).ConfigureAwait(true);
        if (operation == "commit")
            AssertRejectionScenarios(transport, migration: false);


        if (operation == "migration")
        {
            AssertRejectionScenarios(transport, migration: true);
            AssertMigrationAdministration(transport, new AdministrationProbe());
            AssertRecoveryAdministration(transport, new AdministrationProbe());
            AssertSeedDispatch(transport, new SeedDispatchProbe());
            AssertCutoverDispatch(transport, new SeedDispatchProbe());
            foreach (var fault in Enum.GetValues<SeedDispatchFault>())
            {
                if (fault != SeedDispatchFault.None)
                    Assert.ThrowsAny<XunitException>(() =>
                    {
                        AssertSeedDispatch(transport, new SeedDispatchProbe(fault));
                        AssertCutoverDispatch(transport, new SeedDispatchProbe(fault));
                    });
            }
            foreach (var fault in Enum.GetValues<AdministrationFault>())
            {
                if (fault != AdministrationFault.None)
                {
                    Assert.ThrowsAny<XunitException>(() =>
                    {
                        AssertMigrationAdministration(transport, new AdministrationProbe(fault));
                        AssertRecoveryAdministration(transport, new AdministrationProbe(fault));
                    });
                }
            }
            return;
        }


        if (operation != "conflict")
            return;

        AssertReviewFlow(transport, new ReviewProbe());
        AssertFreshReviewFlow(transport, new ReviewProbe());
        AssertReviewDiagnostic(transport, new ReviewProbe(domainValidation: true));
        foreach (var fault in Enum.GetValues<ReviewFault>())
        {
            if (fault != ReviewFault.None)
                Assert.ThrowsAny<XunitException>(() =>
                {
                    AssertReviewFlow(transport, new ReviewProbe(fault));
                    AssertFreshReviewFlow(transport, new ReviewProbe(fault));
                    AssertReviewDiagnostic(transport, new ReviewProbe(fault, domainValidation: true));
                });
        }
    }

    /// <summary>Checks member-filtered list and detail, then rejects the old preview against changed heads.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-StaleReviewRejected,
    /// FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-007/010, TEST-MCP-228/231.
    /// 2026-12-11: Retain the full review projection, timestamps and domain errors across the existing adapters.</remarks>
    private static void AssertReviewFlow(string transport, ReviewProbe probe)
    {
        var project = new Guid("9c8a2635-2730-405b-8c1f-4666daeea6fa");
        var reviewId = new Guid("a5e71792-7801-4fba-8e57-123f7140dcc5");
        var requestId = new Guid("7d90f83f-6400-47c7-8859-f986e09cbbb6");
        var expected = new ReviewEvidence(reviewId, project, "main", ["C0"], "B1", "A1", "review/R2",
            [new Phase0MergeCell("T1", "priority", "low", "medium", "high", false, false)],
            [], ReviewCreatedUtc, ReviewNotifiedUtc);
        var (typed, adapter) = probe.List(transport, project);
        Assert.Equal(200, typed.Status);
        Assert.Equal(typed.Status, adapter.Status);
        Assert.Equal(1, typed.Version);
        Assert.Equal(typed.Version, adapter.Version);
        AssertReviewProjection(expected, Assert.Single(typed.Items));
        AssertReviewProjection(expected, Assert.Single(adapter.Items));

        AssertDetails();
        var preview = probe.Preview(transport, project, adapter.Items[0].Id);
        Assert.Equal(new ReviewPreview(reviewId, "B1", "A1"), preview.Typed);
        Assert.Equal(preview.Typed, preview.Adapter);
        Assert.Equal(new ReviewState("B1", "A1", "A1", 0), probe.ReadState());

        probe.AdvanceIncoming();
        var before = probe.ReadState();
        Assert.Equal(new ReviewState("B1", "A2", "A1", 0), before);
        var resolved = probe.Resolve(transport, project, requestId, preview.Adapter);
        Assert.Equal(new ReviewResolution(409, 1, "stale_review", Retryable: false), resolved.Typed);
        Assert.Equal(resolved.Typed, resolved.Adapter);
        Assert.Equal(before, probe.ReadState());
        AssertDetails();

        void AssertDetails()
        {
            var detail = probe.Get(transport, project, reviewId);
            Assert.Equal(200, detail.Typed.Status);
            Assert.Equal(1, detail.Typed.Version);
            Assert.Equal(detail.Typed.Status, detail.Adapter.Status);
            Assert.Equal(detail.Typed.Version, detail.Adapter.Version);
            AssertReviewProjection(expected, detail.Typed.Review);
            AssertReviewProjection(expected, detail.Adapter.Review);
        }
    }

    /// <summary>Checks all reviewed record fields after adapter normalization.</summary>
    private static void AssertReviewProjection(ReviewEvidence expected, ReviewEvidence observed)
    {
        Assert.Equal((expected.Id, expected.ProjectId, expected.Branch, expected.LocalHead, expected.IncomingHead,
                expected.CandidateRef, expected.CreatedUtc, expected.LastNotifiedUtc, expected.Resolution, expected.Actor),
            (observed.Id, observed.ProjectId, observed.Branch, observed.LocalHead, observed.IncomingHead,
                observed.CandidateRef, observed.CreatedUtc, observed.LastNotifiedUtc, observed.Resolution, observed.Actor));
        Assert.Equal<string>(expected.BaseHeads, observed.BaseHeads);
        Assert.Equal<Phase0MergeCell>(expected.ConflictingCells, observed.ConflictingCells);
        Assert.Equal<string>(expected.ValidationErrors, observed.ValidationErrors);
    }

    /// <summary>Preserves an explicit domain error with both reviewed refs and the immutable timestamps.</summary>
    private static void AssertReviewDiagnostic(string transport, ReviewProbe probe)
    {
        var project = new Guid("9c8a2635-2730-405b-8c1f-4666daeea6fa");
        var reviewId = new Guid("a5e71792-7801-4fba-8e57-123f7140dcc5");
        var detail = probe.Get(transport, project, reviewId);
        Assert.Equal(200, detail.Typed.Status);
        Assert.Equal(detail.Typed.Status, detail.Adapter.Status);
        Assert.Equal(detail.Typed.Version, detail.Adapter.Version);
        Assert.Equal(new[] { "dependency_cycle" }, detail.Typed.Review.ValidationErrors);
        Assert.Empty(detail.Typed.Review.ConflictingCells);
        AssertReviewProjection(detail.Typed.Review, detail.Adapter.Review);
        Assert.Equal(new ReviewState("B1", "A1", "A1", 0), probe.ReadState());
    }

    /// <summary>Applies the explicit incoming value to a fresh, authorized review of both heads.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-StaleReviewRejected,
    /// FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-007/010, TEST-MCP-228/231.
    /// Verify the accepted commit, reviewed value, actor and independent ref and ancestry observations.</remarks>
    private static void AssertFreshReviewFlow(string transport, ReviewProbe probe)
    {
        var project = new Guid("9c8a2635-2730-405b-8c1f-4666daeea6fa");
        var reviewId = new Guid("a5e71792-7801-4fba-8e57-123f7140dcc5");
        var requestId = new Guid("c67c8d21-52c6-4276-999e-37a60d0a6d47");
        var detail = probe.Get(transport, project, reviewId);
        var incoming = Assert.Single(detail.Adapter.Review.ConflictingCells).Incoming;
        Assert.Equal("high", incoming);
        var preview = probe.Preview(transport, project, reviewId);
        Assert.Equal(new ReviewPreview(reviewId, "B1", "A1"), preview.Adapter);
        Assert.Equal(preview.Typed, preview.Adapter);
        Assert.Equal(new ReviewState("B1", "A1", "A1", 0), probe.ReadState());
        Assert.Null(probe.ReadCommit());

        var accepted = probe.ResolveFresh(transport, project, requestId, preview.Adapter, "agent-A",
            incoming!);
        Assert.Equal(new ReviewResolution(201, 1, null, Retryable: false, CommitHash: "M1"), accepted.Typed);
        Assert.Equal(accepted.Typed, accepted.Adapter);
        Assert.Equal(new ReviewState("M1", "A1", "A1", 1), probe.ReadState());
        Assert.Equal(new ReviewedCommit("M1", "B1", "A1", "agent-A", "high"), probe.ReadCommit());
        var settled = probe.Get(transport, project, reviewId);
        var expected = detail.Typed.Review with { Resolution = "high", Actor = "agent-A" };
        AssertReviewProjection(expected, settled.Typed.Review);
        AssertReviewProjection(expected, settled.Adapter.Review);
    }

    /// <summary>Visible identity, ancestry, candidate and cell evidence for the fixed same-cell fixture.</summary>
    private sealed record ReviewEvidence(Guid Id, Guid ProjectId, string Branch, IReadOnlyList<string> BaseHeads,
        string LocalHead, string IncomingHead, string CandidateRef, IReadOnlyList<Phase0MergeCell> ConflictingCells,
        IReadOnlyList<string> ValidationErrors, DateTimeOffset CreatedUtc, DateTimeOffset? LastNotifiedUtc,
        string? Resolution = null, string? Actor = null);

    private static readonly DateTimeOffset ReviewCreatedUtc = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ReviewNotifiedUtc = new(2026, 12, 8, 12, 15, 0, TimeSpan.Zero);

    /// <summary>Normalized list and detail observations from the member-scoped review reads.</summary>
    private sealed record ReviewListReply(int Status, int Version, ReviewEvidence[] Items);

    /// <summary>Normalized detail with the full review projection used by the fixture.</summary>
    private sealed record ReviewDetailReply(int Status, int Version, ReviewEvidence Review);

    /// <summary>The exact expected heads bound to the preview and subsequent resolution.</summary>
    private sealed record ReviewPreview(Guid ReviewId, string LocalHead, string IncomingHead);

    /// <summary>Normalized resolution status, stable error and optional new commit.</summary>
    private sealed record ReviewResolution(int Status, int Version, string? Diagnostic, bool Retryable,
        string? CommitHash = null);

    /// <summary>Independent commit observation including the two reviewed parents and the chosen value.</summary>
    private sealed record ReviewedCommit(string Head, string LocalParent, string IncomingParent, string Actor, string Value);

    /// <summary>Independently observed live, incoming and public refs and merge history.</summary>
    private sealed record ReviewState(string LocalHead, string TrackingHead, string PublishedHead, int MergeCommits);

    /// <summary>Wrong observations that the assertions must distinguish from the approved review flow.</summary>
    private enum ReviewFault
    {
        None, UnfilteredList, WrongReviewId, WrongCell, WrongPreviewHead, WrongDiagnostic, HiddenMerge,
        WrongFreshStatus, WrongResolutionActor, WrongResolutionParent, WrongResolutionValue, PublishedResolvedCommit,
        OmittedBaseHeads, OmittedReviewCreated, OmittedNoticeTime, OmittedValidationError, DroppedResolvedProjection,
    }

    /// <summary>Scripted review adapter observations with independent ref and history reads.</summary>
    private sealed class ReviewProbe(ReviewFault fault = ReviewFault.None, bool domainValidation = false)
    {
        private readonly ReviewEvidence review = new(new Guid("a5e71792-7801-4fba-8e57-123f7140dcc5"),
            new Guid("9c8a2635-2730-405b-8c1f-4666daeea6fa"), "main", ["C0"], "B1", "A1", "review/R2",
            domainValidation ? [] : [new Phase0MergeCell("T1", "priority", "low", "medium", "high", false, false)],
            domainValidation ? ["dependency_cycle"] : [], ReviewCreatedUtc, ReviewNotifiedUtc);
        private ReviewState state = new("B1", "A1", "A1", 0);
        private ReviewedCommit? commit;

        internal (ReviewListReply Typed, ReviewListReply Adapter) List(string transport, Guid project)
        {
            AssertContext(transport, project);
            var typed = new ReviewListReply(200, 1, [review]);
            var adapter = fault == ReviewFault.UnfilteredList
                ? typed with { Items = [review, review with
                    { Id = new Guid("53a22922-dcd2-447d-9ebc-153b604714d3"), ProjectId = Guid.Empty }] }
                : typed;
            return (typed, adapter);
        }

        internal (ReviewDetailReply Typed, ReviewDetailReply Adapter) Get(string transport, Guid project, Guid reviewId)
        {
            AssertContext(transport, project);
            Assert.Equal(review.Id, reviewId);
            var record = review with { Resolution = commit?.Value, Actor = commit?.Actor };
            var typed = new ReviewDetailReply(200, 1, record);
            var adapter = fault switch
            {
                ReviewFault.WrongReviewId => typed with { Review = record with { Id = Guid.Empty } },
                ReviewFault.WrongCell when !domainValidation => typed with
                    { Review = record with { ConflictingCells = [record.ConflictingCells[0] with { Incoming = "low" }] } },
                ReviewFault.OmittedBaseHeads => typed with { Review = record with { BaseHeads = [] } },
                ReviewFault.OmittedReviewCreated => typed with { Review = record with { CreatedUtc = default } },
                ReviewFault.OmittedNoticeTime => typed with { Review = record with { LastNotifiedUtc = null } },
                ReviewFault.OmittedValidationError when domainValidation => typed with
                    { Review = record with { ValidationErrors = [] } },
                ReviewFault.DroppedResolvedProjection when commit is not null => typed with
                    { Review = record with { Resolution = null, Actor = null } },
                _ => typed,
            };
            return (typed, adapter);
        }

        internal (ReviewPreview Typed, ReviewPreview Adapter) Preview(string transport, Guid project, Guid reviewId)
        {
            AssertContext(transport, project);
            Assert.Equal(review.Id, reviewId);
            var typed = new ReviewPreview(reviewId, review.LocalHead, state.TrackingHead);
            var adapter = fault == ReviewFault.WrongPreviewHead ? typed with { IncomingHead = "C0" } : typed;
            return (typed, adapter);
        }

        internal void AdvanceIncoming() => state = state with { TrackingHead = "A2" };

        internal (ReviewResolution Typed, ReviewResolution Adapter) Resolve(string transport, Guid project, Guid requestId,
            ReviewPreview preview)
        {
            AssertContext(transport, project);
            Assert.Equal(new Guid("7d90f83f-6400-47c7-8859-f986e09cbbb6"), requestId);
            Assert.Equal(new ReviewPreview(review.Id, "B1", "A1"), preview);
            Assert.NotEqual(preview.IncomingHead, state.TrackingHead);
            var typed = new ReviewResolution(409, 1, fault == ReviewFault.WrongDiagnostic ? "head_changed" : "stale_review",
                Retryable: false);
            if (fault == ReviewFault.HiddenMerge)
                state = state with { LocalHead = "M1", MergeCommits = 1 };
            return (typed, typed);
        }

        internal (ReviewResolution Typed, ReviewResolution Adapter) ResolveFresh(string transport, Guid project,
            Guid requestId, ReviewPreview preview, string actor, string chosenValue)
        {
            AssertContext(transport, project);
            Assert.Equal(new Guid("c67c8d21-52c6-4276-999e-37a60d0a6d47"), requestId);
            Assert.Equal(new ReviewPreview(review.Id, state.LocalHead, state.TrackingHead), preview);
            Assert.Equal("agent-A", actor);
            Assert.Equal(Assert.Single(review.ConflictingCells).Incoming, chosenValue);

            commit = new ReviewedCommit("M1", state.LocalHead, state.TrackingHead, actor, chosenValue);
            commit = fault switch
            {
                ReviewFault.WrongResolutionActor => commit with { Actor = "agent-B" },
                ReviewFault.WrongResolutionParent => commit with { IncomingParent = Assert.Single(review.BaseHeads) },
                ReviewFault.WrongResolutionValue => commit with { Value = "medium" },
                _ => commit,
            };
            state = state with { LocalHead = commit.Head, MergeCommits = state.MergeCommits + 1 };
            if (fault == ReviewFault.PublishedResolvedCommit)
                state = state with { PublishedHead = commit.Head };
            var typed = new ReviewResolution(201, 1, null, Retryable: false, CommitHash: commit.Head);
            var adapter = fault == ReviewFault.WrongFreshStatus ? typed with { Status = 200 } : typed;
            return (typed, adapter);
        }

        internal ReviewedCommit? ReadCommit() => commit;

        internal ReviewState ReadState() => state;

        private void AssertContext(string transport, Guid project)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(review.ProjectId, project);
        }
    }


    /// <summary>Checks long resume, status and verification against an independently observed seed journal.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-187 ac-ChangedSnapshotRejected and ac-ResumeAfterBatchCommit,
    /// TR-MCP-FEDERATION-010/014, TEST-MCP-231/235. Preserve retained rows and routing on accepted and refused resume.</remarks>
    private static void AssertMigrationAdministration(string transport, AdministrationProbe probe)
    {
        var request = new FederationMigrationExecutionRequest(MigrationId, AdministrationProject, "frozen-atelier", "M0", "S0");
        var copied = new SeedReceipt(AdministrationProject, MigrationId, "M0", "copied", 1, null, null);
        var verified = copied with { State = "verified", TargetHead = "C0", VerificationHash = "verified-digest" };
        var before = new SeedAdminState("S0", "S0", "sqlite", "T1", 1,
            TargetWritesOpen: false, TargetHead: "seed-base", TargetCommits: 0);
        Assert.Equal(before, probe.ReadSeedState());
        AssertMigration(new MigrationAdminReply(200, copied), probe.Migration(transport, "status", request));
        Assert.Equal(before, probe.ReadSeedState());
        var acknowledged = new SeedResumeObservation(1, "T1", "already_applied", Pending: false);
        Assert.Equal(new SeedResumeObservation(1, "T1", null, Pending: false), probe.ReadResume());
        var resume = probe.Migration(transport, "resume", request);
        AssertMigration(new MigrationAdminReply(202, null, Operation: new PendingMigration(MigrationId, InProgress: true)), resume);
        Assert.Equal(new SeedResumeObservation(1, "T1", null, Pending: true), probe.ReadResume());
        Assert.Equal(before, probe.ReadSeedState());
        probe.FinishResume();
        Assert.Equal(acknowledged, probe.ReadResume());
        Assert.Equal(before, probe.ReadSeedState());
        AssertMigration(new MigrationAdminReply(200, copied), probe.Migration(transport, "status", request));
        Assert.Equal(before, probe.ReadSeedState());
        AssertMigration(new MigrationAdminReply(200, verified), probe.Migration(transport, "verify", request));
        var afterVerify = before with { TargetHead = "C0", TargetCommits = 1 };
        Assert.Equal(afterVerify, probe.ReadSeedState());
        AssertMigration(new MigrationAdminReply(200, verified), probe.Migration(transport, "status", request));
        Assert.Equal(afterVerify, probe.ReadSeedState());

        probe.ReplaceSelectedSource();
        AssertMigration(new MigrationAdminReply(409, null, "migration_source_changed"),
            probe.Migration(transport, "resume", request));
        Assert.Equal(afterVerify with { SelectedSource = "S1" }, probe.ReadSeedState());

        static void AssertMigration(MigrationAdminReply expected, (MigrationAdminReply Typed, MigrationAdminReply Adapter) reply)
        {
            Assert.Equal(expected, reply.Typed);
            Assert.Equal(reply.Typed, reply.Adapter);
        }
    }

    /// <summary>Checks read-only plan and dry-run dispatch, new seed execution and durable abort.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-182 ac-LegacyCollisionPreservesReferences and ac-DifferentIdsSameTodoDetected,
    /// FR-MCP-187 ac-SourceRetainedAfterCutover, TR-MCP-FEDERATION-009/010/014, TEST-MCP-230/231/235.</remarks>
    private static void AssertSeedDispatch(string transport, SeedDispatchProbe probe)
    {
        var planRequest = new FederationMigrationPlanRequest(MigrationId, AdministrationProject, "frozen-atelier");
        var manifest = new SeedPlanEvidence(MigrationId, AdministrationProject, "LAB", "sqlite", "S0", "M0",
            [new AliasProvenance("LAB", "Todo", "TODO-7", "LAB-7", "review-LAB"),
             new AliasProvenance("LEGION", "Todo", "TODO-7", "LEGION-7", "review-LEGION")],
            new DuplicateProvenance("LAB", "TODO-7", "LEGION", "TODO-91", "normalized-work-evidence"));
        var initial = new SeedDispatchState("S0", true, "TODO-7", "sqlite", 0, false, 0);
        var expectedCalls = new[] { "plan", "dry-run", "run", "abort", "status" };
        Assert.Equal(initial, probe.ReadState());
        SeedPlanEvidence? reviewed = null;
        foreach (var operation in expectedCalls[..2])
        {
            var (typed, adapter) = probe.Plan(transport, operation, planRequest);
            Assert.Equal(200, typed.Status);
            Assert.Equal(typed.Status, adapter.Status);
            Assert.Equal(manifest with { Aliases = typed.Manifest.Aliases }, typed.Manifest);
            Assert.Equal(manifest with { Aliases = adapter.Manifest.Aliases }, adapter.Manifest);
            Assert.Equal<AliasProvenance>(manifest.Aliases, typed.Manifest.Aliases);
            Assert.Equal<AliasProvenance>(manifest.Aliases, adapter.Manifest.Aliases);
            Assert.Equal(initial, probe.ReadState());
            reviewed = adapter.Manifest;
        }

        Assert.NotNull(reviewed);
        var request = new FederationMigrationExecutionRequest(reviewed.MigrationId, reviewed.ProjectId, planRequest.Source,
            reviewed.ManifestHash, reviewed.SourceFingerprint);
        var copied = new SeedReceipt(AdministrationProject, MigrationId, "M0", "copied", 1, null, null);
        var aborted = copied with { State = "aborted" };
        var afterRun = initial with { TargetRows = 1 };
        AssertSeedDispatchReply(200, copied, probe.Execute(transport, "run", request));
        Assert.Equal(afterRun, probe.ReadState());
        AssertSeedDispatchReply(200, aborted, probe.Execute(transport, "abort", request));
        Assert.Equal(afterRun, probe.ReadState());
        AssertSeedDispatchReply(200, aborted, probe.Execute(transport, "status", request));
        Assert.Equal(afterRun, probe.ReadState());
        Assert.Equal<string>(expectedCalls, probe.ReadDispatches());
    }

    /// <summary>Checks normalized cutover outcomes against independent routing and source-byte observations.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-187 ac-FailedVerifyCannotCutover and ac-SourceRetainedAfterCutover,
    /// TR-MCP-FEDERATION-010/014, TEST-MCP-231/235. Uses an isolated mock of the approved first-host cutover.</remarks>
    private static void AssertCutoverDispatch(string transport, SeedDispatchProbe probe)
    {
        var request = new FederationMigrationExecutionRequest(MigrationId, AdministrationProject, "frozen-atelier", "M0", "S0");
        var initial = new SeedDispatchState("S0", true, "TODO-7", "sqlite", 0, false, 0);
        var staged = initial with { TargetRows = 1 };
        var verified = staged with { TargetCommits = 1 };
        probe.Execute(transport, "run", request);
        Assert.Equal(staged, probe.ReadState());

        var denied = probe.Cutover(transport, request, holdReleased: true);
        Assert.Equal(new CutoverDispatchReply(Applied: false, RefusalStatus: 409, Diagnostic: "migration_verification_failed"), denied.Typed);
        Assert.Equal(denied.Typed, denied.Adapter);
        Assert.Equal(staged, probe.ReadState());

        AssertSeedDispatchReply(200, new SeedReceipt(AdministrationProject, MigrationId, "M0", "verified", 1, "C0", "verified-digest"),
            probe.Execute(transport, "verify", request));
        Assert.Equal(verified, probe.ReadState());
        var held = probe.Cutover(transport, request, holdReleased: false);
        Assert.Equal(new CutoverDispatchReply(Applied: false), held.Typed);
        Assert.Equal(held.Typed, held.Adapter);
        Assert.Equal(verified, probe.ReadState());

        var accepted = probe.Cutover(transport, request, holdReleased: true);
        Assert.Equal(new CutoverDispatchReply(Applied: true), accepted.Typed);
        Assert.Equal(accepted.Typed, accepted.Adapter);
        var active = verified with { RoutingProvider = "dolt", TargetWritesOpen = true };
        Assert.Equal(active, probe.ReadState());
        probe.AddTargetTodo();
        Assert.Equal(active with { TargetRows = 2 }, probe.ReadState());
        Assert.Equal<string>(["run", "cutover", "verify", "cutover", "cutover"], probe.ReadDispatches());
    }

    private static void AssertSeedDispatchReply(int status, SeedReceipt receipt,
        (MigrationAdminReply Typed, MigrationAdminReply Adapter) reply)
    {
        Assert.Equal(new MigrationAdminReply(status, receipt), reply.Typed);
        Assert.Equal(reply.Typed, reply.Adapter);
    }

    /// <summary>Selected seed manifest fields carrying original identities and their approved mappings.</summary>
    private sealed record SeedPlanEvidence(Guid MigrationId, Guid ProjectId, string SourceOriginNodeId, string Provider,
        string SourceFingerprint, string ManifestHash, IReadOnlyList<AliasProvenance> Aliases, DuplicateProvenance Duplicate);

    /// <summary>Origin-scoped alias and the review authorizing it.</summary>
    private sealed record AliasProvenance(string Origin, string EntityKind, string LegacyId, string CanonicalId, string ReviewId);

    /// <summary>Both original identities and evidence retained for the duplicate review.</summary>
    private sealed record DuplicateProvenance(string FirstOrigin, string FirstId, string SecondOrigin, string SecondId, string Evidence);

    /// <summary>Normalized read-only seed plan response.</summary>
    private sealed record SeedPlanReply(int Status, SeedPlanEvidence Manifest);

    /// <summary>Normalized cutover result, with the approved stable refusal when verification fails.</summary>
    private sealed record CutoverDispatchReply(bool Applied, int? RefusalStatus = null, string? Diagnostic = null);

    /// <summary>Independent retained source and isolated target state observed by the mock tests.</summary>
    private sealed record SeedDispatchState(string RetainedSourceHash, bool RetainedReadOnly, string HistoricalReference,
        string RoutingProvider, int TargetRows, bool TargetWritesOpen, int TargetCommits);

    /// <summary>Incorrect dispatch, response and durable-state observations.</summary>
    private enum SeedDispatchFault
    {
        None, DryRunStagesRows, MissingAliasOrigin, DroppedDuplicateEvidence, RunUsesDifferentAttempt, AbortRemovesStagedRow,
        WrongCutoverDenial, IgnoresDeploymentHold, CutoverMutatesSource, CutoverLeavesWrongRoute,
    }

    /// <summary>Scripts the approved seed dispatch observations with independently readable fixture state.</summary>
    private sealed class SeedDispatchProbe(SeedDispatchFault fault = SeedDispatchFault.None)
    {
        private readonly List<string> dispatches = [];
        private SeedDispatchState state = new("S0", true, "TODO-7", "sqlite", 0, false, 0);
        private SeedReceipt? receipt;

        internal (SeedPlanReply Typed, SeedPlanReply Adapter) Plan(string transport, string operation,
            FederationMigrationPlanRequest request)
        {
            Assert.Contains(operation, new[] { "plan", "dry-run" });
            Assert.Equal(new FederationMigrationPlanRequest(MigrationId, AdministrationProject, "frozen-atelier"), request);
            Record(transport, operation);
            if (operation == "dry-run" && fault == SeedDispatchFault.DryRunStagesRows)
                state = state with { TargetRows = 1 };
            var alias = new AliasProvenance("LAB", "Todo", "TODO-7", "LAB-7", "review-LAB");
            var otherAlias = new AliasProvenance("LEGION", "Todo", "TODO-7", "LEGION-7", "review-LEGION");
            var duplicate = new DuplicateProvenance("LAB", "TODO-7", "LEGION", "TODO-91", "normalized-work-evidence");
            var manifest = new SeedPlanEvidence(request.MigrationId, request.ProjectId, "LAB", "sqlite", "S0", "M0",
                [alias, otherAlias], duplicate);
            var typed = new SeedPlanReply(200, manifest);
            var adapter = fault switch
            {
                SeedDispatchFault.MissingAliasOrigin => typed with
                    { Manifest = manifest with { Aliases = [alias, otherAlias with { Origin = "" }] } },
                SeedDispatchFault.DroppedDuplicateEvidence => typed with
                    { Manifest = manifest with { Duplicate = duplicate with { Evidence = "" } } },
                _ => typed,
            };
            return (typed, adapter);
        }

        internal (MigrationAdminReply Typed, MigrationAdminReply Adapter) Execute(string transport, string operation,
            FederationMigrationExecutionRequest request)
        {
            AssertRequest(request);
            Record(transport, operation);
            switch (operation)
            {
                case "run":
                    Assert.Null(receipt);
                    state = state with { TargetRows = 1 };
                    receipt = new SeedReceipt(request.ProjectId, request.MigrationId, request.ManifestHash, "copied", 1, null, null);
                    break;
                case "verify":
                    Assert.NotNull(receipt);
                    Assert.Equal("copied", receipt.State);
                    state = state with { TargetCommits = 1 };
                    receipt = receipt with { State = "verified", TargetHead = "C0", VerificationHash = "verified-digest" };
                    break;
                case "abort":
                    Assert.NotNull(receipt);
                    receipt = receipt with { State = "aborted" };
                    if (fault == SeedDispatchFault.AbortRemovesStagedRow)
                        state = state with { TargetRows = 0 };
                    break;
                default:
                    Assert.Equal("status", operation);
                    break;
            }

            Assert.NotNull(receipt);
            var typed = new MigrationAdminReply(200, receipt);
            var adapter = operation == "run" && fault == SeedDispatchFault.RunUsesDifferentAttempt
                ? typed with { Receipt = receipt with { MigrationId = Guid.Empty } }
                : typed;
            return (typed, adapter);
        }

        internal (CutoverDispatchReply Typed, CutoverDispatchReply Adapter) Cutover(string transport,
            FederationMigrationExecutionRequest request, bool holdReleased)
        {
            AssertRequest(request);
            Record(transport, "cutover");
            if (receipt?.State != "verified")
            {
                var denied = new CutoverDispatchReply(Applied: false, RefusalStatus: 409, Diagnostic: "migration_verification_failed");
                var adapter = fault == SeedDispatchFault.WrongCutoverDenial ? denied with { Diagnostic = "head_changed" } : denied;
                return (denied, adapter);
            }

            if (!holdReleased && fault != SeedDispatchFault.IgnoresDeploymentHold)
            {
                var held = new CutoverDispatchReply(Applied: false);
                return (held, held);
            }

            state = fault switch
            {
                SeedDispatchFault.CutoverMutatesSource => state with
                    { RoutingProvider = "dolt", TargetWritesOpen = true, RetainedSourceHash = "changed-source" },
                SeedDispatchFault.CutoverLeavesWrongRoute => state with { TargetWritesOpen = true },
                _ => state with { RoutingProvider = "dolt", TargetWritesOpen = true },
            };
            var applied = new CutoverDispatchReply(Applied: true);
            return (applied, applied);
        }

        internal void AddTargetTodo()
        {
            Assert.Equal("dolt", state.RoutingProvider);
            Assert.True(state.TargetWritesOpen);
            state = state with { TargetRows = state.TargetRows + 1 };
        }

        internal SeedDispatchState ReadState() => state;

        internal IReadOnlyList<string> ReadDispatches() => dispatches.ToArray();

        private static void AssertRequest(FederationMigrationExecutionRequest request) =>
            Assert.Equal(new FederationMigrationExecutionRequest(MigrationId, AdministrationProject, "frozen-atelier", "M0", "S0"), request);

        private void Record(string transport, string operation)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            dispatches.Add(operation);
        }
    }

    /// <summary>Checks the distinct project and TODO export boundaries using the shared recovery assertions.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-187 ac-DoltTodoExportPreservesNewWrites,
    /// ac-FullProjectRecoveryPreservesAllDomains, TR-MCP-FEDERATION-010/014, TEST-MCP-231/235.</remarks>
    private static void AssertRecoveryAdministration(string transport, AdministrationProbe probe)
    {
        var project = new FederationRecoveryExportRequest(AdministrationProject,
            Path.GetFullPath("phase7-project-export").Replace('\\', '/'));
        var todos = project with { OutputDirectory = Path.GetFullPath("phase7-todos-export").Replace('\\', '/') };
        var main = new ExportedBranch("main", "A1", "A1-clean");
        var feature = new ExportedBranch("feature", "F1", "F1-draft");

        AssertRecovery(probe.Export(transport, project, todosOnly: false), "project", main, feature);
        ProjectRecoveryExportContract.AssertExport(probe.ReadProjectRecovery());

        AssertRecovery(probe.Export(transport, todos, todosOnly: true), "todos", main);
        TodoRecoveryExportContract.AssertExport(probe.ReadTodoRecovery());

        foreach (var missing in new[] { "memories/W1", "branches/feature" })
        {
            var failedProbe = new AdministrationProbe(missingProjectEvidence: missing);
            var denied = failedProbe.Export(transport, project, todosOnly: false);
            Assert.Equal((409, "migration_verification_failed", false),
                (denied.Typed.Status, denied.Typed.Diagnostic, denied.Typed.Retryable));
            Assert.Equal(denied.Typed, denied.Adapter);
            Assert.Null(denied.Adapter.Manifest);
            ProjectRecoveryExportContract.AssertBlocked(missing, failedProbe.ReadFailure());
        }

        static void AssertRecovery((RecoveryAdminReply Typed, RecoveryAdminReply Adapter) response,
            string mode, params ExportedBranch[] expected)
        {
            var (typed, adapter) = response;
            Assert.Equal((200, null, false), (typed.Status, typed.Diagnostic, typed.Retryable));
            Assert.Equal((typed.Status, typed.Diagnostic, typed.Retryable),
                (adapter.Status, adapter.Diagnostic, adapter.Retryable));
            var manifest = Assert.IsType<ExportManifest>(typed.Manifest);
            var adapted = Assert.IsType<ExportManifest>(adapter.Manifest);
            var operationalBoundary = mode == "project" ? "Q1" : null;
            Assert.Equal((AdministrationProject, mode, mode == "project" ? "Q1" : "Q2", OriginalSourceDigest, operationalBoundary),
                (manifest.ProjectId, manifest.Mode, manifest.Boundary, manifest.RetainedSourceSha256, manifest.OperationalBackupBoundary));
            Assert.Equal((manifest.ProjectId, manifest.Mode, manifest.Boundary, manifest.RetainedSourceSha256, manifest.OperationalBackupBoundary),
                (adapted.ProjectId, adapted.Mode, adapted.Boundary, adapted.RetainedSourceSha256, adapted.OperationalBackupBoundary));
            Assert.Equal(expected.OrderBy(branch => branch.Name, StringComparer.Ordinal),
                manifest.Branches.OrderBy(branch => branch.Name, StringComparer.Ordinal));
            Assert.Equal(manifest.Branches.OrderBy(branch => branch.Name, StringComparer.Ordinal),
                adapted.Branches.OrderBy(branch => branch.Name, StringComparer.Ordinal));
        }
    }

    private static readonly Guid AdministrationProject = new("9b69a90b-518b-4a41-b170-a214f40567ca");
    private static readonly Guid MigrationId = new("3d046ae3-0e75-44d0-b0a2-11d03edc7a34");
    private const string OriginalSourceDigest = "92C250E9E391D0AE5CA63F525D3573E42F7293104B345F142676B7EB420C9813";

    /// <summary>The approved fields observed from status and verification of the scripted seed.</summary>
    private sealed record SeedReceipt(Guid ProjectId, Guid MigrationId, string ManifestHash, string State, long Rows,
        string? TargetHead, string? VerificationHash);

    /// <summary>Normalized lifecycle reply with an official stable refusal when applicable.</summary>
    private sealed record MigrationAdminReply(int Status, SeedReceipt? Receipt, string? Diagnostic = null,
        bool Retryable = false, PendingMigration? Operation = null);

    /// <summary>Normalized migration identifier and in-progress status for the long handler acknowledgement.</summary>
    private sealed record PendingMigration(Guid MigrationId, bool InProgress);

    /// <summary>Independent observation of the completed batch and its acknowledgement after resume.</summary>
    private sealed record SeedResumeObservation(int Batch, string Row, string? Outcome, bool Pending);

    /// <summary>Independent selected source, retained source, routing and isolated target readback.</summary>
    private sealed record SeedAdminState(string SelectedSource, string RetainedSource, string RoutingProvider, string Row,
        int Rows, bool TargetWritesOpen, string TargetHead, int TargetCommits);

    /// <summary>One export branch and the captured working set.</summary>
    private sealed record ExportedBranch(string Name, string Head, string WorkingRoot);

    /// <summary>The recovery manifest fields consumed by the administrative fixture.</summary>
    private sealed record ExportManifest(Guid ProjectId, string Mode, string Boundary, string RetainedSourceSha256,
        string? OperationalBackupBoundary, IReadOnlyList<ExportedBranch> Branches);

    /// <summary>Normalized export result and any resulting verified manifest.</summary>
    private sealed record RecoveryAdminReply(int Status, ExportManifest? Manifest, string? Diagnostic = null, bool Retryable = false);

    /// <summary>Wrong migration and recovery results used to test adapter and independent state assertions.</summary>
    private enum AdministrationFault { None, WrongAttempt, StatusWrites, DuplicateOnVerify, ResumeAccepted, SwitchedRouting,
        WrongExportMode, OmittedExportBranch, UnreconciledAudit, WrongTodoAlias,
        AsyncResumeWrongId, AsyncResumeCompletedEarly, AsyncResumeWrongBatch, AsyncResumeDuplicatedRow }

    /// <summary>Scripted admin route observations with independently readable migration and recovery fixtures.</summary>
    private sealed class AdministrationProbe(AdministrationFault fault = AdministrationFault.None, string? missingProjectEvidence = null)
    {
        private SeedAdminState seedState = new("S0", "S0", "sqlite", "T1", 1,
            TargetWritesOpen: false, TargetHead: "seed-base", TargetCommits: 0);
        private SeedReceipt seedReceipt = new(AdministrationProject, MigrationId, "M0", "copied", 1, null, null);
        private SeedResumeObservation resumeObservation = new(1, "T1", null, Pending: false);
        private string? lastExport;
        private bool refusedExport;

        internal (MigrationAdminReply Typed, MigrationAdminReply Adapter) Migration(
            string transport, string operation, FederationMigrationExecutionRequest request)
        {
            AssertContext(transport, request.ProjectId);
            Assert.Equal(new FederationMigrationExecutionRequest(MigrationId, AdministrationProject, "frozen-atelier", "M0", "S0"), request);
            if (operation == "resume")
            {
                if (seedState.SelectedSource == seedState.RetainedSource)
                {
                    resumeObservation = resumeObservation with { Pending = true };
                    var accepted = new MigrationAdminReply(202, null,
                        Operation: new PendingMigration(request.MigrationId, InProgress: true));
                    var asyncAdapter = fault switch
                    {
                        AdministrationFault.AsyncResumeWrongId => accepted with
                            { Operation = new PendingMigration(Guid.Empty, InProgress: true) },
                        AdministrationFault.AsyncResumeCompletedEarly => accepted with
                            { Status = 200, Receipt = seedReceipt, Operation = null },
                        _ => accepted,
                    };
                    return (accepted, asyncAdapter);
                }

                Assert.Equal("S1", seedState.SelectedSource);
                if (fault == AdministrationFault.SwitchedRouting)
                    seedState = seedState with { RoutingProvider = "dolt", TargetWritesOpen = true };
                var refused = new MigrationAdminReply(409, null, "migration_source_changed");
                var adapted = fault == AdministrationFault.ResumeAccepted ? new MigrationAdminReply(200, seedReceipt) : refused;
                return (refused, adapted);
            }

            Assert.Contains(operation, new[] { "status", "verify" });
            if (operation == "verify")
            {
                seedReceipt = seedReceipt with { State = "verified", TargetHead = "C0", VerificationHash = "verified-digest" };
                seedState = seedState with { TargetHead = "C0", TargetCommits = 1 };
                if (fault == AdministrationFault.DuplicateOnVerify)
                    seedState = seedState with { Rows = 2 };
            }
            else if (fault == AdministrationFault.StatusWrites)
                seedState = seedState with { Rows = 2 };

            var typed = new MigrationAdminReply(200, seedReceipt);
            var adapter = fault == AdministrationFault.WrongAttempt
                ? typed with { Receipt = seedReceipt with { MigrationId = Guid.Empty } }
                : typed;
            return (typed, adapter);
        }

        internal SeedResumeObservation ReadResume() => resumeObservation;

        internal void FinishResume()
        {
            Assert.True(resumeObservation.Pending);
            resumeObservation = resumeObservation with { Outcome = "already_applied", Pending = false };
            if (fault == AdministrationFault.AsyncResumeWrongBatch)
                resumeObservation = resumeObservation with { Batch = 2 };
            if (fault == AdministrationFault.AsyncResumeDuplicatedRow)
                seedState = seedState with { Rows = seedState.Rows + 1 };
        }

        internal SeedAdminState ReadSeedState() => seedState;

        internal void ReplaceSelectedSource() => seedState = seedState with { SelectedSource = "S1" };

        internal (RecoveryAdminReply Typed, RecoveryAdminReply Adapter) Export(
            string transport, FederationRecoveryExportRequest request, bool todosOnly)
        {
            AssertContext(transport, request.ProjectId);
            Assert.Equal(todosOnly ? "phase7-todos-export" : "phase7-project-export", Path.GetFileName(request.OutputDirectory));
            if (!todosOnly && missingProjectEvidence is not null)
            {
                refusedExport = true;
                var failed = new RecoveryAdminReply(409, null, "migration_verification_failed");
                return (failed, failed);
            }

            lastExport = todosOnly ? "todos" : "project";
            var main = new ExportedBranch("main", "A1", "A1-clean");
            var feature = new ExportedBranch("feature", "F1", "F1-draft");
            var manifest = new ExportManifest(AdministrationProject, lastExport, todosOnly ? "Q2" : "Q1", OriginalSourceDigest,
                todosOnly ? null : "Q1", todosOnly ? [main] : [main, feature]);
            var result = new RecoveryAdminReply(200, manifest);
            var adapter = fault switch
            {
                AdministrationFault.WrongExportMode => result with { Manifest = manifest with { Mode = "todos" } },
                AdministrationFault.OmittedExportBranch => result with { Manifest = manifest with { Branches = [main] } },
                _ => result,
            };
            return (result, adapter);
        }

        internal ProjectRecoveryReadback ReadProjectRecovery()
        {
            Assert.Equal("project", lastExport);
            return new(["main", "feature"], ["A1", "F1"],
                ["todos", "requirements", "use-cases", "memories", "portable-settings", "promoted-sessions", "aliases"],
                "draft", "Q1", "Q1", true, fault != AdministrationFault.UnreconciledAudit, 0, false);
        }

        internal TodoRecoveryReadback ReadTodoRecovery()
        {
            Assert.Equal("todos", lastExport);
            return new("T2", "T2", fault == AdministrationFault.WrongTodoAlias ? "T1" : "T2",
                OriginalSourceDigest, OriginalSourceDigest, true, true, true);
        }

        internal RecoveryRefusal ReadFailure()
        {
            Assert.True(refusedExport);
            return new("migration_verification_failed", Assert.IsType<string>(missingProjectEvidence), false, 0);
        }

        private static void AssertContext(string transport, Guid project)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(AdministrationProject, project);
        }
    }


    /// <summary>Checks malformed and unsupported requests and retains the normalized mock traces.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-187 ac-SeedPhaseRejectsJoin, TR-MCP-FEDERATION-010/014, TEST-MCP-231/235.</remarks>
    private static void AssertRejectionScenarios(string transport, bool migration)
    {
        var scenarios = migration
            ? new[] { RejectionScenario.UnsupportedJoin }
            : new[] { RejectionScenario.MissingRequestId, RejectionScenario.MissingExpectedHead, RejectionScenario.UnsupportedVersion };
        var output = Assert.IsAssignableFrom<ITestOutputHelper>(TestContext.Current.TestOutputHelper);
        foreach (var scenario in scenarios)
        {
            var trace = AssertTypedRejection(transport, scenario, RejectionFault.None);
            output.WriteLine("FEDERATION_MOCK_TRACE " + JsonSerializer.Serialize(trace, TraceJsonOptions));
            foreach (var fault in Enum.GetValues<RejectionFault>())
            {
                if (fault != RejectionFault.None)
                    Assert.ThrowsAny<XunitException>(() => AssertTypedRejection(transport, scenario, fault));
            }
        }
    }

    /// <summary>Verifies one full rejection envelope and independent mutation and fallback counters.</summary>
    private static RejectionTrace AssertTypedRejection(string transport, RejectionScenario scenario, RejectionFault fault)
    {
        var migration = scenario == RejectionScenario.UnsupportedJoin;
        var requestId = scenario is RejectionScenario.MissingRequestId or RejectionScenario.UnsupportedJoin
            ? (Guid?)null : RejectedRequest;
        var branch = migration ? null : "main";
        object body = migration
            ? new FederationMigrationPlanRequest(MigrationId, AdministrationProject, "frozen-atelier", "join")
            : new MalformedCommitBody(requestId, scenario == RejectionScenario.MissingExpectedHead ? null : CommitHeadFixture,
                WorkingSetFixture, 5, "agent-A", "fixture commit");
        var restPath = transport == "rest" ? migration
            ? "/qbrainai/federation/migration/plan"
            : $"/qbrainai/federation/projects/{AdministrationProject:D}/branches/main/commits"
            : null;
        var request = new RejectionRequest(migration ? "migration.plan" : "commit",
            scenario == RejectionScenario.UnsupportedVersion ? 2 : 1, "session-A", AdministrationProject, branch,
            restPath is null ? null : "POST", restPath, body);
        var (status, code) = scenario switch
        {
            RejectionScenario.MissingRequestId or RejectionScenario.MissingExpectedHead => (400, "invalid_request"),
            RejectionScenario.UnsupportedVersion => (409, "unsupported_contract"),
            RejectionScenario.UnsupportedJoin => (501, "unsupported_capability"),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        var trace = new RejectionProbe(fault).Invoke(transport, scenario, request);
        var response = trace.TypedResponse;
        Assert.False(string.IsNullOrWhiteSpace(response.Message));
        Assert.Equal(new RejectionEnvelope(status, 1, code, response.Message, requestId, AdministrationProject, branch,
            Retryable: false, Details: null), response);
        Assert.Equal(response, trace.AdapterResponse);
        Assert.Equal(request, trace.Request);
        Assert.Equal(new RejectionEffects("C0", "C0", "sqlite", 0, 0, 0, 0), trace.Effects);
        return trace;
    }

    private static readonly Guid RejectedRequest = new("ff359588-1d31-411a-9e34-877ea741ce55");
    private const string CommitHeadFixture = "a672b04d48f04564a09de709f4109bb8";
    private const string WorkingSetFixture = "b1746515f45e464c8a845a514730a970";
    private static readonly JsonSerializerOptions TraceJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter<RejectionScenario>(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Canonical operation scenarios driven through the existing commit and migration cases.</summary>
    private enum RejectionScenario { MissingRequestId, MissingExpectedHead, UnsupportedVersion, UnsupportedJoin }

    /// <summary>Discriminators for canonical status, request context and protected side effects.</summary>
    private enum RejectionFault { None, WrongStatus, WrongCode, WrongRequest, WrongProject, WrongVersion,
        MissingMessage, DroppedBranchContext, Retryable, HiddenMutation, ShellFallback, SqlFallback }

    /// <summary>Commit body permitting a particular required property to be omitted in a scripted request.</summary>
    private sealed record MalformedCommitBody(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? RequestId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedHead,
        string ExpectedWorkingSet, long LeaseFence, string Author, string Message);

    /// <summary>Normalized request and the existing route when the selected transport is REST.</summary>
    private sealed record RejectionRequest(string Operation, int NegotiatedVersion, string SessionId, Guid ProjectId,
        string? Branch, string? HttpMethod, string? HttpPath, object Body);

    /// <summary>Stable normalized error returned by the scripted typed and adapter boundaries.</summary>
    private sealed record RejectionEnvelope(int Status, int ContractVersion, string Code, string Message, Guid? RequestId,
        Guid ProjectId, string? Branch, bool Retryable, string? Details);

    /// <summary>Independent protected refs, routing, write counters, and forbidden dispatch counters.</summary>
    private sealed record RejectionEffects(string LocalHead, string PublishedHead, string Provider, int Commits,
        int MigrationWrites, int ShellFallbacks, int SqlFallbacks);

    /// <summary>Full mock input, normalized typed and adapter outputs and protected-state observations.</summary>
    private sealed record RejectionTrace(string Transport, RejectionScenario Scenario, RejectionRequest Request,
        RejectionEnvelope TypedResponse, RejectionEnvelope AdapterResponse, RejectionEffects Effects);

    /// <summary>Supplies the planned rejection independently of the assertions and varies one observation at a time.</summary>
    private sealed class RejectionProbe(RejectionFault fault)
    {
        internal RejectionTrace Invoke(string transport, RejectionScenario scenario, RejectionRequest request)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(AdministrationProject, request.ProjectId);
            Assert.Equal("session-A", request.SessionId);
            Assert.Equal(transport == "rest", request.HttpPath is not null);
            Guid? requestId = null;
            string? branch = null;
            var status = 400;
            var code = "invalid_request";

            if (request.Body is MalformedCommitBody commit)
            {
                Assert.Equal("commit", request.Operation);
                Assert.Equal("main", request.Branch);
                Assert.Equal(WorkingSetFixture, commit.ExpectedWorkingSet);
                Assert.Equal(5, commit.LeaseFence);
                Assert.Equal("agent-A", commit.Author);
                Assert.Equal("fixture commit", commit.Message);
                Assert.Equal(scenario == RejectionScenario.MissingRequestId ? (Guid?)null : RejectedRequest, commit.RequestId);
                Assert.Equal(scenario == RejectionScenario.MissingExpectedHead ? null : CommitHeadFixture, commit.ExpectedHead);
                Assert.Equal(scenario == RejectionScenario.UnsupportedVersion ? 2 : 1, request.NegotiatedVersion);
                requestId = commit.RequestId;
                branch = "main";
                if (request.NegotiatedVersion != 1)
                {
                    status = 409;
                    code = "unsupported_contract";
                }
            }
            else
            {
                Assert.Equal("migration.plan", request.Operation);
                Assert.Null(request.Branch);
                Assert.Equal(1, request.NegotiatedVersion);
                Assert.Equal(new FederationMigrationPlanRequest(MigrationId, AdministrationProject, "frozen-atelier", "join"),
                    Assert.IsType<FederationMigrationPlanRequest>(request.Body));
                status = 501;
                code = "unsupported_capability";
            }

            var typed = new RejectionEnvelope(status, 1, code, "The requested Federation operation could not complete.",
                requestId, request.ProjectId, branch, Retryable: false, Details: null);
            var adapter = fault switch
            {
                RejectionFault.WrongStatus => typed with { Status = 200 },
                RejectionFault.WrongCode => typed with { Code = "remote_unavailable" },
                RejectionFault.WrongRequest => typed with { RequestId = Guid.Empty },
                RejectionFault.WrongProject => typed with { ProjectId = Guid.Empty },
                RejectionFault.WrongVersion => typed with { ContractVersion = 2 },
                RejectionFault.MissingMessage => typed with { Message = string.Empty },
                RejectionFault.DroppedBranchContext => typed with { Branch = branch is null ? "main" : null },
                RejectionFault.Retryable => typed with { Retryable = true },
                _ => typed,
            };
            var effects = new RejectionEffects("C0", "C0", "sqlite",
                fault == RejectionFault.HiddenMutation && branch is not null ? 1 : 0,
                fault == RejectionFault.HiddenMutation && branch is null ? 1 : 0,
                fault == RejectionFault.ShellFallback ? 1 : 0,
                fault == RejectionFault.SqlFallback ? 1 : 0);
            return new RejectionTrace(transport, scenario, request, typed, adapter, effects);
        }
    }


    internal static async Task VerifyAsync(string transport, string operation, IWorkflowProbe probe)
    {
        var fixture = operation switch
        {
            "commit" => new WorkflowInput(operation, "R1", "Atlas", "main", "session-A", "C0", "C0"),
            "commit-replay" => new WorkflowInput(operation, "R1", "Atlas", "main", "session-A", "C0", "C0"),
            "conflict" => new WorkflowInput(operation, "R2", "Atlas", "main", "session-A", "B1", "A1"),
            "migration" => new WorkflowInput(operation, "R3", "Atlas", "join", "session-A", "J1", "C0"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        var observed = await probe.InvokeAsync(transport, fixture).ConfigureAwait(true);
        Assert.Equal(fixture.RequestId, observed.Typed.RequestId);
        Assert.Equal(fixture.Project, observed.Typed.Project);
        Assert.Equal(fixture.Branch, observed.Typed.Branch);
        Assert.Equal("agent-A", observed.Typed.AuditAgent);
        Assert.Equal(fixture.Session, observed.ResolvedSession);
        Assert.Equal(1, observed.Typed.ContractVersion);
        Assert.False(observed.Typed.Retryable);
        Assert.Equal(observed.Typed, observed.Adapter);
        var expectedAudit = new WorkflowAuditIdentity(fixture.RequestId, fixture.Project, fixture.Branch, "agent-A");
        Assert.Equal(expectedAudit, observed.TypedAudit);
        Assert.Equal(expectedAudit, observed.AdapterAudit);
        Assert.Equal(operation == "commit" ? 1 : 0, observed.Commits);
        Assert.Equal(0, observed.ShellFallbacks);
        Assert.Equal(0, observed.SqlFallbacks);

        switch (operation)
        {
            case "commit":
            case "commit-replay":
                Assert.Equal(operation == "commit" ? 201 : 200, observed.Typed.Status);
                Assert.Equal("A1", observed.Typed.AcceptedHead);
                Assert.Equal("receipt-1", observed.Typed.Receipt);
                break;
            case "conflict":
                Assert.Equal(409, observed.Typed.Status);
                Assert.Equal("stale_review", observed.Typed.Diagnostic);
                Assert.Equal("B1", observed.Typed.AcceptedHead);
                break;
            case "migration":
                Assert.Equal(409, observed.Typed.Status);
                Assert.Equal("migration_verification_failed", observed.Typed.Diagnostic);
                Assert.Equal("C0", observed.Typed.AcceptedHead);
                break;
        }
    }

    /// <summary>Invokes both typed and adapter routes and independently inspects side effects.</summary>
    internal interface IWorkflowProbe
    {
        Task<WorkflowObservation> InvokeAsync(string transport, WorkflowInput input);
    }

    internal sealed record WorkflowInput(string Operation, string RequestId, string Project, string Branch, string Session,
        string ExpectedLocalHead, string ExpectedIncomingHead);

    internal sealed record WorkflowResult(string RequestId, string Project, string Branch, string AuditAgent, int Status,
        string? Diagnostic, string AcceptedHead, string? Receipt, int ContractVersion = 1, bool Retryable = false);

    /// <summary>Identifies the agent on the independently observed audit entry for a scoped operation.</summary>
    /// <remarks>2026-12-19: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    internal sealed record WorkflowAuditIdentity(string RequestId, string Project, string Branch, string Agent);

    internal sealed record WorkflowObservation(WorkflowResult Typed, WorkflowResult Adapter,
        string ResolvedSession, int Commits, int ShellFallbacks, int SqlFallbacks,
        WorkflowAuditIdentity TypedAudit, WorkflowAuditIdentity? AdapterAudit);

    /// <summary>Supplies scripted typed and adapter observations and independently varies the adapter result.</summary>
    internal sealed class ScriptedWorkflow(string? fault = null) : IWorkflowProbe
    {
        public Task<WorkflowObservation> InvokeAsync(string transport, WorkflowInput input)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal("Atlas", input.Project);
            Assert.Equal("session-A", input.Session);
            var expected = input.Operation switch
            {
                "commit" => new WorkflowInput("commit", "R1", "Atlas", "main", "session-A", "C0", "C0"),
                "commit-replay" => new WorkflowInput("commit-replay", "R1", "Atlas", "main", "session-A", "C0", "C0"),
                "conflict" => new WorkflowInput("conflict", "R2", "Atlas", "main", "session-A", "B1", "A1"),
                "migration" => new WorkflowInput("migration", "R3", "Atlas", "join", "session-A", "J1", "C0"),
                _ => throw new ArgumentOutOfRangeException(nameof(input)),
            };
            Assert.Equal(expected, input);
            var typed = input.Operation switch
            {
                "commit" => new WorkflowResult("R1", "Atlas", "main", "agent-A", 201, null, "A1", "receipt-1"),
                "commit-replay" => new WorkflowResult("R1", "Atlas", "main", "agent-A", 200, null, "A1", "receipt-1"),
                "conflict" => new WorkflowResult("R2", "Atlas", "main", "agent-A", 409, "stale_review", "B1", null),
                "migration" => new WorkflowResult("R3", "Atlas", "join", "agent-A", 409, "migration_verification_failed", "C0", null),
                _ => throw new ArgumentOutOfRangeException(nameof(input)),
            };
            typed = fault switch
            {
                "both-wrong-version" => typed with { ContractVersion = 2 },
                "both-retryable" => typed with { Retryable = true },
                "both-wrong-status" => typed with { Status = input.Operation == "commit" ? 200 : 201 },
                _ => typed,
            };
            var adapter = fault switch
            {
                "wrong-head" => typed with { AcceptedHead = "C0" },
                "wrong-status" => typed with { Status = 200 },
                "wrong-diagnostic" => typed with { Diagnostic = "lease_lost" },
                "wrong-agent" => typed with { AuditAgent = "agent-B" },
                "wrong-request" => typed with { RequestId = "R9" },
                "wrong-branch" => typed with { Branch = "feature" },
                "wrong-receipt" => typed with { Receipt = null },
                _ => typed,
            };
            var commits = input.Operation == "commit" || fault == "extra-mutation" ? 1 : 0;
            var resolvedSession = fault == "wrong-session" ? "session-B" : "session-A";
            var typedAudit = new WorkflowAuditIdentity(expected.RequestId, expected.Project, expected.Branch, "agent-A");
            var adapterAudit = fault switch
            {
                "wrong-audit-agent" => typedAudit with { Agent = "agent-B" },
                "wrong-audit-request" => typedAudit with { RequestId = "R9" },
                "missing-audit" => null,
                _ => typedAudit,
            };
            return Task.FromResult(new WorkflowObservation(typed, adapter, resolvedSession, commits,
                ShellFallbacks: 0, SqlFallbacks: 0, typedAudit, adapterAudit));
        }
    }
}
