using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Receives node audit batches on the authenticated hub gateway.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent,
/// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-011, TEST-MCP-232.</remarks>
internal static class FederationAuditEndpoint
{
    /// <summary>Registers node audit delivery and inventory reconciliation on the same authenticated gateway.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.</remarks>
    internal static void Map(WebApplication app)
    {
        app.MapPost("qbrainai/federation/audit/batches", ReceiveAsync).WithMetadata(new FederationNodeEndpoint());
        app.MapPost("qbrainai/federation/audit/inventory", CompareInventoryAsync).WithMetadata(new FederationNodeEndpoint());
    }

    /// <summary>Requests exact missing records for the current hub epoch from the authenticated origin only.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.</remarks>
    private static async Task<IResult> CompareInventoryAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore enrollment, FederationAuditLedger ledger)
    {
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            var token = context.RequestAborted;
            var request = context.Request.HasJsonContentType()
                ? await context.Request.ReadFromJsonAsync(FederationAuditJsonContext.Default.FederationAuditInventoryRequest, token)
                    .ConfigureAwait(false)
                : null;
            if (request is null || request.ProjectId == Guid.Empty || request.HubEpoch == Guid.Empty ||
                request.Offered is not { Count: > 0 and <= FederationAuditRecordKey.MaxBatchSize } ||
                request.Offered.Any(key => key is null || key.RecordId == Guid.Empty ||
                    key.PayloadHash is not { Length: 64 } || !key.PayloadHash.All(char.IsAsciiHexDigit)) ||
                request.Offered.DistinctBy(key => key.RecordId).Count() != request.Offered.Count)
                return Failure("invalid_request", null);

            if (!FederationProjectAuthorization.HasAuditScope(request.ProjectId, node.Principal) ||
                !await enrollment.HasMembershipAsync(request.ProjectId, node.NodeId, node.OwnerSubjectId, token)
                    .ConfigureAwait(false))
                return Failure("unauthorized_project", null);

            if (await enrollment.GetCurrentHubEpochAsync(token).ConfigureAwait(false) != request.HubEpoch)
                return Failure("hub_epoch_changed", null);

            var missing = await ledger.FindMissingRecordsAsync(request.ProjectId, node.NodeId, request.Offered, token)
                .ConfigureAwait(false);
            return Results.Json(new FederationAuditInventoryResponse(1, request.HubEpoch, missing) { ReceiptsVerified = true },
                FederationAuditJsonContext.Default.FederationAuditInventoryResponse);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, null);
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", null);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", null);
        }
    }

    /// <summary>Introspects the token, checks scope and ownership, and applies the entire sanitized batch.</summary>
    private static async Task<IResult> ReceiveAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore enrollment, FederationAuditLedger ledger, ISessionLogSanitizer sanitizer,
        IOptions<SessionLogSanitizationOptions> sanitization, TimeProvider clock)
    {
        FederationAuditBatchRequest? request = null;
        var cancellationToken = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            if (!context.Request.HasJsonContentType())
                return Failure("invalid_request", null);

            request = await context.Request.ReadFromJsonAsync(FederationAuditJsonContext.Default.FederationAuditBatchRequest,
                cancellationToken).ConfigureAwait(false);
            if (request is null || request.ProjectId == Guid.Empty || request.RequestId == Guid.Empty ||
                request.Records is not { Count: > 0 } || request.Records.Any(record => record is null))
                return Failure("invalid_request", request);

            if (!FederationProjectAuthorization.HasAuditScope(request.ProjectId, node.Principal) ||
                !await enrollment.HasMembershipAsync(request.ProjectId, node.NodeId, node.OwnerSubjectId, cancellationToken)
                    .ConfigureAwait(false) ||
                request.Records.Any(record => record.ProjectId != request.ProjectId ||
                    !string.Equals(record.OriginNodeId, node.NodeId, StringComparison.Ordinal)))
                return Failure("unauthorized_project", request);

            // 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
            // A recovery batch cannot acknowledge an inventory from a previous hub epoch.
            if (request.HubEpoch is { } expectedEpoch &&
                await enrollment.GetCurrentHubEpochAsync(cancellationToken).ConfigureAwait(false) != expectedEpoch)
                return Failure("hub_epoch_changed", request);

            if (!sanitization.Value.Enabled)
                return Failure("unsupported_capability", request);
            if (request.Records.Any(record => HasSecret(record, sanitizer)))
                return Failure("secret_detected", request);

            var receipts = await ledger.ReceiveBatchAsync(request.ProjectId, node.NodeId, request.RequestId,
                request.Records, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return Results.Json(new FederationAuditBatchResponse(1, receipts),
                FederationAuditJsonContext.Default.FederationAuditBatchResponse);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, request);
        }
        catch (InvalidDataException error)
        {
            var code = error.Message is "unauthorized_project" or "request_id_conflict" or "audit_id_conflict"
                ? error.Message : "invalid_request";
            return Failure(code, request);
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", null);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", request);
        }
    }

    /// <summary>Refuses payloads or record metadata that would require secret redaction.</summary>
    private static bool HasSecret(FederationAuditRecord record, ISessionLogSanitizer sanitizer) =>
        new[] { record.EntityId, record.EntityKind, record.Actor, record.Action, record.Payload }.Any(
            value => value is not null && !string.Equals(value, sanitizer.SanitizeString(value), StringComparison.Ordinal));

    /// <summary>Returns only the stable code and safe request correlation fields.</summary>
    private static IResult Failure(string code, FederationAuditBatchRequest? request)
    {
        var status = code switch
        {
            "invalid_request" => StatusCodes.Status400BadRequest,
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "request_id_conflict" or "audit_id_conflict" or "hub_epoch_changed" => StatusCodes.Status409Conflict,
            "secret_detected" => StatusCodes.Status422UnprocessableEntity,
            "unsupported_capability" => StatusCodes.Status501NotImplemented,
            _ => StatusCodes.Status503ServiceUnavailable,
        };
        return Results.Json(new FederationEnrollmentError(1, code, "Federation audit delivery could not complete.",
            request?.RequestId, request?.ProjectId, null, status == StatusCodes.Status503ServiceUnavailable, null),
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, statusCode: status);
    }
}

