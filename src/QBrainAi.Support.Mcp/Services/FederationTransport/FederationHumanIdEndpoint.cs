using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Reserves human IDs only for currently authorized project publishers.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-SimultaneousHumanIdReservation,
/// TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
internal static class FederationHumanIdEndpoint
{
    /// <summary>Registers the typed reservation operation on the authenticated node gateway.</summary>
    internal static void Map(WebApplication app) =>
        app.MapPost("qbrainai/federation/ids/reservations", ReserveAsync).WithMetadata(new FederationNodeEndpoint());

    /// <summary>Checks the node and publish scope before attempting an immutable reservation.</summary>
    private static async Task<IResult> ReserveAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore enrollment)
    {
        FederationHumanIdReservationRequest? request = null;
        var cancellationToken = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            if (!context.Request.HasJsonContentType())
                return Failure("invalid_request", null);

            request = await context.Request.ReadFromJsonAsync(
                FederationHumanIdJsonContext.Default.FederationHumanIdReservationRequest, cancellationToken).ConfigureAwait(false);
            if (request is null || !request.IsValid())
                return Failure("invalid_request", request);

            if (!string.Equals(request.NodeId, node.NodeId, StringComparison.Ordinal) ||
                !FederationProjectAuthorization.HasPublishScope(request.ProjectId, node.Principal))
                return Failure("unauthorized_project", request);

            var (receipt, created) = await enrollment.ReserveHumanIdAsync(request, node.OwnerSubjectId, cancellationToken)
                .ConfigureAwait(false);
            return Results.Json(receipt, FederationHumanIdJsonContext.Default.FederationHumanIdReservation,
                statusCode: created ? StatusCodes.Status201Created : StatusCodes.Status200OK);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, request);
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

    /// <summary>Returns the stable reservation refusal without identifying an unrelated holder.</summary>
    private static IResult Failure(string code, FederationHumanIdReservationRequest? request)
    {
        var status = code switch
        {
            "invalid_request" => StatusCodes.Status400BadRequest,
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "request_id_conflict" or "human_id_reserved" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status503ServiceUnavailable,
        };
        return Results.Json(new FederationEnrollmentError(1, code, "The human ID reservation could not complete.",
            request?.RequestId, request?.ProjectId, null, status == StatusCodes.Status503ServiceUnavailable, null),
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, statusCode: status);
    }
}

/// <summary>Serializes the human ID reservation request and durable response.</summary>
/// <remarks>2026-12-11: TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationHumanIdReservationRequest))]
[JsonSerializable(typeof(FederationHumanIdReservation))]
internal sealed partial class FederationHumanIdJsonContext : JsonSerializerContext;
