using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Controllers;

/// <summary>Operator-only local federation maintenance observation and attestation.</summary>
/// <remarks>2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested;
/// TR-MCP-FEDERATION-013, TEST-MCP-234. The actions are reachable only through the local project owner's admin identity.</remarks>
[ApiController]
[Route("qbrainai/federation/maintenance")]
[Route("mcpserver/federation/maintenance")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "admin")]
public sealed class FederationMaintenanceController(WorkspaceContext workspace, FederationProjectCatalog projects) : ControllerBase
{
    /// <summary>Lists every local branch and its current exact fingerprint for operator review.</summary>
    /// <param name="projectId">The enrolled project ID.</param>
    /// <param name="cancellationToken">Cancels the native inventory read.</param>
    /// <returns>The observation or a scoped refusal.</returns>
    [HttpGet("status")]
    public Task<IActionResult> StatusAsync([FromQuery] Guid projectId, CancellationToken cancellationToken) =>
        WithProjectAsync(projectId, null, async (service, route) =>
            Ok(await service.ReadInventoryAsync(route, cancellationToken).ConfigureAwait(false)));

    /// <summary>Attests the exact observed inventory for an explicit maintenance epoch and target.</summary>
    /// <param name="request">The target and exact inventory observed by the operator.</param>
    /// <param name="cancellationToken">Cancels observation and durable recording.</param>
    /// <returns>The immutable local attestation or the reason it was refused.</returns>
    [HttpPost("attest")]
    public Task<IActionResult> AttestAsync(FederationMaintenanceRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(request.ProjectId, request.RequestId, async (service, route) =>
        {
            var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            if (string.IsNullOrWhiteSpace(actor))
                return Failure("unauthorized_project", request.ProjectId, request.RequestId);

            var result = await service.AttestAsync(route, request, actor, cancellationToken).ConfigureAwait(false);
            return ToResponse(request, result);
        });

    /// <summary>Records and fences the operator's exact contract inventory before reporting to the hub.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013
    /// and TEST-MCP-234. An uncertain network result retains the fence and can be retried with the same request.</remarks>
    [HttpPost("contract/prepare")]
    public Task<IActionResult> PrepareContractAsync(FederationMaintenanceRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(request.ProjectId, request.RequestId, async (service, route) =>
        {
            var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            if (string.IsNullOrWhiteSpace(actor))
                return Failure("unauthorized_project", request.ProjectId, request.RequestId);
            if (request.Operation != "contract" || request.HubEpoch is not { } hub || hub == Guid.Empty ||
                request.ContractMigrationId is not { Length: > 0 and <= 128 })
                return Failure("invalid_request", request.ProjectId, request.RequestId);

            var control = HttpContext.RequestServices.GetRequiredService<FederationNodeControlClient>();
            var attested = await service.AttestAsync(route, request, actor, cancellationToken).ConfigureAwait(false);
            if (attested.Code is not null)
                return ToResponse(request, attested);
            var prepared = await service.BeginAsync(route, request, actor, cancellationToken).ConfigureAwait(false);
            if (prepared.Code is not null)
                return ToResponse(request, prepared);

            await service.ReportActiveContractAsync(route, (receipt, token) =>
                control.ReportContractEvidenceAsync(route, receipt, token), cancellationToken).ConfigureAwait(false);
            return ToResponse(request, prepared);
        });

    /// <summary>Runs the approved native contract only on the hub and only with every exact current peer fence.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.
    /// The controller's administrator JWT and the hub-only service registration protect schema authorship.</remarks>
    [HttpPost("contract/apply")]
    public async Task<IActionResult> ApplyContractAsync(FederationSchemaContractTarget target, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var readiness = HttpContext.RequestServices.GetService<FederationHubContractReadiness>();
        var repositories = HttpContext.RequestServices.GetService<FederationHubPublicRepositories>();
        if (readiness is null || repositories is null || string.IsNullOrWhiteSpace(actor))
            return Failure("unauthorized_project", target.ProjectId, target.MaintenanceEpoch);

        try
        {
            var result = await readiness.ApplyAsync(target, actor, repositories.ApplySchemaContractAsync, cancellationToken)
                .ConfigureAwait(false);
            return Ok(result);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, target.ProjectId, target.MaintenanceEpoch);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or IOException)
        {
            return Failure("remote_unavailable", target.ProjectId, target.MaintenanceEpoch);
        }
    }

    /// <summary>Lets the hub operator cancel an exact contract before mutation and allow its node operators to release.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    [HttpPost("contract/abort")]
    public async Task<IActionResult> AbortContractAsync(FederationSchemaContractTarget target, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var readiness = HttpContext.RequestServices.GetService<FederationHubContractReadiness>();
        if (readiness is null || string.IsNullOrWhiteSpace(actor))
            return Failure("unauthorized_project", target.ProjectId, target.MaintenanceEpoch);

        try
        {
            return Ok(await readiness.AbortAsync(target, actor, cancellationToken).ConfigureAwait(false));
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, target.ProjectId, target.MaintenanceEpoch);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or IOException)
        {
            return Failure("remote_unavailable", target.ProjectId, target.MaintenanceEpoch);
        }
    }

