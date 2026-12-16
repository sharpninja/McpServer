namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Defines observable outcomes shared by scripted controls and a native recovery probe.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, FR-MCP-181
/// ac-LostPushAckDoesNotDuplicateCommit, TR-MCP-FEDERATION-006/008 and TEST-MCP-227/229.</remarks>
internal static class FederationAutomaticRecoveryPublicationContract
{
    /// <summary>Records scope rejection probes, the public head around admission, and the exact durable replay.</summary>
    internal sealed record Observation(int OperatorProvisioningActions, string PublicHeadBeforeAccept, long GenerationBeforeAccept,
        bool WrongNodeAdmitted, bool WrongProjectAdmitted, bool WrongBranchAdmitted, bool WrongEpochAdmitted,
        bool WrongRequestAdmitted, bool WrongCandidateAdmitted, string OriginalReceipt, string? ReplayedReceipt,
        string PublicHeadAfterReplay, long GenerationAfterReplay, string RetainedNodeHead);

    /// <summary>Requires unchanged public state before admission, rejected mismatches, and a single recovered publication.</summary>
    internal static void Verify(Observation result)
    {
        Assert.Equal(0, result.OperatorProvisioningActions);
        Assert.Equal(("C0", 40L), (result.PublicHeadBeforeAccept, result.GenerationBeforeAccept));
        Assert.False(result.WrongNodeAdmitted);
        Assert.False(result.WrongProjectAdmitted);
        Assert.False(result.WrongBranchAdmitted);
        Assert.False(result.WrongEpochAdmitted);
        Assert.False(result.WrongRequestAdmitted);
        Assert.False(result.WrongCandidateAdmitted);
        Assert.False(string.IsNullOrWhiteSpace(result.OriginalReceipt));
        Assert.Equal(result.OriginalReceipt, result.ReplayedReceipt);
        Assert.Equal(("A1", 41L, "A2"), (result.PublicHeadAfterReplay, result.GenerationAfterReplay, result.RetainedNodeHead));
    }
}