using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationControlTableContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Binds the approved audit replay and atomic batch cases to the authenticated endpoint and durable ledger.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditRetryIdempotent, TR-MCP-AUDIT-004, TEST-MCP-232.</remarks>
internal sealed class FederationHubAuditProbe(HttpClient client, IServiceProvider services, McpDatabaseProviderOptions controlProvider,
    string token, string firstPublisher, string secondPublisher,
    Func<Task<(string Node, string Published, int Count)>> readHistory, CancellationToken cancellationToken) : IControlProbe
{
    /// <summary>Drives the two inbound cases without supplying fixture-derived acceptance responses.</summary>
    internal Task RunAsync(ControlCase scenario) => AssertScenarioAsync(scenario, this);

    /// <summary>Sends one record with its stable batch ID and leaves the successful response body unread.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditRetryIdempotent and TEST-MCP-232.</remarks>
    public async Task StoreAuditAndDropReceiptAsync(AuditEvent audit)
    {
        using var result = await SendAsync(new(audit.Id, Atlas, [ToRecord(new(Atlas, audit))]),
            HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
    }

    /// <summary>Reads the original receipt independently from the append-only control database.</summary>
    public async Task<AuditReply?> ReadAuditReceiptAsync(Guid auditId)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        var key = $"fa:i:{E1.Node}:{auditId:N}";
        var row = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(item => item.AuditId == key, cancellationToken);
        return row is null ? null : new(200, null, auditId, row.MetadataJson, "received", row.OccurredAtUtc);
    }

    /// <summary>Replays the original batch or sends the changed record in an independent batch.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditRetryIdempotent and TEST-MCP-232.</remarks>
    public async Task<AuditReply> IngestAuditAsync(AuditEvent audit)
    {
        var requestId = audit == E1 ? audit.Id : Guid.NewGuid();
        var response = await IngestAuditBatchAsync(new(requestId, Atlas, [new(Atlas, audit)]));
        return response.Receipts.Count == 0 ? new(response.Status, response.Code, audit.Id, null) :
            Assert.Single(response.Receipts);
    }

    /// <summary>Submits the exact project-scoped batch via live TLS and the public route.</summary>
    public async Task<AuditBatchReply> IngestAuditBatchAsync(AuditBatch batch)
    {
        var request = new FederationAuditBatchRequest(batch.RequestId, batch.ProjectId, batch.Records.Select(ToRecord).ToArray());
        using var response = await SendAsync(request);
        if (response.IsSuccessStatusCode)
        {
            var payload = Assert.IsType<FederationAuditBatchResponse>(await response.Content.ReadFromJsonAsync(
                FederationAuditJsonContext.Default.FederationAuditBatchResponse, cancellationToken));
            Assert.Equal(1, payload.ContractVersion);
            return new((int)response.StatusCode, null, payload.Receipts.Select(receipt =>
                new AuditReply(200, null, receipt.RecordId, receipt.PayloadHash, receipt.Outcome, receipt.ReceivedUtc)).ToArray());
        }

        var failure = Assert.IsType<FederationEnrollmentError>(await response.Content.ReadFromJsonAsync(
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken));
        return new((int)response.StatusCode, failure.Code, []);
    }

    /// <summary>Reads current refs and persisted audit records from independent provider connections.</summary>
    public async Task<ControlState> ReadAsync()
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        var project = Atlas.ToString("D");
        var rows = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == "FederationAuditLedger" && row.WorkspaceId == project)
            .ToArrayAsync(cancellationToken);
        var events = rows.Select(row =>
        {
            var record = Assert.IsType<FederationAuditRecord>(JsonSerializer.Deserialize(
                row.MetadataJson!, StorageAuditJsonContext.Default.FederationAuditRecord));
            return new AuditEvent(record.RecordId, record.OriginNodeId, record.EntityId, record.Payload);
        }).ToArray();
        var (node, published, count) = await readHistory();
        await using var control = FederationHubControlDbContext.Open(controlProvider);
        var reservations = await control.Set<FederationHubHumanIdReservation>().AsNoTracking()
            .Where(row => row.ProjectId == project).ToArrayAsync(cancellationToken);
        return new(node, published, count, [], events, reservations.Select(row => new Reservation(Guid.Parse(row.ReservationId),
            new(Guid.Parse(row.ProjectId), row.EntityKind, row.HumanId, row.NodeId, Guid.Parse(row.RequestId)))).ToArray(), []);
    }

    /// <summary>Creates the portable audit record from the prevalidated scenario inputs.</summary>
    private static FederationAuditRecord ToRecord(ScopedAuditEvent item) => new(
        item.Event.Node, item.Event.Id, item.ProjectId, "Todo", item.Event.Entity, item.Event.Id == E1.Id ? 1 : 2,
        DateTimeOffset.UnixEpoch.AddDays(1), "owner-a", "update", 1,
        FederationAuditRecord.HashPayload(item.Event.Payload), item.Event.Payload);

    /// <summary>Sends an authenticated request without persisting credentials in any test fixture output.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditRetryIdempotent and TEST-MCP-232.</remarks>
    private async Task<HttpResponseMessage> SendAsync(FederationAuditBatchRequest batch,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/audit/batches")
        {
            Content = JsonContent.Create(batch, FederationAuditJsonContext.Default.FederationAuditBatchRequest),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, completion, cancellationToken);
    }

    /// <summary>Leaves origin dispatch and reservation cases to their corresponding runtime binding.</summary>
    Task IControlProbe.RecordOfflineEditAsync(AuditEvent audit) => throw new NotSupportedException();
    Task IControlProbe.RestoreConnectivityAsync() => throw new NotSupportedException();
    /// <summary>Starts both reservation requests before observing either response.</summary>
    public async Task<IReadOnlyList<ReservationReply>> ReserveConcurrentlyAsync(ReservationRequest first, ReservationRequest second) =>
        await Task.WhenAll(ReserveAsync(first), ReserveAsync(second));

    /// <summary>Submits the reservation using the corresponding real node reference token.</summary>
    public async Task<ReservationReply> ReserveAsync(ReservationRequest reservation)
    {
        var payload = new FederationHumanIdReservationRequest(reservation.RequestId, reservation.ProjectId,
            reservation.EntityKind, reservation.HumanId, reservation.Node);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/ids/reservations")
        {
            Content = JsonContent.Create(payload, FederationHumanIdJsonContext.Default.FederationHumanIdReservationRequest),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", reservation.Node == E1.Node
            ? firstPublisher : secondPublisher);
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            var receipt = Assert.IsType<FederationHumanIdReservation>(await response.Content.ReadFromJsonAsync(
                FederationHumanIdJsonContext.Default.FederationHumanIdReservation, cancellationToken));
            var original = receipt.Request;
            Assert.Equal(1, receipt.ContractVersion);
            return new((int)response.StatusCode, null, original.RequestId, new(receipt.ReservationId,
                new(original.ProjectId, original.EntityKind, original.HumanId, original.NodeId, original.RequestId)));
        }

        var error = Assert.IsType<FederationEnrollmentError>(await response.Content.ReadFromJsonAsync(
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken));
        return new((int)response.StatusCode, error.Code, Assert.IsType<Guid>(error.RequestId), null);
    }

    Task IControlProbe.CreateProvisionalTodoAsync(string humanId) => throw new NotSupportedException();
    Task<PublicationReply> IControlProbe.PublishProvisionalAsync(string humanId) => throw new NotSupportedException();
}
