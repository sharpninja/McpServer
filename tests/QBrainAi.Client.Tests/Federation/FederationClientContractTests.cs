namespace QBrainAi.Client.Tests.Federation;

/// <summary>Verifies the typed Federation client and the presentation boundary using scripted responses.</summary>
/// <remarks>2026-12-10, TASK-FEDPH7-001/004. FR-MCP-183 ac-OldServerReportsUnsupportedCapability and
/// ac-ReconnectRevalidatesContext, FR-MCP-180 ac-ReviewAgeVisible. TR-MCP-FEDERATION-007/010,
/// TEST-MCP-228/231.
/// 2026-12-11, TASK-FEDPH7-004. FR-MCP-181 ac-DirtyBranchDefersApply,
/// TR-MCP-FEDERATION-008, TEST-MCP-229. Exercise wait visibility and retained draft state.
/// 2026-12-11, TASK-FEDPH7-001. FR-MCP-183 ac-OldServerReportsUnsupportedCapability and
/// ac-ReconnectRevalidatesContext, TR-MCP-FEDERATION-010, TEST-MCP-231. Exercise an advertised
/// unknown contract version and a stale reconnect reply carrying a synthetic reference token.
/// </remarks>
public sealed class FederationClientContractTests
{
    private const string ScriptedReferenceToken = "d35c401aa2b74b3b958c068edf68c62d0e45db72b8704726a206aafb89ae865f";
    private static readonly int?[] UnsupportedServerContracts = [null, 2];
    private static readonly EditingContext Editing = new("Atlas", "feature", "session-A", 4);
    private static readonly Guid ReviewId = Guid.Parse("d80c6803-2641-40ad-bddb-ed08a86046ec");

    /// <summary>Surfaces unsupported contract status without sending a write or running a local fallback.</summary>
    [Fact]
    public async Task OldServerReportsUnsupportedCapability()
    {
        foreach (var serverContract in UnsupportedServerContracts)
        {
            await VerifyOldServerAsync(new ScriptedClient(), serverContract).ConfigureAwait(true);
        }
    }

    /// <summary>Rejects fallback writes and indistinguishable unsupported errors.</summary>
    [Theory]
    [InlineData("wrong-diagnostic")]
    [InlineData("write-emitted")]
    [InlineData("fallback-shell")]
    [InlineData("fallback-sql")]
    public async Task IncorrectUnsupportedOutcomeIsRejected(string fault)
    {
        foreach (var serverContract in UnsupportedServerContracts)
        {
            await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(
                () => VerifyOldServerAsync(new ScriptedClient(fault), serverContract)).ConfigureAwait(true);
        }
    }

    /// <summary>Preserves visible context during reconnect and requires the newly admitted fence before sending a write.</summary>
    [Fact]
    public Task ReconnectRevalidatesContext() => VerifyReconnectAsync(new ScriptedClient());

