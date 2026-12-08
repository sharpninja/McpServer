namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Checks native-binding assertions for idempotent seed resume and changed-source refusal.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002; FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected;
/// TR-MCP-FEDERATION-014, TEST-MCP-235, TR-MCP-FED-BACKFILL-001 and TEST-MCP-FED-BACKFILL-001.</remarks>
public sealed class MigrationResumeTests
{
    /// <summary>Verifies the original batch journal entry survives the lost acknowledgement.</summary>
    [Fact]
    public void ResumeRecognizesCommittedBatchWithoutReapplyingIt() =>
        MigrationResumeContract.AssertResumed(ResumeObservation());

    /// <summary>Verifies that replacing the selected source cannot write to a partially seeded target.</summary>
    [Fact]
    public void ChangedSourceRefusesResumeWithoutAdditionalRows() =>
        MigrationResumeContract.AssertChangedSource(ChangedSourceObservation());

    /// <summary>Proves that a targeted journal, accounting or source-retention fault is detected.</summary>
    /// <param name="fault">One wrong value observed after resume.</param>
    [Theory]
    [InlineData("duplicate-key")]
    [InlineData("duplicate-journal")]
    [InlineData("missing-acknowledgement-count")]
    [InlineData("reapplied-first-batch")]
    [InlineData("source-modified")]
    [InlineData("route-changed")]
    public void IncorrectResumeReadbackIsRejected(string fault)
    {
        var expectedScript = ResumeObservation();
        var observation = fault switch
        {
            "duplicate-key" => expectedScript with { TargetKeys = ["T1", "T1", "T2"] },
            "duplicate-journal" => expectedScript with { JournalKeys = ["batch1", "batch1", "batch2"] },
            "missing-acknowledgement-count" => expectedScript with { AlreadyAppliedBatches = 0 },
            "reapplied-first-batch" => expectedScript with { NewlyAppliedBatches = 2 },
            "source-modified" => expectedScript with { RetainedFingerprint = "S2" },
            "route-changed" => expectedScript with { RoutingProvider = "dolt" },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => MigrationResumeContract.AssertResumed(observation));
    }

    /// <summary>Proves that a changed source that mutated the target fails even if it returned HTTP 409.</summary>
    [Fact]
    public void ChangedSourceWritingTargetIsRejected()
    {
        var observation = ChangedSourceObservation() with { TargetKeys = ["T1", "T2"] };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(
            () => MigrationResumeContract.AssertChangedSource(observation));
    }

    /// <summary>Verifies that a disposable route switch recovers exactly one verified provider.</summary>
    /// <param name="checkpoint">The boundary where the process is killed.</param>
    [Theory]
    [InlineData(DisposableCutoverCheckpoint.BeforeRouteSwitch)]
    [InlineData(DisposableCutoverCheckpoint.AfterRouteSwitch)]
    public Task DisposableCutoverRecoversAcrossBothProcessDeaths(DisposableCutoverCheckpoint checkpoint) =>
        DisposableCutoverContract.AssertRecoveryAsync(checkpoint, new ScriptedCutoverProbe());

    /// <summary>Proves the cutover assertions detect unsafe durable state and external effects.</summary>
    /// <param name="fault">The observation to corrupt independently of the contract assertions.</param>
    [Theory]
    [InlineData("early-route")]
    [InlineData("early-writes")]
    [InlineData("two-writers")]
    [InlineData("wrong-head")]
    [InlineData("lost-index-row")]
    [InlineData("lost-new-todo")]
    [InlineData("neighbor-route")]
    [InlineData("replayed-operation")]
    [InlineData("source-modified")]
    public Task DisposableCutoverNegativeControlRejectsUnsafeRecovery(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            DisposableCutoverContract.AssertRecoveryAsync(
                DisposableCutoverCheckpoint.BeforeRouteSwitch,
                new ScriptedCutoverProbe(fault)));

    /// <summary>Returns independent scripted readbacks for successive process boundaries.</summary>
    private sealed class ScriptedCutoverProbe(string fault = "") : IDisposableCutoverProbe
    {
        private DisposableCutoverCheckpoint _checkpoint;
        private int _stage;