    /// <summary>Releases a node's own fence only after the hub verifies the exact terminal transition.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    [HttpPost("contract/release")]
    public Task<IActionResult> ReleaseContractAsync(FederationMaintenanceRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(request.ProjectId, request.RequestId, async (service, route) =>
        {
            var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            if (string.IsNullOrWhiteSpace(actor))
                return Failure("unauthorized_project", request.ProjectId, request.RequestId);

            var control = HttpContext.RequestServices.GetRequiredService<FederationNodeControlClient>();
            var result = await service.ReleaseContractAsync(route, request, actor, (receipt, token) =>
                control.ReportContractEvidenceAsync(route, receipt, token), cancellationToken).ConfigureAwait(false);
            return ToResponse(request, result);
        });

    /// <summary>Rechecks the native inventory against the exact retained attestation before maintenance.</summary>
    /// <param name="request">The attested project, request, epoch, target and fingerprint.</param>
    /// <param name="cancellationToken">Cancels the native and control reads.</param>
    /// <returns>Local readiness evidence or a stable conflict identifying an affected branch when known.</returns>
    [HttpPost("preflight")]
    public Task<IActionResult> PreflightAsync(FederationMaintenanceRequest request, CancellationToken cancellationToken) =>
        WithProjectAsync(request.ProjectId, request.RequestId, async (service, route) =>
            ToResponse(request, await service.PreflightAsync(route, request, cancellationToken).ConfigureAwait(false)));

    /// <summary>Reports the number of local enrollments to the host's own deployment tooling.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and TEST-MCP-234.
    /// Discovery is loopback-only and returns no workspace or project identifiers.</remarks>
    [AllowAnonymous]
    [HttpGet("/health/federation-maintenance")]
    public IActionResult ReplacementScope()
    {
        var caller = HttpContext.Connection.RemoteIpAddress;
        if (caller is null || !System.Net.IPAddress.IsLoopback(caller))
            return NotFound();

        return Ok(projects.LocalRoutes.Select(route => route.ProjectId).Distinct().Count());
    }

    /// <summary>Fences the exact local inventory before Nuke replaces the installed server.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and TEST-MCP-234.</remarks>
    [HttpPost("begin")]
    public Task<IActionResult> BeginBinaryAsync(FederationMaintenanceRequest request, CancellationToken cancellationToken) =>
        RunBinaryAsync(request, (service, route, actor) => service.BeginAsync(route, request, actor, cancellationToken));

    /// <summary>Releases the binary fence after the restarted server verifies its target identity.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and TEST-MCP-234.</remarks>
    [HttpPost("complete")]
    public Task<IActionResult> CompleteBinaryAsync(FederationMaintenanceRequest request, CancellationToken cancellationToken) =>
        RunBinaryAsync(request, (service, route, actor) => service.CompleteBinaryAsync(route, request, actor, cancellationToken));

    /// <summary>Applies the existing project-owner authorization to the exact binary replacement.</summary>
    private Task<IActionResult> RunBinaryAsync(FederationMaintenanceRequest request,
        Func<FederationMaintenanceReadiness, FederationProjectRoute, string, Task<FederationMaintenanceCheck>> operation) =>
        WithProjectAsync(request.ProjectId, request.RequestId, async (service, route) =>
        {
            var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            if (string.IsNullOrWhiteSpace(actor))
                return Failure("unauthorized_project", request.ProjectId, request.RequestId);
            if (request.Operation != "binary" || request.TargetBinarySha256 is null)
                return Failure("invalid_request", request.ProjectId, request.RequestId);

            return ToResponse(request, await operation(service, route, actor).ConfigureAwait(false));
        });

    /// <summary>Checks local project membership before opening the native or unversioned databases.</summary>
    private async Task<IActionResult> WithProjectAsync(Guid projectId, Guid? requestId,
        Func<FederationMaintenanceReadiness, FederationProjectRoute, Task<IActionResult>> operation)
    {
        var route = projects.Find(workspace.WorkspacePath);
        if (route is null || route.ProjectId != projectId ||
            !FederationProjectAuthorization.CanAccessLocal(route, User, fullWorkspaceKey: false))
            return Failure("unauthorized_project", projectId, requestId);

        try
        {
            var service = HttpContext.RequestServices.GetRequiredService<FederationMaintenanceReadiness>();
            return await operation(service, route).ConfigureAwait(false);
        }
        catch (FederationHistoryException error)
        {
            return Failure(error.Code, projectId, requestId);
        }
        catch (FederationBranchEditException error)
        {
            return Failure(error.Code, projectId, requestId);
        }
        catch (Exception error) when (error is DbException or DbUpdateException or HttpRequestException or IOException)
        {
            return Failure("remote_unavailable", projectId, requestId);
        }
    }

    /// <summary>Writes the local readiness receipt or the shared stable HTTP error envelope.</summary>
    private IActionResult ToResponse(FederationMaintenanceRequest request, FederationMaintenanceCheck result) =>
        result.Code is null ? Ok(result.Attestation) :
            Failure(result.Code, request.ProjectId, request.RequestId, result.BlockedBranch);

    /// <summary>Returns a scoped operator diagnostic without exposing SQL or connection details.</summary>
    private ObjectResult Failure(string code, Guid projectId, Guid? requestId, string? branch = null)
    {
        var status = code switch
        {
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "invalid_request" => StatusCodes.Status400BadRequest,
            "remote_unavailable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status409Conflict,
        };
        return StatusCode(status, new
        {
            code, message = code, requestId, projectId, branch,
            retryable = code is "maintenance_not_ready" or "remote_unavailable" or "branch_busy",
            details = branch is null ? null : new { blockedBranch = branch },
        });
    }
}