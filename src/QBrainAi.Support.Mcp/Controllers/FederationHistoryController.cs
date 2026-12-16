using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Controllers;

/// <summary>Serves branch-bound project history and explicit local commit operations.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, FR-MCP-175 ac-VersionCommitTriggersSync,
/// FR-MCP-184 ac-CommitPreviewBlocksSecret and FR-MCP-189 ac-CommitRetryReturnsSameHash/ac-PreviewChangeRequiresReview.
/// TR-MCP-FEDERATION-002/010/011/016 and TEST-MCP-223/232/237.</remarks>
[ApiController]
[Route("qbrainai/federation/projects/{projectId:guid}")]
[Route("mcpserver/federation/projects/{projectId:guid}")]
public sealed class FederationHistoryController(
    FederationLocalHistoryService history, FederationBranchLifecycleService branches,
    WorkspaceContext workspace, FederationProjectCatalog projects, TimeProvider clock,
    IOptions<FederationOptions> options) : ControllerBase
{
    /// <summary>Reads the exact local branch state for an authorized project.</summary>
    [HttpGet("status")]
    public Task<IActionResult> StatusAsync(Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var state = await history.StatusAsync(route, cancellationToken).ConfigureAwait(false);
            // 2026-12-13: FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.
            var reviewStore = HttpContext.RequestServices.GetRequiredService<FederationReviewControlStore>();
            var reviews = await reviewStore.ReadOpenAgesAsync(route.Scope, cancellationToken).ConfigureAwait(false);
            // 2026-12-13: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.
            var waiting = await reviewStore.ReadWaitingAgeAsync(route.Scope, cancellationToken).ConfigureAwait(false);
            // 2026-12-13: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TEST-MCP-229.
            var requiredSchema = await reviewStore.ReadRequiredSchemaAsync(route.Scope, state.Local.Head,
                state.Published?.Head, state.Published?.HubEpoch, cancellationToken).ConfigureAwait(false);
            return Ok(new
            {
                contractVersion = 1, projectId, branch = route.Branch, localHead = state.Local.Head,
                state.Local.WorkingSet, state.Local.Dirty, publishedHead = state.Published?.Head,
                hubEpoch = state.Published?.HubEpoch, observedUtc = state.Published?.ObservedUtc, stale = IsStale(state.Published?.ObservedUtc, clock.GetUtcNow()),
                waitingLocalWorkAgeSeconds = waiting?.AgeSeconds,
                waitingLocalWorkSeverity = waiting?.Severity,
                incomingTarget = waiting is null ? requiredSchema?.Target : state.Published?.Head,
                requiredSchemaVersion = requiredSchema?.Version, requiredSchemaCommit = requiredSchema?.Commit,
                reviewCount = reviews.Count, oldestReviewAgeSeconds = reviews.Count == 0 ? (int?)null : reviews[0].AgeSeconds,
                reviews = reviews.Select(review => new { reviewId = review.Id, review.Severity, review.AgeSeconds }),
            });
        });

    /// <summary>Lists durable conflict reviews for the authorized local project and selected branch.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-ReviewAgeVisible,
    /// TR-MCP-FEDERATION-007/010 and TEST-MCP-228.</remarks>
    [HttpGet("conflicts")]
    public Task<IActionResult> ConflictsAsync(Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reviewStore = HttpContext.RequestServices.GetRequiredService<FederationReviewControlStore>();
            var reviews = await reviewStore.ReadReviewsAsync(route.Scope, null, cancellationToken).ConfigureAwait(false);
            return Ok(new { contractVersion = 1, projectId, branch = route.Branch, items = reviews });
        });

    /// <summary>Reads the exact archived alternatives for one independently authorized branch review.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228.</remarks>
    [HttpGet("conflicts/{reviewId:guid}")]
    public Task<IActionResult> ConflictAsync(Guid projectId, Guid reviewId, [FromQuery] string? branch,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reviewStore = HttpContext.RequestServices.GetRequiredService<FederationReviewControlStore>();
            var reviews = await reviewStore.ReadReviewsAsync(route.Scope, reviewId, cancellationToken).ConfigureAwait(false);
            return reviews.SingleOrDefault() is { } review
                ? Ok(new { contractVersion = 1, review })
                : Failure("not_found", projectId, route.Branch, null);
        });

    /// <summary>Previews the retained alternatives against the current local and authoritative incoming heads.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    [HttpGet("conflicts/{reviewId:guid}/preview")]
    public Task<IActionResult> ReviewPreviewAsync(Guid projectId, Guid reviewId, [FromQuery] string? branch,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var store = HttpContext.RequestServices.GetRequiredService<FederationReviewControlStore>();
            var review = (await store.ReadReviewsAsync(route.Scope, reviewId, cancellationToken).ConfigureAwait(false))
                .SingleOrDefault() ?? throw new FederationHistoryException("not_found");
            var local = await history.StatusAsync(route, cancellationToken).ConfigureAwait(false);
            var control = HttpContext.RequestServices.GetService<FederationNodeControlClient>()
                ?? throw new FederationHistoryException("remote_unavailable");
            var incoming = await control.ReadReviewIncomingHeadAsync(route, cancellationToken).ConfigureAwait(false);
            if (review.LocalHead != local.Local.Head || review.IncomingHead != incoming)
                return Failure("stale_review", projectId, route.Branch, null);
            if (local.Local.Dirty)
                return Failure("waiting_local_work", projectId, route.Branch, null);
            return Ok(new { contractVersion = 1, review, workingSet = local.Local.WorkingSet });
        });

    /// <summary>Resolves a head-bound row conflict through the authenticated branch editor and guarded native merge.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007/010 and TEST-MCP-228.</remarks>
    [HttpPost("conflicts/{reviewId:guid}/resolve")]
    public Task<IActionResult> ResolveReviewAsync(Guid projectId, Guid reviewId, [FromQuery] string? branch,
        FederationReviewResolveRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, request.RequestId, async route =>
        {
            if (CurrentActor() is not { } actor)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);
            if (!FederationProjectAuthorization.HasPublishScope(projectId, User))
                return Failure("unauthorized_project", projectId, route.Branch, request.RequestId);
            if (FederationProjectRequest.Current?.Token is not { } token)
                return Failure("lease_lost", projectId, route.Branch, request.RequestId);
            var resolution = HttpContext.RequestServices.GetService<FederationReviewResolution>()
                ?? throw new FederationHistoryException("remote_unavailable");
            var result = await resolution.ResolveAsync(route, reviewId, token, actor, request, cancellationToken).ConfigureAwait(false);
            return StatusCode(result.AlreadyApplied ? StatusCodes.Status200OK : StatusCodes.Status201Created,
                new { contractVersion = 1, projectId, branch = route.Branch, reviewId, result.CommitHash, result.PublicationState });
        });

    /// <summary>Reads the selected branch changes between exact revisions.</summary>
    [HttpGet("diff")]
    public Task<IActionResult> DiffAsync(
        Guid projectId, [FromQuery] string? branch, [FromQuery] string from, [FromQuery] string to,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var changes = await history.DiffAsync(route, from, to, cancellationToken).ConfigureAwait(false);
            return Ok(new { contractVersion = 1, projectId, branch = route.Branch, changes });
        });

    /// <summary>Reads a page of sanitized native branch history.</summary>
    [HttpGet("history")]
    public Task<IActionResult> HistoryAsync(
        Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken, [FromQuery] int count = 100) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var commits = await history.HistoryAsync(route, count, cancellationToken).ConfigureAwait(false);
            return Ok(new { contractVersion = 1, projectId, branch = route.Branch, commits });
        });

    /// <summary>Reads the exact head and working set covered by a successful secret-safe preview.</summary>
    [HttpGet("commit-preview")]
    public Task<IActionResult> PreviewAsync(Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var preview = await history.PreviewAsync(route, cancellationToken).ConfigureAwait(false);
            return Ok(new { contractVersion = 1, projectId, branch = route.Branch, preview.Head, preview.WorkingSet, preview.Changes });
        });

    /// <summary>Applies an explicit commit under the authenticated and fenced branch editing context.</summary>
    [HttpPost("branches/{branch}/commits")]
    public Task<IActionResult> CommitAsync(
        Guid projectId, string branch, FederationLocalCommitRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, request.RequestId, async route =>
        {
            var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            if (actor is null)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);

            var token = FederationProjectRequest.Current?.Token;
            if (token is null)
                return Failure("lease_lost", projectId, route.Branch, request.RequestId);

            var result = await history.CommitAsync(route, token, actor, request, cancellationToken).ConfigureAwait(false);
            var response = new { contractVersion = 1, projectId, branch = route.Branch, result.CommitHash, result.PublicationState };
            return StatusCode(result.AlreadyApplied ? StatusCodes.Status200OK : StatusCodes.Status201Created, response);
        });

    /// <summary>Requests an explicit synchronization of the selected authorized branch.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, TR-MCP-FEDERATION-006 and TEST-MCP-227.
    /// 2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.
    /// A replay returns a proved incompatibility only for the generation assigned to that demand.</remarks>
    [HttpPost("branches/{branch}/sync")]
    public Task<IActionResult> RequestSyncAsync(Guid projectId, string branch, FederationImmediateSyncRequest request,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, request.RequestId, async route =>
        {
            if (request.RequestId == Guid.Empty)
                return Failure("invalid_request", projectId, route.Branch, request.RequestId);
            if (CurrentActor() is null)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);
            var services = HttpContext.RequestServices;
            var control = services.GetService<FederationNodeControlClient>();
            var cadence = services.GetService<FederationNodePollCadence>();
            if (control is null || cadence is null)
                return Failure("remote_unavailable", projectId, route.Branch, request.RequestId);

            var receipt = await control.RequestSyncAsync(route, request.RequestId, cancellationToken).ConfigureAwait(false);
            if (receipt.ObservedGeneration is { } generation)
            {
                var reviewStore = services.GetRequiredService<FederationReviewControlStore>();
                var refusal = await reviewStore.ReadIncompatibleSyncAsync(route.Scope, receipt.HubEpoch, generation, cancellationToken)
                    .ConfigureAwait(false);
                if (refusal is not null)
                    return Failure("incompatible_schema", projectId, route.Branch, request.RequestId, new
                    {
                        receipt.ReceiptId, receipt.HubEpoch, desiredGeneration = generation, incomingTarget = refusal.Target,
                        requiredSchemaVersion = refusal.Release?.Version, requiredSchemaCommit = refusal.Release?.Commit,
                    });
            }

            cadence.Wake();
            return Ok(new
            {
                contractVersion = 1, projectId, branch = route.Branch, receipt.RequestId, receipt.ReceiptId, receipt.HubEpoch,
                desiredGeneration = receipt.ObservedGeneration,
            });
        });

    /// <summary>Lists authorized branches and the freshness of each published observation.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 and FR-MCP-183, TEST-MCP-225/231.</remarks>
    [HttpGet("branches")]
    public Task<IActionResult> ListBranchesAsync(Guid projectId, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, null, async route =>
        {
            var listed = await branches.ListAsync(route, cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            var items = listed.Select(branch => new
            {
                branch.Name, branch.Head, branch.Dirty, branch.PublishedHead, branch.ObservedUtc,
                stale = IsStale(branch.ObservedUtc, now),
            }).ToArray();
            return Ok(new { contractVersion = 1, projectId, items });
        });

    /// <summary>Creates a local branch from an explicit source and expected head.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
    [HttpPost("branches")]
    public Task<IActionResult> CreateBranchAsync(Guid projectId, FederationBranchCreateRequest request,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, request.RequestId, async route =>
        {
            if (CurrentActor() is null)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);

            var head = await branches.CreateAsync(route, request, cancellationToken).ConfigureAwait(false);
            return StatusCode(StatusCodes.Status201Created, new { contractVersion = 1, projectId, request.Branch, head });
        });

    /// <summary>Selects a branch for one authenticated session after validating its local lease.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
    [HttpPost("branches/select")]
    public Task<IActionResult> SelectBranchAsync(Guid projectId, FederationBranchSelectRequest request,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, request.RequestId, async route =>
        {
            if (CurrentActor() is not { } actor)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);

            var head = await branches.SelectAsync(route, actor, request, cancellationToken).ConfigureAwait(false);
            return Ok(new { contractVersion = 1, projectId, request.SessionId, request.Branch, head });
        });

    /// <summary>Applies an expected-head merge for the authorized publisher and target branch lease.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and TEST-MCP-225.</remarks>
    [HttpPost("branches/merge")]
    public Task<IActionResult> MergeBranchesAsync(Guid projectId, FederationBranchMergeRequest request,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, request.TargetBranch, request.RequestId, async route =>
        {
            if (CurrentActor() is not { } actor)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);
            if (!FederationProjectAuthorization.HasPublishScope(projectId, User))
                return Failure("unauthorized_project", projectId, route.Branch, request.RequestId);
            if (FederationProjectRequest.Current?.Token is not { } token)
                return Failure("lease_lost", projectId, route.Branch, request.RequestId);

            var result = await branches.MergeAsync(route, token, actor, request, cancellationToken).ConfigureAwait(false);
            return StatusCode(result.AlreadyApplied ? StatusCodes.Status200OK : StatusCodes.Status201Created,
                new { contractVersion = 1, projectId, branch = route.Branch, result.CommitHash, result.PublicationState });
        });

    /// <summary>Reads the verified caller identity established by the transport.</summary>
    private string? CurrentActor() => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");

    /// <summary>Reports staleness from the retained observation time without refreshing the record.</summary>
    private bool IsStale(DateTimeOffset? observedUtc, DateTimeOffset now) =>
        observedUtc.HasValue && now - observedUtc.Value > TimeSpan.FromSeconds(options.Value.BranchStaleAfterSeconds);

    /// <summary>Performs scoped authorization before resolving branch identity or accepting operation parameters.</summary>
    private async Task<IActionResult> WithProjectAsync(
        Guid projectId, string? branch, Guid? requestId, Func<FederationProjectRoute, Task<IActionResult>> operation)
    {
        var enrolled = projects.Find(workspace.WorkspacePath);
        if (enrolled is null || enrolled.ProjectId != projectId ||
            !FederationProjectAuthorization.CanAccessLocal(enrolled, User, workspace.HasFullWorkspaceKey))
            return Failure("unauthorized_project", projectId, branch, requestId);

        var defaultBranch = FederationProjectRequest.SelectFor(enrolled)!.Branch;
        var selected = branch is null ? defaultBranch : Uri.UnescapeDataString(branch);
        if (!FederationBranchLifecycleService.IsOrdinaryBranch(selected))
            return Failure("invalid_request", projectId, null, requestId);

        try
        {
            return await operation(enrolled.ForBranch(selected)).ConfigureAwait(false);
        }
        catch (FederationBranchEditException exception)
        {
            return Failure(exception.Code, projectId, selected, requestId);
        }
        catch (FederationHistoryException exception)
        {
            return Failure(exception.Code, projectId, selected, requestId);
        }
        catch (DbException)
        {
            return Failure("remote_unavailable", projectId, selected, requestId);
        }
    }

    /// <summary>Maps stable errors without exposing SQL, credentials or the rejected content.</summary>
    private ObjectResult Failure(string code, Guid projectId, string? branch, Guid? requestId, object? details = null)
    {
        var status = code switch
        {
            "invalid_request" => StatusCodes.Status400BadRequest,
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "not_found" => StatusCodes.Status404NotFound,
            "secret_detected" => StatusCodes.Status422UnprocessableEntity,
            "remote_unavailable" or "identity_unavailable" => StatusCodes.Status503ServiceUnavailable,
            "unsupported_capability" => StatusCodes.Status501NotImplemented,
            _ => StatusCodes.Status409Conflict,
        };
        return StatusCode(status, new
        {
            contractVersion = 1, code, message = "The federation history operation could not complete.",
            requestId, projectId, branch, retryable = status == StatusCodes.Status503ServiceUnavailable, details,
        });
    }
}

/// <summary>Identifies one explicit synchronization request across local retries.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
public sealed record FederationImmediateSyncRequest(Guid RequestId);