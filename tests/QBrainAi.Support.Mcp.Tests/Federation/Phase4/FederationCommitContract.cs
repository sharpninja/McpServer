namespace QBrainAi.Support.Mcp.Tests.Federation.Phase4;

/// <summary>Exercises the commit contract through its preparation, mutation and independent readback boundaries.</summary>
/// <remarks>
/// 2026-12-08: TASK-FEDPH4-001. FR-MCP-175 ac-SaveDoesNotPublish, ac-VersionCommitTriggersSync,
/// ac-HubRequestDoesNotCommitDraft. FR-MCP-189 ac-CommitRetryReturnsSameHash and
/// ac-PreviewChangeRequiresReview. FR-MCP-184 ac-CommitPreviewBlocksSecret.
/// TR-MCP-FEDERATION-002/011/016 and TEST-MCP-223/232/237.
/// </remarks>
internal static class FederationCommitContract
{
    internal static readonly Guid RequestId = Guid.Parse("733477c8-974b-4877-9356-3a8b2ddcb948");
    internal const string SyntheticSecret = "federation-phase4-synthetic-secret-fixture";

    /// <summary>Checks that an ordinary save changes the draft only.</summary>
    internal static async Task AssertSaveAsync(IFederationCommitProbe probe)
    {
        await probe.SaveAsync("draft");
        AssertDraft(await probe.ReadAsync(), "W1", "draft");
    }

    /// <summary>Checks the preview, the explicit acknowledgement and the durable publication intent.</summary>
    internal static async Task AssertCommitAsync(IFederationCommitProbe probe)
    {
        await probe.SaveAsync("draft");
        var preview = await AssertPreviewAsync(probe);
        AssertDraft(await probe.ReadAsync(), "W1", "draft");
        Assert.Equal(new CommitContractStatus("main", "C0", "C0", "W1", true), await probe.StatusAsync());
        Assert.Equal(new[] { new CommitContractChange("T1", "title", "draft") },
            await probe.DiffAsync("C0", "W1"));
        Assert.Equal(new[] { "C0" }, await probe.HistoryAsync());

        var result = await probe.CommitAsync(RequestId, preview.Head, preview.WorkingSet, 4);
        Assert.Equal(new CommitContractReply(201, "committed_locally", "A1"), result);
        AssertCommitted(await probe.ReadAsync());
        Assert.Equal(new[] { "A1", "C0" }, await probe.HistoryAsync());
    }

    /// <summary>Checks that an incoming desired head leaves a dirty branch in place.</summary>
    internal static async Task AssertPollAsync(IFederationCommitProbe probe)
    {
        await probe.SaveAsync("draft");
        Assert.Equal("waiting_local_work", await probe.PollAsync("A1"));
        AssertDraft(await probe.ReadAsync(), "W1", "draft");
    }

    /// <summary>Checks that changing a reviewed working set invalidates its preview.</summary>
    internal static async Task AssertChangedPreviewAsync(IFederationCommitProbe probe)
    {
        await probe.SaveAsync("draft");
        var preview = await AssertPreviewAsync(probe);
        await probe.SaveAsync("changed");

        var result = await probe.CommitAsync(RequestId, preview.Head, preview.WorkingSet, 4);
        Assert.Equal(new CommitContractReply(409, "working_set_changed", null), result);
        AssertDraft(await probe.ReadAsync(), "W2", "changed");
        var refreshed = await probe.PreviewAsync();
        Assert.Equal(200, refreshed.Status);
        Assert.Equal("W2", refreshed.WorkingSet);
    }

    /// <summary>Checks a restart following a durable commit whose reply was deliberately lost.</summary>
    internal static async Task AssertLostReplyAsync(IFederationCommitProbe probe)
    {
        await probe.SaveAsync("draft");
        var preview = await AssertPreviewAsync(probe);
        await probe.CommitThenLoseReplyAsync(RequestId, preview.Head, preview.WorkingSet, 4);
        await probe.RestartAsync();

        var retry = await probe.CommitAsync(RequestId, preview.Head, preview.WorkingSet, 4);
        Assert.Equal(new CommitContractReply(200, "committed_locally", "A1"), retry);
        AssertCommitted(await probe.ReadAsync());
    }

