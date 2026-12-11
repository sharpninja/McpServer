using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationPollingContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Proves subscription and epoch assertions against deterministic independent control and history observations.</summary>
/// <remarks>2026-12-08: TASK-FEDPH5-004. TR-MCP-FEDERATION-006/008 and TEST-MCP-227/229.</remarks>
public sealed class FederationPollingTests
{
    /// <summary>Runs the approved generation and epoch scenarios with fixture data.</summary>
    [Theory]
    [InlineData(nameof(PollingCase.RepeatedRead))]
    [InlineData(nameof(PollingCase.DelayedReport))]
    [InlineData(nameof(PollingCase.Reconciliation))]
    [InlineData(nameof(PollingCase.Restore))]
    [InlineData(nameof(PollingCase.OldWorker))]
    [InlineData(nameof(PollingCase.OnDemand))]
    public Task ScriptedPollSatisfiesContract(string scenario)
    {
        var parsed = Enum.Parse<PollingCase>(scenario);
        return AssertScenarioAsync(parsed, new ScriptedPolling(parsed));
    }

    /// <summary>Rejects acknowledgement during reads, incorrect generation changes and mutations from stale owners.</summary>
    [Theory]
    [InlineData(nameof(PollingCase.RepeatedRead), "read-acknowledged")]
    [InlineData(nameof(PollingCase.RepeatedRead), "second-poll-lost")]
    [InlineData(nameof(PollingCase.DelayedReport), "new-request-cleared")]
    [InlineData(nameof(PollingCase.DelayedReport), "no-report-stored")]
    [InlineData(nameof(PollingCase.DelayedReport), "other-branch-changed")]
    [InlineData(nameof(PollingCase.DelayedReport), "acknowledged-without-receipt")]
    [InlineData(nameof(PollingCase.DelayedReport), "new-replay-receipt")]
    [InlineData(nameof(PollingCase.DelayedReport), "replay-changed-row")]
    [InlineData(nameof(PollingCase.DelayedReport), "changed-request-id-reuse-accepted")]
    [InlineData(nameof(PollingCase.DelayedReport), "request-id-conflict-changed-row")]
    [InlineData(nameof(PollingCase.Reconciliation), "missed-head")]
    [InlineData(nameof(PollingCase.Reconciliation), "repeated-generation")]
    [InlineData(nameof(PollingCase.Reconciliation), "new-commit")]
    [InlineData(nameof(PollingCase.Restore), "epoch-reused")]
    [InlineData(nameof(PollingCase.Restore), "epoch-not-durable")]
    [InlineData(nameof(PollingCase.Restore), "accepted-old-hub")]
    [InlineData(nameof(PollingCase.Restore), "node-forced-back")]
    [InlineData(nameof(PollingCase.Restore), "public-ref-changed")]
    [InlineData(nameof(PollingCase.OldWorker), "accepted-old-worker")]
    [InlineData(nameof(PollingCase.OldWorker), "stale-report-changed-receipt")]
    [InlineData(nameof(PollingCase.OldWorker), "stale-report-changed-desired")]
    [InlineData(nameof(PollingCase.OldWorker), "duplicate-subscription")]
    [InlineData(nameof(PollingCase.OnDemand), "demand-ignored")]
    [InlineData(nameof(PollingCase.OnDemand), "demand-replay-advances")]
    [InlineData(nameof(PollingCase.OnDemand), "demand-conflict-accepted")]
    [InlineData(nameof(PollingCase.OnDemand), "new-request-cleared")]
    [InlineData(nameof(PollingCase.OnDemand), "demand-advanced-publication")]
    public Task IncorrectPollIsRejected(string scenario, string fault)
    {
        var parsed = Enum.Parse<PollingCase>(scenario);
        return Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => AssertScenarioAsync(parsed, new ScriptedPolling(parsed, fault)));
    }

    /// <summary>Supplies separate reports, persisted rows, ref observations and receipt observations for controlled inputs.</summary>
    private sealed class ScriptedPolling(PollingCase scenario, string? fault = null) : IPollingProbe, IDemandProbe
    {
        private static readonly Guid NewEpoch = Guid.Parse("b0d63103-fe04-4aed-bc6e-b141e5ffc7f0");
        private static readonly Guid ExistingReceipt = Guid.Parse("7e4156b4-341c-4ab6-8ee8-9be6eb909e87");
        private Subscription _subscription = new(Target, InitialEpoch, 4, scenario == PollingCase.Restore ? 90 : 7, 6,
            scenario == PollingCase.Reconciliation ? "C0" : "A1", "C0");
        private Subscription _other = new(Other, InitialEpoch, 4, 3, 2, "F1", "F0");
        private Guid _receipt = ExistingReceipt;
        private string _publicRef = "A1";
        private string _nodeHead = "A1";
        private int _commits = 2;
        private int _pollReads;
        private bool _reported;
        private Report? _deliveredReport;
        private Demand? _demand;
        private static readonly Guid DemandReceipt = Guid.Parse("5c6eea91-48a4-4ee5-bbfc-7cb7f5cdc647");

        /// <summary>Supplies independently specified outcomes for demand, retry and changed request reuse.</summary>
        /// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
        public Task<DemandReply> RequestAsync(Demand command)
        {
            Assert.Equal((DemandRequest, InitialEpoch), (command.RequestId, command.HubEpoch));
            if (_demand is { } accepted)
            {
                if (accepted != command)
                    return Task.FromResult(fault == "demand-conflict-accepted"
                        ? new DemandReply(200, null, 8, DemandReceipt)
                        : new(409, "request_id_conflict"));

                if (fault == "demand-replay-advances")
                    _subscription = _subscription with { DesiredGeneration = 9 };
                return Task.FromResult(new DemandReply(200, null, 8, DemandReceipt));
            }

            Assert.Equal(Target, command.Key);
            _demand = command;
            if (fault != "demand-ignored")
                _subscription = _subscription with { DesiredGeneration = 8 };
            if (fault == "demand-advanced-publication")
                _commits++;
            return Task.FromResult(new DemandReply(200, null, 8, DemandReceipt));
        }

        public Task<PollReply> PollAsync(SubscriptionKey key)
        {
            Assert.Equal(Target, key);
            _pollReads++;
            if (fault == "read-acknowledged")
                _subscription = _subscription with { ReportedGeneration = 7 };

            var generation = fault == "second-poll-lost" && _pollReads == 2 ? 6 : _subscription.DesiredGeneration;
            return Task.FromResult(new PollReply(200, generation, _subscription.HubEpoch, _subscription.DesiredHead));
        }

        /// <summary>Returns a scoped report acknowledgement and preserves exact retry identity.</summary>
        /// <remarks>2026-12-10: TASK-FEDPH5-004, ac-AckOldGenerationPreservesNewRequest, TR-MCP-FEDERATION-006.</remarks>
        public Task<ReportReply> ReportAsync(Report report)
        {
            Assert.Equal(ReportRequest, report.RequestId);
            if (_deliveredReport is { } accepted)
            {
                if (report == accepted)
                {
                    if (fault == "replay-changed-row")
                        _subscription = _subscription with { DesiredGeneration = 7 };
                    return Task.FromResult(new ReportReply(200, null, fault == "new-replay-receipt" ? Guid.Empty : _receipt));
                }

                Assert.Equal(accepted with { ObservedGeneration = 8, AcceptedHead = "B1" }, report);
                if (fault == "request-id-conflict-changed-row")
                    _subscription = _subscription with { ReportedGeneration = 8 };
                return Task.FromResult(fault == "changed-request-id-reuse-accepted"
                    ? new ReportReply(200, null, _receipt)
                    : new(409, "request_id_conflict"));
            }

            _reported = true;
            Assert.Equal((Target, InitialEpoch, 4L, "A1"), (report.Key, report.HubEpoch, report.WorkerEpoch, report.AcceptedHead));
            if (scenario == PollingCase.Restore)
            {
                Assert.Equal(90L, report.ObservedGeneration);
                if (fault == "node-forced-back")
                    _nodeHead = "C0";
                if (fault == "public-ref-changed")
                    _publicRef = "unexpected";

                return Task.FromResult(fault == "accepted-old-hub" ? new ReportReply(200, null) : new(409, "hub_epoch_changed"));
            }

            Assert.Equal(7L, report.ObservedGeneration);
            if (scenario == PollingCase.OldWorker)
            {
                if (fault == "stale-report-changed-receipt")
                    _receipt = Guid.Empty;
                if (fault == "stale-report-changed-desired")
                    _subscription = _subscription with { DesiredGeneration = 8 };

                return Task.FromResult(fault == "accepted-old-worker" ? new ReportReply(200, null) : new(409, "stale_worker_epoch"));
            }

            if (fault != "no-report-stored")
                _subscription = _subscription with { ReportedGeneration = 7, AcceptedHead = "A1" };
            if (fault == "new-request-cleared")
                _subscription = _subscription with { DesiredGeneration = 7 };
            if (fault == "other-branch-changed")
                _other = _other with { ReportedGeneration = 3 };

            _deliveredReport = report;
            _receipt = Guid.Parse("56694392-dbc9-4c68-896b-dc3b0563de55");
            return Task.FromResult(new ReportReply(200, null, fault == "acknowledged-without-receipt" ? null : _receipt));
        }

        public Task AdvanceExpectedAsync(SubscriptionKey key, long generation, string head)
        {
            Assert.Equal((Target, 8L, "B1"), (key, generation, head));
            _subscription = _subscription with { DesiredGeneration = 8, DesiredHead = "B1" };
            return Task.CompletedTask;
        }

        public Task ReconcileAsync(SubscriptionKey key)
        {
            Assert.Equal(Target, key);
            if (_subscription.DesiredHead == "C0" || fault == "repeated-generation")
                _subscription = _subscription with
                {
                    DesiredGeneration = _subscription.DesiredGeneration + 1,
                    DesiredHead = fault == "missed-head" ? "C0" : "A1",
                };
            if (fault == "new-commit")
                _commits++;

            return Task.CompletedTask;
        }

        public Task RestoreOlderHubAsync()
        {
            _publicRef = "C0";
            _commits = 1;
            var epoch = fault == "epoch-reused" ? InitialEpoch : NewEpoch;
            _subscription = new(Target, epoch, 4, 40, 39, "C0", "C0");
            _other = _other with { HubEpoch = epoch };
            return Task.CompletedTask;
        }

        public Task ReopenHubAsync()
        {
            if (fault == "epoch-not-durable")
                _subscription = _subscription with { HubEpoch = InitialEpoch };

            return Task.CompletedTask;
        }

        public Task StartNextWorkerAsync(SubscriptionKey key)
        {
            Assert.Equal(Target, key);
            _subscription = _subscription with { WorkerEpoch = 5 };
            return Task.CompletedTask;
        }

        public Task<PollState> ReadAsync()
        {
            Subscription[] rows = fault == "duplicate-subscription" && _reported
                ? [_subscription, _other, _subscription] : [_subscription, _other];
            return Task.FromResult(new PollState(rows, _publicRef, _nodeHead, _receipt, _commits));
        }
    }
}