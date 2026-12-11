using System.Net.Http.Headers;
using System.Net.Http.Json;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Delivers permanent origin records to the authenticated Federation audit route.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent,
/// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-011, TEST-MCP-232.
/// The worker supplies its pinned transport and a short-lived project-scoped reference credential.</remarks>
internal sealed class FederationAuditHttpTransport(HttpClient pinnedClient,
    Func<Guid, CancellationToken, ValueTask<string>> getAuditGrant, Func<bool> isConnected) : IFederationAuditTransport
{
    /// <inheritdoc />
    public bool IsAvailable => isConnected();

    /// <summary>Sends the immutable record and accepts only its exact typed durable hub receipt.</summary>
    public async Task<FederationAuditReceipt> DeliverAsync(FederationAuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var origin = pinnedClient.BaseAddress;
        if (!IsAvailable || origin is null || origin.Scheme != Uri.UriSchemeHttps ||
            origin.UserInfo.Length != 0 || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new FederationHistoryException("remote_unavailable");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/audit/batches")
        {
            Content = JsonContent.Create(new FederationAuditBatchRequest(record.RecordId, record.ProjectId, [record]),
                FederationAuditJsonContext.Default.FederationAuditBatchRequest),
        };
        var grant = await getAuditGrant(record.ProjectId, cancellationToken).ConfigureAwait(false);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant);
        using var reply = await pinnedClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!reply.IsSuccessStatusCode)
            throw new FederationHistoryException("remote_unavailable");

        var result = await reply.Content.ReadFromJsonAsync(FederationAuditJsonContext.Default.FederationAuditBatchResponse,
            cancellationToken).ConfigureAwait(false);
        if (result is not { ContractVersion: 1, Receipts: [var receipt] } ||
            receipt.OriginNodeId != record.OriginNodeId || receipt.RecordId != record.RecordId ||
            receipt.PayloadHash != record.PayloadHash || receipt.ReceivedUtc == default ||
            receipt.Outcome is not ("received" or "already_received"))
            throw new FederationHistoryException("remote_unavailable");

        return new(record.OriginNodeId, record.RecordId, record.PayloadHash);
    }
}
