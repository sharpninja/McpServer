using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationSchemaContractAssertions;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks the evidence required before a hub schema contraction can pass the maintenance gate.</summary>
/// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Fixed expectations come from the approved plan and architecture.</remarks>
public sealed class FederationSchemaContractMaintenanceTests
{

    /// <summary>Checks that the refusal evidence independently detects a scope, status, or preservation regression.</summary>
    [Theory]
    [InlineData("offline-enrolled-node")]
    [InlineData("prior-maintenance-epoch")]
    [InlineData("prior-hub-epoch")]
    [InlineData("changed-local-inventory")]
    [InlineData("unrelated-expand-pin")]
    public void MissingCurrentReadinessRefusesBeforeEffect(string scenario)
    {
        var evidence = ObserveMock(scenario);
        VerifyBlocked(evidence);
        Reject(() => VerifyBlocked(evidence with { Status = 200 }));
        Reject(() => VerifyBlocked(evidence with { Code = "branch_busy" }));
        Reject(() => VerifyBlocked(evidence with { EffectCount = 1 }));
        Reject(() => VerifyBlocked(evidence with { RootsPreserved = false }));
        Reject(() => VerifyBlocked(evidence with { PublicHeadAloneWasSufficient = true }));
    }

    /// <summary>Proves the exact unavailable-ancestor case and rejects adjacent cases with the same HTTP status.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-003, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    [Fact]
    public void CurrentPublicHeadCannotAuthorizeAnUnexpandedUnpublishedFeature()
    {
        var baseline = new UnattestedFeatureEvidence("Expand", "Expand", "Base", "Private", "Base",
            FeatureIsPublic: false, FeatureIsClean: true, BlockedBranch: "feature/private",
            HasLocalAttestation: false, HasLocalFence: false, Hub: new(409, "maintenance_not_ready", 0, false, true, false));

        VerifyUnattestedFeature(baseline);
        Reject(() => VerifyUnattestedFeature(baseline with { PublicHead = "Base" }));
        Reject(() => VerifyUnattestedFeature(baseline with { MergeBase = "Expand" }));
        Reject(() => VerifyUnattestedFeature(baseline with { FeatureIsPublic = true }));
        Reject(() => VerifyUnattestedFeature(baseline with { FeatureIsClean = false }));
        Reject(() => VerifyUnattestedFeature(baseline with { BlockedBranch = "main" }));
        Reject(() => VerifyUnattestedFeature(baseline with { HasLocalAttestation = true }));
        Reject(() => VerifyUnattestedFeature(baseline with { HasLocalFence = true }));
        Reject(() => VerifyUnattestedFeature(baseline with { Hub = baseline.Hub with { EffectCount = 1 } }));
    }

    /// <summary>Checks effect count, authenticated fence coverage and independence from the public head.</summary>
    [Fact]
    public void CurrentAuthorizedReadinessCoversTheEntireEffect()
    {
        var evidence = ObserveMock("all-enrolled-nodes-attested");
        VerifyAllowed(evidence);
        Reject(() => VerifyAllowed(evidence with { Status = 409 }));
        Reject(() => VerifyAllowed(evidence with { Code = "maintenance_not_ready" }));
        Reject(() => VerifyAllowed(evidence with { EffectCount = 2 }));
        Reject(() => VerifyAllowed(evidence with { FenceHeldThroughEffect = false }));
        Reject(() => VerifyAllowed(evidence with { PublicHeadAloneWasSufficient = true }));
    }

    /// <summary>Returns fixed fixtures prepared independently of the hub implementation.</summary>
    private static Evidence ObserveMock(string scenario) => scenario switch
    {
        "all-enrolled-nodes-attested" => new(200, null, 1, true, false, false),
        "offline-enrolled-node" or "prior-maintenance-epoch" or
        "prior-hub-epoch" or "changed-local-inventory" or "unrelated-expand-pin" =>
            new(409, "maintenance_not_ready", 0, false, true, false),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
    };

    /// <summary>Requires deliberate contract regressions to fail their real assertions.</summary>
    private static void Reject(Action action) =>
        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(Record.Exception(action));
}