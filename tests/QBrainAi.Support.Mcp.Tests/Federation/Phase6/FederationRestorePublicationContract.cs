namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Shares exact branch restore expectations across scripted and native recovery probes.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
internal static class FederationRestorePublicationContract
{
    /// <summary>Records both native refs, the recovery request and receipt, and rejection controls for target and epoch.</summary>
    internal sealed record Observation(string HubBefore, string NodeBefore, string Candidate, string NodeAfter,
        string HubAfter, string ReceiptEpoch, string FirstRequest, string RestartedRequest,
        IReadOnlyList<string> RecoveredHistory, string? DivergedTargetCandidate, string? SameEpochCandidate);

    /// <summary>Requires the exact verified old publication and preserves all independent node history.</summary>
    internal static void Verify(Observation value)
    {
        Assert.Equal(("C0", "A2", "A1"), (value.HubBefore, value.NodeBefore, value.Candidate));
        Assert.Equal(("A2", "A1", "E2"), (value.NodeAfter, value.HubAfter, value.ReceiptEpoch));
        Assert.False(string.IsNullOrWhiteSpace(value.FirstRequest));
        Assert.Equal(value.FirstRequest, value.RestartedRequest);
        Assert.Equal(["A1", "C0"], value.RecoveredHistory);
        Assert.Null(value.DivergedTargetCandidate);
        Assert.Null(value.SameEpochCandidate);
    }
}
