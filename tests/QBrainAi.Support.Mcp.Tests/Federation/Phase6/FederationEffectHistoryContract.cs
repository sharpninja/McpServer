namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Shares the delivered GitHub result and replay assertions with the real federation receiver binding.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportDoesNotSendExternalAction and
/// ac-RetryDoesNotRepeatEffect, TR-MCP-FEDERATION-015 and TEST-MCP-236.</remarks>
internal static class FederationEffectHistoryContract
{
    internal const int SyncRetries = 10;

    /// <summary>Identifies the independently supplied already-delivered versioned result.</summary>
    internal static EffectInput Input { get; } = new("A1", "E1", "github.issue.update", "fixture-result-1");

    /// <summary>Checks committed identity, one durable effect, original result and the completed replay count.</summary>
    internal static void VerifyHistoryReadback(string? acceptedHead, IReadOnlyList<EffectRecord> effects,
        int retries, int expectedRetries)
    {
        Assert.Equal(Input.Head, acceptedHead);
        Assert.Equal(new EffectRecord(Input.Head, Input.EffectId, Input.Result), Assert.Single(effects));
        Assert.Equal(expectedRetries, retries);
    }

    /// <summary>Specifies the source commit, stable effect identity, original operation and retained result.</summary>
    internal sealed record EffectInput(string Head, string EffectId, string Operation, string Result);

    /// <summary>Represents an independently read effect from native or scripted storage.</summary>
    internal sealed record EffectRecord(string Head, string EffectId, string Result);
}