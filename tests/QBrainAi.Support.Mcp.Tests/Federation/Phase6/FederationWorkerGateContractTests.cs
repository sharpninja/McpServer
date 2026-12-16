using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationWorkerGateContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Validates the assertions for an observed synchronization report during an admitted edit.</summary>
/// <remarks>2026-12-15: TASK-FEDPH6-001, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
/// TR-MCP-FEDERATION-016 and TEST-MCP-237. The mock controls vary each worker or owner observation independently.</remarks>
public sealed class FederationWorkerGateContractTests
{
    /// <summary>Accepts the report only after the owner releases the gate and retains its draft.</summary>
    [Fact]
    public void WaitingReportAndRetainedDraftAreAccepted() =>
        VerifyWaitingReport(new(false, "waiting_local_work", null, true, true, true, 0, true));

    /// <summary>Rejects independent timing, wire, scope, history and draft regressions.</summary>
    [Theory]
    [InlineData("early-report")]
    [InlineData("wrong-outcome")]
    [InlineData("accepted-head")]
    [InlineData("head-changed")]
    [InlineData("fingerprint-unchanged")]
    [InlineData("draft-lost")]
    [InlineData("commit-created")]
    [InlineData("unfenced-report")]
    public void WrongWorkerOrOwnerObservationIsRejected(string fault)
    {
        WorkerGateObservation valid = new(false, "waiting_local_work", null, true, true, true, 0, true);
        var observed = fault switch
        {
            "early-report" => valid with { ReportDuringEdit = true },
            "wrong-outcome" => valid with { Outcome = "accepted" },
            "accepted-head" => valid with { AcceptedHead = "A1" },
            "head-changed" => valid with { HeadUnchanged = false },
            "fingerprint-unchanged" => valid with { FingerprintChanged = false },
            "draft-lost" => valid with { DraftPreserved = false },
            "commit-created" => valid with { CommitCount = 1 },
            "unfenced-report" => valid with { ScopeAndFenceMatch = false },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null),
        };
        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(Record.Exception(() => VerifyWaitingReport(observed)));
    }
}
