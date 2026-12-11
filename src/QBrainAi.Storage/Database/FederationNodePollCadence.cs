using System.Threading.Channels;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Schedules one federation node polling loop and coalesces immediate wake signals.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006, TEST-MCP-227.
/// The single worker owns retry state. Commit, reconnect and demand can signal it concurrently.</remarks>
internal sealed class FederationNodePollCadence
{
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });
    private int _failureDelay;

    /// <summary>Interrupts the scheduled wait with a durable work change or a connectivity trigger.</summary>
    internal void Wake() => _wake.Writer.TryWrite(true);

    /// <summary>Returns a jittered 30-second healthy interval or a bounded exponential retry.</summary>
    internal TimeSpan NextDelay(bool transientFailure, double jitter)
    {
        if (transientFailure)
        {
            _failureDelay = _failureDelay == 0 ? 1 : Math.Min(60, _failureDelay * 2);
            return TimeSpan.FromSeconds(_failureDelay);
        }

        _failureDelay = 0;
        return TimeSpan.FromSeconds(24 + 12 * Math.Clamp(jitter, 0, 1));
    }

    /// <summary>Waits for the next scheduled poll, immediate trigger, or caller cancellation.</summary>
    internal async Task<bool> WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(delay);
        try
        {
            return await _wake.Reader.ReadAsync(timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
