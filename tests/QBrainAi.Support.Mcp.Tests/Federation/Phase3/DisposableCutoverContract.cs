namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Recoverable crash boundaries for disposable provider switching.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002; FR-MCP-187 ac-FailedVerifyCannotCutover and
/// ac-SourceRetainedAfterCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
public enum DisposableCutoverCheckpoint
{
    /// <summary>Process death after verification and before publishing the new route.</summary>
    BeforeRouteSwitch,

    /// <summary>Process death after publishing the route and before reopening writes.</summary>
    AfterRouteSwitch
}

/// <summary>Independent route, storage, and service readback for one cutover checkpoint.</summary>
/// <param name="Provider">Active provider for the fixture project.</param>
/// <param name="OtherProjectRoute">Active provider and connection generation for the neighboring project.</param>
/// <param name="WritableProviders">Providers that accept normal project writes.</param>
/// <param name="RetainedSourceFingerprint">Physical hash of the original source.</param>
/// <param name="SourceReadOnly">Whether the retained snapshot is protected from writes.</param>
/// <param name="VerifiedTargetHead">Immutable target head bound by verification.</param>
/// <param name="SourceTodoIds">TODO IDs physically present in the original source.</param>
/// <param name="TargetTodoIds">TODO IDs physically present in the target.</param>
/// <param name="DerivedIndexTodoIds">IDs found through the rebuilt derived index.</param>
/// <param name="ReplayedExternalOperations">Source-host pending actions observed at the outbound seam.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover and ac-SourceRetainedAfterCutover;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record DisposableCutoverState(
    string Provider,
    string OtherProjectRoute,
    IReadOnlyList<string> WritableProviders,
    string RetainedSourceFingerprint,
    bool SourceReadOnly,
    string VerifiedTargetHead,
    IReadOnlyList<string> SourceTodoIds,
    IReadOnlyList<string> TargetTodoIds,
    IReadOnlyList<string> DerivedIndexTodoIds,
    IReadOnlyList<string> ReplayedExternalOperations);

/// <summary>Exercises the disposable cutover process and collects independent state observations.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002; FR-MCP-187; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal interface IDisposableCutoverProbe
{
    /// <summary>Starts cutover and kills the owning process at the selected boundary.</summary>
    /// <param name="checkpoint">The exact boundary at which the process must die.</param>
    Task KillDuringCutoverAsync(DisposableCutoverCheckpoint checkpoint);

    /// <summary>Reads durable route, source, target, and effect state from independent surfaces.</summary>
    /// <returns>Current durable state, including whether either provider admits normal writes.</returns>
    Task<DisposableCutoverState> ReadStateAsync();

    /// <summary>Recovers from the persisted checkpoint using the verified, unchanged seed.</summary>
    Task RecoverCutoverAsync();

    /// <summary>Creates T3 through the normal reopened TODO command and restarts the owning process.</summary>
    Task WriteTodoAndRestartAsync();
}

/// <summary>Runs the same crash and state assertions against scripted or native probes.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002; FR-MCP-187 ac-FailedVerifyCannotCutover and
/// ac-SourceRetainedAfterCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class DisposableCutoverContract
{
    /// <summary>Checks the exact persisted route during death, restart, and a later independent write.</summary>
    /// <param name="checkpoint">The cutover crash boundary.</param>
    /// <param name="probe">The disposable execution and independent observation boundary.</param>
    internal static async Task AssertRecoveryAsync(DisposableCutoverCheckpoint checkpoint, IDisposableCutoverProbe probe)
    {
        await probe.KillDuringCutoverAsync(checkpoint);
        var crashed = await probe.ReadStateAsync();
        AssertProtectedState(crashed);
        Assert.Equal(checkpoint == DisposableCutoverCheckpoint.BeforeRouteSwitch ? "sqlite" : "dolt", crashed.Provider);
        Assert.Empty(crashed.WritableProviders);
        Assert.Equal(new[] { "T1", "T2" }, crashed.TargetTodoIds);

        await probe.RecoverCutoverAsync();
        var recovered = await probe.ReadStateAsync();
        AssertProtectedState(recovered);
        Assert.Equal("dolt", recovered.Provider);
        Assert.Equal("dolt", Assert.Single(recovered.WritableProviders));
        Assert.Equal(new[] { "T1", "T2" }, recovered.TargetTodoIds);
        Assert.Equal(new[] { "T1", "T2" }, recovered.DerivedIndexTodoIds);

        await probe.WriteTodoAndRestartAsync();
        var restarted = await probe.ReadStateAsync();
        AssertProtectedState(restarted);
        Assert.Equal("dolt", restarted.Provider);
        Assert.Equal("dolt", Assert.Single(restarted.WritableProviders));
        Assert.Equal(new[] { "T1", "T2", "T3" }, restarted.TargetTodoIds);
        Assert.Equal(new[] { "T1", "T2", "T3" }, restarted.DerivedIndexTodoIds);
    }

    private static void AssertProtectedState(DisposableCutoverState state)
    {
        Assert.Equal("sqlite:unrelated-project:generation-7", state.OtherProjectRoute);
        Assert.Equal("S0", state.RetainedSourceFingerprint);
        Assert.True(state.SourceReadOnly);
        Assert.Equal("C0", state.VerifiedTargetHead);
        Assert.Equal(new[] { "T1", "T2" }, state.SourceTodoIds);
        Assert.Empty(state.ReplayedExternalOperations);
    }
}
