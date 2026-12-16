using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Delivers permanent origin records to the authenticated Federation audit route.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent,
/// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-011, TEST-MCP-232.
/// The worker supplies its pinned transport and a short-lived project-scoped reference credential.
/// 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. Bind recovery to the authenticated hub epoch.</remarks>
internal sealed class FederationAuditHttpTransport(HttpClient pinnedClient,
    Func<Guid, CancellationToken, ValueTask<string>> getAuditGrant, Func<bool> isConnected, Guid? hubEpoch = null) : IFederationAuditTransport
{
    /// <inheritdoc />
    public bool IsAvailable => isConnected();

    /// <summary>Sends the immutable record and accepts only its exact typed durable hub receipt.</summary>
    public async Task<FederationAuditReceipt> DeliverAsync(FederationAuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        EnsureAvailable();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/audit/batches")
        {
            Content = JsonContent.Create(new FederationAuditBatchRequest(record.RecordId, record.ProjectId, [record])
            {
                HubEpoch = hubEpoch,
            }, FederationAuditJsonContext.Default.FederationAuditBatchRequest),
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

    /// <summary>Offers exact origin identities and verifies that the server compared the requested hub epoch.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.</remarks>
    internal async Task<IReadOnlyList<FederationAuditRecordKey>> RequestMissingAsync(Guid projectId,
        IReadOnlyList<FederationAuditRecordKey> offered, CancellationToken cancellationToken)
    {
        EnsureAvailable();
        if (hubEpoch is not { } epoch || epoch == Guid.Empty)
            throw new FederationHistoryException("invalid_request");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/audit/inventory")
        {
            Content = JsonContent.Create(new FederationAuditInventoryRequest(projectId, epoch, offered),
                FederationAuditJsonContext.Default.FederationAuditInventoryRequest),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
            await getAuditGrant(projectId, cancellationToken).ConfigureAwait(false));
        using var reply = await pinnedClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!reply.IsSuccessStatusCode)
        {
            if (reply.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
                throw new FederationHistoryException("unsupported_capability");
            var problem = await reply.Content.ReadFromJsonAsync(FederationEnrollmentJsonContext.Default.FederationEnrollmentError,
                cancellationToken).ConfigureAwait(false);
            throw new FederationHistoryException(problem?.Code is "audit_id_conflict" or "hub_epoch_changed"
                ? problem.Code : "remote_unavailable");
        }

        var result = await reply.Content.ReadFromJsonAsync(FederationAuditJsonContext.Default.FederationAuditInventoryResponse,
            cancellationToken).ConfigureAwait(false);
        if (result is not { ContractVersion: 1, Missing: not null } || result.HubEpoch != epoch)
            throw new FederationHistoryException("remote_unavailable");

        // 2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.
        // A record-only inventory from a previous hub version cannot establish durable receipt parity.
        if (!result.ReceiptsVerified)
            throw new FederationHistoryException("unsupported_capability");

        return result.Missing;
    }

    /// <summary>Restricts both normal and recovery audit requests to the configured pinned HTTPS origin.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
    private void EnsureAvailable()
    {
        var origin = pinnedClient.BaseAddress;
        if (!IsAvailable || origin is null || origin.Scheme != Uri.UriSchemeHttps ||
            origin.UserInfo.Length != 0 || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new FederationHistoryException("remote_unavailable");
    }
}
