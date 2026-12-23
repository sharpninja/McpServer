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


    /// <summary>Checks independent lifecycle observations that span the exact typed preflight request.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.</remarks>
    internal static void AssertDeploymentLifecycle(Guid expectedRequestId, LifecycleWitness witness)
    {
        Assert.NotEqual(Guid.Empty, expectedRequestId);
        Assert.Equal(expectedRequestId, witness.RequestId);
        Assert.False(string.IsNullOrWhiteSpace(witness.Before.Endpoint));
        Assert.NotEqual(Guid.Empty, witness.Before.InstanceId);
        Assert.Equal(1, witness.Before.Starts);
        Assert.Equal(0, witness.Before.Stops);
        Assert.False(string.IsNullOrWhiteSpace(witness.Before.Configuration));
        Assert.Equal(witness.Before, Assert.IsType<ServiceIdentity>(witness.InFlight));
        Assert.Equal(witness.Before, witness.After);
    }

    /// <summary>Captures independent configuration notifications and typed reservation reads around one dispatch.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.</remarks>
    internal sealed record DispatchWitness(Guid RequestId, bool ObservedTypedDispatch, long ConfigurationRevisionBefore,
        long ConfigurationRevisionAfter, string? ReservationBefore, string? ReservationAfter);

    /// <summary>Rejects configuration mutations inside dispatch and requires unchanged independently read reservation state.</summary>
    /// <remarks>2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.</remarks>
    internal static void AssertDispatchPreserved(Guid requestId, DispatchWitness witness)
    {
        Assert.NotEqual(Guid.Empty, requestId);
        Assert.Equal(requestId, witness.RequestId);
        Assert.True(witness.ObservedTypedDispatch);
        Assert.InRange(witness.ConfigurationRevisionBefore, 0L, long.MaxValue);
        Assert.Equal(witness.ConfigurationRevisionBefore, witness.ConfigurationRevisionAfter);
        Assert.False(string.IsNullOrWhiteSpace(witness.ReservationBefore));
        Assert.False(string.IsNullOrWhiteSpace(witness.ReservationAfter));
        Assert.Equal(witness.ReservationBefore, witness.ReservationAfter);
    }

    /// <summary>Records the independently observed service identity, lifecycle and configuration without branch contents.</summary>
    internal sealed record ServiceIdentity(string Endpoint, Guid InstanceId, int Starts, int Stops, string Configuration);

    /// <summary>Links three observations to the actual typed preflight request handled during the invocation.</summary>
    internal sealed record LifecycleWitness(Guid RequestId, ServiceIdentity Before, ServiceIdentity? InFlight, ServiceIdentity After);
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
