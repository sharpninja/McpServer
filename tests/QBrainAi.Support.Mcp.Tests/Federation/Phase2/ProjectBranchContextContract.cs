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

    /// <summary>Requires two storage models to share the same EF service configuration.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.
    /// Keep operational data out of the project model without allocating a separate service provider.</remarks>
    internal static void AssertModelIsolation(
        ModelBoundaryObservation standalone, ModelBoundaryObservation project, ModelBoundaryObservation otherProject)
    {
        Assert.Same(standalone.ModelService, project.ModelService);
        Assert.Same(project.ModelService, otherProject.ModelService);
        Assert.NotSame(standalone.Model, project.Model);
        Assert.Same(project.Model, otherProject.Model);
        Assert.True(standalone.ContainsOperationalEntities);
        Assert.False(project.ContainsOperationalEntities);
        Assert.False(otherProject.ContainsOperationalEntities);
    }
}

/// <summary>EF service and model identities with operational entity membership observed for one context.</summary>
/// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
internal sealed record ModelBoundaryObservation(object ModelService, object Model, bool ContainsOperationalEntities);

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
