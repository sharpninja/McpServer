using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;
using QBrainAi.Support.Mcp.Tests.Federation.Phase6;
using QBrainAi.TransactionSecurity.Models;
using QBrainAi.TransactionSecurity.Services;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Native bindings for the federation audit and external-effect boundaries.</summary>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Reads imported command evidence from the real ledger and checks the dispatch boundaries.</summary>
    /// <remarks>2026-12-06: FR-MCP-188 ac-ImportedOperationalRowsRemainInert; TR-MCP-FEDERATION-015; TEST-MCP-236.</remarks>
    [Fact]
    public async Task HistoricalEvidenceRemainsInert()
    {
        var dependencies = new ObservedEffectDependencies();
        await using var hub = new NativeLocalExecutionProbe("HUB", "Hub", effects: dependencies);
        await hub.PrepareAsync();
        await FederationDataBoundaryContract.AssertInertImportAsync(new NativeEffectProbe(hub, dependencies));
    }

    /// <summary>Checks the Phase 6 audit payload and entity identity against the real hub ledger and dispatch boundary.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportedOperationalRowsRemainInert,
    /// TR-MCP-FEDERATION-015 and TEST-MCP-236. The Phase 2 replay and restart checks also apply to this fixture.</remarks>
    [Fact]
    public async Task Phase6ImportedOperationalRowsRemainInert()
    {
        var dependencies = new ObservedEffectDependencies();
        await using var hub = new NativeLocalExecutionProbe("HUB", "Hub", effects: dependencies);
        await hub.PrepareAsync();
        var probe = new NativeEffectProbe(hub, dependencies);
        await FederationEffectAuditContract.VerifyAuditContractAsync(async input =>
        {
            var stored = await probe.ImportAuditRecordAsync(input.Id, input.CommandName, input.Receipt);
            using var body = JsonDocument.Parse(stored.Payload);
            var commandName = Assert.IsType<string>(body.RootElement.GetProperty("commandName").GetString());
            var receipt = Assert.IsType<string>(body.RootElement.GetProperty("receipt").GetString());
            Assert.Equal(commandName, stored.Action);
            return ([new(stored.EntityId, commandName, receipt)], dependencies.ApplyCalls);
        });
    }

    /// <summary>Runs actual project, control and audit transactions while the real QuadBrain coordinator is degraded.</summary>
    /// <remarks>2026-12-06: FR-MCP-188 ac-FederationBypassesQuadBrainKeyserver; TR-MCP-FEDERATION-015; TEST-MCP-236.</remarks>
    [Fact]
    public async Task FederationOperationsBypassUnavailableQuadBrainKeyserver()
    {
        var dependencies = new ObservedEffectDependencies();
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy", effects: dependencies);
        await node.PrepareAsync();
        await FederationDataBoundaryContract.AssertKeyserverBoundaryAsync(new NativeEffectProbe(node, dependencies));
    }

    /// <summary>Exercises production operations and observes their own durable results and dependency calls.</summary>
    private sealed class NativeEffectProbe(NativeLocalExecutionProbe node, ObservedEffectDependencies dependencies)
        : IFederationEffectProbe
    {
        private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

        /// <inheritdoc />
        public async Task<ImportReadback> ImportHistoricalEvidenceAsync(string commandName, string receipt)
        {
            var stored = await ImportAuditRecordAsync("historical-receipt-1", commandName, receipt);
            using var body = JsonDocument.Parse(stored.Payload);
            return new ImportReadback(body.RootElement.GetProperty("commandName").GetString(),
                body.RootElement.GetProperty("receipt").GetString(), dependencies.ApplyCalls);
        }

        /// <summary>Delivers an operational receipt twice and checks storage and dispatch independently after reopening the hub.</summary>
        /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportedOperationalRowsRemainInert, TEST-MCP-236.</remarks>
        internal async Task<FederationAuditRecord> ImportAuditRecordAsync(string entityId, string commandName, string receipt)
        {
            var payload = JsonSerializer.Serialize(new { commandName, receipt });
            var record = new FederationAuditRecord(node.Route.NodeId, Guid.NewGuid(), node.Route.ProjectId,
                "historical-effect", entityId, 1L, DateTimeOffset.UtcNow,
                "fixture-origin", commandName, 1, FederationAuditRecord.HashPayload(payload), payload);
            var workingRoot = node.WorkingRoot;
            await node.AuditLedger.ReceiveAsync(record, CancellationToken);
            await node.AuditLedger.ReceiveAsync(record, CancellationToken);
            var conflict = await Assert.ThrowsAsync<InvalidDataException>(() =>
                node.AuditLedger.ReceiveAsync(record with { Actor = "unexpected-actor" }, CancellationToken));
            Assert.Equal("audit_id_conflict", conflict.Message);
            await node.RestartAsync(node.Route.NodeId);
            var stored = Assert.Single(await node.AuditLedger.ReadAsync(
                record.ProjectId, record.OriginNodeId, CancellationToken));
            Assert.Equal(record, stored);

            var transport = new ControlledAuditLink(node.AuditLedger) { IsAvailable = true };
            Assert.Equal(0, await node.AuditDispatcher.DispatchAsync(node.Route, transport, CancellationToken));
            Assert.Equal(0, transport.Requests);
            Assert.Equal(workingRoot, node.WorkingRoot);
            return stored;
        }

        /// <inheritdoc />
        public async Task<CoordinatorReadback> RunWithDegradedCoordinatorAsync()
        {
            var result = await node.Coordinator.ExecuteAsync(new TurnTransactionRequest
            {
                TransactionId = "ph2-fixture-quadbrain-keyserver",
                TurnId = "ph2-fixture-quadbrain-turn",
                OperationName = "quadbrain.administer",
                OperationBodyJson = "{}",
                PublisherPartyId = "brain-slot:fixture",
                SubscriberPartyId = "subscriber-1",
                Sequence = 1,
                Mutating = true,
            }, _ => throw new InvalidOperationException("A keyserver denial must precede the QuadBrain mutation."), CancellationToken);
            Assert.Equal(TransactionFailureReason.KeyServerUnavailable, result.Reason);
            Assert.True(node.Coordinator.GetStatus().Degraded);
            var quadBrainCalls = dependencies.KeyserverCalls;
            Assert.Equal(1, quadBrainCalls);

            var completed = new List<string>();
            var root = node.WorkingRoot;
            var edit = new LocalEdit(node.Route.NodeId, node.Route.ProjectId, node.Route.Branch,
                FederationLocalExecutionContract.AuthorizedOwner, FederationLocalExecutionContract.TodoId, "degraded local edit");
            Assert.Equal(200, await node.EditAsync(edit));
            Assert.Equal(edit.Title, await node.ReadTitleAsync(edit));
            Assert.NotEqual(root, node.WorkingRoot);
            completed.Add("commit");

            Assert.Equal(HttpStatusCode.OK, await node.SendControlHeartbeatAsync());
            completed.Add("control");

            var record = Assert.Single(await node.AuditLedger.ReadAsync(
                node.Route.ProjectId, node.Route.NodeId, CancellationToken));
            Assert.Equal(edit.Id, record.EntityId);
            await using var hub = await OpenHubLedgerAsync(node.CreateHubLedgerPath(), CancellationToken);
            var ledger = hub.GetRequiredService<FederationAuditLedger>();
            var transport = new ControlledAuditLink(ledger) { IsAvailable = true };
            Assert.Equal(1, await node.AuditDispatcher.DispatchAsync(node.Route, transport, CancellationToken));
            Assert.Equal(record, Assert.Single(await ledger.ReadAsync(record.ProjectId, record.OriginNodeId, CancellationToken)));
            completed.Add("audit");
            Assert.Equal(0, dependencies.ApplyCalls);
            return new CoordinatorReadback(completed.ToArray(), dependencies.KeyserverCalls - quadBrainCalls, quadBrainCalls);
        }
    }

    /// <summary>Counts calls at the keyserver and incoming command-application boundaries.</summary>
    private sealed class ObservedEffectDependencies : IKeyServerManifestService, IFederationOperationApplyService
    {
        private int _keyserverCalls;
        private int _applyCalls;

        internal int KeyserverCalls => Volatile.Read(ref _keyserverCalls);
        internal int ApplyCalls => Volatile.Read(ref _applyCalls);

        /// <summary>Records invocations at the actual GitHub dependency boundary without sending requests.</summary>
        /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportDoesNotSendExternalAction and TEST-MCP-236.</remarks>
        internal IGitHubCliService GitHub { get; } = Substitute.For<IGitHubCliService>();

        /// <inheritdoc />
        public Task<TransactionManifestSignResponse> SignManifestAsync(
            TransactionManifestSignRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _keyserverCalls);
            return Task.FromException<TransactionManifestSignResponse>(new InvalidOperationException("fixture keyserver unavailable"));
        }

        /// <inheritdoc />
        public Task<TransactionManifestVerifyResponse> VerifyManifestAsync(
            TransactionManifestVerifyRequest request, CancellationToken cancellationToken = default) =>
            UnexpectedKeyserverCall<TransactionManifestVerifyResponse>();

        /// <inheritdoc />
        public Task<TransactionManifestTraceRecord?> GetManifestAsync(string transactionId, CancellationToken cancellationToken = default) =>
            UnexpectedKeyserverCall<TransactionManifestTraceRecord?>();

        /// <inheritdoc />
        public Task<TransactionManifestTraceReport> GetManifestReportAsync(
            TransactionManifestTraceReportRequest request, CancellationToken cancellationToken = default) =>
            UnexpectedKeyserverCall<TransactionManifestTraceReport>();

        /// <inheritdoc />
        public ValueTask<FederationApplyResult> ApplyAsync(FederationOperationRequest operation, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _applyCalls);
            throw new InvalidOperationException("Historical audit evidence must never reach the application command boundary.");
        }

        /// <summary>Counts every unexpected request to the fixture's unavailable keyserver.</summary>
        private Task<T> UnexpectedKeyserverCall<T>()
        {
            Interlocked.Increment(ref _keyserverCalls);
            return Task.FromException<T>(new InvalidOperationException("Unexpected call to fixture keyserver."));
        }
    }
}
