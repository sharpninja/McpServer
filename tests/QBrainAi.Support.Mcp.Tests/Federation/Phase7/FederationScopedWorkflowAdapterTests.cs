using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit.Sdk;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase4.FederationBranchContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Checks normalized REST, MCP, and REPL results for authorization, control, and audit workflows.</summary>
/// <remarks>
/// 2026-12-11: TASK-FEDPH7-002, TR-MCP-FEDERATION-010, TEST-MCP-231,
/// FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-179 ac-PollReadDoesNotAcknowledge
/// and ac-AckOldGenerationPreservesNewRequest. Add scripted adapter controls for scoped enrollment,
/// synchronization generation fences, durable acknowledgement, and audit and reservation replay.
/// 2026-12-11: Exercise the approved capability discovery response before enrollment on every adapter.
/// 2026-12-11: FR-MCP-183 ac-EveryPluginUsesSameContract and ac-StaleBranchReportedNotDeleted,
/// TR-MCP-FEDERATION-010, TEST-MCP-231. Check scoped selection and independent state in status, diff and history.
/// 2026-12-11: FR-MCP-181 ac-PluginRecoveryControls and FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-008/010, TEST-MCP-229/231. Read back durable cancellation of remaining work.
/// 2026-12-11: FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-004/010, TEST-MCP-225/231. Check branch list, create, and stale merge without ref changes.
/// 2026-12-11: FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent and FR-MCP-182 ac-SimultaneousHumanIdReservation,
/// TR-MCP-FEDERATION-009/010/011, TEST-MCP-230/231/232. Read durable audit receipts and the original reservation.
/// 2026-12-11: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-184 ac-AuditRetryIdempotent, TR-MCP-AUDIT-004,
/// TR-MCP-FEDERATION-010/011, TEST-MCP-231/232. Check audit pending status and read back atomic batch refusal.
/// 2026-12-11: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch,
/// TR-MCP-FEDERATION-010/013, TEST-MCP-231/234. Preserve all local branches through readiness and attestation checks.
/// 2026-12-11: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010, TEST-MCP-231.
/// Assert the full approved normalized status field set and distinguish each additional field.
/// </remarks>
public sealed class FederationScopedWorkflowAdapterTests
{
    private const string Project = "Atlas";
    private const string Node = "A";
    private const string Branch = "main";
    private const string Agent = "agent-A";
    private const string FeatureBranch = "feature/search";
    private const string Session = "session-A";
    private static readonly Guid Request = new("727d7fd7-3580-4a68-86bd-a981dee1dbb0");
    private static readonly Guid ProjectId = new("b7f84dce-0a4e-492f-9635-e07710bac8f0");
    private static readonly Guid CancelRequest = new("6ab1f4da-cdd8-4a1a-80c0-90f432206200");
    private static readonly Guid MergeRequest = new("1c96d47c-34f7-4f30-81c7-0977b8150a42");
    private static readonly Guid ShareRequest = new("dd756c57-e335-4b90-aeb5-640620a7116e");
    private static readonly Guid FreshMergeRequest = new("db983e6a-00f9-484f-8672-9d6bd501c447");
    private static readonly DateTimeOffset OlderObservation = new(2026, 12, 8, 13, 0, 0, TimeSpan.Zero);

    private static readonly Guid AuditEventId = new("feb3e481-3b56-4cb9-9a31-e47cd4a4370f");
    private static readonly Guid ChangedAuditRequest = new("ce94da5d-31b7-4cc7-b0f6-e34d99461b1d");
    private static readonly Guid LosingReservationRequest = new("5e200e97-ca44-47ac-8084-e5dc24873bfb");
    private static readonly Guid ReservationId = new("a67cc663-161f-4fc8-8929-6dcb1a2e4025");
    private static readonly DateTimeOffset AuditReceivedUtc = new(2026, 12, 8, 13, 5, 0, TimeSpan.Zero);
    private const string AuditPayloadHash = "92C250E9E391D0AE5CA63F525D3573E42F7293104B345F142676B7EB420C9813";
    private const string ChangedAuditPayloadHash = "D58A6F7CAC06DCC034A21F1B3655EF3AF757567B8C7CFAB3ECF1E5E5197A590D";
    private static readonly Guid SecondAuditEventId = new("72b1c7a1-f0f2-4c04-be9b-9d9ef669c636");
    private static readonly Guid WrongScopeBatchId = new("9aa94b28-e025-4e49-855f-f54cf7e739a3");
    private static readonly Guid MalformedBatchId = new("38559dd9-93b3-4081-b9cc-0c211ea4ebcb");

    /// <summary>Enumerates each independent workflow on the three planned transports.</summary>
    public static TheoryData<string, string> TransportCases { get; } = BuildTransportCases();

    /// <summary>Applies the same contract criteria after each adapter's normalization boundary.</summary>
    /// <param name="transport">Planned adapter under test.</param>
    /// <param name="workflow">Named scoped workflow.</param>
    [Theory]
    [MemberData(nameof(TransportCases))]
    public async Task ScopedWorkflowMatchesTypedContract(string transport, string workflow)
    {
        var adapter = new ScriptedAdapter();
        if (workflow == "enroll")
        {
            await AssertCapabilitiesAsync(transport, adapter);
            await Assert.ThrowsAnyAsync<XunitException>(() =>
                AssertCapabilitiesAsync(transport, new ScriptedAdapter("unsupported-capability-version")));
            await Assert.ThrowsAnyAsync<XunitException>(() =>
                AssertCapabilitiesAsync(transport, new ScriptedAdapter("dropped-read-capability")));
        }

        if (workflow == "poll")
        {
            await AssertProjectViewsAsync(transport, new ScriptedAdapter());
            AssertBranchLifecycle(transport, new BranchLifecycleProbe());
            foreach (var fault in Enum.GetValues<BranchFault>())
            {
                if (fault != BranchFault.None)
                    Assert.ThrowsAny<XunitException>(() => AssertBranchLifecycle(transport, new BranchLifecycleProbe(fault)));
            }
            foreach (var fault in Enum.GetValues<ProjectViewFault>())
            {
                if (fault != ProjectViewFault.None)
                    await Assert.ThrowsAnyAsync<XunitException>(() =>
                        AssertProjectViewsAsync(transport, new ScriptedAdapter(viewFault: fault)));
            }
        }

        await VerifyAsync(transport, workflow, adapter);

        if (workflow == "publication")
        {
            await AssertSyncRecoveryAsync(transport, new ScriptedAdapter());
            foreach (var fault in Enum.GetValues<SyncFault>())
            {
                if (fault != SyncFault.None)
                    await Assert.ThrowsAnyAsync<XunitException>(() =>
                        AssertSyncRecoveryAsync(transport, new ScriptedAdapter(syncFault: fault)));
            }
        }

        if (workflow == "audit-replay")
        {
            AssertAuditDelivery(transport, new AuditDeliveryProbe());
            foreach (var fault in Enum.GetValues<AuditFault>())
            {
                if (fault != AuditFault.None)
                    Assert.ThrowsAny<XunitException>(() => AssertAuditDelivery(transport, new AuditDeliveryProbe(fault)));
            }

            AssertAuditBatchAtomicity(transport, new AuditBatchProbe());
            foreach (var fault in Enum.GetValues<AuditBatchFault>())
            {
                if (fault != AuditBatchFault.None)
                    Assert.ThrowsAny<XunitException>(() => AssertAuditBatchAtomicity(transport, new AuditBatchProbe(fault)));
            }
        }

        if (workflow == "reserve-conflict")
        {
            AssertReservationReplay(transport, new ReservationProbe());
            foreach (var fault in Enum.GetValues<ReservationFault>())
            {
                if (fault != ReservationFault.None)
                    Assert.ThrowsAny<XunitException>(() => AssertReservationReplay(transport, new ReservationProbe(fault)));
            }
        }

        if (workflow == "maintenance")
        {
            AssertMaintenanceReadiness(transport);
            foreach (var fault in Enum.GetValues<MaintenanceFault>())
            {
                if (fault != MaintenanceFault.None)
                    Assert.ThrowsAny<XunitException>(() => AssertMaintenanceReadiness(transport, fault));
            }
        }
    }

    /// <summary>Proves that adapter disagreement and shared incorrect behavior are both rejected.</summary>
    /// <param name="transport">Planned adapter under test.</param>
    /// <param name="workflow">Named scoped workflow.</param>
    /// <param name="fault">One invalid observation.</param>
    [Theory]
    [InlineData("rest", "enroll", "wrong-owner")]
    [InlineData("mcp", "enroll-replay", "changed-enrollment")]
    [InlineData("repl", "publication", "publication-not-durable")]
    [InlineData("rest", "publication", "wrong-receipt")]
    [InlineData("mcp", "poll", "poll-acknowledged")]
    [InlineData("repl", "poll", "wrong-subscription")]
    [InlineData("rest", "report", "new-request-cleared")]
    [InlineData("mcp", "report-stale", "stale-accepted")]
    [InlineData("repl", "report-stale", "retryable")]
    [InlineData("rest", "audit-replay", "duplicate-audit")]
    [InlineData("mcp", "audit-replay", "wrong-audit-hash")]
    [InlineData("repl", "reserve-conflict", "stolen-reservation")]
    [InlineData("rest", "maintenance", "binary-swapped")]
    [InlineData("mcp", "maintenance", "fallback")]
    [InlineData("repl", "report", "wrong-project")]
    public Task IncorrectScopedWorkflowIsRejected(string transport, string workflow, string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() => VerifyAsync(transport, workflow, new ScriptedAdapter(fault)));

