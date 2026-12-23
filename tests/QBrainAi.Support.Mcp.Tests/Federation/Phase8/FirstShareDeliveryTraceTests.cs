using Xunit;
using Xunit.Sdk;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase8.FirstShareDeliveryTraceContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Proves the first-share failure evidence discriminates attribution, order, and durable state.</summary>
/// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
public sealed class FirstShareDeliveryTraceTests
{
    private static readonly Guid Request = Guid.Parse("dd1f1d4d-cf06-4876-9a1f-ebaef8e67aea");
    private static readonly Guid Other = Guid.Parse("e88207e6-2114-46ff-962a-1d9e4569de66");
    private const string Local = "feature-f1";
    private const string Main = "main-c0";

    /// <summary>Accepts independent observations for an ordinary failure and both injected interruption boundaries.</summary>
    [Theory]
    [InlineData("ordinary")]
    [InlineData("before-acceptance")]
    [InlineData("after-acceptance")]
    public void IdentifiesTheFailureBoundary(string scenario)
    {
        var (witness, stages, origin, receipt) = Example(scenario);
        AssertWitness(witness, Request, origin, Local, Main, receipt, stages);
    }

    /// <summary>Rejects milestones from another attempt, evidence taken after teardown, and contradictory state.</summary>
    [Theory]
    [InlineData("other-request")]
    [InlineData("missing-stage")]
    [InlineData("invented-stage")]
    [InlineData("duplicate-sequence")]
    [InlineData("snapshot-after-teardown")]
    [InlineData("teardown-attributed")]
    [InlineData("missing-pending")]
    [InlineData("acknowledged")]
    [InlineData("different-local-head")]
    [InlineData("different-main-head")]
    [InlineData("public-feature-visible")]
    [InlineData("receipt-exists")]
    public void RejectsUnverifiedOrContradictoryEvidence(string defect)
    {
        var (witness, stages, origin, receipt) = Example("ordinary");
        var prepared = witness.Entries[0];
        var transfer = witness.Entries[1];
        var snapshot = witness.Entries[2];
        var teardown = witness.Entries[3];
        var invalid = defect switch
        {
            "other-request" => witness with { Entries = [prepared, transfer with { RequestId = Other }, snapshot, teardown] },
            "missing-stage" => witness with { Entries = [prepared, snapshot, teardown] },
            "invented-stage" => witness with { Entries = [prepared, transfer, new(Request, 25, Stage.NativeTransferCommitted), snapshot, teardown] },
            "duplicate-sequence" => witness with { Entries = [prepared, transfer with { Sequence = 10 }, snapshot, teardown] },
            "snapshot-after-teardown" => witness with { Entries = [prepared, transfer, teardown with { Sequence = 30 }, snapshot with { Sequence = 40 }] },
            "teardown-attributed" => witness with { Origin = Origin.FixtureTeardown },
            "missing-pending" => witness with { Pending = false },
            "acknowledged" => witness with { Acknowledged = true },
            "different-local-head" => witness with { LocalHead = "changed" },
            "different-main-head" => witness with { MainHead = "changed" },
            "public-feature-visible" => witness with { PublicFeatureHead = Local },
            "receipt-exists" => witness with { ReceiptId = Other },
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertWitness(invalid, Request, origin, Local, Main, receipt, stages));
    }

    /// <summary>Accepts resumed acceptance with or without a completed repeat transfer.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RequiresAcceptanceAfterTheCommittedPrivateUpload(bool repeatTransfer) =>
        AssertRecoveredAcceptance(Request, RecoveryEntries(repeatTransfer));

