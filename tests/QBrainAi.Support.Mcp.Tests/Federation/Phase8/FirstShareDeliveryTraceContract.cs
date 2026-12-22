using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Checks exact first-share failure evidence before fixture-driven cancellation.</summary>
/// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
internal static class FirstShareDeliveryTraceContract
{
    /// <summary>Identifies delivery milestones and the boundary of the independent failure readback.</summary>
    internal enum Stage
    {
        Prepared, NativeTransferStarted, NativeTransferCommitted, AcceptanceStarted, HubAccepted,
        WorkerAcknowledged, FailureSnapshot, FixtureStopsWorker,
    }

    /// <summary>Distinguishes a delivery failure from the two fixture-owned sources of cancellation.</summary>
    internal enum Origin { OrdinaryDelivery, InjectedInterruption, FixtureTeardown }

    /// <summary>Retains only the observed milestone, its ordering, and its request identity.</summary>
    internal sealed record Entry(Guid RequestId, long Sequence, Stage Stage);

    /// <summary>Pairs independently observed failure state with milestones recorded before worker disposal.</summary>
    internal sealed record Witness(Guid RequestId, Origin Origin, bool Pending, bool Acknowledged,
        string LocalHead, string MainHead, string? PublicFeatureHead, Guid? ReceiptId, IReadOnlyList<Entry> Entries);

    /// <summary>Requires a committed private upload and eventual acceptance of the same request after interruption.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal static void AssertRecoveredAcceptance(Guid requestId, IReadOnlyList<Entry> entries)
    {
        Assert.All(entries, entry => Assert.Equal(requestId, entry.RequestId));
        var sequence = entries.Select(entry => entry.Sequence).ToArray();
        Assert.Equal(sequence.Order().Distinct(), sequence);
        var stages = entries.Select(entry => entry.Stage).ToArray();
        Assert.Equal([Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted, Stage.AcceptanceStarted],
            stages.Take(4));
        Assert.Equal(Stage.Prepared, stages.Skip(4).FirstOrDefault());
        Assert.Equal([Stage.AcceptanceStarted, Stage.HubAccepted, Stage.WorkerAcknowledged, Stage.FixtureStopsWorker],
            stages.TakeLast(4));
        Assert.Equal(2, stages.Count(stage => stage == Stage.AcceptanceStarted));
        Assert.Single(stages, stage => stage == Stage.HubAccepted);
        Assert.Single(stages, stage => stage == Stage.WorkerAcknowledged);
        Assert.DoesNotContain(Stage.FailureSnapshot, stages);
        Assert.Equal(stages.Count(stage => stage == Stage.NativeTransferStarted),
            stages.Count(stage => stage == Stage.NativeTransferCommitted));
    }

    /// <summary>Requires one verified receipt and local acknowledgement after losing the original response.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal static void AssertLostReplyRecovered(Guid requestId, IReadOnlyList<Entry> entries)
    {
        Assert.All(entries, entry => Assert.Equal(requestId, entry.RequestId));
        var sequence = entries.Select(entry => entry.Sequence).ToArray();
        Assert.Equal(sequence.Order().Distinct(), sequence);
        var stages = entries.Select(entry => entry.Stage).ToArray();
        Assert.Equal([Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted, Stage.AcceptanceStarted],
            stages.Take(4));
        Assert.All(stages.Skip(4).SkipLast(3), stage => Assert.Equal(Stage.Prepared, stage));
        Assert.Equal([Stage.HubAccepted, Stage.WorkerAcknowledged, Stage.FixtureStopsWorker], stages.TakeLast(3));
    }

    /// <summary>Contains independently read durable state at a continuation timeout.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    internal sealed record ContinuationWitness(bool Pending, bool Acknowledged, string LocalHead,
        IReadOnlyList<string> MainHeads, string? PublicFeatureHead, Guid? ReceiptId, IReadOnlyList<Entry> Entries);

    /// <summary>Verifies a stopped observation preserved all main heads and the exact old or accepted feature.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    internal static void AssertContinuationWitness(ContinuationWitness observed, Guid requestId,
        string previousFeature, string candidate, string mainHead, Guid? receiptId)
    {
        Assert.All(observed.Entries, entry => Assert.Equal(requestId, entry.RequestId));
        var sequence = observed.Entries.Select(entry => entry.Sequence).ToArray();
        Assert.Equal(sequence.Order().Distinct(), sequence);
        var stages = observed.Entries.Select(entry => entry.Stage).ToArray();
        Assert.Equal([Stage.FailureSnapshot, Stage.FixtureStopsWorker], stages.TakeLast(2));
        Assert.Single(stages, stage => stage == Stage.FailureSnapshot);
        Assert.Single(stages, stage => stage == Stage.FixtureStopsWorker);
        var attempts = new List<List<Stage>>();
        foreach (var stage in stages.SkipLast(2))
        {
            if (stage == Stage.Prepared)
                attempts.Add([]);
            Assert.NotEmpty(attempts);
            attempts[^1].Add(stage);
        }

        Stage[] delivery = [Stage.Prepared, Stage.NativeTransferStarted, Stage.NativeTransferCommitted,
            Stage.AcceptanceStarted, Stage.HubAccepted];
        foreach (var attempt in attempts)
        {
            Stage[] expected = attempt.ElementAtOrDefault(1) switch
            {
                Stage.AcceptanceStarted => [Stage.Prepared, Stage.AcceptanceStarted, Stage.HubAccepted],
                Stage.HubAccepted => [Stage.Prepared, Stage.HubAccepted],
                _ => delivery,
            };
            Assert.Equal(expected.Take(attempt.Count), attempt);
        }
        Assert.InRange(stages.Count(stage => stage == Stage.HubAccepted), 0, 1);
        if (stages.Contains(Stage.HubAccepted))
            Assert.NotNull(receiptId);
        Assert.True(observed.Pending);
        Assert.False(observed.Acknowledged);
        Assert.DoesNotContain(Stage.WorkerAcknowledged, stages);
        Assert.Equal(candidate, observed.LocalHead);
        Assert.Equal([mainHead, mainHead, mainHead, mainHead], observed.MainHeads);
        Assert.Equal(receiptId, observed.ReceiptId);
        Assert.Equal(receiptId.HasValue ? candidate : previousFeature, observed.PublicFeatureHead);
    }

    /// <summary>Verifies the exact expected stages, attribution, and independently read durable state.</summary>
    internal static void AssertWitness(Witness observed, Guid requestId, Origin origin, string localHead,
        string mainHead, Guid? receiptId, IReadOnlyList<Stage> expectedStages)
    {
        Assert.Equal(requestId, observed.RequestId);
        Assert.Equal(origin, observed.Origin);
        Assert.NotEqual(Origin.FixtureTeardown, observed.Origin);
        Assert.All(observed.Entries, entry => Assert.Equal(requestId, entry.RequestId));
        var sequence = observed.Entries.Select(entry => entry.Sequence).ToArray();
        Assert.Equal(sequence.Order().Distinct(), sequence);
        Assert.Equal(expectedStages.Append(Stage.FailureSnapshot).Append(Stage.FixtureStopsWorker),
            observed.Entries.Select(entry => entry.Stage));
        Assert.True(observed.Pending);
        Assert.False(observed.Acknowledged);
        Assert.Equal(localHead, observed.LocalHead);
        Assert.Equal(mainHead, observed.MainHead);
        Assert.Equal(receiptId, observed.ReceiptId);
        Assert.Equal(receiptId.HasValue ? localHead : null, observed.PublicFeatureHead);
    }
}
