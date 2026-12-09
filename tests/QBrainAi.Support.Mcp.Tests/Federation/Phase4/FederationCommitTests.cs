namespace QBrainAi.Support.Mcp.Tests.Federation.Phase4;

/// <summary>Proves the Phase 4 commit assertions against independent scripted commands and fault injection.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, FR-MCP-175/184/189, TR-MCP-FEDERATION-002/011/016,
/// TEST-MCP-223/232/237. Positive and negative cases preserve one shared set of native-binding assertions.</remarks>
public sealed class FederationCommitTests
{
    /// <summary>Checks draft isolation from version history and publication.</summary>
    [Fact]
    public Task SaveDoesNotPublish() => FederationCommitContract.AssertSaveAsync(new ScriptedCommitProbe());

    /// <summary>Checks the reviewed explicit commit and its recoverable intent.</summary>
    [Fact]
    public Task VersionCommitTriggersSync() => FederationCommitContract.AssertCommitAsync(new ScriptedCommitProbe());

    /// <summary>Checks the waiting state with a locally owned draft.</summary>
    [Fact]
    public Task HubRequestDoesNotCommitDraft() => FederationCommitContract.AssertPollAsync(new ScriptedCommitProbe());

    /// <summary>Checks that a changed working set requires a new preview.</summary>
    [Fact]
    public Task PreviewChangeRequiresReview() =>
        FederationCommitContract.AssertChangedPreviewAsync(new ScriptedCommitProbe());

    /// <summary>Checks that the original request returns its existing commit after restart.</summary>
    [Fact]
    public Task CommitRetryReturnsSameHash() => FederationCommitContract.AssertLostReplyAsync(new ScriptedCommitProbe());

    /// <summary>Checks refusal and safe diagnostics for a synthetic secret.</summary>
    [Fact]
    public Task CommitPreviewBlocksSecret() =>
        FederationCommitContract.AssertSecretPreviewAsync(new ScriptedCommitProbe());

