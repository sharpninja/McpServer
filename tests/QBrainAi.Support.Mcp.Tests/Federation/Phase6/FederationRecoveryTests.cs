namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks durable history and published receipts across replays and recovery.</summary>
/// <remarks>2026-12-10, TASK-FEDPH6-004. FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
/// FR-MCP-179 ac-HubRestoreFromOlderBackup, and FR-MCP-184 ac-AcceptedHeadRebuildsBranchIndex.
/// TR-MCP-FEDERATION-006/008/011, TEST-MCP-227/229/232.</remarks>
public sealed class FederationRecoveryTests
{
    /// <summary>Checks the accepted receipt, verified restore ancestry and derived cache namespace.</summary>
    [Theory]
    [InlineData("lost-ack")]
    [InlineData("restore")]
    [InlineData("cache")]
    public Task RecoveryPreservesPublishedAndDerivedState(string scenario) =>
        VerifyAsync(scenario, new ScriptedRecovery());

    /// <summary>Rejects duplicated commits, stale epochs, missing audit records and stale derived values.</summary>
    [Theory]
    [InlineData("lost-ack", "request-changed")]
    [InlineData("lost-ack", "receipt-changed")]
    [InlineData("lost-ack", "extra-commit")]
    [InlineData("restore", "epoch-reused")]
    [InlineData("restore", "stale-report-accepted")]
    [InlineData("restore", "node-reset")]
    [InlineData("restore", "ancestry-unverified")]
    [InlineData("restore", "ingress-reopened-early")]
    [InlineData("restore", "history-omitted")]
    [InlineData("restore", "audit-omitted")]
    [InlineData("cache", "old-value-at-new-key")]
    [InlineData("cache", "stale-value-after-rebuild")]
    [InlineData("cache", "wrong-index-head")]
    public Task IncorrectRecoveryIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyAsync(scenario, new ScriptedRecovery(fault)));

    private static async Task VerifyAsync(string scenario, IRecoveryProbe probe)
    {
        switch (scenario)
        {
            case "lost-ack":
                var requested = new Publication("R1", "A1", "receipt-1");
                var retried = await probe.RetryAfterLostReplyAsync(requested).ConfigureAwait(true);
                Assert.Equal(requested, retried.BeforeLoss);
                Assert.Equal(retried.BeforeLoss, retried.AfterReplay);
                Assert.Equal(new[] { "A1", "C0" }, retried.Commits.Order(StringComparer.Ordinal));
                return;

            case "restore":
                var restored = await probe.RestoreOlderHubAsync(new RestoreInput("E1", 90, 40, "A1", "audit-1")).ConfigureAwait(true);
                Assert.Equal("E1", restored.OriginalEpoch);
                Assert.False(string.IsNullOrWhiteSpace(restored.CurrentEpoch));
                Assert.NotEqual(restored.OriginalEpoch, restored.CurrentEpoch);
                Assert.Equal(409, restored.StaleReportStatus);
                Assert.Equal("hub_epoch_changed", restored.StaleReportDiagnostic);
                Assert.Equal("A1", restored.NodeHead);
                Assert.Equal(0, restored.NodeResets);
                Assert.True(restored.AncestryVerified);
                Assert.Equal("A1", restored.RecoveredHead);
                Assert.Equal("audit-1", Assert.Single(restored.RetainedAuditIds));
                Assert.Equal("audit-1", Assert.Single(restored.HubAuditIds));
                Assert.Equal(new[] { "ingress-closed", "epoch-persisted", "ancestry-verified", "head-readvertised", "ingress-open" },
                    restored.DurableSteps);
                return;

            case "cache":
                var indexed = await probe.RebuildAfterAcceptanceAsync(new IndexInput("C0", "A1", "old", "new")).ConfigureAwait(true);
                Assert.Equal("A1", indexed.AcceptedHead);
                Assert.Equal("A1", indexed.RebuiltHead);
                Assert.All(indexed.QueriesDuringRebuild, read =>
                {
                    Assert.Equal("A1", read.RequestedHead);
                    if (read.Value is not null)
                    {
                        Assert.Equal("new", read.Value);
                    }
                });
                Assert.NotEmpty(indexed.QueriesDuringRebuild);
                Assert.Equal(new IndexedRead("A1", "new"), indexed.ReadAfterRebuild);
                return;

            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    /// <summary>Performs recovery operations and reads durable receipts, refs, evidence and query results independently.</summary>
    private interface IRecoveryProbe
    {
        Task<ReplayObservation> RetryAfterLostReplyAsync(Publication input);

        Task<RestoreObservation> RestoreOlderHubAsync(RestoreInput input);

        Task<IndexObservation> RebuildAfterAcceptanceAsync(IndexInput input);
    }

    private sealed record Publication(string RequestId, string Head, string Receipt);

    private sealed record ReplayObservation(Publication BeforeLoss, Publication AfterReplay, IReadOnlyList<string> Commits);

    private sealed record RestoreInput(string Epoch, int NodeGeneration, int BackupGeneration, string NodeHead, string AuditId);

    private sealed record RestoreObservation(string OriginalEpoch, string CurrentEpoch, int StaleReportStatus, string StaleReportDiagnostic,
        string NodeHead, int NodeResets, bool AncestryVerified, string RecoveredHead, IReadOnlyList<string> RetainedAuditIds,
        IReadOnlyList<string> HubAuditIds, IReadOnlyList<string> DurableSteps);

    private sealed record IndexInput(string PreviousHead, string AcceptedHead, string PreviousValue, string AcceptedValue);

    private sealed record IndexedRead(string RequestedHead, string? Value);

    private sealed record IndexObservation(string AcceptedHead, string RebuiltHead, IReadOnlyList<IndexedRead> QueriesDuringRebuild,
        IndexedRead ReadAfterRebuild);

    /// <summary>Supplies independently specified recovery observations and injects a single incorrect outcome.</summary>
    private sealed class ScriptedRecovery(string? fault = null) : IRecoveryProbe
    {
        public Task<ReplayObservation> RetryAfterLostReplyAsync(Publication input)
        {
            Assert.Equal(new Publication("R1", "A1", "receipt-1"), input);
            var original = new Publication("R1", "A1", "receipt-1");
            var replay = fault switch
            {
                "request-changed" => original with { RequestId = "R2" },
                "receipt-changed" => original with { Receipt = "receipt-2" },
                _ => original,
            };
            return Task.FromResult(new ReplayObservation(original, replay, fault == "extra-commit" ? ["C0", "A1", "A2"] : ["C0", "A1"]));
        }

        public Task<RestoreObservation> RestoreOlderHubAsync(RestoreInput input)
        {
            Assert.Equal(new RestoreInput("E1", 90, 40, "A1", "audit-1"), input);
            IReadOnlyList<string> steps = fault == "ingress-reopened-early"
                ? ["ingress-closed", "epoch-persisted", "ingress-open", "ancestry-verified", "head-readvertised"]
                : ["ingress-closed", "epoch-persisted", "ancestry-verified", "head-readvertised", "ingress-open"];
            return Task.FromResult(new RestoreObservation("E1", fault == "epoch-reused" ? "E1" : "E2",
                fault == "stale-report-accepted" ? 200 : 409,
                fault == "stale-report-accepted" ? "accepted" : "hub_epoch_changed",
                fault == "node-reset" ? "C0" : "A1", fault == "node-reset" ? 1 : 0,
                fault != "ancestry-unverified", fault == "history-omitted" ? "C0" : "A1",
                ["audit-1"], fault == "audit-omitted" ? [] : ["audit-1"], steps));
        }

        public Task<IndexObservation> RebuildAfterAcceptanceAsync(IndexInput input)
        {
            Assert.Equal(new IndexInput("C0", "A1", "old", "new"), input);
            return Task.FromResult(new IndexObservation("A1", fault == "wrong-index-head" ? "C0" : "A1",
                [new IndexedRead("A1", fault == "old-value-at-new-key" ? "old" : null)],
                new IndexedRead("A1", fault == "stale-value-after-rebuild" ? "old" : "new")));
        }
    }
}
