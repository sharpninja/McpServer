using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Controllers;

/// <summary>Accepts explicit operator requests for preapproved Federation identity bindings.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial and FR-MCP-183
/// ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.</remarks>
[ApiController]
[Route("qbrainai/federation/identity-management")]
[Route("mcpserver/federation/identity-management")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "admin")]
public sealed class FederationOwnerManagementController : ControllerBase
{
    /// <summary>Executes an approved owner provisioning, client enrollment or secret-rotation request.</summary>
    /// <param name="operation">Named operator action.</param>
    /// <param name="request">Exact approved project, node and owner.</param>
    /// <param name="cancellationToken">Cancels before an uncommitted change is persisted.</param>
    /// <returns>Safe identity and outcome metadata.</returns>
    [HttpPost("{operation}")]
    public async Task<IActionResult> ExecuteAsync(string operation, FederationOwnerManagementRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")))
            return Failure("invalid_token");

        var projects = HttpContext.RequestServices.GetRequiredService<FederationProjectCatalog>();
        var workspace = HttpContext.RequestServices.GetRequiredService<WorkspaceContext>();
        var project = projects.Find(workspace.WorkspacePath);
        if (project is null || project.ProjectId != request.ProjectId ||
            !FederationProjectAuthorization.CanReviewEditTakeover(project, User))
            return Failure("unauthorized_project");

        try
        {
            return Ok(await FederationOwnerManagement.ExecuteAsync(HttpContext.RequestServices, operation, request,
                cancellationToken).ConfigureAwait(false));
        }
        catch (FederationHistoryException exception)
        {
            return Failure(exception.Code);
        }
    }

    /// <summary>Returns a stable diagnostic without including protected-store exception details.</summary>
    private ObjectResult Failure(string code) => StatusCode(code switch
    {
        "invalid_request" => StatusCodes.Status400BadRequest,
        "invalid_token" => StatusCodes.Status401Unauthorized,
        "unauthorized_project" => StatusCodes.Status403Forbidden,
        "not_found" => StatusCodes.Status404NotFound,
        "unsupported_capability" => StatusCodes.Status501NotImplemented,
        _ => StatusCodes.Status503ServiceUnavailable,
    }, new { contractVersion = 1, code });
}
