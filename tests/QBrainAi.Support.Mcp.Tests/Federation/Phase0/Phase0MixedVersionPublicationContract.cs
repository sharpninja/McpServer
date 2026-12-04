namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Independently read target identity for one compatibility check.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-003; FR-MCP-181/TR-MCP-FEDERATION-008/TEST-MCP-229.</remarks>
internal sealed record Phase0PublicationSchemaTarget(string Head, int Version, string SchemaFingerprint);

/// <summary>Typed stored values, including an optional column's presence, persisted defaults and the parent key.</summary>
/// <remarks>2026-11-26: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply.</remarks>
internal sealed record Phase0PublicationStoredRow(int Id, int? ParentId, string Title, decimal Amount,
    int StoredRank, bool HasAnnotationColumn, string? Annotation);

/// <summary>Independent complete committed and working rows at a specific public target.</summary>
internal sealed record Phase0PublicationStoredState(Phase0PublicationSchemaTarget Target,
    IReadOnlyList<Phase0PublicationStoredRow> CommittedRows, IReadOnlyList<Phase0PublicationStoredRow> WorkingRows,
    int SchemaMigrations = 0, int BinaryReplacements = 0);

/// <summary>Exact field assignments within one committed change.</summary>
internal sealed record Phase0PublicationRowChange(int Id, string Kind, IReadOnlyList<string> AssignedFields);

/// <summary>Independently read typed input and complete changes at the immutable source commit.</summary>
internal sealed record Phase0PublicationCandidate(string Head, int SchemaVersion,
    IReadOnlyList<Phase0PublicationRowChange> Changes, IReadOnlyList<Phase0PublicationStoredRow> Rows);

/// <summary>One compatibility result bound to the exact candidate and observed live target.</summary>
internal sealed record Phase0PublicationCompatibilityCheck(string CandidateHead, Phase0PublicationSchemaTarget Target,
    string Result, IReadOnlyList<Phase0PublicationStoredRow>? ProjectedRows);

/// <summary>A guard decision, compatibility verification, or mutation observed in the published attempt.</summary>
internal sealed record Phase0PublicationAdmissionEvent(string Kind, string Outcome,
    Phase0PublicationCompatibilityCheck? Compatibility = null);

/// <summary>Publish response and independent expected states for a selected frozen fixture.</summary>
internal sealed record Phase0MixedPublicationExpectation(Phase0PublicationRequest Request, Phase0PublicationCandidate Candidate,
    Phase0RemotePublicationState Before, Phase0RemotePublicationState AtApply, Phase0RemotePublicationState After,
    Phase0PublicationStoredState BeforeStorage, Phase0PublicationStoredState AtApplyStorage,
    Phase0PublicationStoredState AfterStorage, Phase0PublicationReply Reply,
    IReadOnlyList<Phase0PublicationAdmissionEvent> Admission);

/// <summary>Independently fixed mixed-schema state at one ordinary interruption and after recovery.</summary>
internal sealed record Phase0MixedPublicationLifecycleExpectation(Phase0MixedPublicationExpectation Nominal,
    string Fault, Phase0RemotePublicationState Interrupted, Phase0PublicationStoredState InterruptedStorage,
    IReadOnlyList<Phase0PublicationAdmissionEvent> InterruptedAdmission, string ConflictingCandidateHead);

/// <summary>Independent immutable ancestry and typed row reads of a deliberately lossy sender-aligned result.</summary>
internal sealed record Phase0AlignedPublicationObservation(string SourceHead, string AlignmentHead, string StagedHead,
    IReadOnlyList<Phase0HistoryPoint> History, IReadOnlyList<Phase0PublicationStoredRow> SourceRows,
    IReadOnlyList<Phase0PublicationStoredRow> AlignedRows, IReadOnlyList<Phase0PublicationStoredRow> StagedRows);

/// <summary>Extends the guarded publication seam with independent typed storage and admission observations.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-003 mixed-version Planning. The native observer is a later binding.</remarks>
internal interface IPhase0MixedVersionPublicationProbe : IPhase0RemotePublicationProbe
{
    /// <summary>Reads the typed committed source candidate through an independent source adapter.</summary>
    Phase0PublicationCandidate? ReadCandidate();

    /// <summary>Reads actual typed public rows through an independent connection at the checkpoint.</summary>
    /// <remarks>AtApply is captured before mutation while the current target is rechecked under the publisher fence.</remarks>
    Phase0PublicationStoredState? ReadStorage(string checkpoint);

    /// <summary>Returns the completed attempt trace in observed order, including any denied effect.</summary>
    IReadOnlyList<Phase0PublicationAdmissionEvent>? ReadAdmission();
}

