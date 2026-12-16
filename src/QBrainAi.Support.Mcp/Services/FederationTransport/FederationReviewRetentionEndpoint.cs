using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Accepts exact private review pins from authorized nodes and acknowledges the retained archive.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
/// TR-MCP-FEDERATION-007 and TEST-MCP-228. All physical destinations come from the hub.</remarks>
internal static class FederationReviewRetentionEndpoint
{
    internal const string PrepareRoute = "/qbrainai/federation/control/review-prepare";
    internal const string RetainRoute = "/qbrainai/federation/control/review-retain";

    /// <summary>Maps authenticated private ingress discovery and protected retention.</summary>
    internal static void Map(WebApplication app)
    {
        app.MapPost(PrepareRoute, PrepareAsync).WithMetadata(new FederationNodeEndpoint());
        app.MapPost(RetainRoute, RetainAsync).WithMetadata(new FederationNodeEndpoint());
    }

    /// <summary>Returns only the request-bound selector allocated to this authorized project and node.</summary>
    private static Task<IResult> PrepareAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore enrollment, FederationNativeRemoteCatalog native,
        FederationHubPublicRepositories repositories, FederationBranchEditLeaseStore gates,
        FederationHubReviewReceiptStore receipts, IHostApplicationLifetime lifetime) =>
        HandleAsync(context, admission, enrollment, native, repositories, gates, receipts, lifetime.ApplicationStopping, prepare: true);

    /// <summary>Serializes archive admission with the native ingress writer for the exact project and node.</summary>
    private static Task<IResult> RetainAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore enrollment, FederationNativeRemoteCatalog native,
        FederationHubPublicRepositories repositories, FederationBranchEditLeaseStore gates,
        FederationHubReviewReceiptStore receipts, IHostApplicationLifetime lifetime) =>
        HandleAsync(context, admission, enrollment, native, repositories, gates, receipts, lifetime.ApplicationStopping, prepare: false);

    /// <summary>Admits a review only for the exact branch membership and configured private ingress.</summary>
    private static async Task<IResult> HandleAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore enrollment, FederationNativeRemoteCatalog native,
        FederationHubPublicRepositories repositories, FederationBranchEditLeaseStore gates,
        FederationHubReviewReceiptStore receipts, CancellationToken stopping, bool prepare)
    {
        FederationReviewRetentionRequest? request = null;
        var cancellationToken = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            if (context.Request.HasJsonContentType())
                request = await context.Request.ReadFromJsonAsync(
                    FederationReviewRetentionJsonContext.Default.FederationReviewRetentionRequest, cancellationToken).ConfigureAwait(false);
            if (request is null || request.ProjectId == Guid.Empty || request.ReviewId == Guid.Empty ||
                !FederationBranchLifecycleService.IsOrdinaryBranch(request.Branch))
                return Failure("invalid_request", request);

            if (!FederationProjectAuthorization.HasControlScope(request.ProjectId, node.Principal) ||
                !await enrollment.HasBranchMembershipAsync(request.ProjectId, request.Branch, node.NodeId,
                    node.OwnerSubjectId, cancellationToken).ConfigureAwait(false))
                return Failure("unauthorized_project", request);

            var ingress = native.ResolveReviewIngress(request.ProjectId, node.NodeId);
            var key = ingress.Upload ?? throw new FederationHistoryException("unauthorized_project");
            var catalog = repositories.ResolveReviewIngress(key);
            var source = catalog.UploadArchiveDirectory ?? throw new FederationHistoryException("remote_unavailable");
            var review = new FederationArchivedConflict(request.ReviewId, request.BaseHead, request.LocalHead,
                request.IncomingHead, $"review/{request.ReviewId:D}/candidate", request.CandidateHead);
            _ = review.ReadPins();
            if (prepare)
                return Results.Json(new FederationReviewIngress(ingress.Path, key.RequestId),
                    FederationReviewRetentionJsonContext.Default.FederationReviewIngress);

            await using var gate = await gates.EnterAsync(key.Scope, cancellationToken).ConfigureAwait(false);
            var scope = new FederationBranchScope(request.ProjectId, node.NodeId, request.Branch);
            // Keep the durable result even if the sender loses its connection during the copy.
            var receipt = await receipts.RetainAsync(scope, review, node.OwnerSubjectId, catalog.ConnectionString, source,
                stopping).ConfigureAwait(false);
            return Results.Json(receipt, FederationReviewRetentionJsonContext.Default.FederationRetainedReviewReceipt);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, request);
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", request);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            return Failure("remote_unavailable", request);
        }
    }

    /// <summary>Reports a stable error while leaving private repositories and credentials off the wire.</summary>
    private static IResult Failure(string code, FederationReviewRetentionRequest? request)
    {
        var status = code switch
        {
            "invalid_request" => StatusCodes.Status400BadRequest,
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "identity_unavailable" or "remote_unavailable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Json(new FederationEnrollmentError(1, code, "Federation review retention could not complete.",
            request?.ReviewId, request?.ProjectId, request?.Branch, status == StatusCodes.Status503ServiceUnavailable, null),
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, statusCode: status);
    }
}

/// <summary>Binds the retention request to one branch and four immutable native roots.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
/// TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed record FederationReviewRetentionRequest(Guid ProjectId, string Branch, Guid ReviewId, string BaseHead,
    string LocalHead, string IncomingHead, string CandidateHead);

/// <summary>Advertises the private wire selector and configured upload grant binding.</summary>
/// <remarks>2026-12-13: TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed record FederationReviewIngress(string WirePath, Guid RequestId);

/// <summary>Defines the typed private retention command and receipt wire contract.</summary>
/// <remarks>2026-12-13: TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationReviewRetentionRequest))]
[JsonSerializable(typeof(FederationReviewIngress))]
[JsonSerializable(typeof(FederationRetainedReviewReceipt))]
internal sealed partial class FederationReviewRetentionJsonContext : JsonSerializerContext;