/// <summary>Identifies a batch and its independently scoped immutable records.</summary>
/// <remarks>2026-12-11: TR-MCP-AUDIT-004, TEST-MCP-232.</remarks>
internal sealed record FederationAuditBatchRequest(Guid RequestId, Guid ProjectId, IReadOnlyList<FederationAuditRecord> Records)
{
    /// <summary>Identifies the epoch that requested a recovery resend. Ordinary delivery omits the field.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? HubEpoch { get; init; }
}

/// <summary>Offers exact origin ledger identities for comparison with the restored hub.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
internal sealed record FederationAuditInventoryRequest(Guid ProjectId, Guid HubEpoch,
    IReadOnlyList<FederationAuditRecordKey> Offered);

/// <summary>Identifies only the immutable records absent in the verified hub epoch.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
internal sealed record FederationAuditInventoryResponse(int ContractVersion, Guid HubEpoch,
    IReadOnlyList<FederationAuditRecordKey> Missing)
{
    /// <summary>Confirms that inventory checked durable receiver receipts as well as record payload hashes.</summary>
    /// <remarks>2026-12-16: FR-MCP-184 ac-AuditBackfillVerified; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    public bool ReceiptsVerified { get; init; }
}

/// <summary>Returns the durable receipt for each submitted record in request order.</summary>
/// <remarks>2026-12-11: TR-MCP-AUDIT-004, TEST-MCP-232.</remarks>
internal sealed record FederationAuditBatchResponse(int ContractVersion, IReadOnlyList<FederationAuditDeliveryReceipt> Receipts);

/// <summary>Serializes authenticated audit protocol requests and responses.</summary>
/// <remarks>2026-12-11: TR-MCP-AUDIT-004, TEST-MCP-232.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationAuditBatchRequest))]
[JsonSerializable(typeof(FederationAuditBatchResponse))]
[JsonSerializable(typeof(FederationAuditInventoryRequest))]
[JsonSerializable(typeof(FederationAuditInventoryResponse))]
internal sealed partial class FederationAuditJsonContext : JsonSerializerContext;
