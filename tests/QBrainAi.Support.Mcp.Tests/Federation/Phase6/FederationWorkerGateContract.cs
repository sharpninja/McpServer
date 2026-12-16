namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Shares the worker report and owner draft assertions between scripted and native bindings.</summary>
/// <remarks>2026-12-15: TASK-FEDPH6-001, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
/// TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
internal static class FederationWorkerGateContract
{
    /// <summary>Checks the actual outgoing report and native draft and history observations.</summary>
    internal static void VerifyWaitingReport(WorkerGateObservation observed)
    {
        Assert.False(observed.ReportDuringEdit);
        Assert.Equal("waiting_local_work", observed.Outcome);
        Assert.Null(observed.AcceptedHead);
        Assert.True(observed.HeadUnchanged);
        Assert.True(observed.FingerprintChanged);
        Assert.True(observed.DraftPreserved);
        Assert.Equal(0, observed.CommitCount);
        Assert.True(observed.ScopeAndFenceMatch);
    }

    /// <summary>Captures evidence read from the worker report and the owner database.</summary>
    internal sealed record WorkerGateObservation(bool ReportDuringEdit, string? Outcome, string? AcceptedHead,
        bool HeadUnchanged, bool FingerprintChanged, bool DraftPreserved, int CommitCount, bool ScopeAndFenceMatch);
}