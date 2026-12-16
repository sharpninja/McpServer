namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks exact branch-history recovery at the boundary between a restored hub and a retained node.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup,
/// TR-MCP-FEDERATION-006/008 and TEST-MCP-227.</remarks>
public sealed class FederationRestorePublicationTests
{
    /// <summary>Republishes the old accepted head in the fresh epoch while retaining an unpublished local descendant.</summary>
    [Fact]
    public void VerifiedHistoryRecoveryPreservesUnpublishedDescendant() =>
        FederationRestorePublicationContract.Verify(ScriptedObservation());

    /// <summary>Rejects an unsafe recovered ref, unstable replay identity or publication in the wrong epoch.</summary>
    [Theory]
    [InlineData("node-rewind")]
    [InlineData("wrong-candidate")]
    [InlineData("stale-epoch")]
    [InlineData("different-retry")]
    [InlineData("wrong-ancestry")]
    [InlineData("diverged-target-published")]
    [InlineData("same-epoch-republished")]
    public void IncorrectHistoryRecoveryIsRejected(string fault) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationRestorePublicationContract.Verify(ScriptedObservation(fault)));

    /// <summary>Produces independently specified mock observations without deriving results from production.</summary>
    private static FederationRestorePublicationContract.Observation ScriptedObservation(string? fault = null) =>
        new("C0", "A2", fault == "wrong-candidate" ? "A2" : "A1", fault == "node-rewind" ? "C0" : "A2",
            "A1", fault == "stale-epoch" ? "E1" : "E2", "recovery-request",
            fault == "different-retry" ? "other-request" : "recovery-request",
            fault == "wrong-ancestry" ? ["A1", "D1"] : ["A1", "C0"],
            fault == "diverged-target-published" ? "D1" : null, fault == "same-epoch-republished" ? "A1" : null);
}
