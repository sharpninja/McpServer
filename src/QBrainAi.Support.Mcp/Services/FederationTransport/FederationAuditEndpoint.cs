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
    /// <summary>Registers the canonical node audit operation.</summary>
    internal static void Map(WebApplication app) =>
        app.MapPost("qbrainai/federation/audit/batches", ReceiveAsync).WithMetadata(new FederationNodeEndpoint());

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
            "request_id_conflict" or "audit_id_conflict" => StatusCodes.Status409Conflict,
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
internal sealed record FederationAuditBatchRequest(Guid RequestId, Guid ProjectId, IReadOnlyList<FederationAuditRecord> Records);

/// <summary>Returns the durable receipt for each submitted record in request order.</summary>
/// <remarks>2026-12-11: TR-MCP-AUDIT-004, TEST-MCP-232.</remarks>
internal sealed record FederationAuditBatchResponse(int ContractVersion, IReadOnlyList<FederationAuditDeliveryReceipt> Receipts);

/// <summary>Serializes authenticated audit protocol requests and responses.</summary>
/// <remarks>2026-12-11: TR-MCP-AUDIT-004, TEST-MCP-232.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationAuditBatchRequest))]
[JsonSerializable(typeof(FederationAuditBatchResponse))]
internal sealed partial class FederationAuditJsonContext : JsonSerializerContext;