    /// <summary>Rejects changing the selection, dropping the diagnostic or writing under the stale fence.</summary>
    [Theory]
    [InlineData("context-discarded")]
    [InlineData("wrong-diagnostic")]
    [InlineData("stale-write")]
    [InlineData("no-reacquisition")]
    [InlineData("write-fence-stale")]
    public Task IncorrectReconnectOutcomeIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyReconnectAsync(new ScriptedClient(fault)));

    /// <summary>Shows the authoritative review identifier and severity across status and inbox at the threshold ages.</summary>
    [Fact]
    public Task ReviewAgeVisible() => VerifyAgeAsync(new ScriptedClient());

    /// <summary>Rejects missing inbox evidence, stale age, inconsistent review identity and premature repeats.</summary>
    [Theory]
    [InlineData("wrong-age")]
    [InlineData("no-escalation")]
    [InlineData("missing-inbox")]
    [InlineData("wrong-review")]
    [InlineData("repeat-too-soon")]
    public Task IncorrectReviewAgeIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyAgeAsync(new ScriptedClient(fault)));

    /// <summary>Shows a pending fetch immediately, warns at fifteen minutes, and escalates at twenty-four hours.</summary>
    [Fact]
    public Task WaitingLocalWorkIsVisibleWithoutApplyingTheIncomingHead() =>
        VerifyWaitingLocalWorkAsync(new ScriptedClient());

    /// <summary>Rejects incorrect wait visibility, timing, and any unauthorized change to the local draft.</summary>
    /// <param name="fault">One wrong field in the scripted observation.</param>
    [Theory]
    [InlineData("missing-immediate")]
    [InlineData("premature-warning")]
    [InlineData("wrong-wait-age")]
    [InlineData("wait-not-escalated")]
    [InlineData("wrong-inbox-branch")]
    [InlineData("reported-synchronized")]
    [InlineData("incoming-head-lost")]
    [InlineData("advanced-local-head")]
    [InlineData("discarded-draft")]
    [InlineData("implicit-commit")]
    [InlineData("external-notice")]
    public Task IncorrectWaitingLocalWorkIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyWaitingLocalWorkAsync(new ScriptedClient(fault)));

    /// <summary>Checks the same refusal and side effects for a missing or advertised unsupported contract.</summary>
    private static async Task VerifyOldServerAsync(IClientProbe probe, int? serverContract)
    {
        var result = await probe.CommitToOldServerAsync(new CommitInput("Atlas", "feature", "R1", RequiredContract: 1, ServerContract: serverContract))
            .ConfigureAwait(true);
        Assert.Equal("unsupported_contract", result.Diagnostic);
        Assert.Equal(0, result.Writes);
        Assert.Equal(0, result.RawSqlCalls);
        Assert.Equal(0, result.ShellCalls);
    }

    /// <summary>Verifies fence refusal even when the stale reconnect reply supplies a usable-looking token.</summary>
    private static async Task VerifyReconnectAsync(IClientProbe probe)
    {
        var reply = new ReconnectReply(CurrentFence: 5, ReportedLeaseFence: 4, ReferenceToken: ScriptedReferenceToken);
        var result = await probe.ReconnectAsync(Editing, reply).ConfigureAwait(true);
        Assert.Equal("Atlas", result.VisibleContext.Project);
        Assert.Equal("feature", result.VisibleContext.Branch);
        Assert.Equal("session-A", result.VisibleContext.Session);
        Assert.Equal(5, result.ServerFence);
        Assert.Equal("lease_lost", result.BeforeReacquisition);
        Assert.Empty(result.WritesBeforeReacquisition);
        Assert.Equal(5, result.ReacquiredFence);
        Assert.Equal(5, Assert.Single(result.WriteFencesAfterReacquisition));
    }

    private static async Task VerifyAgeAsync(IClientProbe probe)
    {
        var result = await probe.ReadReviewAcrossThresholdsAsync(ReviewId, warningAge: 900, criticalAge: 86400).ConfigureAwait(true);
        Assert.Equal(new ReviewNotice(ReviewId, "warning", 900), result.WarningStatus);
        Assert.Equal(new ReviewNotice(ReviewId, "critical", 86400), result.CriticalStatus);
        Assert.Contains(result.WarningStatus, result.Inbox);
        Assert.Contains(result.CriticalStatus, result.Inbox);
        Assert.DoesNotContain(result.Inbox, entry => entry.Id != ReviewId);
        foreach (var notices in result.Inbox.GroupBy(entry => entry.Severity, StringComparer.Ordinal))
        {
            var ages = notices.Select(entry => entry.AgeSeconds).Order().ToArray();
            Assert.All(ages.Zip(ages.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 3600));
        }
    }

    /// <summary>Compares independently observed status, inbox and local state at the required clock boundaries.</summary>
    /// <param name="probe">Scripted or production-bound wait visibility observation seam.</param>
    private static async Task VerifyWaitingLocalWorkAsync(IClientProbe probe)
    {
        var input = new WaitingInput("Atlas", "main", "C0", "A1", "draft");
        foreach (var checkpoint in new (int AgeSeconds, string? Severity)[]
                 {
                     (0, null), (899, null), (900, "warning"), (86399, "warning"), (86400, "critical"),
                 })
        {
            var observed = await probe.ReadWaitingLocalWorkAsync(input, checkpoint.AgeSeconds).ConfigureAwait(true);
            var expected = new WaitingNotice("Atlas", "main", "waiting_local_work", checkpoint.AgeSeconds, checkpoint.Severity);
            AssertWaitingNotice(expected, observed.Status);
            AssertWaitingNotice(expected, observed.Inbox);
            Assert.Equal("A1", observed.IncomingTarget);
            Assert.Equal("C0", observed.LocalHead);
            Assert.Equal("draft", observed.DraftTitle);
            Assert.Equal(0, observed.CreatedCommits);
            Assert.Equal(0, observed.ExternalNotices);
        }
    }

    /// <summary>Validates context and exact age without prescribing the label below warning severity.</summary>
    private static void AssertWaitingNotice(WaitingNotice expected, WaitingNotice? observed)
    {
        Assert.NotNull(observed);
        Assert.Equal(expected.Project, observed.Project);
        Assert.Equal(expected.Branch, observed.Branch);
        Assert.Equal(expected.Outcome, observed.Outcome);
        Assert.Equal(expected.AgeSeconds, observed.AgeSeconds);
        if (expected.Severity is null)
        {
            Assert.NotEqual("warning", observed.Severity);
            Assert.NotEqual("critical", observed.Severity);
            return;
        }

        Assert.Equal(expected.Severity, observed.Severity);
    }

    /// <summary>Exercises a client operation and observes user-facing status and transmitted calls separately.</summary>
    private interface IClientProbe
    {
        Task<UnsupportedResult> CommitToOldServerAsync(CommitInput input);

        /// <summary>Observes reconnect when the response carries a stale lease fence and a reference token.</summary>
        Task<ReconnectResult> ReconnectAsync(EditingContext cached, ReconnectReply reply);

        Task<ReviewResult> ReadReviewAcrossThresholdsAsync(Guid reviewId, int warningAge, int criticalAge);

        /// <summary>Reads both presentations and the underlying branch state at the specified age.</summary>
        Task<WaitingObservation> ReadWaitingLocalWorkAsync(WaitingInput input, int elapsedSeconds);
    }

    private sealed record CommitInput(string Project, string Branch, string RequestId, int RequiredContract, int? ServerContract);

    private sealed record UnsupportedResult(string Diagnostic, int Writes, int RawSqlCalls, int ShellCalls);

    private sealed record EditingContext(string Project, string Branch, string Session, int CachedFence);

    /// <summary>Supplies the scripted current fence and the lease carried by a reconnect reply.</summary>
    private sealed record ReconnectReply(int CurrentFence, int ReportedLeaseFence, string ReferenceToken);

    private sealed record ReconnectResult(EditingContext VisibleContext, int ServerFence, string BeforeReacquisition,
        IReadOnlyList<int> WritesBeforeReacquisition, int? ReacquiredFence, IReadOnlyList<int> WriteFencesAfterReacquisition);

    private sealed record ReviewNotice(Guid Id, string Severity, int AgeSeconds);

    private sealed record ReviewResult(ReviewNotice WarningStatus, ReviewNotice CriticalStatus, IReadOnlyList<ReviewNotice> Inbox);

    /// <summary>Supplies the dirty branch and fetched but unapplied history to the wait fixture.</summary>
    private sealed record WaitingInput(string Project, string Branch, string LocalHead, string IncomingHead, string DraftTitle);

    /// <summary>Normalizes visible information for a single project and branch.</summary>
    private sealed record WaitingNotice(string Project, string Branch, string Outcome, int AgeSeconds, string? Severity);

    /// <summary>Records the two visible surfaces and independent observations of local side effects.</summary>
    private sealed record WaitingObservation(WaitingNotice? Status, WaitingNotice? Inbox, string IncomingTarget,
        string LocalHead, string DraftTitle, int CreatedCommits, int ExternalNotices);

    private sealed class ScriptedClient(string? fault = null) : IClientProbe
    {
        public Task<UnsupportedResult> CommitToOldServerAsync(CommitInput input)
        {
            Assert.Equal(new CommitInput("Atlas", "feature", "R1", 1, input.ServerContract), input);
            Assert.True(input.ServerContract is null or 2);
            return Task.FromResult(new UnsupportedResult(fault == "wrong-diagnostic" ? "not_found" : "unsupported_contract",
                fault == "write-emitted" ? 1 : 0, fault == "fallback-sql" ? 1 : 0, fault == "fallback-shell" ? 1 : 0));
        }

        public Task<ReconnectResult> ReconnectAsync(EditingContext cached, ReconnectReply reply)
        {
            Assert.Equal(new EditingContext("Atlas", "feature", "session-A", 4), cached);
            Assert.Equal(5, reply.CurrentFence);
            Assert.Equal(4, reply.ReportedLeaseFence);
            Assert.Equal(ScriptedReferenceToken, reply.ReferenceToken);
            var context = new EditingContext("Atlas", fault == "context-discarded" ? "main" : "feature", "session-A", 4);
            return Task.FromResult(new ReconnectResult(context, reply.CurrentFence, fault == "wrong-diagnostic" ? "ready" : "lease_lost",
                fault == "stale-write" ? [4] : [], fault == "no-reacquisition" ? null : 5,
                fault == "write-fence-stale" ? [4] : [5]));
        }

        public Task<ReviewResult> ReadReviewAcrossThresholdsAsync(Guid reviewId, int warningAge, int criticalAge)
        {
            Assert.Equal(ReviewId, reviewId);
            Assert.Equal(900, warningAge);
            Assert.Equal(86400, criticalAge);
            var warning = new ReviewNotice(ReviewId, "warning", fault == "wrong-age" ? 899 : 900);
            var critical = new ReviewNotice(fault == "wrong-review" ? Guid.Empty : ReviewId,
                fault == "no-escalation" ? "warning" : "critical", 86400);
            IReadOnlyList<ReviewNotice> inbox = fault switch
            {
                "missing-inbox" => [warning],
                "repeat-too-soon" => [warning, new ReviewNotice(ReviewId, "warning", 901), critical],
                _ => [warning, critical],
            };
            return Task.FromResult(new ReviewResult(warning, critical, inbox));
        }

        /// <inheritdoc />
        public Task<WaitingObservation> ReadWaitingLocalWorkAsync(WaitingInput input, int elapsedSeconds)
        {
            Assert.Equal(new WaitingInput("Atlas", "main", "C0", "A1", "draft"), input);
            var severity = elapsedSeconds switch
            {
                0 or 899 => "information",
                900 or 86399 => "warning",
                86400 => "critical",
                _ => throw new ArgumentOutOfRangeException(nameof(elapsedSeconds)),
            };
            var status = new WaitingNotice("Atlas", "main", "waiting_local_work", elapsedSeconds, severity);
            var inbox = new WaitingNotice("Atlas", "main", "waiting_local_work", elapsedSeconds, severity);
            var observed = new WaitingObservation(status, inbox, "A1", "C0", "draft", 0, 0);
            observed = (elapsedSeconds, fault) switch
            {
                (0, "missing-immediate") => observed with { Inbox = null },
                (899, "premature-warning") => observed with { Status = status with { Severity = "warning" } },
                (900, "wrong-wait-age") => observed with { Status = status with { AgeSeconds = 899 } },
                (86400, "wait-not-escalated") => observed with { Inbox = inbox with { Severity = "warning" } },
                (900, "wrong-inbox-branch") => observed with { Inbox = inbox with { Branch = "feature" } },
                (900, "reported-synchronized") => observed with { Status = status with { Outcome = "synchronized" } },
                (900, "incoming-head-lost") => observed with { IncomingTarget = "C0" },
                (900, "advanced-local-head") => observed with { LocalHead = "A1" },
                (900, "discarded-draft") => observed with { DraftTitle = "incoming" },
                (900, "implicit-commit") => observed with { CreatedCommits = 1 },
                (900, "external-notice") => observed with { ExternalNotices = 1 },
                _ => observed,
            };
            return Task.FromResult(observed);
        }
    }
}
