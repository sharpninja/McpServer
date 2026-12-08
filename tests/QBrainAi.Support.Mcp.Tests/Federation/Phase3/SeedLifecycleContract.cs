namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Readback of a disposable seed attempt, including recovered durable state.</summary>
/// <param name="State">The current persisted lifecycle state.</param>
/// <param name="ManifestRevision">Immutable revision of the original transformation manifest.</param>
/// <param name="SelectedSourceFingerprint">Fingerprint independently read from the selected snapshot.</param>
/// <param name="OriginalSourceFingerprint">Fingerprint independently read from the retained snapshot.</param>
/// <param name="RoutingProvider">Active provider of the fixture project.</param>
/// <param name="TargetKeys">Keys read directly from the isolated target.</param>
/// <param name="BatchKeys">Stable batch keys read directly from the isolated target journal.</param>
/// <param name="TargetHeads">History heads added by this attempt.</param>
/// <param name="Diagnostics">Retained artifact references for the failed or aborted attempt.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-002; FR-MCP-187 ac-ChangedSnapshotRejected and
/// ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record SeedLifecycleState(
    string State,
    string ManifestRevision,
    string SelectedSourceFingerprint,
    string OriginalSourceFingerprint,
    string RoutingProvider,
    IReadOnlyList<string> TargetKeys,
    IReadOnlyList<string> BatchKeys,
    IReadOnlyList<string> TargetHeads,
    IReadOnlyList<string> Diagnostics);

/// <summary>Operates on a partially applied fixture seed with target batch1 committed.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002; FR-MCP-187; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal interface ISeedLifecycleProbe
{
    /// <summary>Reads the public status query for the retained migration ID.</summary>
    /// <returns>The migration lifecycle state reported by the query.</returns>
    string Status();

    /// <summary>Reads the control and provider stores independently of operation responses.</summary>
    /// <returns>The retained migration state and its durable side effects.</returns>
    SeedLifecycleState ReadState();

    /// <summary>Aborts the current seed before switching providers.</summary>
    void Abort();

    /// <summary>Restarts the owning processes against the same stores.</summary>
    void Restart();

    /// <summary>Attempts to resume the original migration using the supplied manifest revision.</summary>
    /// <param name="manifestRevision">Hash of the requested transformation manifest.</param>
    /// <returns>Whether the command accepted the request to continue applying rows.</returns>
    bool Resume(string manifestRevision);
}

/// <summary>Applies identical status, abort, and manifest-revision assertions to each probe.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002; FR-MCP-187 ac-ChangedSnapshotRejected and
/// ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class SeedLifecycleContract
{
    /// <summary>Checks read-only status and durable abort with retained independent diagnostics.</summary>
    /// <param name="probe">The disposable operation and observation seam.</param>
    internal static void AssertAbort(ISeedLifecycleProbe probe)
    {
        AssertPartial(probe.ReadState(), "running");
        Assert.Equal("running", probe.Status());
        AssertPartial(probe.ReadState(), "running");

        probe.Abort();
        probe.Restart();

        Assert.Equal("aborted", probe.Status());
        AssertAborted(probe.ReadState());
        Assert.False(probe.Resume("M0"));
        AssertAborted(probe.ReadState());
    }

    /// <summary>Checks that even an unchanged source cannot resume with altered transformations.</summary>
    /// <param name="probe">The disposable operation and observation seam.</param>
    internal static void AssertChangedManifest(ISeedLifecycleProbe probe)
    {
        AssertPartial(probe.ReadState(), "running");
        Assert.False(probe.Resume("M1"));
        AssertPartial(probe.ReadState(), "running");
    }

    private static void AssertAborted(SeedLifecycleState observed)
    {
        AssertPartial(observed, "aborted");
        Assert.Equal("abort-receipt", Assert.Single(observed.Diagnostics));
    }

    private static void AssertPartial(SeedLifecycleState observed, string expectedState)
    {
        Assert.Equal(expectedState, observed.State);
        Assert.Equal("M0", observed.ManifestRevision);
        Assert.Equal("S0", observed.SelectedSourceFingerprint);
        Assert.Equal("S0", observed.OriginalSourceFingerprint);
        Assert.Equal("sqlite", observed.RoutingProvider);
        Assert.Equal("T1", Assert.Single(observed.TargetKeys));
        Assert.Equal("batch1", Assert.Single(observed.BatchKeys));
        Assert.Empty(observed.TargetHeads);
    }
}
