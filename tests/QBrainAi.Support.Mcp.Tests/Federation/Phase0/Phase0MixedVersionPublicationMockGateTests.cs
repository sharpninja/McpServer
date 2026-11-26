namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

public sealed partial class Phase0RemotePublicationMockGateTests
{
    private static readonly (string Name, int NegativeControls)[] MixedCases =
    [
        ("SameSchema", 179), ("OlderToNewerPreservesExtra", 179), ("NewerToOlderUnusedNullable", 179),
        ("StoredFieldLoss", 167), ("PrecisionLoss", 167), ("ChangedDefault", 167),
        ("Constraint", 166), ("Unknown", 166), ("Missing", 166),
        ("StaleHeadConflict", 180), ("StaleSchemaCompatible", 188), ("StaleSchemaIncompatible", 176),
        ("StaleSchemaMissing", 175), ("AuthorizationDenied", 156), ("DomainDenied", 173), ("FenceDenied", 167),
        ("StaleSchemaConstraint", 175), ("PhysicalChangedDefault", 167), ("PhysicalPrecisionLoss", 167)
    ];

    /// <summary>Gets approved compatibility outcomes and normal-guard controls.</summary>
    public static IEnumerable<object[]> MixedVersionCases => MixedCases.Select(row => new object[] { row.Name });

    /// <summary>Gets the exact independently pinned rejection denominator for each fixture.</summary>
    public static IEnumerable<object[]> MixedVersionNegativeCases =>
        MixedCases.Select(row => new object[] { row.Name, row.NegativeControls });

    /// <summary>Accepts the complete independently scripted publication or the expected safe refusal.</summary>
    /// <param name="name">The independent persisted-data fixture.</param>
    [Theory, MemberData(nameof(MixedVersionCases))]
    public void CorrectMixedVersionPublicationPasses(string name)
    {
        var expected = MixedVersionScript(name);
        Phase0RemotePublicationContract.AssertMixedVersionPublication(new MixedVersionProbe(MixedVersionScript(name)), expected);
    }