    /// <summary>Verifies that each wrong adapter result is rejected by the shared assertions.</summary>
    /// <param name="scenario">The contract walkthrough that consumes the wrong result.</param>
    /// <param name="fault">The divergent response or readback.</param>
    [Theory]
    [InlineData("save", "head-advanced")]
    [InlineData("save", "intent-before-commit")]
    [InlineData("save", "draft-missing")]
    [InlineData("commit", "wrong-preview-value")]
    [InlineData("commit", "wrong-status-branch")]
    [InlineData("commit", "wrong-diff")]
    [InlineData("commit", "history-missing")]
    [InlineData("commit", "remote-advanced")]
    [InlineData("commit", "wrong-author")]
    [InlineData("commit", "wrong-parent")]
    [InlineData("commit", "wrong-trailer")]
    [InlineData("commit", "missing-intent")]
    [InlineData("commit", "duplicate-intent")]
    [InlineData("poll", "wrong-poll-outcome")]
    [InlineData("poll", "draft-missing")]
    [InlineData("stale", "stale-accepted")]
    [InlineData("stale", "stale-refresh")]
    [InlineData("retry", "wrong-replay-hash")]
    [InlineData("retry", "duplicated-commit")]
    [InlineData("secret", "secret-status")]
    [InlineData("secret", "secret-preview")]
    [InlineData("secret", "secret-audit")]
    public Task NegativeControlsRejectBrokenCommitBehavior(string scenario, string fault)
    {
        var probe = new ScriptedCommitProbe(fault);
        return Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => scenario switch
        {
            "save" => FederationCommitContract.AssertSaveAsync(probe),
            "commit" => FederationCommitContract.AssertCommitAsync(probe),
            "poll" => FederationCommitContract.AssertPollAsync(probe),
            "stale" => FederationCommitContract.AssertChangedPreviewAsync(probe),
            "retry" => FederationCommitContract.AssertLostReplyAsync(probe),
            "secret" => FederationCommitContract.AssertSecretPreviewAsync(probe),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        });
    }

    /// <summary>Supplies independent draft, command, history and queue observations.</summary>
    private sealed class ScriptedCommitProbe(string fault = "") : IFederationCommitProbe
    {
        private string _draft = "";
        private int _saves;
        private bool _committed;
        private bool _replyLost;
        private bool _restarted;
        private bool _promoted;

        /// <inheritdoc />
        public Task SaveAsync(string value)
        {
            Assert.False(_committed);
            _draft = value;
            _saves++;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task PromoteSnapshotAsync(string value)
        {
            _promoted = true;
            return SaveAsync(value);
        }

        /// <inheritdoc />
        public Task<CommitContractStatus> StatusAsync() =>
            Task.FromResult(new CommitContractStatus(
                fault == "wrong-status-branch" ? "feature/search" : "main", "C0", "C0", "W1", true));

        /// <inheritdoc />
        public Task<IReadOnlyList<CommitContractChange>> DiffAsync(string from, string to)
        {
            Assert.Equal("C0", from);
            Assert.Equal("W1", to);
            return Task.FromResult<IReadOnlyList<CommitContractChange>>(
                fault == "wrong-diff" ? [] : [new("T1", "title", "draft")]);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> HistoryAsync() => Task.FromResult<IReadOnlyList<string>>(
            _committed && fault != "history-missing" ? ["A1", "C0"] : ["C0"]);

        /// <inheritdoc />
        public Task<CommitContractPreview> PreviewAsync()
        {
            Assert.InRange(_saves, 1, 2);
            if (_promoted)
            {
                Assert.Equal("federation-phase4-synthetic-secret-fixture", _draft);
                return Task.FromResult(new CommitContractPreview(
                    fault == "secret-status" ? 200 : 422, "secret_detected", null, null, [],
                    fault == "secret-preview" ? _draft : "A protected value was detected."));
            }

            return Task.FromResult(new CommitContractPreview(
                200, null, "C0", _saves == 2 && fault != "stale-refresh" ? "W2" : "W1",
                [new("T1", "title", fault == "wrong-preview-value" ? "wrong" : _draft)], ""));
        }

        /// <inheritdoc />
        public Task<CommitContractReply> CommitAsync(Guid requestId, string expectedHead, string expectedWorkingSet, long fence)
        {
            AssertRequest(requestId, expectedHead, expectedWorkingSet, fence);
            if (_saves == 2)
            {
                return Task.FromResult(fault == "stale-accepted"
                    ? new CommitContractReply(201, "committed_locally", "A1")
                    : new CommitContractReply(409, "working_set_changed", null));
            }

            if (_replyLost)
            {
                Assert.True(_restarted);
                return Task.FromResult(new CommitContractReply(
                    200, "committed_locally", fault == "wrong-replay-hash" ? "A2" : "A1"));
            }

            _committed = true;
            return Task.FromResult(new CommitContractReply(201, "committed_locally", "A1"));
        }

        /// <inheritdoc />
        public Task CommitThenLoseReplyAsync(Guid requestId, string expectedHead, string expectedWorkingSet, long fence)
        {
            AssertRequest(requestId, expectedHead, expectedWorkingSet, fence);
            Assert.False(_committed);
            _committed = true;
            _replyLost = true;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task RestartAsync()
        {
            Assert.True(_replyLost);
            _restarted = true;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<string> PollAsync(string desiredHead)
        {
            Assert.Equal("A1", desiredHead);
            Assert.Equal("draft", _draft);
            return Task.FromResult(fault == "wrong-poll-outcome" ? "committed_locally" : "waiting_local_work");
        }

        /// <inheritdoc />
        public Task<CommitContractState> ReadAsync()
        {
            var entry = new CommitContractEntry(
                "A1",
                fault == "wrong-parent" ? "C2" : "C0",
                fault == "wrong-trailer" ? Guid.Empty : Guid.Parse("733477c8-974b-4877-9356-3a8b2ddcb948"),
                fault == "wrong-author" ? "agent-2" : "agent-1");
            IReadOnlyList<CommitContractEntry> history = !_committed ? []
                : fault == "duplicated-commit" ? [entry, entry with { Hash = "A2" }] : [entry];
            IReadOnlyList<string> intents = fault switch
            {
                "intent-before-commit" => ["A1"],
                "duplicate-intent" when _committed => ["A1", "A1"],
                "missing-intent" => [],
                _ => _committed ? ["A1"] : []
            };

            return Task.FromResult(new CommitContractState(
                !_committed, _committed || fault == "head-advanced" ? "A1" : "C0",
                _committed && fault == "remote-advanced" ? "A1" : "C0",
                _saves == 2 ? "W2" : "W1", fault == "draft-missing" ? "" : _draft,
                history, intents, fault == "secret-audit" ? [_draft] : []));
        }

        private static void AssertRequest(Guid requestId, string head, string workingSet, long fence)
        {
            Assert.Equal(Guid.Parse("733477c8-974b-4877-9356-3a8b2ddcb948"), requestId);
            Assert.Equal("C0", head);
            Assert.Equal("W1", workingSet);
            Assert.Equal(4L, fence);
        }
    }
}