    /// <summary>Rejects a second transfer without acceptance, a false acknowledgement, and a different request.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    [Theory]
    [InlineData("stalled-retry")]
    [InlineData("missing-first-commit")]
    [InlineData("missing-second-commit")]
    [InlineData("duplicate-acceptance")]
    [InlineData("wrong-request")]
    public void RejectsAnUnprovenRecovery(string defect)
    {
        var good = RecoveryEntries(repeatTransfer: true);
        var invalid = defect switch
        {
            "stalled-retry" => good.Take(6).Append(new(Request, 7, Stage.FailureSnapshot))
                .Append(new(Request, 8, Stage.FixtureStopsWorker)).ToArray(),
            "missing-first-commit" => good.Where(entry => entry.Sequence != 3).ToArray(),
            "missing-second-commit" => good.Where(entry => entry.Sequence != 7).ToArray(),
            "duplicate-acceptance" => good.Select(entry => entry.Sequence == 7 ? entry with { Stage = Stage.HubAccepted } : entry).ToArray(),
            "wrong-request" => good.Select(entry => entry.Sequence == 9 ? entry with { RequestId = Other } : entry).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertRecoveredAcceptance(Request, invalid));
    }

    /// <summary>Defines the successful retry attempts independently of the native implementation.</summary>
    private static Entry[] RecoveryEntries(bool repeatTransfer)
    {
        Stage[] first = [Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted, Stage.AcceptanceStarted];
        Stage[] next = repeatTransfer
            ? [Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted]
            : [Stage.Prepared];
        Stage[] finish = [Stage.AcceptanceStarted, Stage.HubAccepted, Stage.WorkerAcknowledged, Stage.FixtureStopsWorker];
        return first.Concat(next).Concat(finish).Select((stage, index) => new Entry(Request, index + 1, stage)).ToArray();
    }

    /// <summary>Verifies acknowledgement of the original receipt through lookup or periodic recovery.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AcknowledgesTheReceiptAfterALostReply(bool preparesAgain) =>
        AssertLostReplyRecovered(Request, LostReplyEntries(preparesAgain));

    /// <summary>Rejects unacknowledged success, duplicate delivery, and a different operation's receipt.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    [Theory]
    [InlineData("hub-only")]
    [InlineData("missing-proof")]
    [InlineData("second-transfer")]
    [InlineData("second-accept")]
    [InlineData("other-receipt")]
    public void RejectsIncompleteOrDuplicateLostReplyRecovery(string defect)
    {
        var good = LostReplyEntries(preparesAgain: true);
        var invalid = defect switch
        {
            "hub-only" => good.Where(entry => entry.Stage != Stage.WorkerAcknowledged).ToArray(),
            "missing-proof" => good.Where(entry => entry.Stage != Stage.HubAccepted).ToArray(),
            "second-transfer" => good.Select(entry => entry.Sequence == 5 ? entry with { Stage = Stage.NativeTransferStarted } : entry).ToArray(),
            "second-accept" => good.Select(entry => entry.Sequence == 5 ? entry with { Stage = Stage.AcceptanceStarted } : entry).ToArray(),
            "other-receipt" => good.Select(entry => entry.Stage == Stage.HubAccepted ? entry with { RequestId = Other } : entry).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertLostReplyRecovered(Request, invalid));
    }

    /// <summary>Defines the observed stages independently for the two permitted lost-reply reconciliations.</summary>
    private static Entry[] LostReplyEntries(bool preparesAgain)
    {
        Stage[] first = [Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted, Stage.AcceptanceStarted];
        Stage[] next = preparesAgain ? [Stage.Prepared] : [];
        Stage[] finish = [Stage.HubAccepted, Stage.WorkerAcknowledged, Stage.FixtureStopsWorker];
        return first.Concat(next).Concat(finish).Select((stage, index) => new Entry(Request, index + 1, stage)).ToArray();
    }

    /// <summary>Accepts known continuation states before transfer, during transfer, and after a lost acceptance reply.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    public void ContinuationPreservesEveryMainAndItsDurableFeature(int stageCount, bool accepted)
    {
        var witness = Continuation(stageCount, accepted);
        AssertContinuationWitness(witness, Request, Local, "feature-f2", Main, accepted ? Other : null);
    }

