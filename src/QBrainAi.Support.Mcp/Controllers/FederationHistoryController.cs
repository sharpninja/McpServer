using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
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
    WorkspaceContext workspace, FederationProjectCatalog projects) : ControllerBase
{
    /// <summary>Reports capabilities for the caller in the admitted workspace project.</summary>
    /// <remarks>2026-12-16: FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-012 and TEST-MCP-233.
    /// The project and principal are checked before returning an advertised capability.</remarks>
    [HttpGet("/qbrainai/federation/capabilities")]
    [HttpGet("/mcpserver/federation/capabilities")]
    public Task<IActionResult> CapabilitiesAsync([FromQuery] Guid projectId) =>
        WithProjectAsync(projectId, null, null, route =>
            Task.FromResult<IActionResult>(Ok(FederationCapabilityReport.ForAuthorizedRead(
                CurrentActor() is not null && FederationProjectAuthorization.HasPublishScope(route.ProjectId, User)))));

    /// <summary>Reads the exact local branch state for an authorized project.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231. REST and MCP share the same status reader.</remarks>
    [HttpGet("status")]
    public Task<IActionResult> StatusAsync(Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchStatusReader>();
            return Ok(await reader.ReadAsync(route, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Reads the current project's local audit delivery evidence without sending audit records.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-184 ac-AuditReachesHub and ac-AuditRetryIdempotent,
    /// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-010 and TEST-MCP-231/232.</remarks>
    /// <param name="projectId">The exact project authorized for this workspace.</param>
    /// <param name="cancellationToken">Cancels the ledger inspection.</param>
    /// <returns>Counts of locally pending and acknowledged delivery records.</returns>
    [HttpGet("audit/delivery-status")]
    public Task<IActionResult> AuditDeliveryStatusAsync(Guid projectId, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, null, async route =>
        {
            var ledger = HttpContext.RequestServices.GetRequiredService<FederationAuditLedger>();
            return Ok(await ledger.ReadDeliveryStatusAsync(route.ProjectId, route.NodeId, cancellationToken)
                .ConfigureAwait(false));
        });

    /// <summary>Resolves a permanent legacy alias in the authorized project.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-PluginIdentityDiagnostics,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-229/231.</remarks>
    [HttpGet("ids/aliases")]
    public Task<IActionResult> ResolveAliasAsync(Guid projectId, [FromQuery] string entityKind,
        [FromQuery] string legacyId, [FromQuery] string? originNodeId, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, null, async route =>
            Ok(await FederationAliasReader.ReadAsync(HttpContext.RequestServices.GetRequiredService<FederationIdentityStore>(),
                route.ProjectId, entityKind, legacyId, originNodeId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Reserves a human ID for the authorized project's enrolled node.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-SimultaneousHumanIdReservation,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-230/231.</remarks>
    [HttpPost("ids/reservations")]
    public Task<IActionResult> ReserveHumanIdAsync(Guid projectId, FederationProjectHumanIdRequest request,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, request.RequestId, async route =>
        {
            if (CurrentActor() is null)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);
            if (!FederationProjectAuthorization.HasPublishScope(projectId, User))
                return Failure("unauthorized_project", projectId, route.Branch, request.RequestId);
            var control = HttpContext.RequestServices.GetRequiredService<FederationNodeControlClient>();
            var receipt = await control.ReserveHumanIdAsync(route, request.RequestId, request.EntityKind, request.HumanId,
                cancellationToken).ConfigureAwait(false);
            return StatusCode(receipt.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK, receipt);
        });

    /// <summary>Discovers the local project already authorized for the current workspace.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
    /// <returns>The exact authorized enrollment or a scoped denial.</returns>
    [HttpGet("/qbrainai/federation/projects/enrollment")]
    [HttpGet("/mcpserver/federation/projects/enrollment")]
    public Task<IActionResult> WorkspaceEnrollmentAsync()
    {
        var projectId = projects.Find(workspace.WorkspacePath)?.ProjectId ?? Guid.Empty;
        return WithProjectAsync(projectId, null, null, route =>
            Task.FromResult<IActionResult>(Ok(FederationLocalEnrollment.Read(route))));
    }

    /// <summary>Clones the requested project branch into its enrolled local destination.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics and ac-CloneRefusesNonemptyTarget;
    /// TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
    /// <param name="projectId">Exact project being cloned.</param>
    /// <param name="request">The selected branch and operation correlation ID.</param>
    /// <param name="cancellationToken">Cancels the local clone.</param>
    /// <returns>Clone outcome or a scoped actionable refusal.</returns>
    [HttpPost("clone")]
    public Task<IActionResult> CloneAsync(Guid projectId, FederationLocalCloneRequest request,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, request.Branch, request.RequestId, async route =>
        {
            var clone = HttpContext.RequestServices.GetRequiredService<FederationLocalEnrollment>();
            var outcome = await clone.CloneAsync(route, request.RequestId, cancellationToken).ConfigureAwait(false);
            return outcome.Code is null ? Ok(outcome) : Conflict(outcome);
        });

    /// <summary>Reads identity diagnostics for an exact frozen migration plan in the authorized project.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics, FR-MCP-185 ac-PluginLeastPrivilegeDenial;
    /// TR-MCP-FEDERATION-009/012 and TEST-MCP-230/233.</remarks>
    /// <param name="projectId">Exact enrolled project.</param>
    /// <param name="migrationId">Exact frozen migration plan identifier.</param>
    /// <param name="source">Server-registered source name.</param>
    /// <param name="manifestHash">Expected frozen plan digest.</param>
    /// <param name="cancellationToken">Cancels the identity read.</param>
    /// <returns>Scoped frozen-plan evidence or a stable federation refusal.</returns>
    [HttpGet("identity-review")]
    public Task<IActionResult> IdentityReviewAsync(Guid projectId, [FromQuery] Guid migrationId,
        [FromQuery] string source, [FromQuery] string manifestHash, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, null, async route =>
            Ok(await FederationMigrationAdministration.ReadProjectIdentityReviewAsync(
                new(migrationId, projectId, source, manifestHash), route, HttpContext.RequestServices, cancellationToken)
                .ConfigureAwait(false)));

    /// <summary>Lists durable conflict reviews for the authorized local project and selected branch.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-ReviewAgeVisible,
    /// TR-MCP-FEDERATION-007/010 and TEST-MCP-228.</remarks>
    [HttpGet("conflicts")]
    public Task<IActionResult> ConflictsAsync(Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchReviewReader>();
            return Ok(await reader.ListAsync(route, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Lists durable review and wait notices for the authorized branch without refreshing or acknowledging them.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    [HttpGet("conflicts/inbox")]
    public Task<IActionResult> ReviewInboxAsync(Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchReviewReader>();
            return Ok(await reader.ReadInboxAsync(route, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Reads the exact archived alternatives for one independently authorized branch review.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228.</remarks>
    [HttpGet("conflicts/{reviewId:guid}")]
    public Task<IActionResult> ConflictAsync(Guid projectId, Guid reviewId, [FromQuery] string? branch,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchReviewReader>();
            return Ok(await reader.ReadAsync(route, reviewId, preview: false, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Previews the retained alternatives against the current local and authoritative incoming heads.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    [HttpGet("conflicts/{reviewId:guid}/preview")]
    public Task<IActionResult> ReviewPreviewAsync(Guid projectId, Guid reviewId, [FromQuery] string? branch,
        CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchReviewReader>();
            return Ok(await reader.ReadAsync(route, reviewId, preview: true, cancellationToken).ConfigureAwait(false));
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
            // 2026-12-19: TEST-MCP-231, ac-EveryPluginUsesSameContract. Audit the admitted invocation independently.
            await FederationHistoryInvocationAudit.RecordAsync(HttpContext.RequestServices, route, actor,
                Request.Headers["X-Federation-Agent"], request.RequestId, reviewId, cancellationToken).ConfigureAwait(false);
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
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchHistoryReader>();
            return Ok(await reader.DiffAsync(route, from, to, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Reads a page of sanitized native branch history.</summary>
    [HttpGet("history")]
    public Task<IActionResult> HistoryAsync(
        Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken, [FromQuery] int count = 100) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchHistoryReader>();
            return Ok(await reader.HistoryAsync(route, count, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Reads the exact head and working set covered by a successful secret-safe preview.</summary>
    [HttpGet("commit-preview")]
    public Task<IActionResult> PreviewAsync(Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchHistoryReader>();
            return Ok(await reader.PreviewAsync(route, cancellationToken).ConfigureAwait(false));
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

            // 2026-12-19: TEST-MCP-231, ac-EveryPluginUsesSameContract. Audit the admitted invocation independently.
            await FederationHistoryInvocationAudit.RecordAsync(HttpContext.RequestServices, route, actor,
                Request.Headers["X-Federation-Agent"], request.RequestId, null, cancellationToken).ConfigureAwait(false);
            var result = await history.CommitAsync(route, token, actor, request, cancellationToken).ConfigureAwait(false);
            var response = new { contractVersion = 1, projectId, branch = route.Branch, result.CommitHash, result.PublicationState };
            return StatusCode(result.AlreadyApplied ? StatusCodes.Status200OK : StatusCodes.Status201Created, response);
        });

    /// <summary>Admits an exact authored feature for its first publication through the worker.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177, TR-MCP-FEDERATION-004/010 and TEST-MCP-225
    /// ac-Phase8FirstFeatureShareThroughWorker. Uses the existing signed-in project identity and branch fence.</remarks>
    [HttpPost("branches/{branch}/publication/{requestId:guid}/share")]
    public Task<IActionResult> SharePublicationAsync(Guid projectId, string branch, Guid requestId,
        [FromBody] FederationFirstShareRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, requestId, async route =>
        {
            if (CurrentActor() is not { } actor)
                return Failure("invalid_token", projectId, route.Branch, requestId);
            if (!FederationProjectAuthorization.HasPublishScope(projectId, User))
                return Failure("unauthorized_project", projectId, route.Branch, requestId);
            if (FederationProjectRequest.Current is not { Token: { } token } binding || !binding.MatchesBranch(route))
                return Failure("lease_lost", projectId, route.Branch, requestId);

            await history.AuthorizeFirstShareAsync(route, token, actor, requestId, request.ExpectedHead, cancellationToken)
                .ConfigureAwait(false);
            return Accepted(new { contractVersion = 1, projectId, branch = route.Branch, requestId, request.ExpectedHead });
        });

    /// <summary>Holds the immutable authored commit the signed-in project owner intends to share.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    public sealed record FederationFirstShareRequest(string ExpectedHead);

    /// <summary>Reads proof of publication for an exact request in the current hub epoch.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    [HttpGet("branches/{branch}/publication/{requestId:guid}")]
    public Task<IActionResult> ReadPublicationAsync(Guid projectId, string branch, Guid requestId, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, requestId, async route =>
        {
            var operations = HttpContext.RequestServices.GetService<FederationPublicationOperations>()
                ?? throw new FederationHistoryException("remote_unavailable");
            return Ok(await operations.ReadAsync(route, requestId, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Resumes the exact authored request using the node's existing publication recovery.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    [HttpPost("branches/{branch}/publication/{requestId:guid}/resume")]
    public Task<IActionResult> ResumePublicationAsync(Guid projectId, string branch, Guid requestId, CancellationToken cancellationToken) =>
        MutatePublicationAsync(projectId, branch, requestId, (operations, route, _) =>
            operations.ResumeAsync(route, requestId, cancellationToken));

    /// <summary>Cancels remaining local delivery for an exact, confirmed publication.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    [HttpPost("branches/{branch}/publication/{requestId:guid}/cancel")]
    public Task<IActionResult> CancelPublicationAsync(Guid projectId, string branch, Guid requestId, CancellationToken cancellationToken) =>
        MutatePublicationAsync(projectId, branch, requestId, (operations, route, actor) =>
            operations.CancelRemainingAsync(route, requestId, actor, cancellationToken));

    /// <summary>Checks caller identity and publish scope before changing operation state.</summary>
    private Task<IActionResult> MutatePublicationAsync(Guid projectId, string branch, Guid requestId,
        Func<FederationPublicationOperations, FederationProjectRoute, string, Task<FederationPublicationOperationStatus>> mutate) =>
        WithProjectAsync(projectId, branch, requestId, async route =>
        {
            if (CurrentActor() is not { } actor)
                return Failure("invalid_token", projectId, route.Branch, requestId);
            if (!FederationProjectAuthorization.HasPublishScope(projectId, User))
                return Failure("unauthorized_project", projectId, route.Branch, requestId);
            var operations = HttpContext.RequestServices.GetService<FederationPublicationOperations>()
                ?? throw new FederationHistoryException("remote_unavailable");
            return Ok(await mutate(operations, route, actor).ConfigureAwait(false));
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
            var demand = HttpContext.RequestServices.GetService<FederationSyncDemand>();
            if (demand is null)
                return Failure("remote_unavailable", projectId, route.Branch, request.RequestId);

            try
            {
                return Ok(await demand.RequestAsync(route, request.RequestId, cancellationToken).ConfigureAwait(false));
            }
            catch (FederationSyncSchemaRefusalException refusal)
            {
                return Failure("incompatible_schema", projectId, route.Branch, request.RequestId, refusal.Details);
            }
        });

    /// <summary>Lists authorized branches and the freshness of each published observation.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 and FR-MCP-183, TEST-MCP-225/231.</remarks>
    [HttpGet("branches")]
    public Task<IActionResult> ListBranchesAsync(Guid projectId, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, null, async route =>
        {
            var reader = HttpContext.RequestServices.GetRequiredService<FederationBranchStatusReader>();
            return Ok(await reader.ListAsync(route, cancellationToken).ConfigureAwait(false));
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

    /// <summary>Requests an ordinary edit lease using the authenticated subject and exact selected branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [HttpPost("branches/{branch}/edit-lease")]
    public Task<IActionResult> RequestEditLeaseAsync(
        Guid projectId, string branch, FederationBranchLeaseRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, request.RequestId, async route =>
        {
            if (CurrentActor() is not { } actor)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);
            return Ok(await branches.RequestLeaseAsync(route, actor, request, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Releases the authenticated subject's exact branch editing fence.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [HttpPost("branches/{branch}/edit-lease/release")]
    public Task<IActionResult> ReleaseEditLeaseAsync(
        Guid projectId, string branch, FederationBranchLeaseReleaseRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, request.RequestId, async route =>
        {
            if (CurrentActor() is null)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);
            if (FederationProjectRequest.Current?.Token is not { } token)
                return Failure("lease_lost", projectId, route.Branch, request.RequestId);
            return Ok(await branches.ReleaseLeaseAsync(route, token, request.RequestId, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Reads the native branch state for an authorized takeover review.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [HttpGet("branches/{branch}/edit-lease/takeover")]
    public Task<IActionResult> PreviewEditTakeoverAsync(Guid projectId, string branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            if (!FederationProjectAuthorization.CanReviewEditTakeover(route, User))
                return Failure("unauthorized_project", projectId, route.Branch, null);
            return Ok(await branches.PreviewTakeoverAsync(route, cancellationToken).ConfigureAwait(false));
        });

    /// <summary>Transfers an inactive lease to the reviewed session after validating the exact branch state.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [HttpPost("branches/{branch}/edit-lease/takeover")]
    public Task<IActionResult> TakeoverEditLeaseAsync(
        Guid projectId, string branch, FederationBranchTakeoverRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, request.RequestId, async route =>
        {
            if (CurrentActor() is not { } actor)
                return Failure("invalid_token", projectId, route.Branch, request.RequestId);
            if (!FederationProjectAuthorization.CanReviewEditTakeover(route, User))
                return Failure("unauthorized_project", projectId, route.Branch, request.RequestId);
            return Ok(await branches.TakeoverLeaseAsync(route, actor, request, cancellationToken).ConfigureAwait(false));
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

/// <summary>Identifies an explicit human-ID reservation and its replay key.</summary>
/// <remarks>2026-12-17: FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
/// <param name="RequestId">Stable request ID reused for retries.</param>
/// <param name="EntityKind">Identity family within the authorized project.</param>
/// <param name="HumanId">Requested human identity label.</param>
public sealed record FederationProjectHumanIdRequest(Guid RequestId, string EntityKind, string HumanId);

/// <summary>Identifies one explicit synchronization request across local retries.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
public sealed record FederationImmediateSyncRequest(Guid RequestId);

/// <summary>Identifies the selected federation branch and clone invocation.</summary>
/// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003 and TEST-MCP-224.</remarks>
/// <param name="RequestId">Invocation correlation identifier.</param>
/// <param name="Branch">Explicit selected branch in the authorized project.</param>
public sealed record FederationLocalCloneRequest(Guid RequestId, string Branch);
