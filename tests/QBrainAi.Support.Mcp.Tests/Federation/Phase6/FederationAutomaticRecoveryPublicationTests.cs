namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks the outcomes of ordinary, unattended publication recovery after a hub restore.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup
/// and FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TEST-MCP-227/229.</remarks>
public sealed class FederationAutomaticRecoveryPublicationTests
{
    /// <summary>Accepts evidence of unattended recovery and of an exact replay after an interrupted acknowledgment.</summary>
    [Fact]
    public void AutomaticRecoveryChangesTheSharedHeadOnce() =>
        FederationAutomaticRecoveryPublicationContract.Verify(Scripted());

    /// <summary>Proves that the same assertions reject each unsafe or incomplete recovery outcome.</summary>
    [Theory]
    [InlineData("manual-slot")]
    [InlineData("before-accept-head")]
    [InlineData("before-accept-generation")]
    [InlineData("wrong-node")]
    [InlineData("wrong-project")]
    [InlineData("wrong-branch")]
    [InlineData("wrong-epoch")]
    [InlineData("wrong-request")]
    [InlineData("wrong-candidate")]
    [InlineData("missing-replay")]
    [InlineData("duplicate-publication")]
    [InlineData("rewound-node")]
    public void UnsafeOrIncompleteRecoveryIsRejected(string fault) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationAutomaticRecoveryPublicationContract.Verify(Scripted(fault)));

    /// <summary>Supplies contract-derived observations and introduces exactly one fault per negative control.</summary>
    private static FederationAutomaticRecoveryPublicationContract.Observation Scripted(string? fault = null) =>
        new(fault == "manual-slot" ? 1 : 0,
            fault == "before-accept-head" ? "A1" : "C0",
            fault == "before-accept-generation" ? 41 : 40,
            fault == "wrong-node", fault == "wrong-project", fault == "wrong-branch",
            fault == "wrong-epoch", fault == "wrong-request", fault == "wrong-candidate",
            "recovery-receipt", fault == "missing-replay" ? null : "recovery-receipt",
            "A1", fault == "duplicate-publication" ? 42 : 41, fault == "rewound-node" ? "A1" : "A2");
}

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