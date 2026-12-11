namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Distinguishes reading, acknowledgement, reconciliation and restored ownership at the subscription boundary.</summary>
/// <remarks>2026-12-08: TASK-FEDPH5-004, FR-MCP-179 ac-PollReadDoesNotAcknowledge, ac-AckOldGenerationPreservesNewRequest,
/// ac-MissedNotificationReconciles and ac-HubRestoreFromOlderBackup. FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess.
/// TR-MCP-FEDERATION-006/008 and TEST-MCP-227/229.</remarks>
internal static class FederationPollingContract
{
    internal static readonly SubscriptionKey Target = new(
        Guid.Parse("6475d2e8-827a-4f36-b44c-086358d67b29"), "node-a", "main");
    internal static readonly SubscriptionKey Other = Target with { Branch = "feature/search" };
    internal static readonly Guid InitialEpoch = Guid.Parse("9b0cc517-4adc-4223-aa28-720ae77610e5");
    internal static readonly Guid ReportRequest = Guid.Parse("83e653c5-ad5b-4998-a507-e6f9ab426940");

    /// <summary>Executes the requirement scenario and asserts independently observed control and history state.</summary>
    internal static async Task AssertScenarioAsync(PollingCase scenario, IPollingProbe probe)
    {
        var initial = await probe.ReadAsync();
        var subscription = Assert.Single(initial.Rows, row => row.Key == Target);
        var other = Assert.Single(initial.Rows, row => row.Key == Other);
        Assert.Equal(InitialEpoch, subscription.HubEpoch);
        Assert.Equal(4L, subscription.WorkerEpoch);
        switch (scenario)
        {
            case PollingCase.RepeatedRead:
                Assert.Equal((7L, 6L), (subscription.DesiredGeneration, subscription.ReportedGeneration));
                var first = await probe.PollAsync(Target);
                var second = await probe.PollAsync(Target);
                Assert.Equal(new PollReply(200, 7, InitialEpoch, "A1"), first);
                Assert.Equal(first, second);
                Assert.Equal(subscription, Find(await probe.ReadAsync()));
                break;
            case PollingCase.DelayedReport:
                var requested = await probe.PollAsync(Target);
                Assert.Equal(7L, requested.DesiredGeneration);
                await probe.AdvanceExpectedAsync(Target, 8, "B1");
                var staged = Find(await probe.ReadAsync());
                Assert.Equal((8L, 6L), (staged.DesiredGeneration, staged.ReportedGeneration));
                var delivery = new Report(ReportRequest, Target, InitialEpoch, 4, 7, "A1");
                var reply = await probe.ReportAsync(delivery);
                Assert.Equal((200, (string?)null), (reply.Status, reply.Code));
                var receiptId = Assert.IsType<Guid>(reply.ReceiptId);
                Assert.NotEqual(Guid.Empty, receiptId);
                Assert.NotEqual(initial.ReceiptId, receiptId);
                var recorded = await probe.ReadAsync();
                Assert.Equal(receiptId, recorded.ReceiptId);
                var pending = Find(recorded);
                Assert.Equal((8L, 7L, "B1", "A1"), (pending.DesiredGeneration, pending.ReportedGeneration, pending.DesiredHead, pending.AcceptedHead));
                Assert.Equal(reply, await probe.ReportAsync(delivery));
                AssertNoMutation(recorded, await probe.ReadAsync());
                Assert.Equal(new ReportReply(409, "request_id_conflict"),
                    await probe.ReportAsync(delivery with { ObservedGeneration = 8, AcceptedHead = "B1" }));
                AssertNoMutation(recorded, await probe.ReadAsync());
                Assert.Equal(new PollReply(200, 8, InitialEpoch, "B1"), await probe.PollAsync(Target));
                break;
            case PollingCase.OnDemand:
                var demand = Assert.IsAssignableFrom<IDemandProbe>(probe);
                var command = new Demand(DemandRequest, Target, InitialEpoch);
                var demandBefore = await probe.PollAsync(Target);
                Assert.Equal(new PollReply(200, 7, InitialEpoch, "A1"), demandBefore);
                var demandResult = await demand.RequestAsync(command);
                Assert.Equal((200, (string?)null, 8L), (demandResult.Status, demandResult.Code, demandResult.Generation));
                Assert.NotEqual(Guid.Empty, Assert.IsType<Guid>(demandResult.ReceiptId));
                var demandRecorded = await probe.ReadAsync();
                Assert.Equal((8L, 6L, "A1"), (Find(demandRecorded).DesiredGeneration,
                    Find(demandRecorded).ReportedGeneration, Find(demandRecorded).DesiredHead));
                Assert.Equal((initial.PublicRef, initial.NodeHead, initial.PublishedCommitCount),
                    (demandRecorded.PublicRef, demandRecorded.NodeHead, demandRecorded.PublishedCommitCount));
                Assert.Equal(demandResult, await demand.RequestAsync(command));
                AssertNoMutation(demandRecorded, await probe.ReadAsync());
                Assert.Equal(new DemandReply(409, "request_id_conflict"),
                    await demand.RequestAsync(command with { Key = Other }));
                AssertNoMutation(demandRecorded, await probe.ReadAsync());
                Assert.Equal(200, (await probe.ReportAsync(new(ReportRequest, Target, InitialEpoch, 4, 7, "A1"))).Status);
                Assert.Equal((8L, 7L), (Find(await probe.ReadAsync()).DesiredGeneration, Find(await probe.ReadAsync()).ReportedGeneration));
                Assert.Equal(new PollReply(200, 8, InitialEpoch, "A1"), await probe.PollAsync(Target));
                break;
            case PollingCase.Reconciliation:
                Assert.Equal("A1", initial.PublicRef);
                Assert.Equal("C0", subscription.DesiredHead);
                await probe.ReconcileAsync(Target);
                var recovered = await probe.ReadAsync();
                var changed = Find(recovered);
                Assert.Equal("A1", changed.DesiredHead);
                Assert.Equal(subscription.DesiredGeneration + 1, changed.DesiredGeneration);
                Assert.Equal(subscription.ReportedGeneration, changed.ReportedGeneration);
                Assert.Equal(initial.PublicRef, recovered.PublicRef);
                Assert.Equal(initial.PublishedCommitCount, recovered.PublishedCommitCount);
                await probe.ReconcileAsync(Target);
                Assert.Equal(changed, Find(await probe.ReadAsync()));
                break;
            case PollingCase.Restore:
                Assert.Equal(90L, subscription.DesiredGeneration);
                Assert.Equal("A1", initial.NodeHead);
                await probe.RestoreOlderHubAsync();
                var afterRestore = await probe.ReadAsync();
                var restored = Find(afterRestore);
                Assert.Equal(40L, restored.DesiredGeneration);
                Assert.NotEqual(Guid.Empty, restored.HubEpoch);
                Assert.NotEqual(InitialEpoch, restored.HubEpoch);
                Assert.Equal("C0", afterRestore.PublicRef);
                Assert.Equal("A1", afterRestore.NodeHead);
                await probe.ReopenHubAsync();
                Assert.Equal(restored.HubEpoch, Find(await probe.ReadAsync()).HubEpoch);
                Assert.Equal(new ReportReply(409, "hub_epoch_changed"),
                    await probe.ReportAsync(new(ReportRequest, Target, InitialEpoch, 4, 90, "A1")));
                AssertNoMutation(afterRestore, await probe.ReadAsync());
                return;
            case PollingCase.OldWorker:
                await probe.StartNextWorkerAsync(Target);
                var replacement = await probe.ReadAsync();
                Assert.Equal(5L, Find(replacement).WorkerEpoch);
                Assert.Equal(new ReportReply(409, "stale_worker_epoch"),
                    await probe.ReportAsync(new(ReportRequest, Target, InitialEpoch, 4, 7, "A1")));
                AssertNoMutation(replacement, await probe.ReadAsync());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        var terminal = await probe.ReadAsync();
        Assert.Single(terminal.Rows, row => row.Key == Target);
        Assert.Equal(other, Assert.Single(terminal.Rows, row => row.Key == Other));
    }

    /// <summary>Finds the only subscription for the pinned node, project and branch.</summary>
    private static Subscription Find(PollState state) => Assert.Single(state.Rows, row => row.Key == Target);

    /// <summary>Checks both refs, subscription records and receipt identity after a stale report.</summary>
    private static void AssertNoMutation(PollState expected, PollState observed)
    {
        Assert.Equal(expected.Rows, observed.Rows);
        Assert.Equal(expected.ReceiptId, observed.ReceiptId);
        Assert.Equal(expected.NodeHead, observed.NodeHead);
        Assert.Equal(expected.PublicRef, observed.PublicRef);
        Assert.Equal(expected.PublishedCommitCount, observed.PublishedCommitCount);
    }

    internal enum PollingCase { RepeatedRead, DelayedReport, Reconciliation, Restore, OldWorker, OnDemand }

    /// <summary>Identifies the repeated explicit request independently of its eventual report.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, TEST-MCP-227.</remarks>
    internal static readonly Guid DemandRequest = Guid.Parse("7dba7b6a-d2c4-45c1-a0ee-a9748bad0453");

    /// <summary>Scopes one explicit sync request to an enrolled subscription and hub epoch.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
    internal sealed record Demand(Guid RequestId, SubscriptionKey Key, Guid HubEpoch);

    /// <summary>Observes the durable generation and receipt identity or the precise rejection.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
    internal sealed record DemandReply(int Status, string? Code, long Generation = 0, Guid? ReceiptId = null);

    /// <summary>Exposes the explicit request independently of the read-only poll and report operations.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
    internal interface IDemandProbe
    {
        Task<DemandReply> RequestAsync(Demand command);
    }

    /// <summary>Uses the canonical node, project and branch as the subscription identity.</summary>
    internal sealed record SubscriptionKey(Guid Project, string Node, string Branch);

    /// <summary>Records the persisted subscription observations relevant to report ordering.</summary>
    internal sealed record Subscription(SubscriptionKey Key, Guid HubEpoch, long WorkerEpoch, long DesiredGeneration,
        long ReportedGeneration, string DesiredHead, string AcceptedHead);

    /// <summary>Captures the poll result at the caller boundary.</summary>
    internal sealed record PollReply(int Status, long DesiredGeneration, Guid HubEpoch, string DesiredHead);

    /// <summary>Binds an immutable report request to the exact epoch and generation furnished by the worker.</summary>
    /// <remarks>2026-12-10: TASK-FEDPH5-004, ac-AckOldGenerationPreservesNewRequest, TR-MCP-FEDERATION-006.</remarks>
    internal sealed record Report(Guid RequestId, SubscriptionKey Key, Guid HubEpoch, long WorkerEpoch, long ObservedGeneration, string AcceptedHead);

    /// <summary>Captures the durable acknowledgement identity or rejection code.</summary>
    /// <remarks>2026-12-10: TASK-FEDPH5-004, ac-AckOldGenerationPreservesNewRequest, TR-MCP-FEDERATION-006.</remarks>
    internal sealed record ReportReply(int Status, string? Code, Guid? ReceiptId = null);

    /// <summary>Observes persistent control rows, public ref, retained node head and current receipt independently of replies.</summary>
    internal sealed record PollState(IReadOnlyList<Subscription> Rows, string PublicRef, string NodeHead, Guid ReceiptId, int PublishedCommitCount);

    /// <summary>Separates observations from the control requests and fixtures used to drive them.</summary>
    internal interface IPollingProbe
    {
        Task<PollReply> PollAsync(SubscriptionKey key);
        Task<ReportReply> ReportAsync(Report report);
        Task AdvanceExpectedAsync(SubscriptionKey key, long generation, string head);
        Task ReconcileAsync(SubscriptionKey key);
        Task RestoreOlderHubAsync();
        Task ReopenHubAsync();
        Task StartNextWorkerAsync(SubscriptionKey key);
        Task<PollState> ReadAsync();
    }
}