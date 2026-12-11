using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Verifies subscription timing and wake behavior before binding it to the node worker.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
public sealed partial class FederationPollingCadenceTests
{
    /// <summary>Validates both expected timing and the matching negative control.</summary>
    [Theory]
    [InlineData(CadenceCase.Healthy)]
    [InlineData(CadenceCase.Backoff)]
    [InlineData(CadenceCase.Wake)]
    [InlineData(CadenceCase.Cancellation)]
    public async Task MockScheduleDiscriminatesTheApprovedTiming(CadenceCase scenario)
    {
        await AssertCadenceAsync(scenario, new ScriptedCadence(correct: true));
        var failure = await Record.ExceptionAsync(() => AssertCadenceAsync(scenario, new ScriptedCadence(correct: false)));
        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(failure);
    }

    /// <summary>Binds the same timing and wake assertions to the node's concrete scheduler.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
    [Theory]
    [InlineData(CadenceCase.Healthy)]
    [InlineData(CadenceCase.Backoff)]
    [InlineData(CadenceCase.Wake)]
    [InlineData(CadenceCase.Cancellation)]
    public Task RealScheduleObservesTheSameContract(CadenceCase scenario) =>
        AssertCadenceAsync(scenario, new BoundCadence());

    /// <summary>Observes the delay, cancellation, and immediate wake behavior independently of the adapter.</summary>
    private static async Task AssertCadenceAsync(CadenceCase scenario, ICadenceProbe probe)
    {
        switch (scenario)
        {
            case CadenceCase.Healthy:
                Assert.Equal(24, probe.NextDelay(transientFailure: false, jitter: 0).TotalSeconds);
                Assert.Equal(30, probe.NextDelay(transientFailure: false, jitter: .5).TotalSeconds);
                Assert.Equal(36, probe.NextDelay(transientFailure: false, jitter: 1).TotalSeconds);
                break;
            case CadenceCase.Backoff:
                double[] expected = [1, 2, 4, 8, 16, 32, 60, 60];
                foreach (var seconds in expected)
                    Assert.Equal(seconds, probe.NextDelay(transientFailure: true, jitter: .5).TotalSeconds);
                Assert.Equal(30, probe.NextDelay(transientFailure: false, jitter: .5).TotalSeconds);
                Assert.Equal(1, probe.NextDelay(transientFailure: true, jitter: .5).TotalSeconds);
                break;
            case CadenceCase.Wake:
                foreach (var reason in Enum.GetValues<WakeReason>())
                    Assert.Equal(new WakeObservation(WasWaiting: true, WokeImmediately: true, PendingAfterRead: false),
                        await probe.ObserveWakeAsync(reason));
                break;
            case CadenceCase.Cancellation:
                Assert.True(await probe.ObserveCancellationAsync());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    /// <summary>Identifies the independently observable scheduling contracts.</summary>
    public enum CadenceCase { Healthy, Backoff, Wake, Cancellation }

    /// <summary>Identifies the approved triggers that interrupt the regular delay.</summary>
    private enum WakeReason { Commit, Reconnect, Demand }

    /// <summary>Observes wake while a scheduled wait is active.</summary>
    private sealed record WakeObservation(bool WasWaiting, bool WokeImmediately, bool PendingAfterRead);

    /// <summary>Provides the same observable behavior from a scripted fixture or the real scheduler.</summary>
    private interface ICadenceProbe
    {
        TimeSpan NextDelay(bool transientFailure, double jitter);
        Task<WakeObservation> ObserveWakeAsync(WakeReason reason);
        Task<bool> ObserveCancellationAsync();
    }

    /// <summary>Supplies locked contract values and deliberate wrong timing without calling production code.</summary>
    private sealed class ScriptedCadence(bool correct) : ICadenceProbe
    {
        private readonly Queue<int> _backoffs = new([1, 2, 4, 8, 16, 32, 60, 60]);

        /// <inheritdoc />
        public TimeSpan NextDelay(bool transientFailure, double jitter)
        {
            if (transientFailure)
                return TimeSpan.FromSeconds(correct && _backoffs.TryDequeue(out var seconds) ? seconds : 1);

            if (_backoffs.Count == 0)
                _backoffs.Enqueue(1);
            return TimeSpan.FromSeconds(correct ? jitter switch { 0 => 24, 1 => 36, _ => 30 } : 30);
        }

        /// <inheritdoc />
        public Task<WakeObservation> ObserveWakeAsync(WakeReason reason) => Task.FromResult(new WakeObservation(true, correct, false));

        /// <inheritdoc />
        public Task<bool> ObserveCancellationAsync() => Task.FromResult(correct);
    }

    /// <summary>Observes the concrete wait without advancing wall-clock time.</summary>
    private sealed class BoundCadence : ICadenceProbe
    {
        private readonly FederationNodePollCadence _cadence = new();

        /// <inheritdoc />
        public TimeSpan NextDelay(bool transientFailure, double jitter) => _cadence.NextDelay(transientFailure, jitter);

        /// <inheritdoc />
        public async Task<WakeObservation> ObserveWakeAsync(WakeReason reason)
        {
            var testCancellation = TestContext.Current.CancellationToken;
            var waiting = _cadence.WaitAsync(TimeSpan.FromMinutes(1), testCancellation);
            var wasWaiting = !waiting.IsCompleted;
            _cadence.Wake();
            var signaled = await waiting.WaitAsync(TimeSpan.FromSeconds(5), testCancellation);
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
            var next = _cadence.WaitAsync(TimeSpan.FromMinutes(1), probe.Token);
            var pendingAfterRead = next.IsCompletedSuccessfully && next.Result;
            await probe.CancelAsync();
            if (!pendingAfterRead)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
            return new(wasWaiting, signaled, pendingAfterRead);
        }

        /// <inheritdoc />
        public async Task<bool> ObserveCancellationAsync()
        {
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var waiting = _cadence.WaitAsync(TimeSpan.FromMinutes(1), scope.Token);
            await scope.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            return waiting.IsCanceled;
        }
    }
}
