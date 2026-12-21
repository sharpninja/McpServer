using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using QBrainAi.Client;
using QBrainAi.Support.Mcp.Controllers;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Storage;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Exercises the first-share HTTP action's real authorization before any history mutation.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
public sealed class FederationFirstShareAdmissionTests
{
    /// <summary>Refuses mismatched project, subject, publish grant, branch binding or missing lease at the action.</summary>
    /// <remarks>2026-12-21 - TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. Use a simulated workspace host and a fixed fixture path.</remarks>
    [Theory]
    [InlineData("project", 403, "unauthorized_project")]
    [InlineData("owner", 403, "unauthorized_project")]
    [InlineData("role", 403, "unauthorized_project")]
    [InlineData("branch", 409, "lease_lost")]
    [InlineData("missing-lease", 409, "lease_lost")]
    public async Task RefusesBeforeAccessingHistory(string mismatch, int status, string code)
    {
        var project = Guid.Parse("30000000-0000-0000-0000-000000000001");
        var other = Guid.Parse("30000000-0000-0000-0000-000000000002");
        var request = Guid.Parse("30000000-0000-0000-0000-000000000003");
        const string owner = "owner-a";
        const string branch = "feature/search";
        const string path = "/workspaces/federation-first-share";
        var options = new FederationOptions
        {
            Enabled = true,
            Role = FederationRole.LocalProxy,
            Projects = [new()
            {
                ProjectId = project, NodeId = "AA", OwnerSubjectId = owner, LocalPath = path,
                SchemaVersion = "phase3", Branch = "main", Provider = "dolt", ConnectionName = "fixture",
            }],
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:fixture"] = "Server=localhost;Database=atlas;",
        }).Build();
        var catalog = new FederationProjectCatalog(options, configuration,
            SimulatedWorkspaceHosts.Real(WorkspacePathPlatform.CaseSensitive));
        var selected = Assert.IsType<FederationProjectRoute>(catalog.Find(path)).ForBranch(branch);
        var subject = mismatch == "owner" ? "owner-b" : owner;
        var grant = mismatch == "role" ? "read" : "publish";
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", subject), new Claim("scope", $"fed.project.{project:D}.{grant}"),
        ], "test"));
        var token = mismatch == "missing-lease" ? null : new FederationBranchEditToken("fixture-session", 17) { SubjectId = subject };
        using var invocation = new FederationProjectRequest(selected, token, subject).Enter();

        // The refusal must occur without calling the local history service.
        var controller = new FederationHistoryController(null!, null!, new WorkspaceContext { WorkspacePath = path }, catalog)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } },
        };
        var result = Assert.IsType<ObjectResult>(await controller.SharePublicationAsync(
            mismatch == "project" ? other : project, mismatch == "branch" ? "feature/other" : branch, request,
            new FederationHistoryController.FederationFirstShareRequest("11111111111111111111111111111111"),
            TestContext.Current.CancellationToken));

        Assert.Equal(status, result.StatusCode);
        Assert.Equal(code, JsonSerializer.SerializeToElement(result.Value).GetProperty("code").GetString());
    }
}