    private static TheoryData<string, string> BuildTransportCases()
    {
        var result = new TheoryData<string, string>();
        string[] workflows =
        [
            "enroll", "enroll-replay", "publication", "poll", "report", "report-stale",
            "audit-replay", "reserve-conflict", "maintenance",
        ];
        foreach (var transport in new[] { "rest", "mcp", "repl" })
        {
            foreach (var workflow in workflows)
            {
                result.Add(transport, workflow);
            }
        }

        return result;
    }

    /// <summary>Checks the read-only discovery response before selecting a project or performing enrollment.</summary>
    private static async Task AssertCapabilitiesAsync(string transport, IScopedAdapter adapter)
    {
        var observation = await adapter.ReadCapabilitiesAsync(transport).ConfigureAwait(true);
        Assert.Equal(200, observation.Typed.Status);
        Assert.Equal(1, observation.Typed.Version);
        Assert.Equal("read", Assert.Single(observation.Typed.Capabilities));
        Assert.Equal(observation.Typed.Status, observation.Adapter.Status);
        Assert.Equal(observation.Typed.Version, observation.Adapter.Version);
        Assert.Equal<string>(observation.Typed.Capabilities, observation.Adapter.Capabilities);
        Assert.Equal(0, observation.FallbackCalls);
    }

    /// <summary>Checks the selected session and three read-only views against the same scoped native history.</summary>
    private static async Task AssertProjectViewsAsync(string transport, IScopedAdapter adapter)
    {
        var selection = new ProjectViewInput(ProjectView.Select, ProjectId, FeatureBranch, Session, Request);
        await AssertViewAsync(selection, new SelectedBranch(Session, "A1"));
        await AssertViewAsync(selection with { Operation = ProjectView.Status, RequestId = null },
            new ProjectStatus("A1", "C0", OlderObservation, Dirty: true, Stale: true, Ahead: 1, Behind: 2,
                PublicationState: "committed_locally", IncomingTarget: "H2", Connected: false, ReviewCount: 2,
                OldestReviewAgeSeconds: 900, WaitingLocalWorkAgeSeconds: 120, AuditPendingCount: 3,
                HubEpoch: new Guid("66d919f5-0132-4105-99a3-2daaf5f7bd6b"), WorkerEpoch: 8));
        await AssertViewAsync(selection with { Operation = ProjectView.Diff, RequestId = null, From = "C0", To = "A1" },
            new ProjectDiff("TodoItems", "T1", "draft before commit", "published candidate"));
        await AssertViewAsync(selection with { Operation = ProjectView.History, RequestId = null, Count = 1 },
            new ProjectHistory("A1", "C0", Agent));

        async Task AssertViewAsync(ProjectViewInput input, Payload expectedPayload)
        {
            var observation = await adapter.ObserveProjectViewAsync(transport, input).ConfigureAwait(true);
            Assert.Equal(new ProjectViewReply(200, 1, ProjectId, FeatureBranch, expectedPayload), observation.Typed);
            Assert.Equal(observation.Typed, observation.Adapter);
            Assert.Equal(new ProjectViewState(FeatureBranch, Branch, "A1", "C0", "draft-T2", 2, 0), observation.State);
        }
    }

    /// <summary>Follows the scheduled operation through a lost reply, lookup, cancellation and durable readback.</summary>
    private static async Task AssertSyncRecoveryAsync(string transport, IScopedAdapter adapter)
    {
        var schedule = new SyncInput(SyncAction.Schedule, ProjectId, Branch, RequestId: Request);
        var queued = await AssertOperationAsync(schedule, null, null, cancelled: false);
        var lookup = schedule with { Action = SyncAction.Status, OperationId = queued.OperationId, RequestId = null };
        await AssertOperationAsync(lookup, "A1", "publication-1", cancelled: false);
        await AssertOperationAsync(lookup with { Action = SyncAction.Cancel, RequestId = CancelRequest },
            "A1", "publication-1", cancelled: true);
        await AssertOperationAsync(lookup, "A1", "publication-1", cancelled: true);

        async Task<SyncReply> AssertOperationAsync(SyncInput input, string? head, string? receipt, bool cancelled)
        {
            var observed = await adapter.ObserveSyncAsync(transport, input).ConfigureAwait(true);
            Assert.Equal(new SyncReply("sync-1", ProjectId, Branch, head, receipt, cancelled, RolledBack: false), observed.Typed);
            Assert.Equal(observed.Typed, observed.Adapter);
            Assert.Equal(new SyncState("A1", "publication-1", cancelled, NewCommits: 0, FallbackCalls: 0), observed.Durable);
            return observed.Adapter;
        }
    }

    /// <summary>Checks branch discovery, creation, feature sharing and expected-head merges.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-177 ac-BranchMergeRequiresExpectedHeads,
    /// ac-FeaturePublicationLeavesMainUnchanged, TR-MCP-FEDERATION-004/010, TEST-MCP-225/231.
    /// Inspect refs and history after sharing, rejection and fresh merge.</remarks>
    private static void AssertBranchLifecycle(string transport, BranchLifecycleProbe probe)
    {
        var main = new BranchListItem("main", "C0", Dirty: false, PublishedHead: "C0");
        AssertBranches(main);

        var created = probe.Create(transport, ProjectId, Request, "main", "feature/search", "C0");
        Assert.Equal(new BranchLifecycleReply(201, 1, "feature/search", "C0"), created.Typed);
        Assert.Equal(created.Typed, created.Adapter);
        AssertBranches(new BranchListItem("feature/search", "C0", Dirty: false, PublishedHead: null), main);

        probe.AdvanceFeature("F1");
        var shared = probe.Share(transport, ProjectId, ShareRequest, FeatureBranch, "F1");
        Assert.Equal(new BranchLifecycleReply(200, 1, FeatureBranch, "F1"), shared.Typed);
        Assert.Equal(shared.Typed, shared.Adapter);
        Assert.Equal(new BranchContractState("C0", "C0", "F1", "F1", null, 0), probe.ReadState());
        AssertBranches(new BranchListItem(FeatureBranch, "F1", Dirty: false, PublishedHead: "F1"), main);

        var preview = new BranchMergeHeads(
            Assert.Single(probe.List(transport, ProjectId).Adapter.Items, item => item.Name == "main").Head,
            Assert.Single(probe.List(transport, ProjectId).Adapter.Items, item => item.Name == "feature/search").Head);
        Assert.Equal(new BranchMergeHeads("C0", "F1"), preview);
        probe.AdvanceFeature("F2");
        var before = probe.ReadState();
        Assert.Equal(new BranchContractState("C0", "C0", "F2", "F1", null, 0), before);

        var merged = probe.Merge(transport, ProjectId, MergeRequest, "feature/search", "main", preview);
        Assert.Equal(new BranchLifecycleReply(409, 1, "main", null, "head_changed"), merged.Typed);
        Assert.Equal(merged.Typed, merged.Adapter);
        Assert.Equal(before, probe.ReadState());
        AssertBranches(new BranchListItem(FeatureBranch, "F2", Dirty: false, PublishedHead: "F1"), main);

        var refreshed = new BranchMergeHeads(
            Assert.Single(probe.List(transport, ProjectId).Adapter.Items, item => item.Name == Branch).Head,
            Assert.Single(probe.List(transport, ProjectId).Adapter.Items, item => item.Name == FeatureBranch).Head);
        Assert.Equal(new BranchMergeHeads("C0", "F2"), refreshed);
        var newMerge = probe.Merge(transport, ProjectId, FreshMergeRequest, FeatureBranch, Branch, refreshed);
        Assert.Equal(new BranchLifecycleReply(201, 1, Branch, "M1"), newMerge.Typed);
        Assert.Equal(newMerge.Typed, newMerge.Adapter);
        Assert.Equal(new BranchContractState("M1", "C0", "F2", "F1", null, 1), probe.ReadState());
        Assert.Equal(new BranchMergeHeads("C0", "F2"), probe.ReadMergeParents());
        AssertBranches(new BranchListItem(FeatureBranch, "F2", Dirty: false, PublishedHead: "F1"),
            main with { Head = "M1" });

        void AssertBranches(params BranchListItem[] expected)
        {
            var (typed, adapter) = probe.List(transport, ProjectId);
            Assert.Equal(200, typed.Status);
            Assert.Equal(typed.Status, adapter.Status);
            Assert.Equal(1, typed.Version);
            Assert.Equal(typed.Version, adapter.Version);
            Assert.Equal(expected.OrderBy(item => item.Name, StringComparer.Ordinal),
                typed.Items.OrderBy(item => item.Name, StringComparer.Ordinal));
            Assert.Equal(typed.Items.OrderBy(item => item.Name, StringComparer.Ordinal),
                adapter.Items.OrderBy(item => item.Name, StringComparer.Ordinal));
        }
    }

