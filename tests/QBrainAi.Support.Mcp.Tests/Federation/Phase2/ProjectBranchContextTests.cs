using Xunit;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Exercises the shared project/branch context lookup script and corrupts each scope independently.</summary>
/// <remarks>
/// 2026-12-06: TASK-FEDPH2-002; FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch,
/// TR-MCP-FEDERATION-004, TEST-MCP-225. Preserves the approved 100-read pooled connection case,
/// adding a separate same-ID, different-project control for the route and derived index key.
/// </remarks>
public sealed class ProjectBranchContextTests
{
    /// <summary>Verifies alternating project/branch lookups through one warmed pool and index.</summary>
    [Fact]
    public Task PooledConnectionDoesNotLeakBranch() =>
        ProjectBranchContextContract.AssertIsolationAsync(new ScriptedBranchPool());

    /// <summary>Each scope leak is independently rejected even when row IDs and other scope fields match.</summary>
    [Theory]
    [InlineData("wrong branch")]
    [InlineData("wrong project")]
    [InlineData("wrong node")]
    [InlineData("row leak")]
    [InlineData("wrong index scope")]
    [InlineData("stale pooled branch")]
    public Task CrossScopeLeakIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() =>
            ProjectBranchContextContract.AssertIsolationAsync(new ScriptedBranchPool(fault)));

    /// <summary>Validates the service reuse and isolated model assertions with independent mock observations.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    [Theory]
    [InlineData("")]
    [InlineData("different service provider")]
    [InlineData("shared standalone model")]
    [InlineData("separate model per project")]
    [InlineData("missing standalone entities")]
    [InlineData("operational entities in project")]
    public void DistinctModelsShareEfServices(string fault)
    {
        var service = new object();
        var standalone = new ModelBoundaryObservation(service, new object(), true);
        var project = new ModelBoundaryObservation(service, new object(), false);
        var otherProject = project;

        switch (fault)
        {
            case "different service provider":
                project = project with { ModelService = new object() };
                break;
            case "shared standalone model":
                standalone = standalone with { Model = project.Model };
                break;
            case "separate model per project":
                otherProject = otherProject with { Model = new object() };
                break;
            case "missing standalone entities":
                standalone = standalone with { ContainsOperationalEntities = false };
                break;
            case "operational entities in project":
                project = project with { ContainsOperationalEntities = true };
                break;
        }

        if (fault.Length == 0)
            ProjectBranchContextContract.AssertModelIsolation(standalone, project, otherProject);
        else
            Assert.ThrowsAny<XunitException>(() => ProjectBranchContextContract.AssertModelIsolation(standalone, project, otherProject));
    }

    /// <summary>Represents independently scripted rows, branch selection, and index scope emissions.</summary>
    private sealed class ScriptedBranchPool(string fault = "") : IProjectBranchReadProbe
    {
        private readonly Dictionary<(string Project, string Branch), string> rows = new()
        {
            [("Atlas", "main")] = "main",
            [("Atlas", "feature/search")] = "feature",
            [("Orion", "main")] = "orion",
        };
        private string? previousBranch;

        /// <inheritdoc />
        public Task<BranchQuery> ReadAsync(BranchQuery request)
        {
            Assert.Equal("T1", request.Id);
            Assert.Equal("LG", request.Node);
            var project = fault == "wrong project" && request.Project == "Orion" ? "Atlas" : request.Project;
            var branch = fault == "wrong branch" && request.Branch != "main" ? "main" : request.Branch;
            if (fault == "stale pooled branch" && request.Project == "Atlas")
                branch = previousBranch ?? branch;

            previousBranch = request.Branch;
            var node = fault == "wrong node" ? "LA" : request.Node;
            var title = fault == "row leak" && request.Project == "Atlas" ? rows[("Orion", "main")] : rows[(project, branch)];
            var index = fault == "wrong index scope"
                ? new BranchIndexKey("Atlas", "LG", "main", "T1")
                : new BranchIndexKey(project, node, branch, request.Id);
            return Task.FromResult(new BranchQuery(project, node, branch, request.Id, title, index));
        }
    }
}