    /// <summary>Accepts a same-request retry interrupted after it resumes a committed staged upload.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    [Fact]
    public void ContinuationRetainsTheSameIntentDuringRetry()
    {
        var first = Continuation(4, accepted: false);
        var stages = first.Entries.Take(4).Select(entry => entry.Stage)
            .Concat([Stage.Prepared, Stage.AcceptanceStarted, Stage.FailureSnapshot, Stage.FixtureStopsWorker]);
        var retry = first with { Entries = stages.Select((stage, index) => new Entry(Request, index + 1, stage)).ToArray() };
        AssertContinuationWitness(retry, Request, Local, "feature-f2", Main, null);
    }

    /// <summary>Rejects inconsistent continuation observations before worker teardown.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    [Theory]
    [InlineData("another-request")]
    [InlineData("missing-native-start")]
    [InlineData("early-teardown")]
    [InlineData("wrong-local-head")]
    [InlineData("moved-main")]
    [InlineData("missing-main")]
    [InlineData("premature-publication")]
    [InlineData("unexpected-receipt")]
    [InlineData("pending-lost")]
    [InlineData("false-acknowledgement")]
    [InlineData("lost-accepted-receipt")]
    public void ContinuationRejectsInconsistentDurableState(string defect)
    {
        var good = Continuation(4, accepted: false);
        var invalid = defect switch
        {
            "another-request" => good with { Entries = good.Entries.Select(entry => entry with { RequestId = Other }).ToArray() },
            "missing-native-start" => good with { Entries = good.Entries.Where(entry => entry.Stage != Stage.NativeTransferStarted).ToArray() },
            "early-teardown" => good with { Entries = good.Entries.Reverse().ToArray() },
            "wrong-local-head" => good with { LocalHead = Local },
            "moved-main" => good with { MainHeads = [Main, "changed", Main, Main] },
            "missing-main" => good with { MainHeads = [Main, Main, Main] },
            "premature-publication" => good with { PublicFeatureHead = "feature-f2" },
            "unexpected-receipt" => good with { ReceiptId = Other },
            "pending-lost" => good with { Pending = false },
            "false-acknowledgement" => good with { Acknowledged = true },
            "lost-accepted-receipt" => Continuation(5, accepted: true) with { ReceiptId = null },
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertContinuationWitness(invalid, Request, Local,
            "feature-f2", Main, defect == "lost-accepted-receipt" ? Other : null));
    }

    /// <summary>Accepts independently authored staged and recovered observations for both interruptions.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedFeatureContinuationRetriesTheSameIntentAcrossNativeInterruptions(bool accepted)
    {
        var (interrupted, recovered) = ContinuationRecoveryFixture(accepted);
        AssertContinuationRecovery(Request, Local, "feature-f2", Main, accepted, interrupted, recovered);
    }

