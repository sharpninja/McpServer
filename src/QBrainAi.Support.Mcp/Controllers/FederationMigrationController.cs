using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Controllers;

/// <summary>Admin-only entry for planning a migration of a registered workspace snapshot.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-SeedPhaseRejectsJoin;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. Uses the same service as the local command.</remarks>
[ApiController]
[Route("qbrainai/federation/migration")]
[Route("mcpserver/federation/migration")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "admin")]
public sealed class FederationMigrationController(
    IConfiguration configuration, WorkspaceContext workspace, FederationProjectCatalog projects,
    FederationAuditLedger ledger) : ControllerBase
{
    /// <summary>Plans one authorized frozen source without opening a write path.</summary>
    /// <param name="request">Project ID, migration ID, mode and server source registration name.</param>
    /// <param name="cancellationToken">Cancels the read-only plan.</param>
    /// <returns>A manifest, or a scoped refusal with no provider secrets.</returns>
    [HttpPost("plan")]
    [HttpPost("dry-run")]
    public async Task<IActionResult> PlanAsync(FederationMigrationPlanRequest request, CancellationToken cancellationToken)
    {
        if (request.Mode is not ("seed" or "join"))
            return StatusCode(StatusCodes.Status501NotImplemented, new { error = "unsupported_capability" });

        var project = projects.Find(workspace.WorkspacePath);
        if (project is null || project.ProjectId != request.ProjectId ||
            !FederationProjectAuthorization.CanAccessLocal(project, User, fullWorkspaceKey: false))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "unauthorized_project" });

        try
        {
            return Ok(await FederationMigrationAdministration.PlanForModeAsync(request, project, configuration, cancellationToken)
                .ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is ArgumentException or DbException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            var code = FederationMigrationAdministration.GetFailureCode(exception);
            return code == "unsupported_capability"
                ? StatusCode(StatusCodes.Status501NotImplemented, new { error = code })
                : Conflict(new { error = code });
        }
    }

    /// <summary>Reads canonical and provisional identity evidence for the exact frozen source plan.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    [HttpPost("identity-review")]
    public async Task<IActionResult> ReadIdentityReviewAsync(FederationMigrationIdentityReviewRequest request,
        CancellationToken cancellationToken)
    {
        var project = projects.Find(workspace.WorkspacePath);
        if (project is null || project.ProjectId != request.ProjectId ||
            !FederationProjectAuthorization.CanAccessLocal(project, User, fullWorkspaceKey: false))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "unauthorized_project" });

        var services = HttpContext.RequestServices;
        try
        {
            return Ok(await FederationMigrationAdministration.ReadIdentityReviewAsync(request, project, configuration,
                services.GetRequiredService<FederationIdentityStore>(), services.GetService<FederationHubEnrollmentStore>(),
                cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is ArgumentException or DbException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Conflict(new { error = FederationMigrationAdministration.GetFailureCode(exception) });
        }
    }

    /// <summary>Runs an approved migration operation on its isolated target or reads join cutover readiness.</summary>
    /// <param name="operation">Run, resume, verify, status, abort or the read-only join cutover readiness check.</param>
    /// <param name="request">Attempt identifiers and approved source and manifest fingerprints.</param>
    /// <param name="cancellationToken">Cancels the operation and closes its provider connections.</param>
    /// <returns>Scoped durable execution evidence or a stable refusal.</returns>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit, ac-FailedVerifyCannotCutover,
    /// ac-SeedPhaseRejectsJoin; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// 2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain and FR-MCP-184 ac-AuditBackfillVerified.
    /// The cutover operation verifies prerequisites without switching the provider.</remarks>
    [HttpPost("{operation}")]
    public async Task<IActionResult> ExecuteAsync(
        string operation, FederationMigrationExecutionRequest request, CancellationToken cancellationToken)
    {
        if (request.Mode is not ("seed" or "join") ||
            operation is not ("run" or "resume" or "verify" or "status" or "abort" or "cutover") ||
            (operation == "cutover" && request.Mode != "join"))
            return StatusCode(StatusCodes.Status501NotImplemented, new { error = "unsupported_capability" });

        var project = projects.Find(workspace.WorkspacePath);
        if (project is null || project.ProjectId != request.ProjectId ||
            !FederationProjectAuthorization.CanAccessLocal(project, User, fullWorkspaceKey: false))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "unauthorized_project" });

        try
        {
            if (request.Mode == "join")
                return Ok(await FederationMigrationAdministration.ExecuteJoinAsync(operation, request, project, configuration, ledger,
                    HttpContext.RequestServices.GetService<FederationJoinIntegration>(), User.FindFirstValue(ClaimTypes.NameIdentifier) ?? project.OwnerSubjectId, cancellationToken).ConfigureAwait(false));

            // 2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-231.
            // Project authorization above establishes the exact enrolled operator subject.
            var verifiedOperator = operation == "verify"
                ? FederationSeedOperator.FromRequest(project.OwnerSubjectId, Request.Headers["X-Federation-Agent"])
                : null;
            var result = await FederationMigrationAdministration.ExecuteAsync(operation, request, project, configuration,
                ledger, cancellationToken, verifiedOperator).ConfigureAwait(false);
            return Ok(result);
        }
        catch (Exception exception) when (exception is ArgumentException or DbException or HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            var code = FederationMigrationAdministration.GetFailureCode(exception);
            return code == "unsupported_capability"
                ? StatusCode(StatusCodes.Status501NotImplemented, new { error = code })
                : Conflict(new { error = code });
        }
    }

    /// <summary>Reads the existing isolated execution receipt without opening a write path.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [HttpGet("status")]
    public Task<IActionResult> GetStatusAsync([FromQuery] FederationMigrationExecutionRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync("status", request, cancellationToken);

    /// <summary>Exports all verified local branches and independently verified recovery artifacts for the authorized owner.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [HttpPost("export-project")]
    public Task<IActionResult> ExportProjectAsync(FederationRecoveryExportRequest request, CancellationToken cancellationToken) =>
        ExportAsync(request, false, cancellationToken);

    /// <summary>Exports the TODO graph on the selected project branch to a fresh SQLite file.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [HttpPost("export-todos")]
    public Task<IActionResult> ExportTodosAsync(FederationRecoveryExportRequest request, CancellationToken cancellationToken) =>
        ExportAsync(request, true, cancellationToken);

    /// <summary>Applies the same project-owner check as seed administration before opening any recovery output.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private async Task<IActionResult> ExportAsync(FederationRecoveryExportRequest request, bool todosOnly, CancellationToken cancellationToken)
    {
        var project = projects.Find(workspace.WorkspacePath);
        if (project is null || project.ProjectId != request.ProjectId ||
            !FederationProjectAuthorization.CanAccessLocal(project, User, fullWorkspaceKey: false))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "unauthorized_project" });

        try
        {
            var services = HttpContext.RequestServices;
            var manifest = await FederationMigrationAdministration.ExportAsync(request, project, todosOnly, configuration,
                services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<FederationBranchEditLeaseStore>(),
                cancellationToken).ConfigureAwait(false);
            return Ok(manifest);
        }
        catch (Exception exception) when (exception is ArgumentException or DbException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Conflict(new { error = FederationMigrationAdministration.GetFailureCode(exception) });
        }
    }
}
