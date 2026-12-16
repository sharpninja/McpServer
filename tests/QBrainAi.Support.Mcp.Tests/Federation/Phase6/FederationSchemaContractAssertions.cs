namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks native observations at the exact schema-contraction boundary in both mock and native runs.</summary>
/// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
internal static class FederationSchemaContractAssertions
{
    /// <summary>Represents independent observations at the operation boundary.</summary>
    internal sealed record Evidence(int Status, string? Code, int EffectCount, bool FenceHeldThroughEffect,
        bool RootsPreserved, bool PublicHeadAloneWasSufficient);

    /// <summary>Requires refusal before the first schema effect even when the public repository is current.</summary>
    internal static void VerifyBlocked(Evidence evidence)
    {
        Assert.Equal(409, evidence.Status);
        Assert.Equal("maintenance_not_ready", evidence.Code);
        Assert.Equal(0, evidence.EffectCount);
        Assert.True(evidence.RootsPreserved);
        Assert.False(evidence.PublicHeadAloneWasSufficient);
    }

    /// <summary>Records the actual branch ancestry and operator refusal before any contract effect runs.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    internal sealed record UnattestedFeatureEvidence(string ExpandHead, string PublicHead, string BeforeExpandHead,
        string FeatureHead, string MergeBase, bool FeatureIsPublic, bool FeatureIsClean, string? BlockedBranch,
        bool HasLocalAttestation, bool HasLocalFence, Evidence Hub);

    /// <summary>Checks that a clean unpublished feature is specifically missing the expand and blocks both boundaries.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    internal static void VerifyUnattestedFeature(UnattestedFeatureEvidence evidence)
    {
        Assert.Equal(evidence.ExpandHead, evidence.PublicHead);
        Assert.NotEqual(evidence.ExpandHead, evidence.BeforeExpandHead);
        Assert.NotEqual(evidence.ExpandHead, evidence.FeatureHead);
        Assert.NotEqual(evidence.BeforeExpandHead, evidence.FeatureHead);
        Assert.Equal(evidence.BeforeExpandHead, evidence.MergeBase);
        Assert.False(evidence.FeatureIsPublic);
        Assert.True(evidence.FeatureIsClean);
        Assert.Equal("feature/private", evidence.BlockedBranch);
        Assert.False(evidence.HasLocalAttestation);
        Assert.False(evidence.HasLocalFence);
        VerifyBlocked(evidence.Hub);
    }

    /// <summary>Requires the exact approved contract effect to occur once and within the active maintenance fence.</summary>
    internal static void VerifyAllowed(Evidence evidence)
    {
        Assert.Equal(200, evidence.Status);
        Assert.Null(evidence.Code);
        Assert.Equal(1, evidence.EffectCount);
        Assert.True(evidence.FenceHeldThroughEffect);
        Assert.False(evidence.PublicHeadAloneWasSufficient);
    }
}
