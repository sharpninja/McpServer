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
    /// <summary>Registers reservation and read-only diagnostics on the authenticated node gateway.</summary>
    internal static void Map(WebApplication app)
    {
        app.MapPost("qbrainai/federation/ids/reservations", ReserveAsync).WithMetadata(new FederationNodeEndpoint());
        app.MapGet("qbrainai/federation/ids/reservations", ReadAsync).WithMetadata(new FederationNodeEndpoint());
    }

    /// <summary>Returns only the status of the given ID relative to the authorized enrolled node.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static async Task<IResult> ReadAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore enrollment)
    {
        Guid? boundProject = null;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            var args = context.Request.Query;
            if (args["projectId"] is not { Count: 1 } project || !Guid.TryParseExact(project[0], "D", out var projectId) ||
                projectId == Guid.Empty || args["entityKind"] is not { Count: 1 } kind || args["humanId"] is not { Count: 1 } id)
                return Failure("invalid_request", null);

            boundProject = projectId;
            if (!FederationProjectAuthorization.HasReadScope(projectId, node.Principal))
                return Failure("unauthorized_project", null, boundProject);

            var entityKind = kind.ToString();
            var humanId = id.ToString();
            var outcome = await enrollment.ReadHumanIdReservationOutcomeAsync(projectId, entityKind, humanId,
                node.NodeId, node.OwnerSubjectId, context.RequestAborted).ConfigureAwait(false);
            return Results.Json(new FederationHumanIdReservationOutcome(1, projectId, entityKind, humanId, node.NodeId, outcome),
                FederationHumanIdJsonContext.Default.FederationHumanIdReservationOutcome);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, null, boundProject);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", null, boundProject);
        }
    }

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
    private static IResult Failure(string code, FederationHumanIdReservationRequest? request, Guid? projectId = null)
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
            request?.RequestId, request?.ProjectId ?? projectId, null, status == StatusCodes.Status503ServiceUnavailable, null),
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, statusCode: status);
    }
}

/// <summary>Identifies the status observed by one authorized node without returning the holder's identity.</summary>
/// <param name="ContractVersion">Reservation diagnostics contract version.</param>
/// <param name="ProjectId">Exact project observed by the node.</param>
/// <param name="EntityKind">Observed entity family.</param>
/// <param name="HumanId">Observed human ID.</param>
/// <param name="NodeId">Authenticated node from whose perspective the status was observed.</param>
/// <param name="Outcome">Reserved by the caller, reserved by another node, or unreserved.</param>
internal sealed record FederationHumanIdReservationOutcome(int ContractVersion, Guid ProjectId, string EntityKind,
    string HumanId, string NodeId, string Outcome);

/// <summary>Serializes the human ID reservation and read-only reservation diagnostics.</summary>
/// <remarks>2026-12-11: TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationHumanIdReservationRequest))]
[JsonSerializable(typeof(FederationHumanIdReservation))]
[JsonSerializable(typeof(FederationHumanIdReservationOutcome))]
internal sealed partial class FederationHumanIdJsonContext : JsonSerializerContext;