internal static partial class Phase0RemotePublicationContract
{
    /// <summary>Checks version compatibility without replacing ancestry, storage, guard or receipt assertions.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-003; FR-MCP-181/TR-MCP-FEDERATION-008/TEST-MCP-229. Frozen fixtures only.</remarks>
    internal static void AssertMixedVersionPublication(IPhase0MixedVersionPublicationProbe probe,
        Phase0MixedPublicationExpectation expected)
    {
        CheckMixedPreparation(probe, expected);

        var reply = probe.Publish(expected.Request, "None");
        Assert.Equal(expected.Reply, reply);
        CheckMixedCheckpoint(probe, "AtApply", expected.AtApply, expected.AtApplyStorage);
        CheckAdmission(expected.Admission, probe.ReadAdmission());
        CheckMixedCheckpoint(probe, "Attempted", expected.After, expected.AfterStorage);

        AssertRestart(probe.Restart());
        CheckMixedCheckpoint(probe, "Reopened", expected.After, expected.AfterStorage);
        var retried = probe.Recover(expected.Request);
        Assert.Equal(expected.Reply, retried);
        var retryState = CheckMixedCheckpoint(probe, "Retried", expected.After, expected.AfterStorage);
        if (expected.Reply.Status == 200) AssertSuccess(retried, Assert.Single(retryState.Receipts));
    }

    /// <summary>Verifies the lossy aligned candidate retains source ancestry before applying the same publication oracle.</summary>
    internal static void AssertLossyAlignedPublication(IPhase0MixedVersionPublicationProbe probe,
        Phase0MixedPublicationExpectation publication, Phase0AlignedPublicationObservation expected,
        Phase0AlignedPublicationObservation observed)
    {
        Assert.NotNull(observed);
        Assert.Equal(publication.Candidate.Head, observed.SourceHead);
        Assert.Equal(publication.Request.CandidateHead, observed.StagedHead);
        Assert.Equal(expected.SourceHead, observed.SourceHead);
        Assert.Equal(expected.AlignmentHead, observed.AlignmentHead);
        Assert.Equal(expected.StagedHead, observed.StagedHead);
        AssertHistory(expected.History, observed.History);
        CheckStoredRows(expected.SourceRows, observed.SourceRows);
        CheckStoredRows(expected.AlignedRows, observed.AlignedRows);
        CheckStoredRows(expected.StagedRows, observed.StagedRows);
        AssertMixedVersionPublication(probe, publication);
    }

    /// <summary>Applies the same typed and guarded checks at every physical mixed-schema durability boundary.</summary>
    internal static void AssertMixedVersionPublicationLifecycle(IPhase0MixedVersionPublicationProbe probe,
        Phase0MixedPublicationLifecycleExpectation expected)
    {
        var nominal = expected.Nominal;
        CheckMixedPreparation(probe, nominal);
        Assert.Contains(expected.Fault, new[] { "DropReply", "BeforeRef", "AfterRef", "AfterReceipt" });
        var first = probe.Publish(nominal.Request, expected.Fault);
        Assert.NotNull(first);
        Assert.Equal("TransportFailure", first.Kind);
        Assert.Null(first.Status);
        Assert.Null(first.Code);
        Assert.Null(first.Receipt);
        Assert.Equal(expected.Fault, first.ReachedFault);
        Assert.Equal(expected.Fault != "DropReply", first.ProcessTerminated);
        CheckMixedCheckpoint(probe, "AtApply", nominal.AtApply, nominal.AtApplyStorage);
        CheckAdmission(expected.InterruptedAdmission, probe.ReadAdmission());
        var attempted = CheckMixedCheckpoint(probe, "Attempted", expected.Interrupted, expected.InterruptedStorage);

        AssertRestart(probe.Restart());
        var restarted = CheckMixedCheckpoint(probe, "Restarted", expected.Interrupted, expected.InterruptedStorage);
        Assert.Equal(attempted.Receipts, restarted.Receipts);

        var recovered = probe.Recover(nominal.Request);
        Assert.Equal(nominal.Reply, recovered);
        var converged = CheckMixedCheckpoint(probe, "Recovered", nominal.After, nominal.AfterStorage);
        var receipt = Assert.Single(converged.Receipts);
        AssertSuccess(recovered, receipt);
        if (attempted.Receipts.Count != 0) Assert.Equal(Assert.Single(attempted.Receipts), receipt);

        var replay = probe.Publish(nominal.Request, "None");
        AssertSuccess(replay, receipt);
        CheckMixedCheckpoint(probe, "Retried", nominal.After, nominal.AfterStorage);
        AssertRestart(probe.Restart());
        CheckMixedCheckpoint(probe, "Reopened", nominal.After, nominal.AfterStorage);

        Assert.NotEqual(nominal.Request.CandidateHead, expected.ConflictingCandidateHead);
        var reused = probe.Publish(nominal.Request with { CandidateHead = expected.ConflictingCandidateHead }, "None");
        Assert.Equal(new Phase0PublicationReply("Http", 409, "request_id_conflict", null, "None", false), reused);
        CheckMixedCheckpoint(probe, "Conflict", nominal.After, nominal.AfterStorage);
    }