    /// <summary>One branch and its observed local and published head.</summary>
    private sealed record BranchListItem(string Name, string Head, bool Dirty, string? PublishedHead);

    /// <summary>Normalized branch list with status and contract version.</summary>
    private sealed record BranchListReply(int Status, int Version, BranchListItem[] Items);

    /// <summary>Normalized branch mutation and stale-head diagnostic.</summary>
    private sealed record BranchLifecycleReply(int Status, int Version, string Branch, string? Head,
        string? Diagnostic = null, bool Retryable = false);

    /// <summary>Incorrect fixtures for branch list, create, and merge handling.</summary>
    private enum BranchFault
    {
        None, MissingListItem, WrongCreatedHead, RetryableMerge, ChangedPublicRef, CreatedMergeCommit,
        WrongSharedHead, PublishedMainOnShare, WrongFreshMergeStatus, WrongMergeParents,
    }

    /// <summary>Exposes adapter results and independent fixture refs for both branch mutations.</summary>
    private sealed class BranchLifecycleProbe(BranchFault fault = BranchFault.None)
    {
        private BranchContractState state = new("C0", "C0", null, null, null, 0);
        private BranchMergeHeads? mergeParents;

        internal (BranchListReply Typed, BranchListReply Adapter) List(string transport, Guid project)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(ProjectId, project);
            var main = new BranchListItem("main", state.Main, Dirty: false, state.PublishedMain);
            BranchListItem[] items = state.Feature is { } feature
                ? [new BranchListItem("feature/search", feature, Dirty: false, state.PublishedFeature), main]
                : [main];
            var typed = new BranchListReply(200, 1, items);
            var adapter = fault == BranchFault.MissingListItem && items.Length > 1
                ? typed with { Items = [main] }
                : typed;
            return (typed, adapter);
        }

