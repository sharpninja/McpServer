using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Exposes authorized subscriptions, worker claims and fenced node reports.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-PollReadDoesNotAcknowledge/ac-AckOldGenerationPreservesNewRequest,
/// FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess, TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
internal static class FederationSyncEndpoint
{
    /// <summary>Registers the read-only poll and explicit control mutations.</summary>
    internal static void Map(WebApplication app)
    {
        const string path = "qbrainai/federation/control/";
        app.MapPost(path + "poll", PollAsync).WithMetadata(new FederationNodeEndpoint());
        app.MapPost(path + "claim", ClaimAsync).WithMetadata(new FederationNodeEndpoint());
        app.MapPost(path + "request", RequestSyncAsync).WithMetadata(new FederationNodeEndpoint());
        app.MapPost(path + "report", ReportAsync).WithMetadata(new FederationNodeEndpoint());
    }

    /// <summary>Returns only the authenticated node's pending work for the requested project.</summary>
    private static async Task<IResult> PollAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore store)
    {
        FederationSyncPollRequest? request = null;
        var cancellationToken = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            if (!context.Request.HasJsonContentType())
                return Failure("invalid_request", null, null, null);
            request = await context.Request.ReadFromJsonAsync(FederationSyncJsonContext.Default.FederationSyncPollRequest,
                cancellationToken).ConfigureAwait(false);
            if (request is null || request.ProjectId == Guid.Empty ||
                request.Branch is not null && !FederationBranchLifecycleService.IsOrdinaryBranch(request.Branch))
                return Failure("invalid_request", null, request?.ProjectId, request?.Branch);
            if (!FederationProjectAuthorization.HasControlScope(request.ProjectId, node.Principal))
                return Failure("unauthorized_project", null, request.ProjectId, request.Branch);

            var work = await store.PollAsync(request.ProjectId, request.Branch, node.NodeId, node.OwnerSubjectId, cancellationToken)
                .ConfigureAwait(false);
            return Results.Json(work, FederationSyncJsonContext.Default.FederationSyncPoll);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, null, request?.ProjectId, request?.Branch);
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", null, null, null);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", null, request?.ProjectId, request?.Branch);
        }
    }

    /// <summary>Allocates the reconnecting worker's durable fence in a separate control operation.</summary>
    private static Task<IResult> ClaimAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore store) => ApplyAsync(context, admission, store.ClaimWorkerAsync, report: false);

    /// <summary>Advances the authorized subscription even if the published head is unchanged.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
    private static Task<IResult> RequestSyncAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore store) => ApplyAsync(context, admission, store.RequestSyncAsync, report: false);

    /// <summary>Accepts the observed generation under the current worker and hub fences.</summary>
    private static Task<IResult> ReportAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore store, FederationHubPublicRepositories repositories) =>
        ApplyAsync(context, admission, (request, node, owner, cancellationToken) =>
            store.ReportAsync(request, node, owner, (target, accepted, token) =>
                repositories.ContainsPublishedTargetAsync(request.ProjectId, request.Branch, target, accepted, token),
                cancellationToken), report: true);

    /// <summary>Applies one typed mutation under the exact scope and records a safe public error code.</summary>
    private static async Task<IResult> ApplyAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        Func<FederationSyncCommand, string, string, CancellationToken, Task<FederationSyncOperationReceipt>> apply, bool report)
    {
        FederationSyncCommand? request = null;
        var cancellationToken = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            if (!context.Request.HasJsonContentType())
                return Failure("invalid_request", null, null, null);
            request = await context.Request.ReadFromJsonAsync(FederationSyncJsonContext.Default.FederationSyncCommand,
                cancellationToken).ConfigureAwait(false);
            if (request is null || !IsValid(request, report))
                return Failure("invalid_request", request?.RequestId, request?.ProjectId, request?.Branch);
            if (!FederationProjectAuthorization.HasControlScope(request.ProjectId, node.Principal))
                return Failure("unauthorized_project", request.RequestId, request.ProjectId, request.Branch);

            var result = await apply(request, node.NodeId, node.OwnerSubjectId, cancellationToken).ConfigureAwait(false);
            return Results.Json(result, FederationSyncJsonContext.Default.FederationSyncOperationReceipt);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, request?.RequestId, request?.ProjectId, request?.Branch);
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", null, null, null);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", request?.RequestId, request?.ProjectId, request?.Branch);
        }
    }

    /// <summary>Requires report fields only for worker reports and exact epoch scope for all requests.</summary>
    private static bool IsValid(FederationSyncCommand request, bool report)
    {
        if (request.ProjectId == Guid.Empty || request.HubEpoch == Guid.Empty || request.RequestId == Guid.Empty ||
            !FederationBranchLifecycleService.IsOrdinaryBranch(request.Branch))
            return false;
        if (!report)
            return request.WorkerEpoch is null && request.ObservedGeneration is null &&
                request.AcceptedHead is null && request.Outcome is null;
        if (request.WorkerEpoch is not > 0 || request.ObservedGeneration is not >= 0 ||
            request.AcceptedHead is not null && !FederationHistorySql.IsHash(request.AcceptedHead))
            return false;

        return request.Outcome switch
        {
            "accepted" => request.AcceptedHead is not null,
            "waiting_local_work" or "needs_review" or "incompatible_schema" or "denied" => true,
            _ => false,
        };
    }

    /// <summary>Returns stable, scoped response details without exposing storage errors.</summary>
    private static IResult Failure(string code, Guid? request, Guid? project, string? branch)
    {
        var status = code switch
        {
            "invalid_request" => StatusCodes.Status400BadRequest,
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "identity_unavailable" or "remote_unavailable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Json(new FederationEnrollmentError(1, code, "Federation control request could not complete.",
            request, project, branch, status == StatusCodes.Status503ServiceUnavailable, null),
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, statusCode: status);
    }
}

/// <summary>Scopes a read-only poll to an enrolled project and optional exact branch.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-PollReadDoesNotAcknowledge, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
internal sealed record FederationSyncPollRequest(Guid ProjectId, string? Branch = null);

/// <summary>Serializes the canonical authenticated control payloads.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179/181 and TEST-MCP-227/229.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationSyncPollRequest))]
[JsonSerializable(typeof(FederationSyncPoll))]
[JsonSerializable(typeof(FederationSyncCommand))]
[JsonSerializable(typeof(FederationSyncOperationReceipt))]
internal sealed partial class FederationSyncJsonContext : JsonSerializerContext;
