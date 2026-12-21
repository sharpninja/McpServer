namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Defines the independently observed boundary for a complete disposable project restore.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-007, FR-MCP-187, TR-MCP-FEDERATION-014, TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains.</remarks>
internal static class Phase8FullProjectRecoveryContract
{
    /// <summary>Requires one manifest, independently reopened data and immutable capture bytes throughout reconciliation.</summary>
    internal static void AssertComplete(Observation expected, Observation actual)
    {
        Assert.False(string.IsNullOrWhiteSpace(actual.Boundary));
        Assert.Equal(actual.Boundary, actual.OperationalBoundary);
        Assert.Equal(expected.Refs, actual.Refs);
        Assert.Equal(expected.IdentityValue, actual.IdentityValue);
        Assert.Equal(expected.ControlAlias, actual.ControlAlias);
        Assert.Equal(expected.AuditOrder, actual.AuditOrder);
        Assert.Equal(expected.PendingBeforeReplay, actual.PendingBeforeReplay);
        Assert.Equal(expected.ReceiptsAfterReplay, actual.ReceiptsAfterReplay);
        Assert.Empty(actual.PendingAfterReplay);
        Assert.Equal(expected.ManifestSha256, actual.ManifestSha256);
        Assert.Equal(expected.ControlSha256, actual.ControlSha256);
        Assert.Equal(expected.IdentitySha256, actual.IdentitySha256);
        Assert.Equal(expected.RetainedSourceSha256, actual.RetainedSourceSha256);
        Assert.Equal("migration_verification_failed", actual.MissingBranchError);
        Assert.Equal(expected.Refs, actual.RefsAfterRefusal);
    }

    /// <summary>Checks a real admission refusal and independently read routing and write behavior.</summary>
    /// <remarks>2026-12-21: FR-MCP-187, TR-MCP-FEDERATION-014 and TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains. Capture refusal alone cannot establish the routing boundary.</remarks>
    internal static void AssertIncompleteRestoreRefused(RoutingBoundary expected, RoutingBoundary before,
        RoutingBoundary after, IncompleteAdmission refusal)
    {
        Assert.Equal(expected, before);
        Assert.Equal(before, after);
        Assert.True(refusal.AdmissionInvoked);
        Assert.Equal("migration_verification_failed", refusal.Code);
        Assert.False(refusal.IncompleteFixtureAdmitted);
        Assert.True(after.SourceWriteSucceeded);
        Assert.False(after.TargetWriteSucceeded);
    }

    /// <summary>Captures the persisted route and independently observed source read and source and target write behavior.</summary>
    internal sealed record RoutingBoundary(string PersistedRoute, string SourceReadValue,
        bool SourceWriteSucceeded, bool TargetWriteSucceeded);

    /// <summary>Captures the result from presenting an incomplete restored fixture to verified routing.</summary>
    internal sealed record IncompleteAdmission(bool AdmissionInvoked, string Code, bool IncompleteFixtureAdmitted);

    /// <summary>Contains the full before and after observations independently read from the owned fixture.</summary>
    internal sealed record Observation(string Boundary, string OperationalBoundary, string[] Refs, int IdentityValue,
        string ControlAlias, string[] AuditOrder, string[] PendingBeforeReplay, string[] ReceiptsAfterReplay,
        string[] PendingAfterReplay, string ManifestSha256, string ControlSha256, string IdentitySha256,
        string RetainedSourceSha256, string MissingBranchError, string[] RefsAfterRefusal);
}