    /// <summary>Rejects individually changed state, wire, guard, target, value, or receipt measurements.</summary>
    /// <param name="name">The independent persisted-data fixture.</param>
    /// <param name="negativeControls">The exact rejection denominator pinned independently of generated faults.</param>
    [Theory, MemberData(nameof(MixedVersionNegativeCases))]
    public void WrongMixedVersionObservationsAreRejected(string name, int negativeControls)
    {
        var expected = MixedVersionScript(name);
        var checkpoints = new[] { "Before", "Uploaded", "AtApply", "Attempted", "Reopened", "Retried" };
        var sample = MixedVersionScript(name);
        var negatives = MixedFaults(sample, checkpoints).ToArray();
        Assert.Equal(negativeControls, negatives.Length);
        Assert.Equal(negatives.Length, negatives.Distinct(StringComparer.Ordinal).Count());
        foreach (var negative in negatives)
        {
            var probe = new MixedVersionProbe(MixedVersionScript(name), negative);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
                Phase0RemotePublicationContract.AssertMixedVersionPublication(probe, expected));
            Assert.True(probe.Injected, negative);
        }
    }

    /// <summary>Accepts publication of the exact sender-reconciled commit with both histories.</summary>
    [Fact]
    public void CorrectSenderReconciledMixedVersionHistoryPasses()
    {
        var expected = SenderReconciledScript();
        Phase0RemotePublicationContract.AssertMixedVersionPublication(new MixedVersionProbe(SenderReconciledScript()), expected);
    }

    /// <summary>Rejects each independently corrupted parent set or published head.</summary>
    /// <param name="fault">The exact publication observation to corrupt.</param>
    [Theory]
    [InlineData("IncomingParentMissing")]
    [InlineData("IncomingParentReplaced")]
    [InlineData("UnexpectedThirdParent")]
    [InlineData("RawIncomingPublished")]
    public void WrongSenderReconciledMixedVersionHistoryIsRejected(string fault)
    {
        var expected = SenderReconciledScript();
        var probe = new MixedVersionProbe(SenderReconciledScript(), fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            Phase0RemotePublicationContract.AssertMixedVersionPublication(probe, expected));
        Assert.True(probe.Injected, fault);
    }

    /// <summary>Pins the raw v1 input, the v2 target and sender-reconciled output independently.</summary>
    private static Phase0MixedPublicationExpectation SenderReconciledScript()
    {
        var template = MixedVersionScript("OlderToNewerPreservesExtra");
        var request = Request("M1");
        var receipt = new Phase0PublicationReceipt("receipt-R1", request, "M1", 13, true);
        var sourceHistory = new Phase0HistoryPoint[] { new("root", []), new("A1", ["root"]) };
        var publicHistory = OriginalHistory();
        var reconciledHistory = new Phase0HistoryPoint[]
        {
            new("root", []), new("C0", ["root"]), new("A1", ["root"]), new("M1", ["C0", "A1"])
        };
        var before = template.Before with { SourceHistory = sourceHistory, PublicHistory = publicHistory, Intent = request };
        var atApply = template.AtApply with
        {
            SourceHistory = sourceHistory, PublicHistory = publicHistory, Intent = request,
            UploadHead = "M1", RecoveryRoots = ["M1"]
        };
        var after = template.After with
        {
            SourceHistory = sourceHistory, PublicHistory = reconciledHistory, Intent = request,
            PublicRefs = new Dictionary<string, string> { ["main"] = "M1", ["feature"] = "F0", ["other"] = "X0" },
            UploadHead = "M1", RecoveryRoots = ["M1"], Receipts = [receipt]
        };
        return template with
        {
            Request = request, Before = before, AtApply = atApply, After = after,
            AfterStorage = template.AfterStorage with { Target = template.AfterStorage.Target with { Head = "M1" } },
            Reply = template.Reply with { Receipt = receipt }
        };
    }

    /// <summary>Freezes a complete source effect and a separately authored destination outcome.</summary>
    private static Phase0MixedPublicationExpectation MixedVersionScript(string name)
    {
        var physicalDefault = name == "PhysicalChangedDefault";
        var physicalPrecision = name == "PhysicalPrecisionLoss";
        var legacyTarget = name is "NewerToOlderUnusedNullable" or "StoredFieldLoss" or "PrecisionLoss" ||
            physicalDefault || physicalPrecision;
        var targetVersion = legacyTarget ? 1 : 2;
        var sourceVersion = name == "SameSchema" || (legacyTarget && !physicalDefault && !physicalPrecision) ? 2 : 1;
        var target = new Phase0PublicationSchemaTarget("C0", targetVersion,
            name == "Constraint" ? "schema-2-restricted-title" : $"schema-{targetVersion}-original");
        var applyTarget = name switch
        {
            "StaleHeadConflict" => target with { Head = "C2" },
            "StaleSchemaCompatible" or "StaleSchemaIncompatible" or "StaleSchemaMissing" or "StaleSchemaConstraint" =>
                target with { SchemaFingerprint = "schema-2-revised" },
            _ => target
        };
        var candidateAmount = name == "PrecisionLoss" || physicalPrecision ? 2.257m : 2.25m;
        var candidate = new Phase0PublicationCandidate("A1", sourceVersion,
        [
            new(2, "Update", name == "StoredFieldLoss" ? ["Title", "Amount", "Annotation"] : ["Title", "Amount"])
        ],
        [
            new(1, null, "parent", 9.25m, 7, sourceVersion == 2, name == "SameSchema" ? "hub parent" : null),
            new(2, 1, "published", candidateAmount, 7, sourceVersion == 2, name switch
            {
                "StoredFieldLoss" => "source data",
                "SameSchema" => "hub data",
                _ => null
            })
        ]);
        if (physicalDefault) candidate = candidate with
        {
            Changes = [new(3, "Insert", ["Id", "ParentId", "Title", "Amount"])],
            Rows = [candidate.Rows[0], candidate.Rows[1] with { Title = "original", Amount = 1.25m },
                new(3, 1, "new row", 3.75m, 7, false, null)]
        };
        if (physicalPrecision) candidate = candidate with
        {
            Changes = [new(2, "Update", ["Amount"])],
            Rows = [candidate.Rows[0], candidate.Rows[1] with { Title = "original" }]
        };
        if (name == "ChangedDefault") candidate = candidate with
        {
            Changes = [..candidate.Changes, new(3, "Insert", ["Id", "ParentId", "Title", "Amount"])],
            Rows = [..candidate.Rows, new(3, 1, "new row", 3.75m, 7, false, null)]
        };

        var beforeRows = new Phase0PublicationStoredRow[]
        {
            new(1, null, "parent", 9.25m, 7, !legacyTarget, legacyTarget ? null : "hub parent"),
            new(2, 1, "original", 1.25m, 7, !legacyTarget, legacyTarget ? null : "hub data")
        };
        var applyRows = name == "StaleHeadConflict"
            ? new[] { beforeRows[0] with { Title = "concurrent-parent" }, beforeRows[1] }
            : beforeRows;
        var projected = new[] { applyRows[0], applyRows[1] with { Title = "published", Amount = 2.25m } };
        var verification = name switch
        {
            "StoredFieldLoss" or "PrecisionLoss" or "PhysicalPrecisionLoss" => "loss",
            "ChangedDefault" or "PhysicalChangedDefault" => "persisted_default",
            "Constraint" or "StaleSchemaConstraint" => "constraint",
            "Unknown" => "unknown",
            "Missing" or "StaleSchemaMissing" => "missing",
            "StaleSchemaIncompatible" => "loss",
            _ => "equivalent"
        };
        Phase0PublicationStoredRow[]? currentProjected = verification switch
        {
            "unknown" or "missing" or "constraint" => null,
            "persisted_default" when physicalDefault => [..applyRows, new(3, 1, "new row", 3.75m, 9, false, null)],
            "persisted_default" => [..projected, new(3, 1, "new row", 3.75m, 9, true, null)],
            "loss" when physicalPrecision => [applyRows[0], applyRows[1] with { Amount = 2.26m }],
            _ when name == "StaleSchemaIncompatible" => [projected[0], projected[1] with { Amount = 2m }],
            _ => projected
        };
        var request = Request();
        var before = Snapshot(true, true, "None", "Before");
        var atApply = Snapshot(true, true, "None", "Uploaded");
        if (name == "StaleHeadConflict") atApply = atApply with
        {
            PublicRefs = new Dictionary<string, string> { ["main"] = "C2", ["feature"] = "F0", ["other"] = "X0" },
            PublicHistory = [..OriginalHistory(), new("C2", ["C0"])],
            Generation = 8
        };
        var error = name switch
        {
            "AuthorizationDenied" => "unauthorized_project",
            "DomainDenied" => "candidate_domain_invalid",
            "FenceDenied" => "publication_in_progress",
            "StaleHeadConflict" => "head_changed",
            _ when verification != "equivalent" => "incompatible_schema",
            _ => null
        };
        var after = error is null ? Snapshot(true, true, "None", "Recovered") : atApply;
        var response = error is null ? Reply("None", "First") :
            new("Http", name == "AuthorizationDenied" ? 403 : 409, error, null, "None", false);

        var observations = new List<Phase0PublicationAdmissionEvent>
        {
            new("Authorization", name == "AuthorizationDenied" ? "denied" : "allowed")
        };
        if (name != "AuthorizationDenied")
        {
            var movedTarget = target != applyTarget;
            observations.Add(new("Verify", movedTarget ? "equivalent" : verification,
                new("A1", target, movedTarget ? "equivalent" : verification,
                    movedTarget ? [beforeRows[0], beforeRows[1] with { Title = "published", Amount = 2.25m }] : currentProjected)));
            observations.Add(new("Fence", name == "FenceDenied" ? "denied" : "allowed"));
            if (name != "FenceDenied")
            {
                if (movedTarget) observations.Add(new("Verify", verification, new("A1", applyTarget, verification, currentProjected)));
                if (verification == "equivalent")
                {
                    observations.Add(new("Epoch", "allowed"));
                    observations.Add(new("ExpectedHead", name == "StaleHeadConflict" ? "denied" : "allowed"));
                    if (name != "StaleHeadConflict")
                        observations.Add(new("Domain", name == "DomainDenied" ? "denied" : "allowed"));
                }

                if (error is null)
                {
                    observations.Add(new("CommitAuthorization", "allowed"));
                    observations.Add(new("MoveRef", "main"));
                    observations.Add(new("PersistReceipt", "generation"));
                }
            }
        }

        var final = error is null
            ? new Phase0PublicationStoredState(applyTarget with { Head = "A1" }, projected, projected)
            : new Phase0PublicationStoredState(applyTarget, applyRows, applyRows);
        return new(request, candidate, before, atApply, after,
            new(target, beforeRows, beforeRows), new(applyTarget, applyRows, applyRows), final, response, observations);
    }

    /// <summary>Accepts the independently typed immutable original and the separately staged lossy alignment.</summary>
    [Fact]
    public void CorrectLossyAlignedPublicationIsRefusedWithoutMutation()
    {
        var (publication, expected) = LossyAlignedPrecisionScript();
        var (sample, observed) = LossyAlignedPrecisionScript();
        Phase0RemotePublicationContract.AssertLossyAlignedPublication(new MixedVersionProbe(sample), publication, expected, observed);
    }

    /// <summary>Rejects a single corrupted ancestry, stored value or unrelated retained field.</summary>
    /// <param name="fault">The independently observed field to modify.</param>
    [Theory]
    [InlineData("SourceLabel")]
    [InlineData("AlignmentLabel")]
    [InlineData("StageLabel")]
    [InlineData("RawParent")]
    [InlineData("AlignmentParent")]
    [InlineData("StagedAlignmentParent")]
    [InlineData("StagedTargetParent")]
    [InlineData("OriginalRounded")]
    [InlineData("AlignmentUnrounded")]
    [InlineData("StageUnrounded")]
    [InlineData("StageUnrelated")]
    public void WrongLossyAlignmentObservationIsRejected(string fault)
    {
        var (publication, expected) = LossyAlignedPrecisionScript();
        var (sample, observed) = LossyAlignedPrecisionScript();
        observed = fault switch
        {
            "SourceLabel" => observed with { SourceHead = "B1" },
            "AlignmentLabel" => observed with { AlignmentHead = "A1" },
            "StageLabel" => observed with { StagedHead = "A1" },
            "RawParent" => observed with { History = ChangedParents("A1", ["C0"]) },
            "AlignmentParent" => observed with { History = ChangedParents("B1", ["C0"]) },
            "StagedAlignmentParent" => observed with { History = ChangedParents("M2", ["C0", "A1"]) },
            "StagedTargetParent" => observed with { History = ChangedParents("M2", ["root", "B1"]) },
            "OriginalRounded" => observed with { SourceRows = [observed.SourceRows[0], observed.SourceRows[1] with { Amount = 2.26m }] },
            "AlignmentUnrounded" => observed with { AlignedRows = [observed.AlignedRows[0], observed.AlignedRows[1] with { Amount = 2.257m }] },
            "StageUnrounded" => observed with { StagedRows = [observed.StagedRows[0], observed.StagedRows[1] with { Amount = 2.257m }] },
            "StageUnrelated" => observed with { StagedRows = [observed.StagedRows[0] with { Title = "unexpected" }, observed.StagedRows[1]] },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            Phase0RemotePublicationContract.AssertLossyAlignedPublication(new MixedVersionProbe(sample), publication, expected, observed));

        Phase0HistoryPoint[] ChangedParents(string head, string[] parents) =>
            observed.History.Select(point => point.Hash == head ? point with { Parents = parents } : point).ToArray();
    }

    /// <summary>Freezes an independently reconciled precision loss and the exact unchanged data it must protect.</summary>
    private static (Phase0MixedPublicationExpectation, Phase0AlignedPublicationObservation) LossyAlignedPrecisionScript()
    {
        var original = MixedVersionScript("PhysicalPrecisionLoss");
        var request = original.Request with { CandidateHead = "M2" };
        var before = original.Before with
        {
            SourceHistory = [new("root", []), new("A1", ["root"])],
            PublicHistory = [new("root", []), new("C0", ["root"])],
            Intent = request
        };
        var unchanged = before with { UploadHead = "M2", RecoveryRoots = ["M2"] };
        var publication = original with { Request = request, Before = before, AtApply = unchanged, After = unchanged };
        var raw = publication.Candidate.Rows;
        var aligned = new[] { raw[0], raw[1] with { Amount = 2.26m } };
        return (publication, new("A1", "B1", "M2",
            [new("root", []), new("C0", ["root"]), new("A1", ["root"]), new("B1", ["A1"]), new("M2", ["C0", "B1"])],
            raw, aligned, aligned));
    }

    /// <summary>Gets the approved publication interruption boundaries.</summary>
    public static IEnumerable<object[]> MixedLifecycleCases =>
        new[] { "DropReply", "BeforeRef", "AfterRef", "AfterReceipt" }.Select(fault => new object[] { fault });

    /// <summary>Accepts four independently fixed two-parent interruption and recovery transcripts.</summary>
    /// <param name="fault">The approved fault boundary.</param>
    [Theory, MemberData(nameof(MixedLifecycleCases))]
    public void CorrectMixedVersionLifecyclePasses(string fault)
    {
        var expected = MixedLifecycleScript(fault);
        Phase0RemotePublicationContract.AssertMixedVersionPublicationLifecycle(new MixedLifecycleProbe(MixedLifecycleScript(fault)), expected);
    }

    /// <summary>Rejects each individually corrupted interruption, ancestry, durable or wire observation.</summary>
    /// <param name="fault">The approved fault boundary.</param>
    [Theory, MemberData(nameof(MixedLifecycleCases))]
    public void WrongMixedVersionLifecycleObservationsAreRejected(string fault)
    {
        var expected = MixedLifecycleScript(fault);
        string[] controls =
        [
            "FirstKind", "FirstStatus", "FirstCode", "FirstReceipt", "FaultBoundary", "Termination",
            "AttemptedHead", "AttemptedGeneration", "AttemptedReceipt", "EarlySenderCompletion", "RestartedGeneration",
            "RestartedProcess", "MissingIncomingParent", "UnexpectedParent", "RecoveredTypedValue",
            "RecoveredCode", "RecoveredReceipt", "RetriedReceipt", "RetriedGeneration", "ReopenedProcess",
            "ConflictStatus", "ConflictCode", "ConflictMutatesRef", "UnexpectedAdmissionMove"
        ];
        Assert.Equal(24, controls.Distinct(StringComparer.Ordinal).Count());
        foreach (var control in controls)
        {
            var probe = new MixedLifecycleProbe(MixedLifecycleScript(fault), control);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
                Phase0RemotePublicationContract.AssertMixedVersionPublicationLifecycle(probe, expected));
            Assert.True(probe.Injected, control);
        }
    }

    /// <summary>Pins the expected native phase boundaries without using lifecycle assertion decisions.</summary>
    private static Phase0MixedPublicationLifecycleExpectation MixedLifecycleScript(string fault)
    {
        var nominal = SenderReconciledScript();
        var afterRef = fault != "BeforeRef";
        var completed = fault is "DropReply" or "AfterReceipt";
        var interrupted = (afterRef ? nominal.After : nominal.AtApply) with
        {
            Generation = completed ? 13 : 7,
            IntentCompleted = false,
            Receipts = completed ? nominal.After.Receipts : []
        };
        var admission = nominal.Admission.Take(fault switch { "BeforeRef" => 7, "AfterRef" => 8, _ => 9 }).ToArray();
        return new(nominal, fault, interrupted, afterRef ? nominal.AfterStorage : nominal.AtApplyStorage, admission, "A1");
    }

    /// <summary>Plays the scripted Windows two-parent lifecycle with one optional observation corruption.</summary>
    private sealed class MixedLifecycleProbe(Phase0MixedPublicationLifecycleExpectation script, string? mutation = null)
        : IPhase0MixedVersionPublicationProbe
    {
        private int restarts;
        public bool Injected { get; private set; }

        private bool Active(string key)
        {
            if (mutation != key) return false;
            Injected = true;
            return true;
        }

        public void Prepare(bool sourceDirty, bool hubDirty) => Assert.True(sourceDirty && hubDirty);

        public Phase0PublicationCandidate ReadCandidate() => script.Nominal.Candidate;

        public Phase0RemotePublicationState Read(string checkpoint)
        {
            var nominal = script.Nominal;
            var state = checkpoint switch
            {
                "Before" => nominal.Before,
                "Uploaded" or "AtApply" => nominal.AtApply,
                "Attempted" or "Restarted" => script.Interrupted,
                "Recovered" or "Retried" or "Reopened" or "Conflict" => nominal.After,
                _ => throw new InvalidOperationException(checkpoint)
            };
            if (checkpoint == "Attempted")
            {
                if (Active("AttemptedHead")) return ChangedRef(state);
                if (Active("AttemptedGeneration")) return state with { Generation = state.Generation + 1 };
                if (Active("AttemptedReceipt")) return state with { Receipts = state.Receipts.Count == 0 ? nominal.After.Receipts : [] };
                if (Active("EarlySenderCompletion")) return state with { IntentCompleted = true };
            }
            if (checkpoint == "Restarted" && Active("RestartedGeneration")) return state with { Generation = state.Generation + 1 };
            if (checkpoint == "Recovered")
            {
                if (Active("MissingIncomingParent")) return ChangedParents(state, ["C0"]);
                if (Active("UnexpectedParent")) return ChangedParents(state, ["C0", "A1", "wrong"]);
            }
            if (checkpoint == "Retried" && Active("RetriedGeneration")) return state with { Generation = state.Generation + 1 };
            if (checkpoint == "Conflict" && Active("ConflictMutatesRef")) return ChangedRef(state);
            return state;
        }

        public Phase0PublicationStoredState ReadStorage(string checkpoint)
        {
            var nominal = script.Nominal;
            var storage = checkpoint switch
            {
                "Before" or "Uploaded" => nominal.BeforeStorage,
                "AtApply" => nominal.AtApplyStorage,
                "Attempted" or "Restarted" => script.InterruptedStorage,
                _ => nominal.AfterStorage
            };
            if (checkpoint != "Recovered" || !Active("RecoveredTypedValue")) return storage;
            return storage with { CommittedRows = [storage.CommittedRows[0], storage.CommittedRows[1] with { Amount = 0.001m }] };
        }

        public IReadOnlyList<Phase0PublicationAdmissionEvent> ReadAdmission() =>
            Active("UnexpectedAdmissionMove") ? [..script.InterruptedAdmission, new("MoveRef", "wrong")] : script.InterruptedAdmission;

        public void Upload(Phase0PublicationRequest request) => Assert.Equal(script.Nominal.Request, request);

        public Phase0PublicationReply Publish(Phase0PublicationRequest request, string fault)
        {
            var nominal = script.Nominal;
            if (fault != "None")
            {
                Assert.Equal(nominal.Request, request);
                Assert.Equal(script.Fault, fault);
                return new(Active("FirstKind") ? "Http" : "TransportFailure", Active("FirstStatus") ? 200 : null,
                    Active("FirstCode") ? "head_changed" : null, Active("FirstReceipt") ? nominal.Reply.Receipt : null,
                    Active("FaultBoundary") ? "wrong" : script.Fault, Active("Termination") == (fault == "DropReply"));
            }
            if (request.CandidateHead == script.ConflictingCandidateHead)
            {
                Assert.Equal(nominal.Request with { CandidateHead = script.ConflictingCandidateHead }, request);
                return new("Http", Active("ConflictStatus") ? 200 : 409,
                    Active("ConflictCode") ? "head_changed" : "request_id_conflict", null, "None", false);
            }
            Assert.Equal(nominal.Request, request);
            return Active("RetriedReceipt") ? DifferentReceipt(nominal.Reply) : nominal.Reply;
        }

        public Phase0PublicationRestart Restart()
        {
            var old = 400 + restarts++;
            var same = Active(restarts == 1 ? "RestartedProcess" : "ReopenedProcess");
            return new(old, same ? old : old + 1, true, true);
        }

        public Phase0PublicationReply Recover(Phase0PublicationRequest request)
        {
            Assert.Equal(script.Nominal.Request, request);
            var reply = script.Nominal.Reply;
            if (Active("RecoveredCode")) return reply with { Code = "incompatible_schema" };
            return Active("RecoveredReceipt") ? DifferentReceipt(reply) : reply;
        }

        private static Phase0RemotePublicationState ChangedRef(Phase0RemotePublicationState state) =>
            state with { PublicRefs = new Dictionary<string, string>(state.PublicRefs) { ["main"] = "wrong" } };

        private static Phase0RemotePublicationState ChangedParents(Phase0RemotePublicationState state, string[] parents) =>
            state with
            {
                PublicHistory = state.PublicHistory.Select(point => point.Hash == "M1" ? point with { Parents = parents } : point).ToArray()
            };

        private static Phase0PublicationReply DifferentReceipt(Phase0PublicationReply reply) =>
            reply with { Receipt = reply.Receipt! with { Id = "different-receipt-id" } };
    }

    /// <summary>Lists single-field negatives for every checkpoint and verification, plus forbidden live effects.</summary>
    private static IEnumerable<string> MixedFaults(Phase0MixedPublicationExpectation sample, string[] checkpoints)
    {
        foreach (var name in checkpoints)
        foreach (var field in new[] { "Version", "Schema", "Head", "Id", "Relationship", "Title", "Amount", "Default", "NullableShape",
                     "Annotation", "Unrelated", "ExtraRow", "Working", "Migration", "Binary", "Ref", "History", "Generation", "Receipt", "Intent",
                     "SourceDraft", "HubDraft", "Force" })
            yield return $"{name}:{field}";
        foreach (var field in new[] { "Candidate:Head", "Candidate:Version", "Candidate:Operation", "Candidate:Assignment", "Candidate:Column", "Candidate:Missing",
                     "Push:Status", "Push:Code", "Push:Receipt", "Retry:Receipt", "Restart:Process",
                     "Trace:Missing", "Trace:Order", "Trace:LiveWrite", "Trace:Migration", "Trace:Binary" })
            yield return field;
        for (var i = 0; i < sample.Admission.Count; i++)
        {
            yield return $"Trace:{i}:Kind";
            yield return $"Trace:{i}:Outcome";
            if (sample.Admission[i].Compatibility is not { } compatibility) continue;
            foreach (var field in new[] { "Binding", "CheckHead", "CheckSchema", "Version", "Result", "Projection" })
                yield return $"Trace:{i}:{field}";
            if (compatibility.ProjectedRows is not null) yield return $"Trace:{i}:StoredValue";
        }
    }

    /// <summary>Plays a test-owned observation script and corrupts one selected observation on demand.</summary>
    private sealed class MixedVersionProbe(Phase0MixedPublicationExpectation script, string? fault = null) : IPhase0MixedVersionPublicationProbe
    {
        public bool Injected { get; private set; }

        private bool Active(string key)
        {
            if (fault != key) return false;
            Injected = true;
            return true;
        }

        public void Prepare(bool sourceDirty, bool hubDirty) => Assert.True(sourceDirty && hubDirty);

        public Phase0PublicationCandidate? ReadCandidate()
        {
            if (Active("Candidate:Missing")) return null;
            if (Active("Candidate:Head")) return script.Candidate with { Head = "C0" };
            if (Active("Candidate:Version")) return script.Candidate with { SchemaVersion = 777 };
            if (Active("Candidate:Operation"))
            {
                var changes = script.Candidate.Changes.ToArray();
                changes[0] = changes[0] with { Kind = "Delete" };
                return script.Candidate with { Changes = changes };
            }
            if (Active("Candidate:Assignment"))
            {
                var changes = script.Candidate.Changes.ToArray();
                changes[^1] = changes[^1] with { AssignedFields = [..changes[^1].AssignedFields, "StoredRank"] };
                return script.Candidate with { Changes = changes };
            }
            if (Active("Candidate:Column")) return script.Candidate with { Rows = script.Candidate.Rows.Skip(1).ToArray() };
            return script.Candidate;
        }

        public Phase0RemotePublicationState Read(string checkpoint)
        {
            var state = checkpoint switch
            {
                "Before" => script.Before,
                "Uploaded" => script.Before with
                {
                    UploadHead = script.Request.CandidateHead, RecoveryRoots = [script.Request.CandidateHead]
                },
                "AtApply" => script.AtApply,
                "Attempted" or "Reopened" or "Retried" => script.After,
                _ => throw new InvalidOperationException(checkpoint)
            };
            if (checkpoint == "Attempted")
            {
                if (Active("IncomingParentMissing")) return WithReconciledParents(state, ["C0"]);
                if (Active("IncomingParentReplaced")) return WithReconciledParents(state, ["C0", "wrong"]);
                if (Active("UnexpectedThirdParent")) return WithReconciledParents(state, ["C0", "A1", "wrong"]);
                if (Active("RawIncomingPublished"))
                    return state with { PublicRefs = new Dictionary<string, string>(state.PublicRefs) { ["main"] = "A1" } };
            }
            if (Active(checkpoint + ":Ref")) return state with { PublicRefs = new Dictionary<string, string>(state.PublicRefs) { ["other"] = "wrong" } };
            if (Active(checkpoint + ":History")) return state with { PublicHistory = [new("invented", [])] };
            if (Active(checkpoint + ":Generation")) return state with { Generation = state.Generation + 1 };
            if (Active(checkpoint + ":Receipt")) return state with { Receipts = state.Receipts.Count == 0 ? [Receipt()] : [] };
            if (Active(checkpoint + ":Intent")) return state with { Intent = state.Intent with { Branch = "wrong" } };
            if (Active(checkpoint + ":SourceDraft")) return state with { SourceWorkingTitle = "lost" };
            if (Active(checkpoint + ":HubDraft")) return state with { HubWorkingTitle = "lost" };
            if (Active(checkpoint + ":Force")) return state with { ForceUpdates = 1 };
            return state;
        }

        /// <summary>Changes only the observed published merge commit's immediate-parent set.</summary>
        private static Phase0RemotePublicationState WithReconciledParents(Phase0RemotePublicationState state, string[] parents) =>
            state with
            {
                PublicHistory = state.PublicHistory.Select(point => point.Hash == "M1" ? point with { Parents = parents } : point).ToArray()
            };

        public Phase0PublicationStoredState ReadStorage(string checkpoint)
        {
            var state = checkpoint switch
            {
                "Before" or "Uploaded" => script.BeforeStorage,
                "AtApply" => script.AtApplyStorage,
                "Attempted" or "Reopened" or "Retried" => script.AfterStorage,
                _ => throw new InvalidOperationException(checkpoint)
            };
            if (Active(checkpoint + ":Version")) return state with { Target = state.Target with { Version = 777 } };
            if (Active(checkpoint + ":Schema")) return state with { Target = state.Target with { SchemaFingerprint = "wrong" } };
            if (Active(checkpoint + ":Head")) return state with { Target = state.Target with { Head = "wrong" } };
            if (Active(checkpoint + ":Migration")) return state with { SchemaMigrations = 1 };
            if (Active(checkpoint + ":Binary")) return state with { BinaryReplacements = 1 };
            if (Active(checkpoint + ":Working")) return state with { WorkingRows = [] };
            if (Active(checkpoint + ":ExtraRow")) return state with { CommittedRows = [..state.CommittedRows, new(4, null, "extra", 0m, 7, false, null)] };
            var rows = state.CommittedRows.ToArray();
            if (Active(checkpoint + ":Unrelated")) rows[0] = rows[0] with { Title = "lost" };
            rows[1] = fault?.StartsWith(checkpoint + ":", StringComparison.Ordinal) == true
                ? CorruptRow(checkpoint, rows[1])
                : rows[1];
            return state with { CommittedRows = rows };
        }

        /// <summary>Changes exactly one typed field without changing the selected checkpoint.</summary>
        private Phase0PublicationStoredRow CorruptRow(string checkpoint, Phase0PublicationStoredRow row)
        {
            if (Active(checkpoint + ":Id")) return row with { Id = 777 };
            if (Active(checkpoint + ":Relationship")) return row with { ParentId = null };
            if (Active(checkpoint + ":Title")) return row with { Title = "wrong" };
            if (Active(checkpoint + ":Amount")) return row with { Amount = row.Amount + 0.001m };
            if (Active(checkpoint + ":Default")) return row with { StoredRank = 26 };
            if (Active(checkpoint + ":NullableShape")) return row with { HasAnnotationColumn = !row.HasAnnotationColumn };
            if (Active(checkpoint + ":Annotation")) return row with { Annotation = "wrong" };
            return row;
        }

        public void Upload(Phase0PublicationRequest request) => Assert.Equal(script.Request, request);

        public Phase0PublicationReply Publish(Phase0PublicationRequest request, string faultBoundary)
        {
            Assert.Equal(script.Request, request);
            Assert.Equal("None", faultBoundary);
            if (Active("Push:Status")) return script.Reply with { Status = 418 };
            if (Active("Push:Code"))
                return script.Reply with { Code = script.Reply.Code == "head_changed" ? "published_head_conflict" : "wrong" };
            if (Active("Push:Receipt")) return script.Reply with { Receipt = script.Reply.Receipt is null ? Receipt() : null };
            return script.Reply;
        }

        public Phase0PublicationRestart Restart() => new(15, Active("Restart:Process") ? 15 : 16, true, true);

        public Phase0PublicationReply Recover(Phase0PublicationRequest request)
        {
            Assert.Equal(script.Request, request);
            return Active("Retry:Receipt")
                ? script.Reply with { Receipt = script.Reply.Receipt is null ? Receipt() : null }
                : script.Reply;
        }

        public IReadOnlyList<Phase0PublicationAdmissionEvent>? ReadAdmission()
        {
            if (Active("Trace:Missing")) return null;
            if (Active("Trace:Order"))
                return script.Admission.Count == 1 ? [] : script.Admission.Reverse().ToArray();
            if (Active("Trace:LiveWrite")) return [..script.Admission, new("LiveWrite", "touched")];
            if (Active("Trace:Migration")) return [..script.Admission, new("MigrateSchema", "invoked")];
            if (Active("Trace:Binary")) return [..script.Admission, new("ReplaceBinary", "invoked")];
            return script.Admission.Select(CorruptEvent).ToArray();
        }

        /// <summary>Changes one compatibility outcome, exact target, or checked projection.</summary>
        private Phase0PublicationAdmissionEvent CorruptEvent(Phase0PublicationAdmissionEvent observed, int index)
        {
            var prefix = $"Trace:{index}:";
            if (Active(prefix + "Kind")) return observed with { Kind = "wrong" };
            if (Active(prefix + "Outcome")) return observed with { Outcome = "wrong" };
            if (observed.Compatibility is not { } check) return observed;
            var changed = check;
            if (Active(prefix + "Binding")) changed = check with { CandidateHead = "wrong" };
            if (Active(prefix + "CheckHead")) changed = check with { Target = check.Target with { Head = "wrong" } };
            if (Active(prefix + "CheckSchema")) changed = check with { Target = check.Target with { SchemaFingerprint = "wrong" } };
            if (Active(prefix + "Version")) changed = check with { Target = check.Target with { Version = 777 } };
            if (Active(prefix + "Result")) changed = check with { Result = "wrong" };
            if (Active(prefix + "Projection")) changed = check with { ProjectedRows = check.ProjectedRows is null ? [] : null };
            if (Active(prefix + "StoredValue"))
                changed = check with { ProjectedRows = [..check.ProjectedRows!.SkipLast(1), check.ProjectedRows![^1] with { Amount = 99m }] };
            return observed with { Compatibility = changed };
        }
    }
}
