namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Verifies hub audit delivery and global human ID reservations against durable state observations.</summary>
/// <remarks>2026-12-08: TASK-FEDPH5-005. FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent,
/// FR-MCP-182 ac-SimultaneousHumanIdReservation/ac-OfflineHumanIdPublicationDenied.
/// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-009/011 and TEST-MCP-230/232.</remarks>
internal static class FederationControlTableContract
{
    internal const string HumanId = "IMPL-UNITGREEN-001";
    internal static readonly Guid Atlas = Guid.Parse("6475d2e8-827a-4f36-b44c-086358d67b29");
    internal static readonly AuditEvent E1 = new(
        Guid.Parse("a461d6ee-f7e7-438e-a775-9022f5bc9c0c"), "node-a", "todo:X", "title:offline-draft");
    internal static readonly AuditEvent E2 = new(
        Guid.Parse("1c50c19a-5b3a-4621-a9de-aadea8a7b887"), "node-a", "todo:Y", "title:second-draft");
    internal static readonly Guid ForeignProject = Guid.Parse("9bc0f61a-6028-475f-8198-317a51a4b642");
    private static readonly Guid RequestA = Guid.Parse("17c91bcc-9536-49c9-ab48-b298362577aa");
    private static readonly Guid RequestB = Guid.Parse("71e67fe9-8438-481d-9940-de1e09902ca6");

