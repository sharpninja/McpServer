using System.Net;
using QBrainAi.Support.Mcp.Storage.Database;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Exercises the gateway report contract with controlled readbacks before binding it to the native fixture.</summary>
/// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
public sealed class GatewayReportRecoveryContractTests
{
    private static readonly Guid Project = Guid.Parse("aaa7eb58-1568-4944-b663-603585b28684");
    private static readonly Guid HubEpoch = Guid.Parse("463534b5-6642-4795-8fbf-4aa3686b4402");
    private static readonly Guid OtherEpoch = Guid.Parse("a09654f1-77fd-4f67-96ec-5afc259ccb5c");
    private static readonly Guid HeldRequest = Guid.Parse("818aec55-f2a3-4ea7-afb2-f7698edd511f");
    private static readonly Guid NewRequest = Guid.Parse("eb84bfc1-00cb-41b7-a9ff-92c11db57a06");
    private static readonly Guid Receipt = Guid.Parse("155ebf1b-9ca4-420e-aa2e-e6b7ba55a5e1");

    /// <summary>Accepts the original receipt and an identical replay while the captured claim remains current.</summary>
    [Fact]
    public void CurrentClaimReplaysIdenticalReceipt()
    {
        var original = new FederationSyncOperationReceipt(HeldRequest, Receipt, HubEpoch, 4, 8, "A1", "accepted");
        GatewayReportRecoveryContract.AssertCurrent(Held(), original, original with { });
    }

