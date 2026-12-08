namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Checks the complete approved portable workspace projection by comparing independent row readback.</summary>
/// <remarks>2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-1/2/3;
/// FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class PortableWorkspaceSeedContract
{
    /// <summary>Checks exact portable values, null versus empty, and absence of host-owned configuration.</summary>
    /// <param name="row">The complete stored workspace row with original column names.</param>
    /// <param name="projectId">Immutable project scope that replaces the original host path key.</param>
    internal static void AssertPortableConfiguration(IReadOnlyDictionary<string, string?> row, string projectId)
    {
        var expected = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["WorkspaceId"] = projectId,
            ["Name"] = "Atlas café",
            ["PromptTemplate"] = "portable κόσμος",
            ["StatusPrompt"] = "verified",
            ["ImplementPrompt"] = "",
            ["PlanPrompt"] = null,
        };
        Assert.Equal(expected.OrderBy(value => value.Key, StringComparer.Ordinal),
            row.OrderBy(value => value.Key, StringComparer.Ordinal));
    }
}