    /// <summary>Runs the scenario against the contract rather than implementation-derived outputs.</summary>
    internal static async Task AssertScenarioAsync(ControlCase scenario, IControlProbe probe)
    {
        var initial = await probe.ReadAsync();
        Assert.Equal(("C0", "C0"), (initial.NodeHead, initial.PublishedHead));
        Assert.Empty(initial.HubAudit);
        Assert.Empty(initial.LocalAudit);
        Assert.Empty(initial.Reservations);
        switch (scenario)
        {
            case ControlCase.OfflineAudit:
                await probe.RecordOfflineEditAsync(E1);
                var offline = await probe.ReadAsync();
                Assert.Equal(E1, Assert.Single(offline.LocalAudit));
                Assert.Empty(offline.HubAudit);
                Assert.Equal(initial.PublishedHead, offline.PublishedHead);
                Assert.Equal(initial.NodeHead, offline.NodeHead);
                await probe.RestoreConnectivityAsync();
                var delivered = await probe.ReadAsync();
                Assert.Equal(E1, Assert.Single(delivered.LocalAudit));
                Assert.Equal(E1, Assert.Single(delivered.HubAudit));
                AssertUnchangedHistory(initial, delivered);
                break;
            case ControlCase.AuditReplay:
                await probe.StoreAuditAndDropReceiptAsync(E1);
                var stored = await probe.ReadAsync();
                Assert.Equal(E1, Assert.Single(stored.HubAudit));
                var original = Assert.IsType<AuditReply>(await probe.ReadAuditReceiptAsync(E1.Id));
                Assert.Equal(200, original.Status);
                Assert.Null(original.Code);
                Assert.Equal(E1.Id, original.EventId);
                Assert.False(string.IsNullOrWhiteSpace(original.ReceiptHash));
                Assert.NotNull(original.ReceivedUtc);
                var retry = await probe.IngestAuditAsync(E1);
                Assert.Equal(original with { Outcome = "already_received" }, retry);
                var incompatible = await probe.IngestAuditAsync(E1 with { Payload = "title:changed-body" });
                Assert.Equal(new AuditReply(409, "audit_id_conflict", E1.Id, null), incompatible);
                var terminal = await probe.ReadAsync();
                Assert.Equal(E1, Assert.Single(terminal.HubAudit));
                Assert.Equal(original, await probe.ReadAuditReceiptAsync(E1.Id));
                AssertUnchangedHistory(initial, terminal);
                break;
            case ControlCase.AuditBatchScopeAndAtomicity:
                await AssertAuditBatchAsync(initial, probe);
                break;
            case ControlCase.ConcurrentReservation:
                var a = new ReservationRequest(Atlas, "Todo", HumanId, "node-a", RequestA);
                var b = new ReservationRequest(Atlas, "Todo", HumanId, "node-b", RequestB);
                var replies = await probe.ReserveConcurrentlyAsync(a, b);
                Assert.Equal(2, replies.Count);
                var winner = Assert.Single(replies, reply => reply.Status == 201);
                var loser = Assert.Single(replies, reply => reply.Status == 409);
                var record = Assert.IsType<Reservation>(winner.Record);
                Assert.NotEqual(Guid.Empty, record.Id);
                Assert.Null(winner.Code);
                var originalRequest = winner.RequestId == RequestA ? a : b;
                var lostRequest = originalRequest == a ? b : a;
                Assert.Equal(originalRequest, record.Request);
                Assert.Equal(originalRequest.RequestId, winner.RequestId);
                Assert.Equal(new ReservationReply(409, "human_id_reserved", lostRequest.RequestId, null), loser);
                Assert.Equal(record, Assert.Single((await probe.ReadAsync()).Reservations));
                var replay = await probe.ReserveAsync(originalRequest);
                Assert.Equal(200, replay.Status);
                Assert.Equal(originalRequest.RequestId, replay.RequestId);
                Assert.Equal(record, replay.Record);
                Assert.Null(replay.Code);
                Assert.Equal(record, Assert.Single((await probe.ReadAsync()).Reservations));
                break;
            case ControlCase.UnreservedOfflineId:
                await probe.CreateProvisionalTodoAsync(HumanId);
                var draft = await probe.ReadAsync();
                Assert.Equal(new ProvisionalTodo("IMPL-UNITGREEN-AA-001", HumanId, "Offline TODO"), Assert.Single(draft.ProvisionalTodos));
                await probe.RestoreConnectivityAsync();
                Assert.Equal(new PublicationReply(409, "human_id_unreserved"), await probe.PublishProvisionalAsync(HumanId));
                var rejected = await probe.ReadAsync();
                Assert.Equal(draft.ProvisionalTodos, rejected.ProvisionalTodos);
                Assert.Empty(rejected.Reservations);
                Assert.Equal(draft.PublishedHead, rejected.PublishedHead);
                Assert.Equal(draft.NodeHead, rejected.NodeHead);
                Assert.Equal(draft.HistoryCount, rejected.HistoryCount);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    /// <summary>Compares local and remote refs and the number of committed histories.</summary>
    private static void AssertUnchangedHistory(ControlState before, ControlState after) =>
        Assert.Equal((before.NodeHead, before.PublishedHead, before.HistoryCount),
            (after.NodeHead, after.PublishedHead, after.HistoryCount));

    /// <summary>Observes an invalid second record and a valid batch through independent durable reads.</summary>
    /// <remarks>2026-12-10: TASK-FEDPH5-005. FR-MCP-184 ac-AuditRetryIdempotent and TR-MCP-AUDIT-004 require scoped atomic ingestion.</remarks>
    private static async Task AssertAuditBatchAsync(ControlState initial, IControlProbe probe)
    {
        ScopedAuditEvent first = new(Atlas, E1);
        var rejected = await probe.IngestAuditBatchAsync(new(RequestA, Atlas, [first, new(ForeignProject, E2)]));
        Assert.Equal((403, "unauthorized_project"), (rejected.Status, rejected.Code));
        Assert.Empty(rejected.Receipts);
        var afterRejection = await probe.ReadAsync();
        Assert.Empty(afterRejection.HubAudit);
        Assert.Null(await probe.ReadAuditReceiptAsync(E1.Id));
        Assert.Null(await probe.ReadAuditReceiptAsync(E2.Id));
        AssertUnchangedHistory(initial, afterRejection);

        var accepted = await probe.IngestAuditBatchAsync(new(RequestB, Atlas, [first, new(Atlas, E2)]));
        Assert.Equal(200, accepted.Status);
        Assert.Null(accepted.Code);
        Assert.Equal(2, accepted.Receipts.Count);
        foreach (var audit in new[] { E1, E2 })
        {
            var receipt = Assert.Single(accepted.Receipts, candidate => candidate.EventId == audit.Id);
            Assert.Equal(200, receipt.Status);
            Assert.Null(receipt.Code);
            Assert.Equal("received", receipt.Outcome);
            Assert.False(string.IsNullOrWhiteSpace(receipt.ReceiptHash));
            Assert.NotNull(receipt.ReceivedUtc);
            Assert.Equal(receipt, await probe.ReadAuditReceiptAsync(audit.Id));
        }

        var afterAcceptance = await probe.ReadAsync();
        Assert.Equal(new[] { E1, E2 }, afterAcceptance.HubAudit.OrderBy(record => record.Entity).ToArray());
        AssertUnchangedHistory(initial, afterAcceptance);
    }

    internal enum ControlCase { OfflineAudit, AuditReplay, AuditBatchScopeAndAtomicity, ConcurrentReservation, UnreservedOfflineId }

    /// <summary>Identifies one controlled audit payload and its owner and entity.</summary>
    internal sealed record AuditEvent(Guid Id, string Node, string Entity, string Payload);

    /// <summary>Reports the result of the audit request and exact immutable receipt hash.</summary>
    internal sealed record AuditReply(int Status, string? Code, Guid EventId, string? ReceiptHash,
        string? Outcome = null, DateTimeOffset? ReceivedUtc = null);

    /// <summary>Binds each audit record independently to its project.</summary>
    /// <remarks>2026-12-10: TASK-FEDPH5-005, TR-MCP-AUDIT-004.</remarks>
    internal sealed record ScopedAuditEvent(Guid ProjectId, AuditEvent Event);

    /// <summary>Preserves the batch request ID and project independently of the record projects.</summary>
    /// <remarks>2026-12-10: TASK-FEDPH5-005, TR-MCP-AUDIT-004.</remarks>
    internal sealed record AuditBatch(Guid RequestId, Guid ProjectId, IReadOnlyList<ScopedAuditEvent> Records);

    /// <summary>Captures the response envelope and per-record audit receipts.</summary>
    /// <remarks>2026-12-10: TASK-FEDPH5-005, TR-MCP-AUDIT-004.</remarks>
    internal sealed record AuditBatchReply(int Status, string? Code, IReadOnlyList<AuditReply> Receipts);

    /// <summary>Defines a caller's globally unique human ID request.</summary>
    internal sealed record ReservationRequest(Guid ProjectId, string EntityKind, string HumanId, string Node, Guid RequestId);

    /// <summary>Records the durable global reservation and its original requester.</summary>
    internal sealed record Reservation(Guid Id, ReservationRequest Request);

    /// <summary>Observes which request succeeded and what reservation it received.</summary>
    internal sealed record ReservationReply(int Status, string? Code, Guid RequestId, Reservation? Record);

    /// <summary>Captures publication or the existing stable failure code.</summary>
    internal sealed record PublicationReply(int Status, string? Code);

    /// <summary>Captures the provisional identifier and retained user data independently of the request.</summary>
    internal sealed record ProvisionalTodo(string GeneratedId, string RequestedHumanId, string Title);

    /// <summary>Independently reads local and hub records plus native history.</summary>
    internal sealed record ControlState(string NodeHead, string PublishedHead, int HistoryCount, IReadOnlyList<AuditEvent> LocalAudit,
        IReadOnlyList<AuditEvent> HubAudit, IReadOnlyList<Reservation> Reservations, IReadOnlyList<ProvisionalTodo> ProvisionalTodos);

    /// <summary>Drives the test with isolated audit, reservation and publication observations.</summary>
    internal interface IControlProbe
    {
        Task RecordOfflineEditAsync(AuditEvent audit);
        Task RestoreConnectivityAsync();
        Task StoreAuditAndDropReceiptAsync(AuditEvent audit);
        Task<AuditReply?> ReadAuditReceiptAsync(Guid auditId);
        Task<AuditReply> IngestAuditAsync(AuditEvent audit);

        /// <summary>Submits a real or scripted authenticated batch with independent project identity on every record.</summary>
        /// <remarks>2026-12-10: TASK-FEDPH5-005, TR-MCP-AUDIT-004.</remarks>
        Task<AuditBatchReply> IngestAuditBatchAsync(AuditBatch batch);

        /// <summary>Both requests start before either receives its result.</summary>
        Task<IReadOnlyList<ReservationReply>> ReserveConcurrentlyAsync(ReservationRequest first, ReservationRequest second);
        Task<ReservationReply> ReserveAsync(ReservationRequest request);
        Task CreateProvisionalTodoAsync(string humanId);
        Task<PublicationReply> PublishProvisionalAsync(string humanId);
        Task<ControlState> ReadAsync();
    }
}