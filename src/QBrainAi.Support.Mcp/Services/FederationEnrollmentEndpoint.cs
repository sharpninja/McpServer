using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Maps the hub's project enrollment route to scoped authorization and durable data.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject and ac-UnauthorizedProjectDenied,
/// FR-MCP-185 ac-ForeignProjectCloneDenied, TR-MCP-FEDERATION-003/010/012, TEST-MCP-224/231/233.
/// The branch lookup is performed only after the exact project grant and owner binding are verified.</remarks>
internal static class FederationEnrollmentEndpoint
{
    /// <summary>Registers the canonical Federation enrollment route.</summary>
    internal static void Map(WebApplication app) =>
        app.MapPost("qbrainai/federation/enroll", EnrollAsync).WithMetadata(new FederationNodeEndpoint());

    /// <summary>Handles token-authorized enrollment and returns the same immutable payload for replay.</summary>
    private static async Task<IResult> EnrollAsync(
        HttpContext context, FederationReferenceTokenAdmission admission, FederationHubEnrollmentStore enrollment,
        FederationHubPublicRepositories repositories, FederationBranchEditLeaseStore gates)
    {
        FederationHubEnrollmentRequest? request = null;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            if (!context.Request.HasJsonContentType())
                return Failure("invalid_request", null);

            request = await context.Request.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationHubEnrollmentRequest, context.RequestAborted)
                .ConfigureAwait(false);
            if (request is null || request.ProjectId == Guid.Empty)
                return Failure("invalid_request", request);
            if (!FederationProjectAuthorization.HasEnrollScope(request.ProjectId, node.Principal) ||
                !string.Equals(node.OwnerSubjectId, request.OwnerSubjectId, StringComparison.Ordinal))
                return Failure("unauthorized_project", request);

            var response = await enrollment.EnrollAsync(node.NodeId, request, async (projectId, branch, cancellationToken) =>
            {
                var head = await repositories.ReadHeadAsync(projectId, branch, cancellationToken).ConfigureAwait(false);
                return await enrollment.ReadOrInitializeTargetAsync(projectId, branch, head, cancellationToken)
                    .ConfigureAwait(false);
            }, context.RequestAborted, (projectId, branch, token) =>
                gates.EnterAsync(FederationHubPublicRepositories.Scope(projectId, branch), token)).ConfigureAwait(false);

            return Results.Json(new FederationHubEnrollmentResponse(1, response.Enrollment),
                FederationEnrollmentJsonContext.Default.FederationHubEnrollmentResponse,
                statusCode: response.AlreadyEnrolled ? StatusCodes.Status200OK : StatusCodes.Status201Created);
        }
        catch (FederationHistoryException exception)
        {
            return Failure(exception.Code, request);
        }
        catch (Exception exception) when (exception is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", null);
        }
        catch (Exception exception) when (exception is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", request);
        }
    }

    /// <summary>Maps canonical protocol failures without returning underlying exception messages or object details.</summary>
    private static IResult Failure(string code, FederationHubEnrollmentRequest? request)
    {
        var status = code switch
        {
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "not_found" => StatusCodes.Status404NotFound,
            "identity_unavailable" or "remote_unavailable" => StatusCodes.Status503ServiceUnavailable,
            "unsupported_capability" => StatusCodes.Status501NotImplemented,
            "invalid_request" => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Json(new FederationEnrollmentError(1, code, "Federation enrollment could not complete.",
            request?.RequestId, request?.ProjectId, request?.Branch,
            status == StatusCodes.Status503ServiceUnavailable, null),
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, statusCode: status);
    }
}

/// <summary>Returns the original enrollment payload in the versioned Federation response.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject, TR-MCP-FEDERATION-003/010, TEST-MCP-224.</remarks>
internal sealed record FederationHubEnrollmentResponse(int ContractVersion, FederationHubEnrollmentRequest Enrollment);

/// <summary>Returns the stable Federation error envelope for enrollment.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-UnauthorizedProjectDenied, TR-MCP-FEDERATION-010, TEST-MCP-224/231.</remarks>
internal sealed record FederationEnrollmentError(
    int ContractVersion, string Code, string Message, Guid? RequestId, Guid? ProjectId, string? Branch,
    bool Retryable, object? Details);

/// <summary>Serializes the enrollment contract without reflection.</summary>
/// <remarks>2026-12-11: TR-MCP-FEDERATION-010, TEST-MCP-231.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationHubEnrollmentRequest))]
[JsonSerializable(typeof(FederationHubEnrollmentResponse))]
[JsonSerializable(typeof(FederationEnrollmentError))]
[JsonSerializable(typeof(FederationNativeHelperResponse))]
internal sealed partial class FederationEnrollmentJsonContext : JsonSerializerContext;
