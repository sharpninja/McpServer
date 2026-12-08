using System.Diagnostics;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Runs one native fixture operation in a child and kills it at a durable checkpoint.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-SourceRetainedAfterCutover;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class Phase3NativeChild
{
    private const string CheckpointVariable = "QBRAIN_PHASE3_CHILD_CHECKPOINT";

    /// <summary>Signals from the child after the required write has been committed, then blocks before acknowledgement.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TEST-MCP-235.</remarks>
    internal static async Task AwaitTerminationAsync(CancellationToken cancellationToken)
    {
        var marker = Environment.GetEnvironmentVariable(CheckpointVariable);
        Assert.NotNull(marker);
        Assert.True(Path.IsPathFullyQualified(marker));
        using (File.Create(marker))
        {
        }

        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    /// <summary>Waits for the verified boundary and terminates only the child process created for this case.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TEST-MCP-235.</remarks>
    internal static async Task KillAtCheckpointAsync(Type fixtureType, string method, string directory,
        IReadOnlyDictionary<string, string> childEnvironment, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(fixtureType.Assembly.Location);
        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(fixtureType.FullName + "." + method);
        foreach (var (key, value) in childEnvironment)
            start.Environment[key] = value;

        var marker = Path.Combine(directory, "phase3-child-checkpoint");
        start.Environment[CheckpointVariable] = marker;
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the native Phase 3 fixture.");
        var stdout = child.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = child.StandardError.ReadToEndAsync(cancellationToken);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        try
        {
            while (!File.Exists(marker) && !child.HasExited)
                await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);

            if (child.HasExited)
                throw new InvalidOperationException($"Fixture exited before its checkpoint ({child.ExitCode}). {await stdout}{await stderr}");

            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync(cancellationToken);
            Assert.NotEqual(0, child.ExitCode);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
