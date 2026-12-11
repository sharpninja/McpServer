using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationControlTableContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Proves the audit and global ID control assertions with independent fixture observations and expected rejections.</summary>
/// <remarks>2026-12-08: TASK-FEDPH5-005. TR-MCP-AUDIT-004, TR-MCP-FEDERATION-009/011 and TEST-MCP-230/232.</remarks>
public sealed class FederationControlTableTests
{
    /// <summary>Exercises each control scenario with the approved durable behavior.</summary>
    [Theory]
    [InlineData(nameof(ControlCase.OfflineAudit))]
    [InlineData(nameof(ControlCase.AuditReplay))]
    [InlineData(nameof(ControlCase.AuditBatchScopeAndAtomicity))]
    [InlineData(nameof(ControlCase.ConcurrentReservation))]
    [InlineData(nameof(ControlCase.UnreservedOfflineId))]
    public Task ScriptedControlSatisfiesContract(string scenario) =>
        AssertScenarioAsync(Enum.Parse<ControlCase>(scenario), new ScriptedControl());

    /// <summary>Rejects corrupt durable state, conflicting replies, duplicate reservations or lost offline work.</summary>
    [Theory]
    [InlineData(nameof(ControlCase.OfflineAudit), "audit-sent-offline")]
    [InlineData(nameof(ControlCase.OfflineAudit), "no-delivery")]
    [InlineData(nameof(ControlCase.OfflineAudit), "audit-removed-locally")]
    [InlineData(nameof(ControlCase.OfflineAudit), "audit-caused-commit")]
    [InlineData(nameof(ControlCase.AuditReplay), "duplicate-audit")]
    [InlineData(nameof(ControlCase.AuditReplay), "wrong-replay-outcome")]
    [InlineData(nameof(ControlCase.AuditReplay), "different-hash")]
    [InlineData(nameof(ControlCase.AuditReplay), "changed-payload-accepted")]
    [InlineData(nameof(ControlCase.AuditBatchScopeAndAtomicity), "partial-batch")]
    [InlineData(nameof(ControlCase.AuditBatchScopeAndAtomicity), "partial-batch-receipt")]
    [InlineData(nameof(ControlCase.AuditBatchScopeAndAtomicity), "missing-second-receipt")]
    [InlineData(nameof(ControlCase.AuditBatchScopeAndAtomicity), "acceptance-not-durable")]
    [InlineData(nameof(ControlCase.AuditBatchScopeAndAtomicity), "cross-project-accepted")]
    [InlineData(nameof(ControlCase.ConcurrentReservation), "second-reservation")]
    [InlineData(nameof(ControlCase.ConcurrentReservation), "winner-owner-missing")]
    [InlineData(nameof(ControlCase.ConcurrentReservation), "new-reservation-on-replay")]
    [InlineData(nameof(ControlCase.UnreservedOfflineId), "unauthorized-publication")]
    [InlineData(nameof(ControlCase.UnreservedOfflineId), "local-todo-lost")]
    [InlineData(nameof(ControlCase.UnreservedOfflineId), "local-todo-altered")]
    [InlineData(nameof(ControlCase.UnreservedOfflineId), "implicit-reservation")]
    public Task IncorrectControlIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            AssertScenarioAsync(Enum.Parse<ControlCase>(scenario), new ScriptedControl(fault)));

    /// <summary>Provides controlled records and replies without applying product business logic.</summary>
    private sealed class ScriptedControl(string? fault = null) : IControlProbe
    {
        private static readonly Guid ReservationId = Guid.Parse("0bee2f5a-bbaa-4ab7-9744-47a3681b55d6");
        private static readonly DateTimeOffset FixtureTime = new(2026, 12, 8, 16, 15, 0, TimeSpan.Zero);
        private const string FixtureHash = "6b6f591629c983b8680678f7e6d0c1c6b72d0bcc0797a3bfc0b148a735c89459";
        private AuditEvent[] _localAudit = [];
        private AuditEvent[] _hubAudit = [];
        private AuditReply? _auditReceipt;
        private AuditReply? _secondAuditReceipt;
        private Reservation[] _reservations = [];
        private ProvisionalTodo[] _provisional = [];
        private bool _connected;
        private string _publishedHead = "C0";

        public Task RecordOfflineEditAsync(AuditEvent audit)
        {
            Assert.False(_connected);
            Assert.Equal(E1, audit);
            _localAudit = [E1];
            if (fault == "audit-sent-offline")
                _hubAudit = [E1];

            return Task.CompletedTask;
        }

        public Task RestoreConnectivityAsync()
        {
            _connected = true;
            if (_localAudit.Length != 0 && fault != "no-delivery")
                _hubAudit = [E1];
            if (fault == "audit-removed-locally")
                _localAudit = [];
            if (fault == "audit-caused-commit")
                _publishedHead = "A1";

            return Task.CompletedTask;
        }

        public Task StoreAuditAndDropReceiptAsync(AuditEvent audit)
        {
            Assert.Equal(E1, audit);
            _hubAudit = [E1];
            _auditReceipt = new(200, null, E1.Id, FixtureHash, "received", FixtureTime);
            return Task.CompletedTask;
        }

        /// <summary>Returns independent durable audit evidence for the scripted record.</summary>
        /// <remarks>2026-12-10: TASK-FEDPH5-005, TR-MCP-AUDIT-004. Includes both records in the test batch.</remarks>
        public Task<AuditReply?> ReadAuditReceiptAsync(Guid auditId)
        {
            Assert.True(auditId == E1.Id || auditId == E2.Id);
            return Task.FromResult(auditId == E1.Id ? _auditReceipt : _secondAuditReceipt);
        }

        /// <summary>Scripts an unauthorized batch and an accepted two-record batch with independent failure controls.</summary>
        /// <remarks>2026-12-10: TASK-FEDPH5-005, TR-MCP-AUDIT-004. Exercises scope, atomicity and receipt durability.</remarks>
        public Task<AuditBatchReply> IngestAuditBatchAsync(AuditBatch batch)
        {
            Assert.Equal(Atlas, batch.ProjectId);
            Assert.Collection(batch.Records,
                first => Assert.Equal(new ScopedAuditEvent(Atlas, E1), first),
                second => Assert.Equal(E2, second.Event));
            var firstReceipt = new AuditReply(200, null, E1.Id, FixtureHash, "received", FixtureTime);
            if (batch.Records[1].ProjectId == ForeignProject)
            {
                if (fault == "partial-batch")
                    _hubAudit = [E1];
                if (fault == "partial-batch-receipt")
                    _auditReceipt = firstReceipt;
                return Task.FromResult(fault == "cross-project-accepted"
                    ? new AuditBatchReply(200, null, [firstReceipt])
                    : new(403, "unauthorized_project", []));
            }

            Assert.Equal(Atlas, batch.Records[1].ProjectId);
            var secondReceipt = new AuditReply(200, null, E2.Id,
                "ea6dde9e840d240a2867e4e9b48e2f7dfcec5bb10f15e8b6b5010271b6c4f441", "received", FixtureTime);
            _hubAudit = [E1, E2];
            _auditReceipt = firstReceipt;
            if (fault != "acceptance-not-durable")
                _secondAuditReceipt = secondReceipt;
            return Task.FromResult(fault == "missing-second-receipt"
                ? new AuditBatchReply(200, null, [firstReceipt])
                : new(200, null, [firstReceipt, secondReceipt]));
        }

        public Task<AuditReply> IngestAuditAsync(AuditEvent audit)
        {
            Assert.Equal(E1.Id, audit.Id);
            var receipt = Assert.IsType<AuditReply>(_auditReceipt);
            if (audit.Payload != E1.Payload)
            {
                Assert.Equal("title:changed-body", audit.Payload);
                return Task.FromResult(fault == "changed-payload-accepted"
                    ? receipt : new(409, "audit_id_conflict", audit.Id, null));
            }

            if (fault == "duplicate-audit")
                _hubAudit = [E1, E1];

            var reply = receipt with
            {
                ReceiptHash = fault == "different-hash" ? "different-digest" : FixtureHash,
                Outcome = fault == "wrong-replay-outcome" ? "received" : "already_received",
            };
            return Task.FromResult(reply);
        }

        public Task<IReadOnlyList<ReservationReply>> ReserveConcurrentlyAsync(ReservationRequest first, ReservationRequest second)
        {
            Assert.Equal((Atlas, "Todo", HumanId, "node-a"), (first.ProjectId, first.EntityKind, first.HumanId, first.Node));
            Assert.Equal((Atlas, "Todo", HumanId, "node-b"), (second.ProjectId, second.EntityKind, second.HumanId, second.Node));
            Assert.NotEqual(first.RequestId, second.RequestId);
            var winner = new Reservation(ReservationId, fault == "winner-owner-missing" ? first with { Node = "" } : first);
            _reservations = [winner];
            ReservationReply other = fault == "second-reservation"
                ? new(201, null, second.RequestId, new(ReservationId, second))
                : new(409, "human_id_reserved", second.RequestId, null);
            return Task.FromResult<IReadOnlyList<ReservationReply>>([new(201, null, first.RequestId, winner), other]);
        }

        public Task<ReservationReply> ReserveAsync(ReservationRequest request)
        {
            var existing = Assert.Single(_reservations);
            Assert.Equal(existing.Request, request);
            var record = fault == "new-reservation-on-replay" ? existing with { Id = Guid.Empty } : existing;
            return Task.FromResult(new ReservationReply(200, null, request.RequestId, record));
        }

        public Task CreateProvisionalTodoAsync(string humanId)
        {
            Assert.False(_connected);
            Assert.Equal(HumanId, humanId);
            _provisional = [new("IMPL-UNITGREEN-AA-001", HumanId, "Offline TODO")];
            return Task.CompletedTask;
        }

        public Task<PublicationReply> PublishProvisionalAsync(string humanId)
        {
            Assert.True(_connected);
            Assert.Equal(HumanId, humanId);
            if (fault == "local-todo-lost")
                _provisional = [];
            if (fault == "local-todo-altered")
                _provisional = [new("IMPL-UNITGREEN-AA-001", HumanId, "Incorrect Title")];
            if (fault == "implicit-reservation")
                _reservations = [new(ReservationId, new(Atlas, "Todo", HumanId, "node-a", Guid.Empty))];

            return Task.FromResult(fault == "unauthorized-publication"
                ? new PublicationReply(200, null) : new(409, "human_id_unreserved"));
        }

        public Task<ControlState> ReadAsync() =>
            Task.FromResult(new ControlState("C0", _publishedHead, _publishedHead == "C0" ? 1 : 2, _localAudit, _hubAudit,
                _reservations, _provisional));
    }
}