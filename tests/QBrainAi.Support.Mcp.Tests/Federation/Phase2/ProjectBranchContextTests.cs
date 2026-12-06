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