    /// <summary>Rejects a different request, claim, receipt, or replay in the current-claim path.</summary>
    [Theory]
    [InlineData("request")]
    [InlineData("claim")]
    [InlineData("receipt")]
    [InlineData("replay")]
    public void CurrentClaimRejectsWrongEvidence(string fault)
    {
        var original = new FederationSyncOperationReceipt(HeldRequest, Receipt, HubEpoch, 4, 8, "A1", "accepted");
        var changed = fault switch
        {
            "request" => original with { RequestId = NewRequest },
            "claim" => original with { WorkerEpoch = 5 },
            "receipt" => original with { ReceiptId = Guid.Empty },
            "replay" => original,
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        FederationSyncOperationReceipt? replay = fault == "replay" ? null : changed;
        Assert.ThrowsAny<XunitException>(() => GatewayReportRecoveryContract.AssertCurrent(Held(), changed, replay));
    }

    /// <summary>Accepts exactly one coherent successor observation and an inert stale replay.</summary>
    [Fact]
    public void SupersededClaimRefusesStaleReplayWithoutChangingState()
    {
        var replacement = Replacement();
        GatewayReportRecoveryContract.AssertSuperseded(Held(), replacement, replacement with { },
            HttpStatusCode.Conflict, "stale_worker_epoch");
    }

    /// <summary>Rejects mismatched successor scope, replay outcome, or changes to state after the refusal.</summary>
    [Theory]
    [InlineData("same-request")]
    [InlineData("same-claim")]
    [InlineData("epoch")]
    [InlineData("generation")]
    [InlineData("head")]
    [InlineData("success")]
    [InlineData("refusal-code")]
    [InlineData("receipt")]
    [InlineData("revision")]
    [InlineData("refs")]
    [InlineData("desired")]
    public void SupersededClaimRejectsWrongEvidence(string fault)
    {
        var original = Replacement();
        var before = fault switch
        {
            "same-request" => original with { Receipt = original.Receipt with { RequestId = HeldRequest } },
            "same-claim" => original with { Receipt = original.Receipt with { WorkerEpoch = 4 } },
            "epoch" => original with { Receipt = original.Receipt with { HubEpoch = OtherEpoch } },
            "generation" => original with { Receipt = original.Receipt with { ObservedGeneration = 7 } },
            "head" => original with { Receipt = original.Receipt with { AcceptedHead = "A0" } },
            _ => original,
        };
        var after = fault switch
        {
            "receipt" => before with { Receipt = before.Receipt with { ReceiptId = HeldRequest } },
            "revision" => before with { Revision = 22 },
            "refs" => before with { PublicRefs = "main=A0" },
            "desired" => before with { DesiredGeneration = 9 },
            _ => before,
        };
        var status = fault == "success" ? HttpStatusCode.OK : HttpStatusCode.Conflict;
        var refusal = fault == "refusal-code" ? "different_refusal" : "stale_worker_epoch";
        Assert.ThrowsAny<XunitException>(() => GatewayReportRecoveryContract.AssertSuperseded(
            Held(), before, after, status, refusal));
    }

    /// <summary>Requires the expected pending snapshot from a separate enrolled peer while the gateway is unavailable.</summary>
    [Fact]
    public void IndependentPeerReturnsExactPendingWork()
    {
        var pending = PeerWork();
        GatewayReportRecoveryContract.AssertPendingPeer("node-b", "node-h", HubEpoch, pending, new(HubEpoch, [pending]));
    }

    /// <summary>Rejects reporter self-witnessing, missing work, and any mismatch in the pending projection.</summary>
    [Theory]
    [InlineData("reporter")]
    [InlineData("missing")]
    [InlineData("epoch")]
    [InlineData("head")]
    [InlineData("generation")]
    [InlineData("acknowledged")]
    public void IndependentPeerRejectsWrongEvidence(string fault)
    {
        var pending = PeerWork();
        var observed = fault switch
        {
            "head" => pending with { PublishedHead = "A0" },
            "generation" => pending with { DesiredGeneration = 9 },
            "acknowledged" => pending with { ReportedGeneration = 8 },
            _ => pending,
        };
        var peer = fault == "reporter" ? "node-b" : "node-h";
        var epoch = fault == "epoch" ? OtherEpoch : HubEpoch;
        var actual = new FederationSyncPoll(epoch, fault == "missing" ? [] : [observed]);
        Assert.ThrowsAny<XunitException>(() => GatewayReportRecoveryContract.AssertPendingPeer(
            "node-b", peer, HubEpoch, pending, actual));
    }

    /// <summary>Accepts exactly one distinct current and superseded execution per host.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    [Theory]
    [InlineData("complete")]
    [InlineData("missing-superseded")]
    [InlineData("same-execution")]
    [InlineData("other-host")]
    [InlineData("worker-restart")]
    [InlineData("other-candidate")]
    [InlineData("mislabeled-outcome")]
    [InlineData("unsupported-result")]
    public void GatewayRestartAtReportReplaysCurrentAndRejectsSupersededClaim(string defect)
    {
        const string candidate = "verified-phase8-candidate";
        var linuxCurrent = GatewayRow("LAB-OMARCHY", "current", candidate);
        var linuxSuperseded = GatewayRow("LAB-OMARCHY", "superseded", candidate);
        var windowsCurrent = GatewayRow("PAYTON-LEGION2", "current", candidate);
        var windowsSuperseded = GatewayRow("PAYTON-LEGION2", "superseded", candidate);
        var tested = defect switch
        {
            "complete" or "missing-superseded" => windowsSuperseded,
            "same-execution" => windowsSuperseded with { ExecutionId = windowsCurrent.ExecutionId },
            "other-host" => windowsSuperseded with { Host = linuxSuperseded.Host },
            "worker-restart" => windowsSuperseded with { TestName = "WorkerRestartAtReportRefusesOldClaim" },
            "other-candidate" => windowsSuperseded with { Candidate = "older-candidate" },
            "mislabeled-outcome" => windowsSuperseded with { Observation = windowsCurrent.Observation },
            "unsupported-result" => windowsSuperseded with { Outcome = "NotExecuted" },
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };
        if (defect == "complete")
            GatewayReportRecoveryContract.AssertBothGatewayClaimStates(candidate, [linuxCurrent, linuxSuperseded, windowsCurrent, tested]);
        else
            Assert.ThrowsAny<XunitException>(() => GatewayReportRecoveryContract.AssertBothGatewayClaimStates(candidate,
                defect == "missing-superseded" ? [linuxCurrent, linuxSuperseded, windowsCurrent] :
                    [linuxCurrent, linuxSuperseded, windowsCurrent, tested]));
    }

    /// <summary>Defines a gateway only observation with an independent original execution identifier.</summary>
    /// <remarks>2026-12-22: TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    private static Phase8ExitCaseReadback GatewayRow(string host, string state, string candidate) =>
        new(host, $"restart/gateway/report/{state}", candidate,
            $"Fixture.GatewayRestartAtReportReplaysCurrentAndRejectsSupersededClaim(outcome: \"{state}\")",
            "Passed", new string('A', 64), $"Gateway report claim outcome: {state}") { ExecutionId = Guid.NewGuid() };

    /// <summary>Returns the frozen report request and its expected result fields.</summary>
    private static FederationSyncCommand Held() => new(Project, "main", HubEpoch, HeldRequest, 4, 8, "A1", "accepted");

    /// <summary>Returns independently defined evidence for the replacement report.</summary>
    private static GatewayReportRecoveryContract.ReportState Replacement() =>
        new(new(NewRequest, Receipt, HubEpoch, 5, 8, "A1", "accepted"), 8, 21, "main=A1");

    /// <summary>Returns an independent peer with the desired publication still pending.</summary>
    private static FederationSyncWork PeerWork() =>
        new(Project, "main", "A1", 8, 8, 7, 1, "A0", "accepted", null, DateTimeOffset.UnixEpoch, null);
}