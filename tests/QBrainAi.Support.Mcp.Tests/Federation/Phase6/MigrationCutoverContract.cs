namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Shares the approved migration cutover assertions between mock and native probes.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6J-001/002, FR-MCP-187/184, TR-MCP-FEDERATION-014/011, TEST-MCP-235/232.
/// Preserves the mock-gated assertions and scenario inputs for the production binding.</remarks>
internal static class MigrationCutoverContract
{
    /// <summary>Verifies that only independently verified reviewed main can change isolated routing.</summary>
    internal static async Task VerifyCutoverAsync(ICutoverProbe probe)
    {
        var blocked = await probe.TryCutoverAsync(new CutoverInput("J1", true, null, false)).ConfigureAwait(true);
        Assert.Equal(409, blocked.Status);
        Assert.Equal("migration_verification_failed", blocked.Diagnostic);
        Assert.Equal("legacy", blocked.Routing);
        Assert.Equal(0, blocked.RouteChanges);

        var accepted = await probe.TryCutoverAsync(new CutoverInput("J1", true, "M1", true)).ConfigureAwait(true);
        Assert.InRange(accepted.Status, 200, 299);
        Assert.Equal("M1", accepted.AcceptedMain);
        Assert.Equal("joined", accepted.Routing);
        Assert.Equal(1, accepted.RouteChanges);
    }

    /// <summary>Exercises the checked cutover boundary and reads routing and accepted main by independent probes.</summary>
    internal interface ICutoverProbe
    {
        Task<CutoverObservation> TryCutoverAsync(CutoverInput input);
    }

    /// <summary>The requested import and reviewed head and whether each has verification evidence.</summary>
    internal sealed record CutoverInput(string JoinHead, bool JoinVerified, string? ReviewedMain, bool MainVerified);

    /// <summary>The resulting response, accepted main and independently observed route.</summary>
    internal sealed record CutoverObservation(int Status, string Diagnostic, string Routing, int RouteChanges, string? AcceptedMain);
}