        /// <inheritdoc />
        public Task KillDuringCutoverAsync(DisposableCutoverCheckpoint checkpoint)
        {
            Assert.Equal(0, _stage);
            _checkpoint = checkpoint;
            _stage = 1;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task RecoverCutoverAsync()
        {
            Assert.Equal(1, _stage);
            _stage = 2;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task WriteTodoAndRestartAsync()
        {
            Assert.Equal(2, _stage);
            _stage = 3;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<DisposableCutoverState> ReadStateAsync() =>
            Task.FromResult(new DisposableCutoverState(
                Provider: _stage >= 2 || _checkpoint == DisposableCutoverCheckpoint.AfterRouteSwitch || fault == "early-route" ? "dolt" : "sqlite",
                OtherProjectRoute: fault == "neighbor-route" ? "dolt:unrelated-project:generation-8" : "sqlite:unrelated-project:generation-7",
                WritableProviders: _stage == 1
                    ? fault == "early-writes" ? ["dolt"] : []
                    : fault == "two-writers" ? ["sqlite", "dolt"] : ["dolt"],
                RetainedSourceFingerprint: fault == "source-modified" ? "S1" : "S0",
                SourceReadOnly: true,
                VerifiedTargetHead: fault == "wrong-head" ? "C1" : "C0",
                SourceTodoIds: ["T1", "T2"],
                TargetTodoIds: _stage == 3 && fault != "lost-new-todo" ? ["T1", "T2", "T3"] : ["T1", "T2"],
                DerivedIndexTodoIds: _stage switch
                {
                    1 => [],
                    2 when fault == "lost-index-row" => ["T1"],
                    2 => ["T1", "T2"],
                    3 => ["T1", "T2", "T3"],
                    _ => throw new InvalidOperationException("No process boundary has been reached.")
                },
                ReplayedExternalOperations: fault == "replayed-operation" ? ["legacy-federation-op"] : []));
    }

    /// <summary>Checks that status is read-only and abort retains diagnostics across restart.</summary>
    [Fact]
    public void PartialSeedStatusAndAbortRemainDurable() =>
        SeedLifecycleContract.AssertAbort(new ScriptedSeedLifecycleProbe());

    /// <summary>Checks that changing approved transformations requires a new seed attempt.</summary>
    [Fact]
    public void ChangedManifestRefusesResumeEvenWithSameSource() =>
        SeedLifecycleContract.AssertChangedManifest(new ScriptedSeedLifecycleProbe());

    /// <summary>Checks that observation faults each invalidate the abort and status checks.</summary>
    /// <param name="fault">The wrong behavior deliberately supplied by the fake.</param>
    [Theory]
    [InlineData("status-mutates-target")]
    [InlineData("abort-lost-on-restart")]
    [InlineData("abort-loses-diagnostics")]
    [InlineData("resume-after-abort")]
    [InlineData("abort-switches-routing")]
    public void UnsafeAbortOrStatusIsDetected(string fault) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            SeedLifecycleContract.AssertAbort(new ScriptedSeedLifecycleProbe(fault)));

    /// <summary>Checks that accepting a new manifest or rewriting the original both fail.</summary>
    /// <param name="fault">The wrong behavior deliberately supplied by the fake.</param>
    [Theory]
    [InlineData("accept-changed-manifest")]
    [InlineData("replace-manifest-on-refusal")]
    public void UnsafeManifestChangeIsDetected(string fault) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            SeedLifecycleContract.AssertChangedManifest(new ScriptedSeedLifecycleProbe(fault)));

    /// <summary>Models persisted fixture observations independently of the assertion contract.</summary>
    private sealed class ScriptedSeedLifecycleProbe(string fault = "") : ISeedLifecycleProbe
    {
        private string _state = "running";
        private string _revision = "M0";
        private bool _unexpectedWrite;

        /// <inheritdoc />
        public string Status()
        {
            _unexpectedWrite |= fault == "status-mutates-target";
            return _state;
        }

        /// <inheritdoc />
        public SeedLifecycleState ReadState() =>
            new(
                State: _state,
                ManifestRevision: _revision,
                SelectedSourceFingerprint: "S0",
                OriginalSourceFingerprint: "S0",
                RoutingProvider: _state == "aborted" && fault == "abort-switches-routing" ? "dolt" : "sqlite",
                TargetKeys: _unexpectedWrite ? ["T1", "T2"] : ["T1"],
                BatchKeys: _unexpectedWrite ? ["batch1", "batch2"] : ["batch1"],
                TargetHeads: [],
                Diagnostics: _state == "aborted" && fault != "abort-loses-diagnostics" ? ["abort-receipt"] : []);

        /// <inheritdoc />
        public void Abort() => _state = "aborted";

        /// <inheritdoc />
        public void Restart()
        {
            if (fault == "abort-lost-on-restart")
                _state = "running";
        }

        /// <inheritdoc />
        public bool Resume(string manifestRevision)
        {
            if (_state == "aborted")
                return fault == "resume-after-abort";

            if (fault == "replace-manifest-on-refusal")
                _revision = manifestRevision;

            return fault == "accept-changed-manifest";
        }
    }

    private static MigrationResumeObservation ResumeObservation() =>
        new(200, null, "S0", "S0", "S0", "sqlite", ["T1", "T2"], ["batch1", "batch2"], 1, 1);

    private static MigrationResumeObservation ChangedSourceObservation() =>
        new(409, "migration_source_changed", "S0", "S1", "S0", "sqlite", ["T1"], ["batch1"], 0, 0);
}
