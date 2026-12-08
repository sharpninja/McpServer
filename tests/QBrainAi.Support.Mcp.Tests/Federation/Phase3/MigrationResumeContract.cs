namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Independent state readback after a seed resume request follows a lost acknowledgement.</summary>
/// <param name="Status">The public response status.</param>
/// <param name="ErrorCode">The public error code, or null on success.</param>
/// <param name="ManifestFingerprint">The frozen source fingerprint stored in the original manifest.</param>
/// <param name="SelectedFingerprint">The current selected source fingerprint.</param>
/// <param name="RetainedFingerprint">The original retained source fingerprint.</param>
/// <param name="RoutingProvider">The active workspace provider after the request.</param>
/// <param name="TargetKeys">All target row keys independently read after the request.</param>
/// <param name="JournalKeys">All durable batch journal keys independently read after the request.</param>
/// <param name="AlreadyAppliedBatches">Prior commits recognized during this request.</param>
/// <param name="NewlyAppliedBatches">New commits applied during this request.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected;
/// TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
internal sealed record MigrationResumeObservation(
    int Status,
    string? ErrorCode,
    string ManifestFingerprint,
    string SelectedFingerprint,
    string RetainedFingerprint,
    string RoutingProvider,
    IReadOnlyList<string> TargetKeys,
    IReadOnlyList<string> JournalKeys,
    int AlreadyAppliedBatches,
    int NewlyAppliedBatches);

/// <summary>Fixed-fixture assertions shared by scripted and native seed resume tests.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected;
/// TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
internal static class MigrationResumeContract
{
    /// <summary>Asserts only the uncommitted batch was applied and the original route remains active.</summary>
    /// <param name="observed">Public response and independent database readbacks.</param>
    internal static void AssertResumed(MigrationResumeObservation observed)
    {
        AssertProtectedSource(observed);
        Assert.Equal(200, observed.Status);
        Assert.Null(observed.ErrorCode);
        Assert.Equal("S0", observed.SelectedFingerprint);
        Assert.Equal(new[] { "T1", "T2" }, observed.TargetKeys.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "batch1", "batch2" }, observed.JournalKeys.Order(StringComparer.Ordinal));
        Assert.Equal(1, observed.AlreadyAppliedBatches);
        Assert.Equal(1, observed.NewlyAppliedBatches);
    }

    /// <summary>Asserts source replacement leaves the target and its journal at their pre-resume state.</summary>
    /// <param name="observed">Public refusal and independent database readbacks.</param>
    internal static void AssertChangedSource(MigrationResumeObservation observed)
    {
        AssertProtectedSource(observed);
        Assert.Equal(409, observed.Status);
        Assert.Equal("migration_source_changed", observed.ErrorCode);
        Assert.Equal("S1", observed.SelectedFingerprint);
        Assert.Equal("T1", Assert.Single(observed.TargetKeys));
        Assert.Equal("batch1", Assert.Single(observed.JournalKeys));
        Assert.Equal(0, observed.AlreadyAppliedBatches);
        Assert.Equal(0, observed.NewlyAppliedBatches);
    }

    private static void AssertProtectedSource(MigrationResumeObservation observed)
    {
        Assert.Equal("S0", observed.ManifestFingerprint);
        Assert.Equal("S0", observed.RetainedFingerprint);
        Assert.Equal("sqlite", observed.RoutingProvider);
    }
}