        internal (BranchLifecycleReply Typed, BranchLifecycleReply Adapter) Create(string transport, Guid project,
            Guid request, string source, string feature, string expectedSourceHead)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(ProjectId, project);
            Assert.Equal(Request, request);
            Assert.Equal("main", source);
            Assert.Equal("feature/search", feature);
            Assert.Equal(state.Main, expectedSourceHead);
            state = state with { Feature = state.Main };
            var typed = new BranchLifecycleReply(201, 1, feature, state.Main);
            var adapter = fault == BranchFault.WrongCreatedHead ? typed with { Head = "F1" } : typed;
            return (typed, adapter);
        }

        internal (BranchLifecycleReply Typed, BranchLifecycleReply Adapter) Share(string transport, Guid project,
            Guid request, string branch, string head)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(ProjectId, project);
            Assert.Equal(ShareRequest, request);
            Assert.Equal(FeatureBranch, branch);
            Assert.Equal(state.Feature, head);
            state = state with { PublishedFeature = head };
            if (fault == BranchFault.PublishedMainOnShare)
                state = state with { PublishedMain = head };
            var typed = new BranchLifecycleReply(200, 1, branch, head);
            var adapter = fault == BranchFault.WrongSharedHead ? typed with { Head = "C0" } : typed;
            return (typed, adapter);
        }

        internal void AdvanceFeature(string head) => state = state with { Feature = head };

        internal (BranchLifecycleReply Typed, BranchLifecycleReply Adapter) Merge(string transport, Guid project,
            Guid request, string source, string target, BranchMergeHeads preview)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(ProjectId, project);
            Assert.Equal(FeatureBranch, source);
            Assert.Equal(Branch, target);

            if (preview.Main == state.Main && preview.Feature == state.Feature)
            {
                Assert.Equal(FreshMergeRequest, request);
                state = state with { Main = "M1", MergeCommits = state.MergeCommits + 1 };
                mergeParents = fault == BranchFault.WrongMergeParents
                    ? new BranchMergeHeads(state.PublishedMain, "F1")
                    : preview;
                var fresh = new BranchLifecycleReply(201, 1, target, "M1");
                var adapter = fault == BranchFault.WrongFreshMergeStatus ? fresh with { Status = 200 } : fresh;
                return (fresh, adapter);
            }

            Assert.Equal(MergeRequest, request);
            Assert.Equal(new BranchMergeHeads("C0", "F1"), preview);
            Assert.NotEqual(preview.Feature, state.Feature);

            var typed = new BranchLifecycleReply(409, 1, target, null, "head_changed",
                Retryable: fault == BranchFault.RetryableMerge);
            state = fault switch
            {
                BranchFault.ChangedPublicRef => state with { PublishedMain = "F2" },
                BranchFault.CreatedMergeCommit => state with { MergeCommits = 1 },
                _ => state,
            };
            return (typed, typed);
        }

        internal BranchContractState ReadState() => state;

        internal BranchMergeHeads? ReadMergeParents() => mergeParents;
    }

    /// <summary>Checks delivery and exact receipt replay while the offline edit stays outside committed history.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-184 ac-AuditReachesHub and ac-AuditRetryIdempotent,
    /// TR-MCP-FEDERATION-010/011, TEST-MCP-231/232. Keep the original record and first receipt after rejection.</remarks>
    private static void AssertAuditDelivery(string transport, AuditDeliveryProbe probe)
    {
        var record = new FederationAuditRecord("A", AuditEventId, ProjectId, "Todo", "T1", 1,
            OlderObservation, "agent-A", "update", 1, AuditPayloadHash, "title=draft");
        var expectedReceipt = new FederationAuditReceipt("A", AuditEventId, AuditPayloadHash);
        var firstReceipt = new AuditDeliveryReply(200, 1, expectedReceipt, "received", AuditReceivedUtc);

        AssertStatus(expectedPending: 1);
        AssertLedger(hubHasRecord: false);
        probe.Connect();
        Assert.Null(probe.Send(transport, Request, ProjectId, record, dropResponse: true));
        AssertStatus(expectedPending: 1);
        AssertLedger(hubHasRecord: true);
        Assert.Equal(firstReceipt, probe.ReadOriginalReceipt());

        var replay = probe.Send(transport, Request, ProjectId, record, dropResponse: false);
        AssertReply(firstReceipt with { Outcome = "already_received" }, replay);
        AssertStatus(expectedPending: 1);
        Assert.NotNull(replay);
        probe.RecordReceiptReceived(Assert.IsType<FederationAuditReceipt>(replay.Value.Adapter.Receipt));
        AssertStatus(expectedPending: 0);
        AssertLedger(hubHasRecord: true);

        var altered = record with { PayloadHash = ChangedAuditPayloadHash, Payload = "title=changed-body" };
        var refused = probe.Send(transport, ChangedAuditRequest, ProjectId, altered, dropResponse: false);
        AssertReply(new AuditDeliveryReply(409, 1, Diagnostic: "audit_id_conflict"), refused);
        AssertStatus(expectedPending: 0);
        AssertLedger(hubHasRecord: true);
        Assert.Equal(firstReceipt, probe.ReadOriginalReceipt());

        void AssertStatus(int expectedPending)
        {
            Assert.Equal(expectedPending, probe.Read().PendingCount);
            var (typed, adapter) = probe.ReadStatus(transport, ProjectId, "main");
            Assert.Equal(new AuditStatusReply(200, 1, ProjectId, "main", expectedPending), typed);
            Assert.Equal(typed, adapter);
            Assert.Equal(expectedPending, probe.Read().PendingCount);
        }

        void AssertLedger(bool hubHasRecord)
        {
            var state = probe.Read();
            Assert.Equal(record, Assert.Single(state.Origin));
            if (hubHasRecord)
                Assert.Equal(record, Assert.Single(state.Hub));
            else
                Assert.Empty(state.Hub);
            Assert.Equal("C0", state.LocalHead);
            Assert.Equal("C0", state.PublishedHead);
            Assert.Equal("T1.title=draft", state.Draft);
            Assert.Equal(0, state.NewCommits);
        }

        static void AssertReply(AuditDeliveryReply expected,
            (AuditDeliveryReply Typed, AuditDeliveryReply Adapter)? observed)
        {
            Assert.NotNull(observed);
            Assert.Equal(expected, observed.Value.Typed);
            Assert.Equal(observed.Value.Typed, observed.Value.Adapter);
        }
    }

    /// <summary>Checks the winning reservation, immutable retry and independent unique owner.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-182 ac-SimultaneousHumanIdReservation,
    /// TR-MCP-FEDERATION-009/010, TEST-MCP-230/231. Model the gateway outcomes with an ordered winner and loser.</remarks>
    private static void AssertReservationReplay(string transport, ReservationProbe probe)
    {
        var winner = new ReservationInput(Request, ProjectId, "Todo", "IMPL-UNITGREEN-001", "B");
        var loser = winner with { RequestId = LosingReservationRequest, NodeId = "A" };
        var expected = new ReservationRecord(ReservationId, winner);
        Assert.Equal("human_id_unreserved", probe.ReadOutcome(winner));
        Assert.Empty(probe.Read());

        AssertReply(new ReservationReply(201, 1, winner.RequestId, expected), probe.Reserve(transport, winner));
        Assert.Equal("reserved", probe.ReadOutcome(winner));
        Assert.Equal("human_id_reserved", probe.ReadOutcome(loser));
        Assert.Equal("human_id_unreserved", probe.ReadOutcome(winner with { ProjectId = Guid.Empty }));
        Assert.Equal(expected, Assert.Single(probe.Read()));

        AssertReply(new ReservationReply(409, 1, loser.RequestId, Diagnostic: "human_id_reserved"),
            probe.Reserve(transport, loser));
        Assert.Equal(expected, Assert.Single(probe.Read()));

        AssertReply(new ReservationReply(200, 1, winner.RequestId, expected), probe.Reserve(transport, winner));
        Assert.Equal(expected, Assert.Single(probe.Read()));

        static void AssertReply(ReservationReply expected, (ReservationReply Typed, ReservationReply Adapter) observed)
        {
            Assert.Equal(expected, observed.Typed);
            Assert.Equal(observed.Typed, observed.Adapter);
        }
    }

    /// <summary>Normalized audit receipt or a non-retryable diagnostic for a rejected batch.</summary>
    private sealed record AuditDeliveryReply(int Status, int Version, FederationAuditReceipt? Receipt = null,
        string? Outcome = null, DateTimeOffset? ReceivedUtc = null, string? Diagnostic = null, bool Retryable = false);

    /// <summary>Project status fields that expose the pending audit outbox count.</summary>
    private sealed record AuditStatusReply(int Status, int Version, Guid ProjectId, string Branch, int AuditPendingCount);

    /// <summary>Audit sources and project state read independently of delivery replies.</summary>
    private sealed record AuditDeliveryState(FederationAuditRecord[] Origin, FederationAuditRecord[] Hub,
        string LocalHead, string PublishedHead, string Draft, int NewCommits, int PendingCount);

    /// <summary>Deliberate invalid audit observations across receipts, ledgers and project state.</summary>
    private enum AuditFault { None, LostOriginRecord, DuplicateHubRecord, ChangedReference, WrongReceiptHash,
        ChangedReceiptTime, WrongReplayOutcome, ReplacedOriginalOnConflict, PrematureAcknowledgment,
        StalePendingCount, WrongStatusScope, StatusAcknowledges }

    /// <summary>Supplies independent audit observations before reconnect and after every delivery attempt.</summary>
    private sealed class AuditDeliveryProbe(AuditFault fault = AuditFault.None)
    {
        private readonly FederationAuditRecord record = new("A", AuditEventId, ProjectId, "Todo", "T1", 1,
            OlderObservation, "agent-A", "update", 1, AuditPayloadHash, "title=draft");
        private readonly List<FederationAuditRecord> hub = [];
        private AuditDeliveryReply? firstReceipt;
        private bool online;
        private bool pending = true;

        internal void Connect() => online = true;

        internal (AuditDeliveryReply Typed, AuditDeliveryReply Adapter)? Send(string transport, Guid request,
            Guid project, FederationAuditRecord input, bool dropResponse)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.True(online);
            Assert.Equal(ProjectId, project);

            if (dropResponse)
            {
                Assert.Equal(Request, request);
                Assert.Equal(record, input);
                Assert.Empty(hub);
                hub.Add(input);
                firstReceipt = new AuditDeliveryReply(200, 1,
                    new FederationAuditReceipt(input.OriginNodeId, input.RecordId, input.PayloadHash), "received", AuditReceivedUtc);
                if (fault == AuditFault.PrematureAcknowledgment)
                    pending = false;
                return null;
            }

            var original = Assert.IsType<AuditDeliveryReply>(firstReceipt);
            if (request == ChangedAuditRequest)
            {
                Assert.Equal(record with { Payload = "title=changed-body", PayloadHash = ChangedAuditPayloadHash }, input);
                if (fault == AuditFault.ReplacedOriginalOnConflict)
                    hub[0] = input;
                var refused = new AuditDeliveryReply(409, 1, Diagnostic: "audit_id_conflict");
                return (refused, refused);
            }

            Assert.Equal(Request, request);
            Assert.Equal(record, input);
            if (fault == AuditFault.DuplicateHubRecord)
                hub.Add(input);
            var typed = original with { Outcome = fault == AuditFault.WrongReplayOutcome ? "received" : "already_received" };
            var adapter = fault switch
            {
                AuditFault.WrongReceiptHash => typed with { Receipt = original.Receipt! with { PayloadHash = ChangedAuditPayloadHash } },
                AuditFault.ChangedReceiptTime => typed with { ReceivedUtc = AuditReceivedUtc.AddMinutes(1) },
                _ => typed,
            };
            return (typed, adapter);
        }

        internal (AuditStatusReply Typed, AuditStatusReply Adapter) ReadStatus(string transport, Guid project, string branch)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(ProjectId, project);
            Assert.Equal("main", branch);
            var typed = new AuditStatusReply(200, 1, project, branch, pending ? 1 : 0);
            var adapter = fault switch
            {
                AuditFault.StalePendingCount when !pending => typed with { AuditPendingCount = 1 },
                AuditFault.WrongStatusScope => typed with { ProjectId = Guid.Empty },
                _ => typed,
            };
            if (fault == AuditFault.StatusAcknowledges)
                pending = false;
            return (typed, adapter);
        }

        internal void RecordReceiptReceived(FederationAuditReceipt receipt)
        {
            Assert.Equal(firstReceipt?.Receipt, receipt);
            pending = false;
        }

        internal AuditDeliveryReply? ReadOriginalReceipt() => firstReceipt;

        internal AuditDeliveryState Read() => new(
            firstReceipt is not null && fault == AuditFault.LostOriginRecord ? [] : [record], [.. hub], "C0",
            firstReceipt is not null && fault == AuditFault.ChangedReference ? "A1" : "C0", "T1.title=draft", 0,
            pending ? 1 : 0);
    }

    /// <summary>The immutable reservation input and the stored ID bound to it.</summary>
    private sealed record ReservationInput(Guid RequestId, Guid ProjectId, string EntityKind, string HumanId, string NodeId);

    /// <summary>Independent durable identity returned by initial reservation and by retry.</summary>
    private sealed record ReservationRecord(Guid Id, ReservationInput Request);

    /// <summary>Normalized reservation result or stable conflict mapped to the submitted request.</summary>
    private sealed record ReservationReply(int Status, int Version, Guid RequestId, ReservationRecord? Record = null,
        string? Diagnostic = null, bool Retryable = false);

    /// <summary>Wrong delivery, identity and ledger outcomes for the reservation fixture.</summary>
    private enum ReservationFault
    {
        None, WrongWinner, ChangedReplayId, CreatedOnReplay, SecondOwner, DuplicatedOnReplay,
        ReadChangesLedger, ReadConfusesOwners, ReadCrossesProjects,
    }

    /// <summary>Supplies reservation outcomes and an independent read of its uniquely keyed records.</summary>
    private sealed class ReservationProbe(ReservationFault fault = ReservationFault.None)
    {
        private readonly List<ReservationRecord> reservations = [];

        internal (ReservationReply Typed, ReservationReply Adapter) Reserve(string transport, ReservationInput input)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(ProjectId, input.ProjectId);
            Assert.Equal("Todo", input.EntityKind);
            Assert.Equal("IMPL-UNITGREEN-001", input.HumanId);

            if (reservations.Count == 0)
            {
                Assert.Equal(Request, input.RequestId);
                Assert.Equal("B", input.NodeId);
                var record = new ReservationRecord(ReservationId, input);
                reservations.Add(record);
                var typed = new ReservationReply(201, 1, input.RequestId, record);
                var adapter = fault == ReservationFault.WrongWinner
                    ? typed with { Record = record with { Request = input with { NodeId = "A" } } }
                    : typed;
                return (typed, adapter);
            }

            var original = reservations[0];
            if (input == original.Request)
            {
                if (fault == ReservationFault.DuplicatedOnReplay)
                    reservations.Add(original);
                var typed = new ReservationReply(fault == ReservationFault.CreatedOnReplay ? 201 : 200, 1,
                    input.RequestId, original);
                var adapter = fault == ReservationFault.ChangedReplayId
                    ? typed with { Record = original with { Id = Guid.Empty } }
                    : typed;
                return (typed, adapter);
            }

            Assert.Equal(LosingReservationRequest, input.RequestId);
            Assert.Equal("A", input.NodeId);
            if (fault == ReservationFault.SecondOwner)
                reservations.Add(new ReservationRecord(new Guid("65025bc8-9444-43fd-98cc-a920869362c6"), input));
            var refused = new ReservationReply(409, 1, input.RequestId, Diagnostic: "human_id_reserved");
            return (refused, refused);
        }

        /// <summary>Scripts project-scoped reservation diagnostics, independently of the write request replay key.</summary>
        /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
        internal string ReadOutcome(ReservationInput input)
        {
            var match = reservations.SingleOrDefault(record =>
                (fault == ReservationFault.ReadCrossesProjects || record.Request.ProjectId == input.ProjectId) &&
                record.Request.EntityKind == input.EntityKind && record.Request.HumanId == input.HumanId);

            if (fault == ReservationFault.ReadChangesLedger)
                reservations.Add(new ReservationRecord(ReservationId, input));

            if (match is null)
                return "human_id_unreserved";

            return match.Request.NodeId == input.NodeId || fault == ReservationFault.ReadConfusesOwners
                ? "reserved"
                : "human_id_reserved";
        }

        internal IReadOnlyList<ReservationRecord> Read() => reservations.ToArray();
    }


    /// <summary>Checks mixed valid and invalid audit batches against separately read rows and receipts.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-184, TR-MCP-AUDIT-004,
    /// TR-MCP-FEDERATION-010/011, TEST-MCP-231/232. The second record must not let the first record leak into the ledger.</remarks>
    private static void AssertAuditBatchAtomicity(string transport, AuditBatchProbe probe)
    {
        var first = new FederationAuditRecord("A", AuditEventId, ProjectId, "Todo", "T1", 1,
            OlderObservation, "agent-A", "update", 1, AuditPayloadHash, "title=draft");
        var second = first with
        {
            RecordId = SecondAuditEventId,
            EntityId = "T2",
            OriginSequence = 2,
            Payload = "title=changed-body",
            PayloadHash = ChangedAuditPayloadHash,
        };
        AssertUntouched();
        AssertRejected(WrongScopeBatchId, second with { ProjectId = new Guid("a846802b-b2b7-4f44-a586-20c1ff0fb5ad") },
            403, "unauthorized_project");
        AssertRejected(MalformedBatchId, second with { PayloadHash = AuditPayloadHash }, 400, "invalid_request");

        var accepted = probe.Send(transport, Request, ProjectId, [first, second]);
        Assert.Equal((200, 1, null, false),
            (accepted.Typed.Status, accepted.Typed.Version, accepted.Typed.Diagnostic, accepted.Typed.Retryable));
        AssertParity(accepted);
        Assert.Equal(2, accepted.Adapter.Receipts.Count);
        foreach (var input in new[] { first, second })
        {
            var receipt = Assert.Single(accepted.Adapter.Receipts, item => item.Receipt?.RecordId == input.RecordId);
            Assert.Equal(new AuditDeliveryReply(200, 1,
                new FederationAuditReceipt("A", input.RecordId, input.PayloadHash), "received", AuditReceivedUtc), receipt);
            Assert.Equal(receipt, probe.ReadReceipt(input.RecordId));
        }

        Assert.Equal(new[] { first, second }.OrderBy(item => item.RecordId),
            probe.ReadLedger().OrderBy(item => item.RecordId));
        Assert.Equal(("C0", "C0", 0), probe.ReadProject());

        void AssertRejected(Guid request, FederationAuditRecord invalid, int status, string code)
        {
            var rejected = probe.Send(transport, request, ProjectId, [first, invalid]);
            Assert.Equal((status, 1, code, false),
                (rejected.Typed.Status, rejected.Typed.Version, rejected.Typed.Diagnostic, rejected.Typed.Retryable));
            AssertParity(rejected);
            Assert.Empty(rejected.Adapter.Receipts);
            AssertUntouched();
        }

        void AssertUntouched()
        {
            Assert.Empty(probe.ReadLedger());
            Assert.Null(probe.ReadReceipt(first.RecordId));
            Assert.Null(probe.ReadReceipt(second.RecordId));
            Assert.Equal(("C0", "C0", 0), probe.ReadProject());
        }

        static void AssertParity((AuditBatchReply Typed, AuditBatchReply Adapter) observed)
        {
            var (typed, adapter) = observed;
            Assert.Equal((typed.Status, typed.Version, typed.Diagnostic, typed.Retryable),
                (adapter.Status, adapter.Version, adapter.Diagnostic, adapter.Retryable));
            Assert.Equal(typed.Receipts.OrderBy(item => item.Receipt?.RecordId),
                adapter.Receipts.OrderBy(item => item.Receipt?.RecordId));
        }
    }

    /// <summary>Preserves the batch envelope and the per-record normalized receipts.</summary>
    private sealed record AuditBatchReply(int Status, int Version, string? Diagnostic,
        IReadOnlyList<AuditDeliveryReply> Receipts, bool Retryable = false);

    /// <summary>Incorrect observations for batch refusal, persistence and receipt binding.</summary>
    private enum AuditBatchFault { None, PartialWrite, StrayReceipt, WrongRefusal, MissingAcceptedRecord, WrongAcceptedReceipt }

    /// <summary>Scripted scoped batch response with independent ledger and receipt reads.</summary>
    private sealed class AuditBatchProbe(AuditBatchFault fault = AuditBatchFault.None)
    {
        private readonly List<FederationAuditRecord> ledger = [];
        private readonly Dictionary<Guid, AuditDeliveryReply> receipts = [];

        internal (AuditBatchReply Typed, AuditBatchReply Adapter) Send(string transport, Guid request, Guid project,
            IReadOnlyList<FederationAuditRecord> records)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(ProjectId, project);
            Assert.Equal(2, records.Count);
            Assert.Equal(AuditEventId, records[0].RecordId);
            Assert.Equal(SecondAuditEventId, records[1].RecordId);

            if (request != Request)
            {
                Assert.Empty(ledger);
                Assert.Empty(receipts);
                var deniedForScope = request == WrongScopeBatchId;
                Assert.Equal(deniedForScope, records[1].ProjectId != project);
                Assert.Equal(deniedForScope ? ChangedAuditPayloadHash : AuditPayloadHash, records[1].PayloadHash);
                if (!deniedForScope)
                    Assert.Equal(MalformedBatchId, request);
                if (fault == AuditBatchFault.PartialWrite)
                    ledger.Add(records[0]);
                if (fault == AuditBatchFault.StrayReceipt)
                    receipts.Add(records[0].RecordId, ReceiptFor(records[0]));
                var code = deniedForScope ? "unauthorized_project" : "invalid_request";
                var typed = new AuditBatchReply(deniedForScope ? 403 : 400, 1, code, []);
                var adapter = fault == AuditBatchFault.WrongRefusal ? typed with { Status = 200 } : typed;
                return (typed, adapter);
            }

            Assert.All(records, record => Assert.Equal(project, record.ProjectId));
            Assert.Equal(ChangedAuditPayloadHash, records[1].PayloadHash);
            foreach (var record in records)
            {
                if (fault != AuditBatchFault.MissingAcceptedRecord || record.RecordId != SecondAuditEventId)
                    ledger.Add(record);
                receipts.Add(record.RecordId, ReceiptFor(record));
            }

            var accepted = new AuditBatchReply(200, 1, null, records.Select(record => receipts[record.RecordId]).ToArray());
            if (fault != AuditBatchFault.WrongAcceptedReceipt)
                return (accepted, accepted);

            var wrongReceipt = accepted.Receipts[1] with { ReceivedUtc = AuditReceivedUtc.AddMinutes(1) };
            return (accepted, accepted with { Receipts = [accepted.Receipts[0], wrongReceipt] });
        }

        internal IReadOnlyList<FederationAuditRecord> ReadLedger() => ledger.ToArray();

        internal AuditDeliveryReply? ReadReceipt(Guid id) => receipts.GetValueOrDefault(id);

        internal (string NodeHead, string PublishedHead, int NewCommits) ReadProject() => ("C0", "C0", 0);

        private static AuditDeliveryReply ReceiptFor(FederationAuditRecord record) =>
            new(200, 1, new FederationAuditReceipt(record.OriginNodeId, record.RecordId, record.PayloadHash), "received",
                AuditReceivedUtc);
    }


    /// <summary>Checks the operator readiness views and both deployment refusals with independent local state.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH7-002, FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade,
    /// ac-ContractBlockedUntilLocalBranchesAttested, ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch,
    /// TR-MCP-FEDERATION-010/013, TEST-MCP-231/234. The typed views do not prescribe a wire success envelope.</remarks>
    private static void AssertMaintenanceReadiness(string transport, MaintenanceFault fault = MaintenanceFault.None)
    {
        var main = new LocalMaintenanceBranch("main", "S1", "clean-S1", 2, Dirty: false, Attested: true);
        var feature = new LocalMaintenanceBranch("feature/unpublished", "F1", "draft-42", 2, Dirty: true, Attested: false);
        var dirty = new MaintenanceProbe(dirty: true, fault);
        var expected = new MaintenanceView(ProjectId, 12, "binary-2", 2, main, feature);
        var protectedState = new MaintenanceEffects("T2.title=draft", "S1", "F1", 0, 0, 0);
        AssertStatus(dirty, expected, protectedState);
        AssertDenied(dirty);
        AssertStatus(dirty, expected, protectedState);

        feature = feature with { WorkingRoot = "clean-F1", Dirty = false };
        expected = expected with { Feature = feature };
        protectedState = protectedState with { Draft = null };
        var clean = new MaintenanceProbe(dirty: false, fault);
        AssertStatus(clean, expected, protectedState);
        AssertDenied(clean);
        AssertStatus(clean, expected, protectedState);

        var attested = feature with { Attested = true };
        var binding = new MaintenanceBinding(ProjectId, expected.Epoch, expected.Binary, attested.Name,
            attested.Head, attested.WorkingRoot, attested.Schema);
        var receipt = clean.Attest(transport, binding);
        Assert.Equal(binding, receipt.Typed);
        Assert.Equal(receipt.Typed, receipt.Adapter);
        AssertStatus(clean, expected with { Feature = attested }, protectedState);
        var ready = clean.Preflight(transport, ProjectId);
        Assert.Equal(new MaintenanceDecision(Ready: true, Failure: null), ready.Typed);
        Assert.Equal(ready.Typed, ready.Adapter);
        AssertStatus(clean, expected with { Feature = attested }, protectedState);

        void AssertDenied(MaintenanceProbe probe)
        {
            var result = probe.Preflight(transport, ProjectId);
            Assert.Equal(new MaintenanceDecision(Ready: false,
                new Phase0SchemaReadinessReply(409, "maintenance_not_ready", Retryable: false)), result.Typed);
            Assert.Equal(result.Typed, result.Adapter);
        }

        void AssertStatus(MaintenanceProbe probe, MaintenanceView view, MaintenanceEffects effects)
        {
            var result = probe.Status(transport, ProjectId);
            Assert.Equal(view, result.Typed);
            Assert.Equal(result.Typed, result.Adapter);
            Assert.Equal(view, probe.ReadInventory());
            Assert.Equal(effects, probe.ReadEffects());
        }
    }

    /// <summary>Read-only view of one local branch and its explicit readiness attestation.</summary>
    private sealed record LocalMaintenanceBranch(string Name, string Head, string WorkingRoot, int Schema, bool Dirty, bool Attested);

    /// <summary>Normalized readiness projection with the published main and unpublished feature included.</summary>
    private sealed record MaintenanceView(Guid ProjectId, long Epoch, string Binary, int SupportedSchema,
        LocalMaintenanceBranch Main, LocalMaintenanceBranch? Feature);

    /// <summary>Attestation bound to the exact current branch inventory and maintenance epoch.</summary>
    private sealed record MaintenanceBinding(Guid ProjectId, long Epoch, string Binary, string Branch,
        string Head, string WorkingRoot, int Schema);

    /// <summary>Semantic readiness result and canonical refusal when the fence fails.</summary>
    private sealed record MaintenanceDecision(bool Ready, Phase0SchemaReadinessReply? Failure);

    /// <summary>Independent draft, ref and deployment effects read by the fixture.</summary>
    private sealed record MaintenanceEffects(string? Draft, string Main, string Feature, int BinarySwaps,
        int ServiceChanges, int SchemaChanges);

    /// <summary>Possible wrong inventory, branch attestation, or denial side effect.</summary>
    private enum MaintenanceFault { None, OmitsFeature, FalseReady, SwapsBinaryWhenDenied, WrongAttestation,
        AttestationNotStored, WrongWorkingRoot }

    /// <summary>Scripted operator projections, explicit attestation and readback of untouched deployment state.</summary>
    private sealed class MaintenanceProbe(bool dirty, MaintenanceFault fault)
    {
        private readonly LocalMaintenanceBranch main = new("main", "S1", "clean-S1", 2, Dirty: false, Attested: true);
        private LocalMaintenanceBranch feature =
            new("feature/unpublished", "F1", dirty ? "draft-42" : "clean-F1", 2, dirty, Attested: false);
        private MaintenanceEffects effects = new(dirty ? "T2.title=draft" : null, "S1", "F1", 0, 0, 0);

        internal (MaintenanceView Typed, MaintenanceView Adapter) Status(string transport, Guid project)
        {
            CheckContext(transport, project);
            var typed = ReadInventory();
            var adapter = fault switch
            {
                MaintenanceFault.OmitsFeature => typed with { Feature = null },
                MaintenanceFault.WrongWorkingRoot => typed with { Feature = feature with { WorkingRoot = "F2" } },
                _ => typed,
            };
            return (typed, adapter);
        }

        internal (MaintenanceDecision Typed, MaintenanceDecision Adapter) Preflight(string transport, Guid project)
        {
            CheckContext(transport, project);
            if (!feature.Dirty && feature.Attested)
            {
                var ready = new MaintenanceDecision(true, null);
                return (ready, ready);
            }

            if (fault == MaintenanceFault.SwapsBinaryWhenDenied)
                effects = effects with { BinarySwaps = 1 };
            var refused = new MaintenanceDecision(false, new Phase0SchemaReadinessReply(409, "maintenance_not_ready", false));
            var adapter = fault == MaintenanceFault.FalseReady ? new MaintenanceDecision(true, null) : refused;
            return (refused, adapter);
        }

        internal (MaintenanceBinding Typed, MaintenanceBinding Adapter) Attest(string transport, MaintenanceBinding binding)
        {
            CheckContext(transport, binding.ProjectId);
            Assert.Equal(new MaintenanceBinding(ProjectId, 12, "binary-2", feature.Name, feature.Head,
                feature.WorkingRoot, feature.Schema), binding);
            Assert.False(feature.Dirty);
            if (fault != MaintenanceFault.AttestationNotStored)
                feature = feature with { Attested = true };
            var adapter = fault == MaintenanceFault.WrongAttestation ? binding with { Epoch = 11 } : binding;
            return (binding, adapter);
        }

        internal MaintenanceView ReadInventory() => new(ProjectId, 12, "binary-2", 2, main, feature);

        internal MaintenanceEffects ReadEffects() => effects;

        private static void CheckContext(string transport, Guid project)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(ProjectId, project);
        }
    }


    private static async Task VerifyAsync(string transport, string workflow, IScopedAdapter adapter)
    {
        var input = new Input(workflow, Request, Project, Branch, Node);
        var actual = await adapter.InvokeAsync(transport, input).ConfigureAwait(true);
        Assert.Equal(input.RequestId, actual.Typed.RequestId);
        Assert.Equal(input.ProjectId, actual.Typed.ProjectId);
        Assert.Equal(input.Branch, actual.Typed.Branch);
        Assert.Equal(Agent, actual.Typed.AuditAgent);
        Assert.Equal(1, actual.Typed.Version);
        Assert.False(actual.Typed.Retryable);
        Assert.Equal(actual.Typed, actual.Adapter);
        Assert.Equal(0, actual.FallbackCalls);

        switch (workflow)
        {
            case "enroll":
                Assert.Equal(new Enrollment("enrollment-1", "owner-A", "C0"), actual.Typed.Payload);
                Assert.Equal(201, actual.Typed.Status);
                Assert.Equal(1, actual.EnrollmentWrites);
                break;
            case "enroll-replay":
                Assert.Equal(new Enrollment("enrollment-1", "owner-A", "C0"), actual.Typed.Payload);
                Assert.Equal(200, actual.Typed.Status);
                Assert.Equal(0, actual.EnrollmentWrites);
                break;
            case "publication":
                Assert.Equal(new Publication("E1", "A1", 7, "publication-1"), actual.Typed.Payload);
                Assert.Equal(200, actual.Typed.Status);
                Assert.Equal("A1", actual.PersistedHeadAtReply);
                break;
            case "poll":
                Assert.Equal(new Subscription("E1", Node, 7, 6, "C0"), actual.Typed.Payload);
                Assert.Equal(200, actual.Typed.Status);
                Assert.Equal(6, actual.StoredReported);
                break;
            case "report":
                Assert.Equal(new ControlReceipt("E1", 7, "report-1"), actual.Typed.Payload);
                Assert.Equal(200, actual.Typed.Status);
                Assert.Equal(7, actual.StoredReported);
                Assert.Equal(8, actual.StoredDesired);
                break;
            case "report-stale":
                Assert.Equal(new Refusal("stale_worker_epoch"), actual.Typed.Payload);
                Assert.Equal(409, actual.Typed.Status);
                Assert.Equal(6, actual.StoredReported);
                Assert.Equal(8, actual.StoredDesired);
                break;
            case "audit-replay":
                Assert.Equal(new AuditReceipt(Node, "audit-1", "hash-E1", "already_received"), actual.Typed.Payload);
                Assert.Equal(200, actual.Typed.Status);
                Assert.Equal(1, actual.StoredAuditRows);
                Assert.Equal("C0", actual.PersistedHeadAtReply);
                break;
            case "reserve-conflict":
                Assert.Equal(new Refusal("human_id_reserved"), actual.Typed.Payload);
                Assert.Equal(409, actual.Typed.Status);
                Assert.Equal("B", actual.ReservationOwner);
                break;
            case "maintenance":
                Assert.Equal(new Refusal("maintenance_not_ready"), actual.Typed.Payload);
                Assert.Equal(409, actual.Typed.Status);
                Assert.Equal(0, actual.BinaryReplacements);
                Assert.Equal("T2.title=draft", actual.RetainedDraft);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(workflow), workflow, "Unknown scoped workflow.");
        }
    }

    /// <summary>Probes a typed call and one adapter, with separate durable state observations.</summary>
    private interface IScopedAdapter
    {
        /// <summary>Invokes capability discovery before a project-specific command.</summary>
        Task<CapabilityObservation> ReadCapabilitiesAsync(string transport);

        /// <summary>Observes one project operation in an authenticated session and its resulting local state.</summary>
        Task<ProjectViewObservation> ObserveProjectViewAsync(string transport, ProjectViewInput input);

        /// <summary>Observes normalized sync scheduling, status or cancellation and the independent durable effects.</summary>
        Task<SyncObservation> ObserveSyncAsync(string transport, SyncInput input);

        Task<Observation> InvokeAsync(string transport, Input input);
    }

    /// <summary>Models the status code, server contract version and normalized discovery capabilities.</summary>
    private sealed record CapabilityReply(int Status, int Version, IReadOnlyList<string> Capabilities);

    /// <summary>Carries independently observed discovery replies and fallback calls.</summary>
    private sealed record CapabilityObservation(CapabilityReply Typed, CapabilityReply Adapter, int FallbackCalls);

    /// <summary>Names the scoped branch selection and three approved read operations.</summary>
    private enum ProjectView { Select, Status, Diff, History }

    /// <summary>Identifies the one incorrect observation in each independent control run.</summary>
    private enum ProjectViewFault { None, WrongProject, WrongSession, WrongBranch, HiddenStale, WrongDiff, WrongParent,
        ExtraCommit, WrongAhead, WrongBehind, WrongPublication, MissingIncoming, WrongConnectivity, WrongReviewCount,
        WrongReviewAge, WrongWaitingAge, WrongAuditCount, WrongHubEpoch, WrongWorkerEpoch }

    /// <summary>Carries the operation parameters and resolved session context.</summary>
    private sealed record ProjectViewInput(ProjectView Operation, Guid ProjectId, string Branch, string SessionId,
        Guid? RequestId = null, string? From = null, string? To = null, int? Count = null);

    /// <summary>Normalizes each supported scoped adapter reply.</summary>
    private sealed record ProjectViewReply(int Status, int Version, Guid ProjectId, string Branch, Payload Payload);

    /// <summary>Separately observes the selected contexts, native refs, draft and operation counts.</summary>
    private sealed record ProjectViewState(string SelectedBranch, string OtherSessionBranch, string LocalHead,
        string PublishedHead, string Draft, int CommitCount, int FallbackCalls);

    /// <summary>Carries the same-operation replies and the independent local state readback.</summary>
    private sealed record ProjectViewObservation(ProjectViewReply Typed, ProjectViewReply Adapter, ProjectViewState State);

    /// <summary>Preserves the exact session and selected branch head.</summary>
    private sealed record SelectedBranch(string SessionId, string Head) : Payload;

    /// <summary>Normalized status fields, retaining the observed published head and local control state independently.</summary>
    private sealed record ProjectStatus(string LocalHead, string PublishedHead, DateTimeOffset ObservedUtc, bool Dirty,
        bool Stale, int Ahead, int Behind, string PublicationState, string? IncomingTarget, bool Connected, int ReviewCount,
        long OldestReviewAgeSeconds, long WaitingLocalWorkAgeSeconds, int AuditPendingCount, Guid HubEpoch, long WorkerEpoch)
        : Payload;

    /// <summary>Names one changed row and its before and after title at the requested revisions.</summary>
    private sealed record ProjectDiff(string Table, string ItemId, string BeforeTitle, string AfterTitle) : Payload;

    /// <summary>Names the head commit, its native parent, and its author in the requested history page.</summary>
    private sealed record ProjectHistory(string Head, string Parent, string Author) : Payload;

    /// <summary>Names the three approved sync operations without assigning an unapproved wire route.</summary>
    private enum SyncAction { Schedule, Status, Cancel }

    /// <summary>Identifies the independent wrong observation introduced by each recovery control.</summary>
    private enum SyncFault
    {
        None, WrongOperationId, WrongPublicationReceipt, FalseRollback, NonDurableCancellation, LostCancellation,
        PublishedRefRewound, DuplicateCommit,
    }

    /// <summary>Correlates a scoped command request or status query with its scheduled operation.</summary>
    private sealed record SyncInput(SyncAction Action, Guid ProjectId, string Branch, string? OperationId = null,
        Guid? RequestId = null);

    /// <summary>Contains only the normalized recovery observations that the approved workflow defines.</summary>
    private sealed record SyncReply(string OperationId, Guid ProjectId, string Branch, string? PublishedHead,
        string? PublicationReceipt, bool RemainingWorkCancelled, bool RolledBack);

    /// <summary>Reads actual fixture state independently from the cancellation claim.</summary>
    private sealed record SyncState(string PublicRef, string PublicationReceipt, bool CancellationDurable, int NewCommits,
        int FallbackCalls);

    /// <summary>Carries normalized replies and independently observed publication and cancellation state.</summary>
    private sealed record SyncObservation(SyncReply Typed, SyncReply Adapter, SyncState Durable);

    private sealed record Input(string Workflow, Guid RequestId, string ProjectId, string Branch, string NodeId);

    private sealed record Reply(Guid RequestId, string ProjectId, string Branch, string AuditAgent, int Status,
        Payload Payload, int Version = 1, bool Retryable = false);

    private abstract record Payload;
    private sealed record Enrollment(string Id, string Owner, string Head) : Payload;
    private sealed record Publication(string Epoch, string Head, long Generation, string ReceiptId) : Payload;
    private sealed record Subscription(string Epoch, string NodeId, long Desired, long Reported, string AcceptedHead) : Payload;
    private sealed record ControlReceipt(string Epoch, long Reported, string ReceiptId) : Payload;
    private sealed record AuditReceipt(string OriginNodeId, string RecordId, string Hash, string Outcome) : Payload;
    private sealed record Refusal(string Code) : Payload;

    private sealed record Observation(Reply Typed, Reply Adapter, int EnrollmentWrites = 0,
        string? PersistedHeadAtReply = null, long StoredReported = 0, long StoredDesired = 0,
        int StoredAuditRows = 0, string? ReservationOwner = null, int BinaryReplacements = 0,
        string? RetainedDraft = null, int FallbackCalls = 0);

    /// <summary>Returns scripted typed and adapter replies with independent effects available for negative controls.</summary>
    private sealed class ScriptedAdapter(string? fault = null, ProjectViewFault viewFault = ProjectViewFault.None,
        SyncFault syncFault = SyncFault.None) : IScopedAdapter
    {
        private string _selectedBranch = Branch;
        private bool _scheduled;
        private bool _cancelled;

        /// <inheritdoc />
        public Task<SyncObservation> ObserveSyncAsync(string transport, SyncInput input)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            var context = new SyncInput(input.Action, ProjectId, Branch, OperationId: "sync-1");
            var expected = input.Action switch
            {
                SyncAction.Schedule => context with { OperationId = null, RequestId = Request },
                SyncAction.Cancel => context with { RequestId = CancelRequest },
                SyncAction.Status => context,
                _ => throw new ArgumentOutOfRangeException(nameof(input)),
            };
            Assert.Equal(expected, input);
            var scheduling = input.Action == SyncAction.Schedule;
            Assert.Equal(!scheduling, _scheduled);
            _scheduled = true;

            var cancelling = input.Action == SyncAction.Cancel;
            if (cancelling)
                _cancelled = syncFault != SyncFault.NonDurableCancellation;

            var durableCancellation = _cancelled && (input.Action != SyncAction.Status || syncFault != SyncFault.LostCancellation);
            // The fixture starts at the approved lost-reply point: A1 and its original receipt are already durable at the hub.
            var typed = new SyncReply("sync-1", ProjectId, Branch, scheduling ? null : "A1",
                scheduling ? null : "publication-1", cancelling || durableCancellation, RolledBack: false);
            var adapter = (input.Action, syncFault) switch
            {
                (SyncAction.Schedule, SyncFault.WrongOperationId) => typed with { OperationId = "sync-2" },
                (SyncAction.Status, SyncFault.WrongPublicationReceipt) => typed with { PublicationReceipt = "publication-2" },
                (SyncAction.Cancel, SyncFault.FalseRollback) => typed with { RolledBack = true },
                _ => typed,
            };
            var publicRef = cancelling && syncFault == SyncFault.PublishedRefRewound ? "C0" : "A1";
            var commits = cancelling && syncFault == SyncFault.DuplicateCommit ? 1 : 0;
            var durable = new SyncState(publicRef, "publication-1", durableCancellation, commits, FallbackCalls: 0);
            return Task.FromResult(new SyncObservation(typed, adapter, durable));
        }

        /// <inheritdoc />
        public Task<ProjectViewObservation> ObserveProjectViewAsync(string transport, ProjectViewInput input)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            var context = new ProjectViewInput(input.Operation, ProjectId, FeatureBranch, Session);
            var expected = input.Operation switch
            {
                ProjectView.Select => context with { RequestId = Request },
                ProjectView.Diff => context with { From = "C0", To = "A1" },
                ProjectView.History => context with { Count = 1 },
                _ => context,
            };
            Assert.Equal(expected, input);
            if (input.Operation == ProjectView.Select)
                _selectedBranch = input.Branch;

            Assert.Equal(FeatureBranch, _selectedBranch);
            Payload payload = input.Operation switch
            {
                ProjectView.Select => new SelectedBranch(Session, "A1"),
                ProjectView.Status => new ProjectStatus("A1", "C0", OlderObservation, Dirty: true, Stale: true,
                    Ahead: 1, Behind: 2, PublicationState: "committed_locally", IncomingTarget: "H2", Connected: false,
                    ReviewCount: 2, OldestReviewAgeSeconds: 900, WaitingLocalWorkAgeSeconds: 120, AuditPendingCount: 3,
                    HubEpoch: new Guid("66d919f5-0132-4105-99a3-2daaf5f7bd6b"), WorkerEpoch: 8),
                ProjectView.Diff => new ProjectDiff("TodoItems", "T1", "draft before commit", "published candidate"),
                ProjectView.History => new ProjectHistory("A1", "C0", Agent),
                _ => throw new ArgumentOutOfRangeException(nameof(input)),
            };
            var typed = new ProjectViewReply(200, 1, ProjectId, _selectedBranch, payload);
            var adapter = (input.Operation, viewFault) switch
            {
                (ProjectView.Select, ProjectViewFault.WrongProject) => typed with { ProjectId = Guid.Empty },
                (ProjectView.Select, ProjectViewFault.WrongSession) => typed with { Payload = new SelectedBranch("session-B", "A1") },
                (ProjectView.Status, ProjectViewFault.WrongBranch) => typed with { Branch = Branch },
                (ProjectView.Status, _) when payload is ProjectStatus status => typed with
                {
                    Payload = viewFault switch
                    {
                        ProjectViewFault.HiddenStale => status with { Stale = false },
                        ProjectViewFault.WrongAhead => status with { Ahead = 2 },
                        ProjectViewFault.WrongBehind => status with { Behind = 1 },
                        ProjectViewFault.WrongPublication => status with { PublicationState = "needs_review" },
                        ProjectViewFault.MissingIncoming => status with { IncomingTarget = null },
                        ProjectViewFault.WrongConnectivity => status with { Connected = true },
                        ProjectViewFault.WrongReviewCount => status with { ReviewCount = 0 },
                        ProjectViewFault.WrongReviewAge => status with { OldestReviewAgeSeconds = 0 },
                        ProjectViewFault.WrongWaitingAge => status with { WaitingLocalWorkAgeSeconds = 0 },
                        ProjectViewFault.WrongAuditCount => status with { AuditPendingCount = 0 },
                        ProjectViewFault.WrongHubEpoch => status with { HubEpoch = Guid.Empty },
                        ProjectViewFault.WrongWorkerEpoch => status with { WorkerEpoch = 7 },
                        _ => status,
                    },
                },
                (ProjectView.Diff, ProjectViewFault.WrongDiff) => typed with
                {
                    Payload = new ProjectDiff("TodoItems", "T1", "draft before commit", "different title"),
                },
                (ProjectView.History, ProjectViewFault.WrongParent) => typed with { Payload = new ProjectHistory("A1", "B1", Agent) },
                _ => typed,
            };
            var commits = input.Operation == ProjectView.History && viewFault == ProjectViewFault.ExtraCommit ? 3 : 2;
            var state = new ProjectViewState(_selectedBranch, Branch, "A1", "C0", "draft-T2", commits, 0);
            return Task.FromResult(new ProjectViewObservation(typed, adapter, state));
        }

        /// <inheritdoc />
        public Task<CapabilityObservation> ReadCapabilitiesAsync(string transport)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            var version = fault == "unsupported-capability-version" ? 2 : 1;
            var typed = new CapabilityReply(200, version, ["read"]);
            var adapter = new CapabilityReply(200, version, fault == "dropped-read-capability" ? [] : ["read"]);
            return Task.FromResult(new CapabilityObservation(typed, adapter, FallbackCalls: 0));
        }

        public Task<Observation> InvokeAsync(string transport, Input input)
        {
            Assert.Contains(transport, new[] { "rest", "mcp", "repl" });
            Assert.Equal(Project, input.ProjectId);
            Assert.Equal(Branch, input.Branch);
            Assert.Equal(Node, input.NodeId);
            Assert.Equal(Request, input.RequestId);

            var actual = input.Workflow switch
            {
                "enroll" => Observe(201, new Enrollment("enrollment-1", "owner-A", "C0")) with { EnrollmentWrites = 1 },
                "enroll-replay" => Observe(200, new Enrollment("enrollment-1", "owner-A", "C0")),
                "publication" => Observe(200, new Publication("E1", "A1", 7, "publication-1")) with { PersistedHeadAtReply = "A1" },
                "poll" => Observe(200, new Subscription("E1", "A", 7, 6, "C0")) with { StoredReported = 6 },
                "report" => Observe(200, new ControlReceipt("E1", 7, "report-1")) with { StoredReported = 7, StoredDesired = 8 },
                "report-stale" => Observe(409, new Refusal("stale_worker_epoch")) with { StoredReported = 6, StoredDesired = 8 },
                "audit-replay" => Observe(200, new AuditReceipt("A", "audit-1", "hash-E1", "already_received")) with
                {
                    StoredAuditRows = 1,
                    PersistedHeadAtReply = "C0",
                },
                "reserve-conflict" => Observe(409, new Refusal("human_id_reserved")) with { ReservationOwner = "B" },
                "maintenance" => Observe(409, new Refusal("maintenance_not_ready")) with { RetainedDraft = "T2.title=draft" },
                _ => throw new ArgumentOutOfRangeException(nameof(input)),
            };

            actual = fault switch
            {
                "wrong-owner" => actual with { Adapter = actual.Adapter with { Payload = new Enrollment("enrollment-1", "owner-B", "C0") } },
                "changed-enrollment" => ReplaceBoth(actual, actual.Typed with { Payload = new Enrollment("enrollment-2", "owner-A", "C0") }),
                "publication-not-durable" => actual with { PersistedHeadAtReply = "C0" },
                "wrong-receipt" => actual with { Adapter = actual.Adapter with { Payload = new Publication("E1", "A1", 7, "publication-2") } },
                "poll-acknowledged" => actual with { StoredReported = 7 },
                "wrong-subscription" => ReplaceBoth(actual, actual.Typed with { Payload = new Subscription("E1", "B", 7, 6, "C0") }),
                "new-request-cleared" => actual with { StoredDesired = 7 },
                "stale-accepted" => actual with { StoredReported = 7 },
                "retryable" => ReplaceBoth(actual, actual.Typed with { Retryable = true }),
                "duplicate-audit" => actual with { StoredAuditRows = 2 },
                "wrong-audit-hash" => ReplaceBoth(actual, actual.Typed with { Payload = new AuditReceipt("A", "audit-1", "other-hash", "already_received") }),
                "stolen-reservation" => actual with { ReservationOwner = "A" },
                "binary-swapped" => actual with { BinaryReplacements = 1 },
                "fallback" => actual with { FallbackCalls = 1 },
                "wrong-project" => actual with { Adapter = actual.Adapter with { ProjectId = "other" } },
                _ => actual,
            };

            return Task.FromResult(actual);
        }

        private static Observation Observe(int status, Payload payload)
        {
            var reply = new Reply(Request, Project, Branch, Agent, status, payload);
            return new Observation(reply, reply);
        }

        private static Observation ReplaceBoth(Observation observation, Reply reply) =>
            observation with { Typed = reply, Adapter = reply };
    }
}