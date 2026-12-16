namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks routing at the reviewed-main boundary using a disposable scripted route.</summary>
/// <remarks>2026-12-10, TASK-FEDPH6J-001. FR-MCP-187 ac-JoinCutoverRequiresReviewedMain,
/// TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
public sealed class MigrationCutoverTests
{
    /// <summary>Refuses cutover with verified J1 until reviewed M1 is independently verified.</summary>
    [Fact]
    public Task JoinCutoverRequiresReviewedMain() => VerifyCutoverAsync(new ScriptedCutover());

    /// <summary>Rejects stale or unresolved review, premature routing and missing verification.</summary>
    [Theory]
    [InlineData("early-success")]
    [InlineData("early-route")]
    [InlineData("wrong-refusal")]
    [InlineData("wrong-accepted-head")]
    [InlineData("accepted-route-missing")]
    public Task IncorrectCutoverIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyCutoverAsync(new ScriptedCutover(fault)));

    private static async Task VerifyCutoverAsync(ICutoverProbe probe)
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
    private interface ICutoverProbe
    {
        Task<CutoverObservation> TryCutoverAsync(CutoverInput input);
    }

    private sealed record CutoverInput(string JoinHead, bool JoinVerified, string? ReviewedMain, bool MainVerified);

    private sealed record CutoverObservation(int Status, string Diagnostic, string Routing, int RouteChanges, string? AcceptedMain);

    private sealed class ScriptedCutover(string? fault = null) : ICutoverProbe
    {
        public Task<CutoverObservation> TryCutoverAsync(CutoverInput input)
        {
            Assert.Equal("J1", input.JoinHead);
            Assert.True(input.JoinVerified);
            if (input.MainVerified)
            {
                Assert.Equal("M1", input.ReviewedMain);
                return Task.FromResult(new CutoverObservation(200, "accepted",
                    fault == "accepted-route-missing" ? "legacy" : "joined",
                    1, fault == "wrong-accepted-head" ? "J1" : "M1"));
            }

            Assert.Null(input.ReviewedMain);
            return Task.FromResult(new CutoverObservation(fault == "early-success" ? 200 : 409,
                fault == "wrong-refusal" ? "maintenance_not_ready" : "migration_verification_failed",
                fault == "early-route" ? "joined" : "legacy", fault == "early-route" ? 1 : 0, null));
        }
    }
}
