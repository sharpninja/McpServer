using System.Net;
using QBrainAi.Support.Mcp.Storage.Database;
using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Validates the gateway report and independent control observations against the Phase 8 contract.</summary>
/// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
internal static class GatewayReportRecoveryContract
{
    /// <summary>Checks a current claim by comparing the captured request with the sole receipt and its replay.</summary>
    internal static void AssertCurrent(FederationSyncCommand held, FederationSyncOperationReceipt receipt,
        FederationSyncOperationReceipt? replay)
    {
        Assert.Equal(held.RequestId, receipt.RequestId);
        Assert.Equal(held.WorkerEpoch, (long?)receipt.WorkerEpoch);
        AssertReportIdentity(held, receipt);
        Assert.Equal(receipt, replay);
    }

    /// <summary>Checks the successor report and proves that refusing the stale request left its durable state intact.</summary>
    internal static void AssertSuperseded(FederationSyncCommand held, ReportState before, ReportState after,
        HttpStatusCode status, string? refusal)
    {
        Assert.True(before.Receipt.WorkerEpoch > held.WorkerEpoch);
        Assert.NotEqual(held.RequestId, before.Receipt.RequestId);
        AssertReportIdentity(held, before.Receipt);
        Assert.Equal(held.ObservedGeneration, (long?)before.DesiredGeneration);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("stale_worker_epoch", refusal);
        Assert.Equal(before, after);
    }

    /// <summary>Checks that an independent enrolled peer can still observe its exact outstanding work.</summary>
    internal static void AssertPendingPeer(string reporter, string peer, Guid hubEpoch,
        FederationSyncWork expected, FederationSyncPoll actual)
    {
        Assert.NotEqual(reporter, peer);
        Assert.True(expected.DesiredGeneration > expected.ReportedGeneration);
        Assert.Equal(hubEpoch, actual.HubEpoch);
        Assert.Equal(expected, Assert.Single(actual.Subscriptions));
    }

    /// <summary>Requires distinct exact-host executions for the two gateway claim outcomes.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    internal static void AssertBothGatewayClaimStates(string candidate, IReadOnlyList<Phase8ExitCaseReadback> rows)
    {
        string[] hosts = ["LAB-OMARCHY", "PAYTON-LEGION2"];
        string[] states = ["current", "superseded"];
        var gateway = rows.Where(row => row.CaseId.StartsWith("restart/gateway/report/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, gateway.Length);
        Assert.Equal(4, gateway.Select(row => row.ExecutionId).Distinct().Count());
        foreach (var host in hosts)
        {
            foreach (var state in states)
            {
                var observed = Assert.Single(gateway, row => row.Host == host
                    && row.CaseId == $"restart/gateway/report/{state}");
                Assert.Equal(candidate, observed.Candidate);
                Assert.Equal("Passed", observed.Outcome);
                Assert.NotEqual(Guid.Empty, observed.ExecutionId);
                Assert.Contains(".GatewayRestartAtReportReplaysCurrentAndRejectsSupersededClaim(", observed.TestName,
                    StringComparison.Ordinal);
                Assert.Equal($"Gateway report claim outcome: {state}", Assert.Single(
                    observed.Observation.Split('\n').Select(line => line.Trim()), line =>
                        line.StartsWith("Gateway report claim outcome: ", StringComparison.Ordinal)));
            }
        }
    }

    /// <summary>Checks fields shared by the original and successor report outcomes.</summary>
    private static void AssertReportIdentity(FederationSyncCommand held, FederationSyncOperationReceipt receipt)
    {
        Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
        Assert.Equal((held.HubEpoch, held.ObservedGeneration, held.AcceptedHead, held.Outcome),
            (receipt.HubEpoch, receipt.ObservedGeneration, receipt.AcceptedHead, receipt.Outcome));
    }

    /// <summary>Captures the accepted receipt and mutation-sensitive subscription state around a stale replay.</summary>
    internal sealed record ReportState(FederationSyncOperationReceipt Receipt, long DesiredGeneration, long Revision, string PublicRefs);
}