    /// <summary>Rejects each missing or substituted continuation outcome despite other passing observations.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    [Theory]
    [InlineData("staging-missing", false)]
    [InlineData("wrong-local-head", false)]
    [InlineData("first-acceptance-too-early", false)]
    [InlineData("early-receipt", false)]
    [InlineData("lost-pending", false)]
    [InlineData("wrong-main-during-interruption", false)]
    [InlineData("wrong-main-after-recovery", true)]
    [InlineData("wrong-request-after-retry", true)]
    [InlineData("duplicate-receipt", true)]
    [InlineData("replaced-receipt", true)]
    [InlineData("missing-acknowledgement", true)]
    [InlineData("wrong-public-head", true)]
    public void RejectsIncompleteOrSubstitutedContinuationRecovery(string defect, bool accepted)
    {
        var (interrupted, recovered) = ContinuationRecoveryFixture(accepted);
        (interrupted, recovered) = defect switch
        {
            "staging-missing" => (interrupted with { StagingHead = null }, recovered),
            "wrong-local-head" => (interrupted with { LocalHead = Local }, recovered),
            "first-acceptance-too-early" => (interrupted with { PublicHead = "feature-f2" }, recovered),
            "early-receipt" => (interrupted with { ReceiptId = Other, ReceiptCount = 1 }, recovered),
            "lost-pending" => (interrupted with { Pending = false }, recovered),
            "wrong-main-during-interruption" => (interrupted with { MainHeads = [Main, "other", Main, Main] }, recovered),
            "wrong-main-after-recovery" => (interrupted, recovered with { MainHeads = [Main, Main, Main, "other"] }),
            "wrong-request-after-retry" => (interrupted, recovered with { RequestId = Other }),
            "duplicate-receipt" => (interrupted, recovered with { ReceiptCount = 2 }),
            "replaced-receipt" => (interrupted, recovered with { ReceiptId = Request }),
            "missing-acknowledgement" => (interrupted, recovered with { Acknowledged = false }),
            "wrong-public-head" => (interrupted, recovered with { PublicHead = Local }),
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };
        Assert.ThrowsAny<XunitException>(() =>
            AssertContinuationRecovery(Request, Local, "feature-f2", Main, accepted, interrupted, recovered));
    }

    /// <summary>Defines the fault and recovered state independently of the test assertion and runtime.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    private static (ContinuationRecoveryState Interrupted, ContinuationRecoveryState Recovered) ContinuationRecoveryFixture(bool accepted)
    {
        const string next = "feature-f2";
        string[] mainHeads = [Main, Main, Main, Main];
        return (
            new(Request, next, next, accepted ? next : Local, mainHeads, accepted ? Other : null, accepted ? 1 : 0, true, false),
            new(Request, next, null, next, mainHeads, Other, 1, false, true));
    }

    /// <summary>Defines known continuation outcomes without invoking the production state machine.</summary>
    private static ContinuationWitness Continuation(int stageCount, bool accepted)
    {
        const string next = "feature-f2";
        Stage[] delivery = [Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted,
            Stage.AcceptanceStarted, Stage.HubAccepted];
        return new(true, false, next, [Main, Main, Main, Main], accepted ? next : Local, accepted ? Other : null,
            delivery.Take(stageCount).Append(Stage.FailureSnapshot).Append(Stage.FixtureStopsWorker)
                .Select((stage, index) => new Entry(Request, index + 1, stage)).ToArray());
    }

    /// <summary>Defines known stage sequences and concrete independent readbacks for the three failure boundaries.</summary>
    private static (Witness, Stage[], Origin, Guid?) Example(string scenario)
    {
        var (origin, receipt, milestones, expected) = scenario switch
        {
            "ordinary" => (Origin.OrdinaryDelivery, (Guid?)null,
                new[] { Stage.Prepared, Stage.NativeTransferStarted, Stage.FailureSnapshot, Stage.FixtureStopsWorker },
                new[] { Stage.Prepared, Stage.NativeTransferStarted }),
            "before-acceptance" => (Origin.InjectedInterruption, (Guid?)null,
                new[] { Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted, Stage.AcceptanceStarted,
                    Stage.FailureSnapshot, Stage.FixtureStopsWorker },
                new[] { Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted, Stage.AcceptanceStarted }),
            "after-acceptance" => (Origin.InjectedInterruption, (Guid?)Other,
                new[] { Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted, Stage.AcceptanceStarted,
                    Stage.HubAccepted, Stage.FailureSnapshot, Stage.FixtureStopsWorker },
                new[] { Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted, Stage.AcceptanceStarted, Stage.HubAccepted }),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        var entries = milestones.Select((stage, index) => new Entry(Request, (index + 1) * 10, stage)).ToArray();
        return (new(Request, origin, true, false, Local, Main, receipt.HasValue ? Local : null, receipt, entries),
            expected, origin, receipt);
    }
}
