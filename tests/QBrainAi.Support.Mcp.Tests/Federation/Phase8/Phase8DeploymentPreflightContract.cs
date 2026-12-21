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

    /// <summary>Requires the same independently observed running instance, lifecycle, configuration and branch schemas.</summary>
    /// <remarks>2026-12-21: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch. A listener address alone cannot establish process continuity.</remarks>
    internal static void AssertObservedServiceInstance(ServiceBoundary before, ServiceBoundary after)
    {
        Assert.False(string.IsNullOrWhiteSpace(before.Endpoint));
        Assert.NotEqual(Guid.Empty, before.InstanceId);
        Assert.True(before.Starts > 0);
        Assert.Equal(0, before.Stops);
        Assert.False(string.IsNullOrWhiteSpace(before.Configuration));
        Assert.Equal(before.Endpoint, after.Endpoint);
        Assert.Equal(before.InstanceId, after.InstanceId);
        Assert.Equal(before.Starts, after.Starts);
        Assert.Equal(before.Stops, after.Stops);
        Assert.Equal(before.Configuration, after.Configuration);
        Assert.NotEmpty(before.BranchSchema);
        Assert.Equal(before.BranchSchema, after.BranchSchema);
    }

    /// <summary>Identifies the service instance and the observable schema of each fixture branch at a boundary.</summary>
    internal sealed record ServiceBoundary(string Endpoint, Guid InstanceId, int Starts, int Stops,
        string Configuration, string[] BranchSchema);

    /// <summary>Captures deployment package state and the exact branch and draft observable state.</summary>
    internal sealed record Snapshot(string BinaryHash, string StagedHash, string ServiceIdentity, string Schema,
        string MainHead, string FeatureHead, string FeatureRoot, string FeatureTitle);

    /// <summary>Captures one real command and its observed readiness, begin and deployment boundaries.</summary>
    internal sealed record Readback(string Scenario, int ExitCode, int ReadinessStatus, bool BeginReached, bool ReplacementReached,
        Snapshot Before, Snapshot After);
}
