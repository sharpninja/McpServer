namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Checks what the supported update entry point observes before it may replace a binary.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch and ac-Phase8DirtyDraftRefusedBeforeBinarySwap.</remarks>
internal static class Phase8DeploymentPreflightContract
{
    /// <summary>Checks an exact readiness result and independently read installation and branch state.</summary>
    internal static void AssertPreflight(string scenario, Readback readback)
    {
        Assert.Equal(scenario, readback.Scenario);
        Assert.True(readback.ExitCode != 0);
        Assert.Equal(scenario == "ready" ? 200 : 409, readback.ReadinessStatus);
        Assert.False(readback.BeginReached);
        Assert.False(readback.ReplacementReached);
        Assert.Equal(readback.Before, readback.After);
        Assert.Equal(scenario == "dirty" ? "protected draft" : "unpublished", readback.After.FeatureTitle);
    }

    /// <summary>Captures deployment package state and the exact branch and draft observable state.</summary>
    internal sealed record Snapshot(string BinaryHash, string StagedHash, string ServiceIdentity, string Schema,
        string MainHead, string FeatureHead, string FeatureRoot, string FeatureTitle);

    /// <summary>Captures one real command and its observed readiness, begin and deployment boundaries.</summary>
    internal sealed record Readback(string Scenario, int ExitCode, int ReadinessStatus, bool BeginReached, bool ReplacementReached,
        Snapshot Before, Snapshot After);
}