    /// <summary>Checks that a refused preview cannot commit or expose the synthetic value.</summary>
    internal static async Task AssertSecretPreviewAsync(IFederationCommitProbe probe)
    {
        await probe.PromoteSnapshotAsync(SyntheticSecret);
        var preview = await probe.PreviewAsync();

        Assert.Equal(422, preview.Status);
        Assert.Equal("secret_detected", preview.Code);
        Assert.Empty(preview.Changes);
        var state = await probe.ReadAsync();
        AssertDraft(state, "W1", SyntheticSecret);
        Assert.DoesNotContain(SyntheticSecret, preview.Diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(state.AuditDiagnostics, item => item.Contains(SyntheticSecret, StringComparison.Ordinal));
    }

    private static async Task<(string Head, string WorkingSet)> AssertPreviewAsync(IFederationCommitProbe probe)
    {
        var preview = await probe.PreviewAsync();
        Assert.Equal(200, preview.Status);
        Assert.Equal("C0", preview.Head);
        Assert.Equal("W1", preview.WorkingSet);
        Assert.Equal(new[] { new CommitContractChange("T1", "title", "draft") }, preview.Changes);
        return (Assert.IsType<string>(preview.Head), Assert.IsType<string>(preview.WorkingSet));
    }

    private static void AssertDraft(CommitContractState state, string fingerprint, string value)
    {
        Assert.True(state.Dirty);
        Assert.Equal("C0", state.LocalHead);
        Assert.Equal("C0", state.PublishedHead);
        Assert.Equal(fingerprint, state.WorkingSet);
        Assert.Equal(value, state.BranchValue);
        Assert.Empty(state.AuthoredHistory);
        Assert.Empty(state.PublicationIntents);
    }

    private static void AssertCommitted(CommitContractState state)
    {
        Assert.False(state.Dirty);
        Assert.Equal("A1", state.LocalHead);
        Assert.Equal("C0", state.PublishedHead);
        Assert.Equal("draft", state.BranchValue);
        var commit = Assert.Single(state.AuthoredHistory);
        Assert.Equal(new CommitContractEntry("A1", "C0", RequestId, "agent-1"), commit);
        Assert.Equal(new[] { "A1" }, state.PublicationIntents);
    }
}

/// <summary>Specifies product commands and independent local, remote, audit and control-store observations.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, TEST-MCP-223/232/237. The native adapter supplies the same readback.</remarks>
internal interface IFederationCommitProbe
{
    /// <summary>Saves the test record through the normal edit path.</summary>
    Task SaveAsync(string value);

    /// <summary>Places a synthetic secret in a disposable promoted snapshot.</summary>
    Task PromoteSnapshotAsync(string value);

    /// <summary>Reads project branch status without editing it.</summary>
    Task<CommitContractStatus> StatusAsync();

    /// <summary>Reads the diff between the base commit and the selected working root.</summary>
    Task<IReadOnlyList<CommitContractChange>> DiffAsync(string from, string to);

    /// <summary>Reads the selected branch's ordered commit history.</summary>
    Task<IReadOnlyList<string>> HistoryAsync();

    /// <summary>Reads the selected branch's commit preview without changing it.</summary>
    Task<CommitContractPreview> PreviewAsync();

    /// <summary>Submits the exact request, fingerprints and owner fence.</summary>
    Task<CommitContractReply> CommitAsync(Guid requestId, string expectedHead, string expectedWorkingSet, long fence);

    /// <summary>Runs the explicit commit and drops its reply after the history write.</summary>
    Task CommitThenLoseReplyAsync(Guid requestId, string expectedHead, string expectedWorkingSet, long fence);

    /// <summary>Reopens the owning server against the same project and control stores.</summary>
    Task RestartAsync();

    /// <summary>Inspects the local outcome for the hub's desired head.</summary>
    Task<string> PollAsync(string desiredHead);

    /// <summary>Reads branch, history, intents and sanitized audit diagnostics independently of the command response.</summary>
    Task<CommitContractState> ReadAsync();
}

/// <summary>Wire-equivalent status for the selected branch.</summary>
internal sealed record CommitContractStatus(
    string Branch, string LocalHead, string PublishedHead, string WorkingSet, bool Dirty);

/// <summary>A changed field in the read-only preview.</summary>
internal sealed record CommitContractChange(string RecordId, string Field, string Value);

/// <summary>Selected branch preview or structured refusal.</summary>
internal sealed record CommitContractPreview(
    int Status,
    string? Code,
    string? Head,
    string? WorkingSet,
    IReadOnlyList<CommitContractChange> Changes,
    string Diagnostic);

/// <summary>Wire-equivalent acknowledgement of a local commit.</summary>
internal sealed record CommitContractReply(int Status, string Code, string? Hash);

/// <summary>History identity, direct parent, request trailer and author.</summary>
internal sealed record CommitContractEntry(string Hash, string Parent, Guid RequestId, string Author);

/// <summary>Independently observed local and published state after the tested operation.</summary>
internal sealed record CommitContractState(
    bool Dirty,
    string LocalHead,
    string PublishedHead,
    string WorkingSet,
    string BranchValue,
    IReadOnlyList<CommitContractEntry> AuthoredHistory,
    IReadOnlyList<string> PublicationIntents,
    IReadOnlyList<string> AuditDiagnostics);
