using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Shared assertions for the exact pooled-read workload and cross-project readback.</summary>
internal static class ProjectBranchContextContract
{
    /// <summary>Checks actual branch identity, row value, and branch-qualified index key on each lookup.</summary>
    internal static async Task AssertIsolationAsync(IProjectBranchReadProbe probe)
    {
        for (var index = 0; index < 100; index++)
        {
            var query = index % 2 == 0
                ? new BranchQuery("Atlas", "LG", "main", "T1", "main", new BranchIndexKey("Atlas", "LG", "main", "T1"))
                : new BranchQuery("Atlas", "LG", "feature/search", "T1", "feature", new BranchIndexKey("Atlas", "LG", "feature/search", "T1"));
            Assert.Equal(query, await probe.ReadAsync(query with { Title = "", IndexKey = null }));
        }

        var orion = new BranchQuery("Orion", "LG", "main", "T1", "orion", new BranchIndexKey("Orion", "LG", "main", "T1"));
        Assert.Equal(orion, await probe.ReadAsync(orion with { Title = "", IndexKey = null }));
        var atlas = new BranchQuery("Atlas", "LG", "main", "T1", "main", new BranchIndexKey("Atlas", "LG", "main", "T1"));
        Assert.Equal(atlas, await probe.ReadAsync(atlas with { Title = "", IndexKey = null }));
    }
}

/// <summary>Reads through the actual request-selected project context, warmed provider pool, and derived index.</summary>
internal interface IProjectBranchReadProbe
{
    /// <summary>Reads one row and returns observed identity, content, and cache scope.</summary>
    Task<BranchQuery> ReadAsync(BranchQuery request);
}

/// <summary>Immutable scope and row address with separately observed data and index scope.</summary>
internal sealed record BranchQuery(string Project, string Node, string Branch, string Id, string Title, BranchIndexKey? IndexKey);

/// <summary>Observed structured scope of an index lookup. The contract is independent of serialization.</summary>
internal sealed record BranchIndexKey(string Project, string Node, string Branch, string RowId);
