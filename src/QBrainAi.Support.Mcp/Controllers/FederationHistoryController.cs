using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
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
    FederationLocalHistoryService history, WorkspaceContext workspace, FederationProjectCatalog projects) : ControllerBase
{
    /// <summary>Reads the exact local branch state for an authorized project.</summary>
    [HttpGet("status")]
    public Task<IActionResult> StatusAsync(Guid projectId, [FromQuery] string? branch, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, branch, null, async route =>
        {
            var state = await history.StatusAsync(route, cancellationToken).ConfigureAwait(false);
            return Ok(new
            {
                contractVersion = 1, projectId, branch = route.Branch, localHead = state.Local.Head,
                state.Local.WorkingSet, state.Local.Dirty, publishedHead = state.Published?.Head,
                observedUtc = state.Published?.ObservedUtc,
            });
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

    /// <summary>Performs scoped authorization before resolving branch identity or accepting operation parameters.</summary>
    private async Task<IActionResult> WithProjectAsync(
        Guid projectId, string? branch, Guid? requestId, Func<FederationProjectRoute, Task<IActionResult>> operation)
    {
        var enrolled = projects.Find(workspace.WorkspacePath);
        if (enrolled is null || enrolled.ProjectId != projectId ||
            !FederationProjectAuthorization.CanAccessLocal(enrolled, User, workspace.HasFullWorkspaceKey))
            return Failure("unauthorized_project", projectId, branch, requestId);

        var selected = branch is null ? enrolled.Branch : Uri.UnescapeDataString(branch);
        if (!IsBranchName(selected))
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

    /// <summary>Accepts explicit ordinary project branch names and excludes protected protocol refs.</summary>
    private static bool IsBranchName(string branch) =>
        branch is { Length: > 0 and <= 120 } && !branch.EndsWith('/') &&
        !branch.Contains("..", StringComparison.Ordinal) && !branch.Contains("//", StringComparison.Ordinal) &&
        !branch.StartsWith("integration/", StringComparison.OrdinalIgnoreCase) &&
        !branch.StartsWith("review/", StringComparison.OrdinalIgnoreCase) &&
        !branch.StartsWith("upload/", StringComparison.OrdinalIgnoreCase) &&
        branch.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '/') &&
        char.IsAsciiLetterOrDigit(branch[0]);

    /// <summary>Maps stable errors without exposing SQL, credentials or the rejected content.</summary>
    private ObjectResult Failure(string code, Guid projectId, string? branch, Guid? requestId)
    {
        var status = code switch
        {
            "invalid_request" => StatusCodes.Status400BadRequest,
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "not_found" => StatusCodes.Status404NotFound,
            "secret_detected" => StatusCodes.Status422UnprocessableEntity,
            "remote_unavailable" => StatusCodes.Status503ServiceUnavailable,
            "unsupported_capability" => StatusCodes.Status501NotImplemented,
            _ => StatusCodes.Status409Conflict,
        };
        return StatusCode(status, new
        {
            contractVersion = 1, code, message = "The federation history operation could not complete.",
            requestId, projectId, branch, retryable = status == StatusCodes.Status503ServiceUnavailable, details = (object?)null,
        });
    }
}