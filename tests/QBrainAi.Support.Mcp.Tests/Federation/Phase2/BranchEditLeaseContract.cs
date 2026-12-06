using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Contains shared requirements-derived assertions for the scripted and native lease adapters.</summary>
internal static class BranchEditLeaseContract
{
    private static readonly BranchReadback Initial = new("agent1", 4, "C0", "agent1 draft", 0);
    private static readonly LeaseReply LeaseLost = new(409, "lease_lost");

    /// <summary>Executes the specified sequence and reads branch state independently before and after each boundary.</summary>
    internal static async Task AssertScenarioAsync(string scenario, IBranchEditLeaseProbe probe)
    {
        Assert.Equal(Initial, await probe.ReadAsync());

        switch (scenario)
        {
            case "other-owner-commit":
                Assert.Equal(new LeaseReply(409, "branch_busy"), await probe.CommitAsync("agent2", 4, "C0"));
                Assert.Equal(Initial, await probe.ReadAsync());
                break;
            case "stale-fence":
                probe.AdvancePastExpiry();
                Assert.True(await probe.RequestAuthorizedTakeoverAsync("agent2"));
                await AssertStaleRefusalAsync(probe, new BranchReadback("agent2", 5, "C0", "agent1 draft", 0));
                break;
            case "admitted-before-expiry":
                await probe.AdmitHeldWriteAsync("agent1", 4, "admitted edit");
                probe.AdvancePastExpiry();
                Assert.False(await probe.RequestAuthorizedTakeoverAsync("agent2"));
                Assert.Equal(Initial, await probe.ReadAsync());
                await probe.ReleaseAndObserveTakeoverAsync();
                await AssertStaleRefusalAsync(probe, new BranchReadback("agent2", 5, "C0", "admitted edit", 1));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    /// <summary>Confirms the new owner and fence and then observes the old fence's refusal and unchanged storage.</summary>
    private static async Task AssertStaleRefusalAsync(IBranchEditLeaseProbe probe, BranchReadback expected)
    {
        Assert.Equal(expected, await probe.ReadAsync());
        Assert.Equal(LeaseLost, await probe.EditAsync("agent1", 4, "stale value"));
        Assert.Equal(expected, await probe.ReadAsync());
    }
}

/// <summary>Branch operations and independent durable readbacks used by the reusable lease tests.</summary>
internal interface IBranchEditLeaseProbe
{
    /// <summary>Reads the current lease and project state through independent observers.</summary>
    Task<BranchReadback> ReadAsync();

    /// <summary>Requests a commit with an explicit actor, fence, and current head.</summary>
    Task<LeaseReply> CommitAsync(string actor, long fence, string expectedHead);

    /// <summary>Waits until a write is admitted under its fence and holds it before commit.</summary>
    Task AdmitHeldWriteAsync(string actor, long fence, string value);

    /// <summary>Advances the fixture clock without releasing the admitted write.</summary>
    void AdvancePastExpiry();

    /// <summary>Requests authorized takeover, returning true for issued and false for observed queued.</summary>
    Task<bool> RequestAuthorizedTakeoverAsync(string actor);

    /// <summary>Releases the admitted write and awaits durable takeover.</summary>
    Task ReleaseAndObserveTakeoverAsync();

    /// <summary>Submits an edit with the prior actor and fence.</summary>
    Task<LeaseReply> EditAsync(string actor, long fence, string value);
}

/// <summary>Independently read ownership, history, and SQL write effects.</summary>
internal sealed record BranchReadback(string Owner, long Fence, string Head, string Draft, int Writes);

/// <summary>The operation's status and stable error code.</summary>
internal sealed record LeaseReply(int Status, string? Code);