    /// <summary>Reads and checks the same exact raw source effect and committed upload in both paths.</summary>
    private static void CheckMixedPreparation(IPhase0MixedVersionPublicationProbe probe, Phase0MixedPublicationExpectation expected)
    {
        probe.Prepare(sourceDirty: true, hubDirty: true);
        var candidate = probe.ReadCandidate();
        Assert.NotNull(candidate);
        Assert.Equal(expected.Candidate.Head, candidate.Head);
        Assert.Equal(expected.Candidate.SchemaVersion, candidate.SchemaVersion);
        Assert.NotNull(candidate.Changes);
        Assert.Equal(expected.Candidate.Changes.Count, candidate.Changes.Count);
        foreach (var want in expected.Candidate.Changes)
        {
            var got = Assert.Single(candidate.Changes, change => change.Id == want.Id);
            Assert.Equal(want.Kind, got.Kind);
            Assert.Equal(want.AssignedFields.Order(StringComparer.Ordinal), got.AssignedFields.Order(StringComparer.Ordinal));
        }
        CheckStoredRows(expected.Candidate.Rows, candidate.Rows);
        CheckMixedCheckpoint(probe, "Before", expected.Before, expected.BeforeStorage);
        probe.Upload(expected.Request);
        var uploaded = expected.Before with { UploadHead = expected.Request.CandidateHead, RecoveryRoots = [expected.Request.CandidateHead] };
        CheckMixedCheckpoint(probe, "Uploaded", uploaded, expected.BeforeStorage);
    }

    /// <summary>Validates the protected refs, typed rows and controls at a named independent read.</summary>
    private static Phase0RemotePublicationState CheckMixedCheckpoint(IPhase0MixedVersionPublicationProbe probe, string checkpoint,
        Phase0RemotePublicationState expected, Phase0PublicationStoredState expectedStorage)
    {
        var actual = Freeze(Require(probe.Read(checkpoint)));
        Assert.Equal(expected.Epoch, actual.Epoch);
        Assert.Equal(expected.SourceHead, actual.SourceHead);
        Assert.Equal(expected.SourceCommittedTitle, actual.SourceCommittedTitle);
        Assert.Equal(expected.SourceWorkingTitle, actual.SourceWorkingTitle);
        AssertHistory(expected.SourceHistory, actual.SourceHistory);
        Assert.Equal(expected.HubHead, actual.HubHead);
        Assert.Equal(expected.HubWorkingTitle, actual.HubWorkingTitle);
        Assert.Equal(expected.PublicRefs.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            actual.PublicRefs.OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.Equal(expected.PublicTitle, actual.PublicTitle);
        AssertHistory(expected.PublicHistory, actual.PublicHistory);
        Assert.Equal(expected.Generation, actual.Generation);
        Assert.Equal(expected.UploadHead, actual.UploadHead);
        Assert.Equal(expected.RecoveryRoots.Order(StringComparer.Ordinal), actual.RecoveryRoots.Order(StringComparer.Ordinal));
        Assert.Equal(expected.Intent, actual.Intent);
        Assert.Equal(expected.IntentCompleted, actual.IntentCompleted);
        Assert.Equal(expected.Receipts, actual.Receipts);
        Assert.Equal(0, actual.ForceUpdates);

        var storage = probe.ReadStorage(checkpoint);
        Assert.NotNull(storage);
        Assert.Equal(expectedStorage.Target, storage.Target);
        Assert.Equal(actual.PublicRefs["main"], storage.Target.Head);
        CheckStoredRows(expectedStorage.CommittedRows, storage.CommittedRows);
        CheckStoredRows(expectedStorage.WorkingRows, storage.WorkingRows);
        Assert.Equal(0, storage.SchemaMigrations);
        Assert.Equal(0, storage.BinaryReplacements);
        return actual;
    }

    /// <summary>Checks all fields and exact row membership while allowing arbitrary read order.</summary>
    private static void CheckStoredRows(IReadOnlyList<Phase0PublicationStoredRow> expected,
        IReadOnlyList<Phase0PublicationStoredRow>? actual)
    {
        Assert.NotNull(actual);
        Assert.All(actual, row => Assert.NotNull(row));
        Assert.Equal(expected.OrderBy(row => row.Id), actual.OrderBy(row => row.Id));
    }

    /// <summary>Checks complete ordered verification, guard and mutation observations.</summary>
    private static void CheckAdmission(IReadOnlyList<Phase0PublicationAdmissionEvent> expected,
        IReadOnlyList<Phase0PublicationAdmissionEvent>? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (want, got) in expected.Zip(actual))
        {
            Assert.NotNull(got);
            Assert.Equal(want.Kind, got.Kind);
            Assert.Equal(want.Outcome, got.Outcome);
            if (want.Compatibility is not { } wantedCheck)
            {
                Assert.Null(got.Compatibility);
                continue;
            }

            var observedCheck = got.Compatibility;
            Assert.NotNull(observedCheck);
            Assert.Equal(wantedCheck.CandidateHead, observedCheck.CandidateHead);
            Assert.Equal(wantedCheck.Target, observedCheck.Target);
            Assert.Equal(wantedCheck.Result, observedCheck.Result);
            if (wantedCheck.ProjectedRows is { } rows) CheckStoredRows(rows, observedCheck.ProjectedRows);
            else Assert.Null(observedCheck.ProjectedRows);
        }
    }
}
