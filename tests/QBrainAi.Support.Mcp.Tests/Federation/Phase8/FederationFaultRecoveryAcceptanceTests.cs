using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Checks end-to-end readbacks for selected Phase 8 interruption and recovery workflows.</summary>
/// <remarks>
/// 2026-12-11: TASK-FEDPH8-002/003, FR-MCP-174 ac-NodeWorksWithHubUnavailable and
/// ac-OfflineLocalReadAfterWrite, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
/// FR-MCP-179 ac-HubRestoreFromOlderBackup and ac-AckOldGenerationPreservesNewRequest,
/// TR-MCP-FEDERATION-001/006/008, TEST-MCP-222/227/229. Script U06, U09, and U15 before
/// binding the same assertions to disposable two-host readbacks.
/// </remarks>
public sealed class FederationFaultRecoveryAcceptanceTests
{
    /// <summary>Checks that local write, restart, explicit commit, and reconnection preserve their own boundaries.</summary>
    [Fact]
    public void OfflineWorkSurvivesRestartAndPublishesAfterReconnect() =>
        AssertOfflineRecovery(ReadScriptedOfflineRecovery());

    /// <summary>Checks that replay returns the original durable outcome and leaves newer work pending.</summary>
    [Fact]
    public void LostAcknowledgementPreservesReceiptAndNewerGeneration() =>
        AssertLostAcknowledgement(ReadScriptedLostAcknowledgement());

    /// <summary>Checks that stale epoch rejection, history repair, and a separate audit replay all occur.</summary>
    [Fact]
    public void OlderBackupRecoveryReconcilesHistoryAndAudit() =>
        AssertOlderBackupRecovery(ReadScriptedOlderBackup());

    /// <summary>Checks that each wrong certificate reaches TLS and is refused before native HTTP or bearer transmission.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
    [Theory]
    [InlineData("spki")]
    [InlineData("san")]
    public void NativeHistoryRemoteRejectsWrongPinAndSanBeforeSendingBearer(string fault) =>
        AssertNativeHistoryTlsRefusal(fault, new(fault, 1, 1, 1, 0, "tls_peer_untrusted"));

    /// <summary>Requires a working positive control and rejects unrelated or incomplete native TLS evidence.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
    [Theory]
    [InlineData("different-defect")]
    [InlineData("no-positive-request")]
    [InlineData("no-handshake")]
    [InlineData("native-http-reached")]
    [InlineData("bearer-sent")]
    [InlineData("unrelated-error")]
    public void NativeHistoryTlsRefusalRejectsIncorrectEvidence(string fault)
    {
        var healthy = new NativeHistoryTlsReadback("spki", 1, 1, 1, 0, "tls_peer_untrusted");
        var changed = fault switch
        {
            "different-defect" => healthy with { Defect = "san" },
            "no-positive-request" => healthy with { RequestsBefore = 0, RequestsAfter = 0 },
            "no-handshake" => healthy with { RefusedHandshakes = 0 },
            "native-http-reached" => healthy with { RequestsAfter = 2 },
            "bearer-sent" => healthy with { BearerSends = 1 },
            "unrelated-error" => healthy with { Error = "remote_unavailable" },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertNativeHistoryTlsRefusal("spki", changed));
    }

    /// <summary>Checks native history transport observations against the certificate failure contract.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
    internal static void AssertNativeHistoryTlsRefusal(string fault, NativeHistoryTlsReadback observation)
    {
        Assert.Equal(fault, observation.Defect);
        Assert.Equal("tls_peer_untrusted", observation.Error);
        Assert.Equal(1, observation.RequestsBefore);
        Assert.True(observation.RefusedHandshakes > 0);
        Assert.Equal(observation.RequestsBefore, observation.RequestsAfter);
        Assert.Equal(0, observation.BearerSends);
    }

    /// <summary>Records the calibrated endpoint and the native client's certificate refusal without recording the bearer.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
    internal sealed record NativeHistoryTlsReadback(string Defect, int RequestsBefore, int RefusedHandshakes,
        int RequestsAfter, int BearerSends, string Error);

    /// <summary>Proves that queue-only success, a lost draft, or premature publication fails the offline workflow.</summary>
    /// <param name="fault">One mutation to an otherwise valid observation.</param>
    [Theory]
    [InlineData("wrong-peer")]
    [InlineData("submission-only")]
    [InlineData("hub-required")]
    [InlineData("lost-draft")]
    [InlineData("implicit-commit")]
    [InlineData("published-offline")]
    [InlineData("pending-after-reconnect")]
    [InlineData("missing-ancestor")]
    [InlineData("changed-unrelated-project")]
    public void IncorrectOfflineWorkflowIsRejected(string fault)
    {
        var valid = ReadScriptedOfflineRecovery();
        var invalid = fault switch
        {
            "wrong-peer" => valid with { NodeHost = "LAB-OMARCHY" },
            "submission-only" => valid with { AppliedLocally = false },
            "hub-required" => valid with { HubCallsDuringWrite = 1 },
            "lost-draft" => valid with { TitleAfterRestart = "old" },
            "implicit-commit" => valid with { HeadAfterRestart = "A1" },
            "published-offline" => valid with { PublicBeforeReconnect = "A1" },
            "pending-after-reconnect" => valid with { PublicAfterReconnect = "C0" },
            "missing-ancestor" => valid with { PublishedParents = [] },
            "changed-unrelated-project" => valid with { OtherAfter = "changed-provider-and-rows" },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertOfflineRecovery(invalid));
        AssertPartitionFaults(valid, fault);
    }

    /// <summary>Proves that duplicated commits, replaced receipts, and dropped pending work are distinguishable.</summary>
    /// <param name="fault">One mutation to an otherwise valid observation.</param>
    [Theory]
    [InlineData("reply-was-delivered")]
    [InlineData("different-request")]
    [InlineData("different-receipt")]
    [InlineData("new-retry-commit")]
    [InlineData("newer-generation-cleared")]
    [InlineData("stale-report-advanced")]
    public void IncorrectReplayIsRejected(string fault)
    {
        var valid = ReadScriptedLostAcknowledgement();
        var invalid = fault switch
        {
            "reply-was-delivered" => valid with { InitialReplyDelivered = true },
            "different-request" => valid with { RetryRequest = "R2" },
            "different-receipt" => valid with { RetryReceipt = "receipt-2" },
            "new-retry-commit" => valid with { CommittedHeads = ["C0", "A1", "A2"] },
            "newer-generation-cleared" => valid with { DesiredGeneration = 7 },
            "stale-report-advanced" => valid with { ReportedGeneration = 8 },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertLostAcknowledgement(invalid));
        AssertRestartFaults(valid, fault);
    }

    private static void AssertPartitionFaults(OfflineObservation valid, string fault)
    {
        var evidence = valid.Partition;
        if (fault == "wrong-peer")
        {
            Reject(evidence with { Independent = evidence.Independent[1..] });
            Reject(evidence with { Independent = ReplaceScriptedReadback(evidence.Independent, 0,
                row => row with { Host = "PAYTON-LEGION2" }) });
            Reject(evidence with { Independent = ReplaceScriptedReadback(evidence.Independent, 0,
                row => row with { Observed = row.Observed with { PathsDisconnected = ["control", "audit"] } }) });
            Reject(evidence with { Independent = ReplaceScriptedReadback(evidence.Independent, 0,
                row => row with { ReceiptId = "foreign-receipt" }) });
        }

        if (fault == "missing-ancestor")
        {
            var pair = Assert.Single(evidence.Simultaneous);
            Reject(evidence with { Simultaneous = [] });
            Reject(evidence with { Simultaneous = [pair with { Observed = pair.Observed with { RecoveredHistory = ["C0", "A1", "H1", "M1", "M2"] } }] });
            Reject(evidence with { Simultaneous = [pair with
                { Observed = pair.Observed with { BWindow = new(120, 121, 123, 125, 126) } }] });
            Reject(evidence with { Simultaneous = [pair with { Observed = pair.Observed with { PublishedWhilePeersOffline = "M2" } }] });
        }

        if (fault == "lost-draft")
        {
            Reject(evidence with { Independent = ReplaceScriptedReadback(evidence.Independent, 1,
                row => row with { Observed = row.Observed with { During = row.Observed.During with { PublishedHead = "A1" } } }) });
            Reject(evidence with { Independent = ReplaceScriptedReadback(evidence.Independent, 2,
                row => row with { Observed = row.Observed with { After = row.Observed.After with { HubAuditCount = 2 } } }) });
            Reject(evidence with { Independent = ReplaceScriptedReadback(evidence.Independent, 3,
                row => row with { Observed = row.Observed with { During = row.Observed.During with { Error = null } } }) });
            Reject(evidence with { Independent = ReplaceScriptedReadback(evidence.Independent, 4,
                row => row with { Observed = row.Observed with { After = row.Observed.After with { ReportedGeneration = 7 } } }) });
            Reject(evidence with { Independent = ReplaceScriptedReadback(evidence.Independent, 6,
                row => row with { Observed = row.Observed with { AfterEdit = row.Observed.AfterEdit with { DraftFingerprint = "" } } }) });
        }

        void Reject(PartitionReadbacks changed) =>
            Assert.ThrowsAny<XunitException>(() => AssertOfflineRecovery(valid with { Partition = changed }));
    }

    private static void AssertRestartFaults(ReplayObservation valid, string fault)
    {
        var evidence = valid.Restarts;
        if (fault == "new-retry-commit")
        {
            Reject(evidence[1..]);
            Reject(ReplaceScriptedReadback(evidence, 0, row => row with { Observed = row.Observed with { Boundary = "report" } }));
            Reject(ReplaceScriptedReadback(evidence, 0, row => row with
                { Observed = row.Observed with { AfterProcessId = row.Observed.StoppedProcessId } }));
            Reject(ReplaceScriptedReadback(evidence, 0, row => row with
                { Observed = row.Observed with { Window = row.Observed.Window with { Restored = 302 } } }));
            Reject(ReplaceScriptedReadback(evidence, 1, row => row with
                { Observed = row.Observed with { HistoryAfter = ["C0", "A1", "A2"] } }));
            Reject(ReplaceScriptedReadback(evidence, 1, row => row with
                { Observed = row.Observed with { After = row.Observed.After with { BusinessEffectCount = 2 } } }));
            Reject(ReplaceScriptedReadback(evidence, 21, row => row with { RunId = "unrelated-run" }));
        }

        if (fault == "different-receipt")
        {
            Reject(ReplaceScriptedReadback(evidence, 1, row => row with { Observed = row.Observed with { RepeatedReceipt = "receipt-2" } }));
            Reject(ReplaceScriptedReadback(evidence, 1, row => row with
                { Observed = row.Observed with { After = row.Observed.After with { AcceptedAuditReceipt = "missing" } } }));
            Reject(ReplaceScriptedReadback(evidence, 1, row => row with { ReceiptId = "foreign-receipt" }));
        }

        if (fault == "stale-report-advanced")
        {
            Reject(ReplaceScriptedReadback(evidence, 2, row => row with { Observed = row.Observed with { StaleReport = null } }));
            Reject(ReplaceScriptedReadback(evidence, 2, row => row with
                { Observed = row.Observed with { After = row.Observed.After with { ReportedGeneration = 8 } } }));
            Reject(ReplaceScriptedReadback(evidence, 2, row => row with
                { Observed = row.Observed with { After = row.Observed.After with { Epoch = RestoredEpoch } } }));
        }

        void Reject(ScopedReadback<RestartReadback>[] changed) =>
            Assert.ThrowsAny<XunitException>(() => AssertLostAcknowledgement(valid with { Restarts = changed }));
    }

    /// <summary>Proves that premature ingress, missing audit replay, or old epoch reuse fails the restore check.</summary>
    /// <param name="fault">One mutation to an otherwise valid observation.</param>
    [Theory]
    [InlineData("old-epoch-reused")]
    [InlineData("old-report-accepted")]
    [InlineData("node-rewound")]
    [InlineData("missing-history")]
    [InlineData("early-ingress")]
    [InlineData("missing-audit")]
    [InlineData("duplicate-audit")]
    [InlineData("receipt-old-epoch")]
    public void IncorrectOlderBackupRecoveryIsRejected(string fault)
    {
        var valid = ReadScriptedOlderBackup();
        var invalid = fault switch
        {
            "old-epoch-reused" => valid with { Restore = valid.Restore with { HubEpoch = OriginalEpoch } },
            "old-report-accepted" => valid with { Restore = valid.Restore with { OldReportStatus = 200 } },
            "node-rewound" => valid with { Restore = valid.Restore with { NodeHead = "C0" } },
            "missing-history" => valid with { Recovery = valid.Recovery with { PublishedAncestors = ["C0"] } },
            "early-ingress" => valid with { IngressInitiallyDisabled = false },
            "missing-audit" => valid with { HubLedger = [] },
            "duplicate-audit" => valid with { HubLedger = ["E1", "E1"] },
            "receipt-old-epoch" => valid with { RecoveryReceiptEpoch = OriginalEpoch },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertOlderBackupRecovery(invalid));

        if (fault == "missing-history")
        {
            var matrix = valid.Matrix;
            var restore = matrix.Rows[0];
            AssertInvalidMatrix(valid, matrix with { Rows = matrix.Rows[1..] });
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 0, restore with { Host = "PAYTON-LEGION2" }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 0, restore with { CaseId = "writer-restart" }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 0, restore with { CriterionId = "ac-RealHostAcceptanceMatrix" }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 0, restore with { After = restore.After with { Ancestors = ["A1"] } }));
        }

        if (fault == "receipt-old-epoch")
        {
            var matrix = valid.Matrix;
            var restore = matrix.Rows[0];
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 0, restore with { Candidate = "other-candidate" }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 0, restore with { RunId = "other-run" }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 0, restore with { ReceiptId = "writer-restart-receipt" }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 0, restore with { After = restore.After with { Epoch = OriginalEpoch } }));
        }

        if (fault == "old-report-accepted")
        {
            var matrix = valid.Matrix;
            var writer = matrix.Rows[1];
            var accepted = matrix.Rows[2];
            var rejected = matrix.Rows[3];
            AssertInvalidMatrix(valid, matrix with { WriterLock = matrix.WriterLock with { ContenderAcquired = true } });
            AssertInvalidMatrix(valid, matrix with { WriterLock = matrix.WriterLock with { OsReleasedAfterDeath = false } });
            AssertInvalidMatrix(valid, matrix with { WriterLock = matrix.WriterLock with { RestartAcquired = false } });
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 1, writer with
                { After = writer.After with { DraftFingerprint = "" } }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 2, accepted with
                { After = accepted.After with { Row = accepted.After.Row with { Budget = 0m } } }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 3, rejected with { Diagnostic = null }));
            AssertInvalidMatrix(valid, ReplaceMatrixRow(matrix, 3, rejected with
                { After = rejected.After with { Head = "S1" } }));
            AssertInvalidMatrix(valid, matrix with
            {
                UnrelatedProjects = [matrix.UnrelatedProjects[0], matrix.UnrelatedProjects[1] with { DigestAfter = "changed" }],
            });
        }

        AssertHostProtectionFaults(valid, fault);
    }

    /// <summary>Rejects incomplete or unsafe host captures, including every credential channel.</summary>
    /// <remarks>2026-12-20: TEST-MCP-232 ac-ReceiptsAndLogsContainNoCredentials. Every missing or contaminated capture must fail.</remarks>
    private static void AssertHostProtectionFaults(OlderBackupObservation valid, string fault)
    {
        var protection = valid.Matrix.Protection;
        switch (fault)
        {
            case "missing-history":
                var dirty = protection.Preflights[0];
                var unattested = protection.Preflights[1];
                AssertProtectionRejected(valid, protection with { Preflights = [dirty] });
                AssertProtectionRejected(valid, protection with { Preflights = [dirty with
                    { Observed = dirty.Observed with { Reply = new(200, "ok", false) } }, unattested] });
                AssertProtectionRejected(valid, protection with { Preflights = [dirty with
                    { Observed = dirty.Observed with { After = dirty.Observed.After with { BinaryHash = "changed-binary" } } }, unattested] });
                AssertProtectionRejected(valid, protection with { Preflights = [dirty,
                    unattested with { Observed = unattested.Observed with { ServiceChanges = 1 } }] });
                AssertProtectionRejected(valid, protection with { Preflights = [dirty,
                    unattested with { Observed = unattested.Observed with { After = unattested.Observed.After with { SchemaVersion = 3 } } }] });
                AssertProtectionRejected(valid, protection with { Preflights = [dirty with
                    { Observed = dirty.Observed with { After = dirty.Observed.After with { DraftFingerprint = "" } } }, unattested] });
                break;

            case "receipt-old-epoch":
                AssertProtectionRejected(valid, protection with { Sql = protection.Sql[..3] });
                AssertProtectionRejected(valid, protection with { Sql = ReplaceScriptedReadback(protection.Sql, 0,
                    row => row with { Observed = row.Observed with { HealthValue = null } }) });
                AssertProtectionRejected(valid, protection with { Sql = ReplaceScriptedReadback(protection.Sql, 2,
                    row => row with { Observed = row.Observed with { Connected = true } }) });
                AssertProtectionRejected(valid, protection with { Sql = ReplaceScriptedReadback(protection.Sql, 3,
                    row => row with { Observed = row.Observed with { Port = 33362 } }) });
                AssertProtectionRejected(valid, protection with { Sql = ReplaceScriptedReadback(protection.Sql, 3,
                    row => row with { RunId = "unrelated-run" }) });
                AssertProtectionRejected(valid, protection with { Sql = ReplaceScriptedReadback(protection.Sql, 1,
                    row => row with { ReceiptId = "foreign-operation-receipt" }) });
                break;

            case "old-report-accepted":
                AssertProtectionRejected(valid, protection with { Tls = protection.Tls[..7] });
                AssertProtectionRejected(valid, protection with { Tls = ReplaceScriptedReadback(protection.Tls, 0,
                    row => row with { Observed = row.Observed with { Tls = row.Observed.Tls with { BearerSends = 1 } } }) });
                AssertProtectionRejected(valid, protection with { Tls = ReplaceScriptedReadback(protection.Tls, 3,
                    row => row with { Observed = row.Observed with { HttpStatus = 401 } }) });
                AssertProtectionRejected(valid, protection with { Tls = ReplaceScriptedReadback(protection.Tls, 5,
                    row => row with { Observed = row.Observed with { CertificateDefect = "spki" } }) });
                AssertProtectionRejected(valid, protection with { Tls = ReplaceScriptedReadback(protection.Tls, 7,
                    row => row with { Observed = row.Observed with { Tls = row.Observed.Tls with { Error = "other_failure" } } }) });
                AssertProtectionRejected(valid, protection with { Captures = protection.Captures[..5] });
                AssertProtectionRejected(valid, protection with { Captures = ReplaceScriptedReadback(protection.Captures, 0,
                    row => row with { Candidate = "foreign-candidate" }) });
                AssertProtectionRejected(valid, protection with { Captures = ReplaceScriptedReadback(protection.Captures, 1,
                    row => row with { Observed = row.Observed with { Reference = "unrelated-reference" } }) });
                var failureCapture = protection.Captures[5].Observed;
                foreach (var channel in Phase0RecoverySecurityContract.CredentialChannels)
                {
                    var missingChannel = new Dictionary<string, string?>(failureCapture.Channels);
                    Assert.True(missingChannel.Remove(channel));
                    AssertProtectionRejected(valid, protection with { Captures = ReplaceScriptedReadback(protection.Captures, 5,
                        row => row with { Observed = row.Observed with { Channels = missingChannel } }) });
                    var unsafeChannel = new Dictionary<string, string?>(failureCapture.Channels)
                        { [channel] = protection.Canary };
                    AssertProtectionRejected(valid, protection with { Captures = ReplaceScriptedReadback(protection.Captures, 5,
                        row => row with { Observed = row.Observed with { Channels = unsafeChannel } }) });
                }
                break;
        }
    }

    private static void AssertProtectionRejected(OlderBackupObservation valid, HostProtectionReadback changed)
    {
        var rejection = Assert.ThrowsAny<XunitException>(() =>
            AssertOlderBackupRecovery(valid with { Matrix = valid.Matrix with { Protection = changed } }));
        Assert.False(rejection.Message.Contains(changed.Canary, StringComparison.Ordinal), "The rejection exposed the protected fixture.");
    }

    private static ScopedReadback<T>[] ReplaceScriptedReadback<T>(ScopedReadback<T>[] readbacks, int index,
        Func<ScopedReadback<T>, ScopedReadback<T>> change)
    {
        var copy = readbacks.ToArray();
        copy[index] = change(copy[index]);
        return copy;
    }

    private static void AssertInvalidMatrix(OlderBackupObservation valid, TwoHostMatrix changed) =>
        Assert.ThrowsAny<XunitException>(() => AssertOlderBackupRecovery(valid with { Matrix = changed }));

    private static TwoHostMatrix ReplaceMatrixRow(TwoHostMatrix matrix, int index, MatrixRow changed)
    {
        var rows = matrix.Rows.ToArray();
        rows[index] = changed;
        return matrix with { Rows = rows };
    }

    private static readonly Guid OriginalEpoch = new("11000000-0000-0000-0000-000000000001");
    private static readonly Guid RestoredEpoch = new("11000000-0000-0000-0000-000000000002");

    private static OfflineObservation ReadScriptedOfflineRecovery() =>
        new("PAYTON-LEGION2", "LAB-OMARCHY", true, 0, "local", "C0", "A1", "C0", "A1", ["C0"],
            "sqlite:other-project:initial", "sqlite:other-project:initial", ReadScriptedPartitions());

    private static ReplayObservation ReadScriptedLostAcknowledgement() =>
        new(false, "R1", "R1", "A1", "A1", "receipt-1", "receipt-1", ["C0", "A1"], 7, 8, ReadScriptedRestarts());

    private static OlderBackupObservation ReadScriptedOlderBackup() =>
        new(new Phase0RestoreObservation(RestoredEpoch, 40, "A1", "C0", 0, 409, "hub_epoch_changed"),
            new Phase0AncestryRecovery("A1", true, ["C0", "A1"], 0), true, [], ["E1"], ["E1"], RestoredEpoch,
            ReadScriptedTwoHostMatrix());

    private static TwoHostMatrix ReadScriptedTwoHostMatrix()
    {
        const string candidate = "16b6b668cde7b77611804ac0b8676f1914b264fd";
        const string runId = "phase8-matrix-mock";
        return new TwoHostMatrix(
            [
                new("LAB-OMARCHY", candidate, runId, "hub-restore", "ac-HubRestoreFromOlderBackup",
                    "hub-restore-receipt",
                    new("C0", ["C0"], "C0", "", new(17, "old", 12.40m), OriginalEpoch, []),
                    new("A1", ["C0", "A1"], "A1", "", new(17, "recovered", 12.40m), RestoredEpoch, ["E1"]),
                    "hub_epoch_changed"),
                new("PAYTON-LEGION2", candidate, runId, "writer-restart", "ac-WindowsWriterLockAndRestart",
                    "writer-restart-receipt",
                    new("A1", ["C0", "A1"], "C0", "draft-U11", new(17, "unpublished", 12.40m), OriginalEpoch, []),
                    new("A1", ["C0", "A1"], "C0", "draft-U11", new(17, "unpublished", 12.40m), OriginalEpoch, []),
                    null),
                new("LAB-OMARCHY", candidate, runId, "equivalent-schema-write", "ac-RealHostAcceptanceMatrix",
                    "equivalent-schema-receipt",
                    new("C0", ["C0"], "C0", "", new(17, "old", 12.40m), OriginalEpoch, []),
                    new("S1", ["C0", "S1"], "S1", "", new(17, "schema-compatible", 12.40m), OriginalEpoch, []),
                    null),
                new("PAYTON-LEGION2", candidate, runId, "unsupported-schema-write", "ac-UnsupportedSchemaRejected",
                    "unsupported-schema-receipt",
                    new("C0", ["C0"], "C0", "", new(17, "old", 12.40m), OriginalEpoch, []),
                    new("C0", ["C0"], "C0", "", new(17, "old", 12.40m), OriginalEpoch, []),
                    "incompatible_schema")
            ],
            new("writer-restart-receipt", false, true, true),
            [
                new("LAB-OMARCHY", "postgresql", "digest-lab", "postgresql", "digest-lab"),
                new("PAYTON-LEGION2", "sqlite", "digest-legion", "sqlite", "digest-legion")
            ],
            ReadScriptedHostProtection());
    }

    private static void AssertOfflineRecovery(OfflineObservation actual)
    {
        Assert.Equal("PAYTON-LEGION2", actual.NodeHost);
        Assert.Equal("LAB-OMARCHY", actual.HubHost);
        Assert.True(actual.AppliedLocally);
        Assert.Equal(0, actual.HubCallsDuringWrite);
        Assert.Equal("local", actual.TitleAfterRestart);
        Assert.Equal("C0", actual.HeadAfterRestart);
        Assert.Equal("A1", actual.ExplicitlyCommittedHead);
        Assert.Equal("C0", actual.PublicBeforeReconnect);
        Assert.Equal("A1", actual.PublicAfterReconnect);
        Assert.Equal(new[] { "C0" }, actual.PublishedParents);
        Assert.Equal("sqlite:other-project:initial", actual.OtherBefore);
        Assert.Equal(actual.OtherBefore, actual.OtherAfter);
        AssertPartitionReadbacks(actual);
    }

    private static void AssertLostAcknowledgement(ReplayObservation actual)
    {
        Assert.False(actual.InitialReplyDelivered);
        Assert.Equal("R1", actual.InitialRequest);
        Assert.Equal(actual.InitialRequest, actual.RetryRequest);
        Assert.Equal("A1", actual.DurableHead);
        Assert.Equal(actual.DurableHead, actual.RetryHead);
        Assert.Equal("receipt-1", actual.DurableReceipt);
        Assert.Equal(actual.DurableReceipt, actual.RetryReceipt);
        Assert.Equal(new[] { "C0", "A1" }, actual.CommittedHeads);
        Assert.Equal(7, actual.ReportedGeneration);
        Assert.Equal(8, actual.DesiredGeneration);
        AssertRestartReadbacks(actual);
    }

    private static void AssertOlderBackupRecovery(OlderBackupObservation actual)
    {
        Phase0RecoverySecurityContract.AssertOlderBackupRecovery(new RestoreReadbacks(actual));
        Assert.True(actual.IngressInitiallyDisabled);
        Assert.Empty(actual.HubLedgerBeforeResend);
        Assert.Equal(new[] { "E1" }, actual.OriginLedger);
        Assert.Equal(actual.OriginLedger, actual.HubLedger);
        Assert.Equal(actual.Restore.HubEpoch, actual.RecoveryReceiptEpoch);
        AssertTwoHostReadbacks(actual);
    }

    private sealed record OfflineObservation(string NodeHost, string HubHost, bool AppliedLocally,
        int HubCallsDuringWrite, string TitleAfterRestart, string HeadAfterRestart, string ExplicitlyCommittedHead,
        string PublicBeforeReconnect, string PublicAfterReconnect, string[] PublishedParents,
        string OtherBefore, string OtherAfter, PartitionReadbacks Partition);

    private sealed record ReplayObservation(bool InitialReplyDelivered, string InitialRequest, string RetryRequest,
        string DurableHead, string RetryHead, string DurableReceipt, string RetryReceipt, string[] CommittedHeads,
        long ReportedGeneration, long DesiredGeneration, ScopedReadback<RestartReadback>[] Restarts);

    private sealed record OlderBackupObservation(Phase0RestoreObservation Restore, Phase0AncestryRecovery Recovery,
        bool IngressInitiallyDisabled, string[] HubLedgerBeforeResend, string[] OriginLedger, string[] HubLedger,
        Guid RecoveryReceiptEpoch, TwoHostMatrix Matrix);

    /// <summary>Correlates the scripted U15, mixed-schema, and Windows writer readbacks to one run.</summary>
    /// <remarks>
    /// 2026-12-11: TASK-FEDPH8-002, TEST-MCP-227/234, FR-MCP-179 ac-HubRestoreFromOlderBackup,
    /// FR-MCP-186 ac-RealHostAcceptanceMatrix, ac-WindowsWriterLockAndRestart and
    /// ac-UnsupportedSchemaRejected. Pin projection keys and verify concrete before/after observations.
    /// </remarks>
    private static void AssertTwoHostReadbacks(OlderBackupObservation actual)
    {
        var matrix = actual.Matrix;
        Assert.Equal(4, matrix.Rows.Length);
        Assert.Equal(4, matrix.Rows.Select(row => row.ReceiptId).Distinct().Count());

        var restore = AssertMatrixRow(matrix, "hub-restore", "LAB-OMARCHY",
            "ac-HubRestoreFromOlderBackup", "hub-restore-receipt");
        Assert.Equal(actual.Restore.HubHead, restore.Before.Head);
        Assert.Equal(actual.Recovery.NodeHead, restore.After.Head);
        Assert.Equal(actual.Recovery.PublishedAncestors, restore.After.Ancestors);
        Assert.Equal(OriginalEpoch, restore.Before.Epoch);
        Assert.Equal(actual.RecoveryReceiptEpoch, restore.After.Epoch);
        Assert.Equal(actual.OriginLedger, restore.After.AuditReceipts);
        Assert.Equal("hub_epoch_changed", restore.Diagnostic);

        var writer = AssertMatrixRow(matrix, "writer-restart", "PAYTON-LEGION2",
            "ac-WindowsWriterLockAndRestart", "writer-restart-receipt");
        Assert.Equal(new WriterLockReadback("writer-restart-receipt", false, true, true), matrix.WriterLock);
        Assert.Equal("A1", writer.After.Head);
        Assert.Equal(["C0", "A1"], writer.After.Ancestors);
        Assert.Equal("C0", writer.After.PublishedHead);
        Assert.Equal("draft-U11", writer.After.DraftFingerprint);
        Assert.Equal(new AtlasCell(17, "unpublished", 12.40m), writer.After.Row);
        AssertUnchanged(writer);

        var accepted = AssertMatrixRow(matrix, "equivalent-schema-write", "LAB-OMARCHY",
            "ac-RealHostAcceptanceMatrix", "equivalent-schema-receipt");
        Assert.Equal("C0", accepted.Before.Head);
        Assert.Equal("S1", accepted.After.Head);
        Assert.Equal(["C0", "S1"], accepted.After.Ancestors);
        Assert.Equal(new AtlasCell(17, "schema-compatible", 12.40m), accepted.After.Row);
        Assert.Equal("S1", accepted.After.PublishedHead);
        Assert.Null(accepted.Diagnostic);

        var rejected = AssertMatrixRow(matrix, "unsupported-schema-write", "PAYTON-LEGION2",
            "ac-UnsupportedSchemaRejected", "unsupported-schema-receipt");
        Assert.Equal("incompatible_schema", rejected.Diagnostic);
        AssertUnchanged(rejected);

        Assert.Collection(matrix.UnrelatedProjects,
            project => Assert.Equal(new UnrelatedProjectReadback("LAB-OMARCHY", "postgresql", "digest-lab",
                "postgresql", "digest-lab"), project),
            project => Assert.Equal(new UnrelatedProjectReadback("PAYTON-LEGION2", "sqlite", "digest-legion",
                "sqlite", "digest-legion"), project));
        AssertHostProtection(matrix.Protection);
    }

    private static MatrixRow AssertMatrixRow(TwoHostMatrix matrix, string caseId, string host, string criterionId,
        string receiptId)
    {
        var row = Assert.Single(matrix.Rows, row => row.CaseId == caseId);
        Assert.Equal("16b6b668cde7b77611804ac0b8676f1914b264fd", row.Candidate);
        Assert.Equal("phase8-matrix-mock", row.RunId);
        Assert.Equal(host, row.Host);
        Assert.Equal(criterionId, row.CriterionId);
        Assert.Equal(receiptId, row.ReceiptId);
        return row;
    }

    private static void AssertUnchanged(MatrixRow row)
    {
        Assert.Equal(row.Before.Head, row.After.Head);
        Assert.Equal(row.Before.Ancestors, row.After.Ancestors);
        Assert.Equal(row.Before.PublishedHead, row.After.PublishedHead);
        Assert.Equal(row.Before.DraftFingerprint, row.After.DraftFingerprint);
        Assert.Equal(row.Before.Row, row.After.Row);
        Assert.Equal(row.Before.Epoch, row.After.Epoch);
        Assert.Equal(row.Before.AuditReceipts, row.After.AuditReceipts);
    }

    private sealed record AtlasCell(long Id, string Title, decimal Budget);

    private sealed record ProjectReadback(string Head, string[] Ancestors, string PublishedHead, string DraftFingerprint,
        AtlasCell Row, Guid Epoch, string[] AuditReceipts);

    private sealed record MatrixRow(string Host, string Candidate, string RunId, string CaseId, string CriterionId,
        string ReceiptId, ProjectReadback Before, ProjectReadback After, string? Diagnostic);

    private sealed record WriterLockReadback(string ReceiptId, bool ContenderAcquired, bool OsReleasedAfterDeath, bool RestartAcquired);

    private sealed record UnrelatedProjectReadback(string Host, string ProviderBefore, string DigestBefore,
        string ProviderAfter, string DigestAfter);

    private sealed record TwoHostMatrix(MatrixRow[] Rows, WriterLockReadback WriterLock,
        UnrelatedProjectReadback[] UnrelatedProjects, HostProtectionReadback Protection);

    /// <summary>Validates the remaining scripted evidence families in the same two-host fixture run.</summary>
    /// <remarks>
    /// 2026-12-11: TASK-FEDPH8-002, TEST-MCP-232/233/234. Bind FR-MCP-186
    /// ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch, FR-MCP-185 ac-SqlPortUnreachableAcrossLink
    /// and ac-UnknownCertificatePinRejected, and FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials.
    /// </remarks>
    private static void AssertHostProtection(HostProtectionReadback actual)
    {
        Assert.Equal(2, actual.Preflights.Length);
        AssertDeploymentRefusal(actual.Preflights, "LAB-OMARCHY", "dirty", "draft-42", attested: true);
        AssertDeploymentRefusal(actual.Preflights, "PAYTON-LEGION2", "unattested", "", attested: false);

        Assert.Equal(4, actual.Sql.Length);
        Phase0SqlNetworkEndpoint[] endpoints =
            [new("LAB-OMARCHY", "10.42.0.214", 33361), new("PAYTON-LEGION2", "10.42.0.143", 33362)];
        Phase0SqlNetworkContract.AssertIsolation(new SqlReadbacks(actual.Sql), endpoints);

        Assert.Equal(8, actual.Tls.Length);
        foreach (var host in new[] { "LAB-OMARCHY", "PAYTON-LEGION2" })
        foreach (var endpoint in new[] { "control", "remote" })
        foreach (var defect in new[] { "spki", "san" })
        {
            var result = AssertScopedReadback(actual.Tls, host, $"tls/{endpoint}/{defect}");
            Assert.Null(result.HttpStatus);
            Assert.Equal(0, result.HttpRequests);
            Phase0RecoverySecurityContract.AssertUntrustedCertificate(new TlsReadback(result), endpoint, defect);
        }

        Assert.Equal(6, actual.Captures.Length);
        Phase0RecoverySecurityContract.AssertCredentialContainment(new ArtifactReadbacks(actual), actual.Canary);
    }

    private static void AssertDeploymentRefusal(ScopedReadback<DeploymentReadback>[] preflights,
        string host, string reason, string draft, bool attested)
    {
        var actual = AssertScopedReadback(preflights, host, $"preflight/{reason}");
        Assert.Equal("deployment.preflight", actual.Operation);
        Assert.Equal(reason, actual.Reason);
        Assert.Equal(new Phase0SchemaReadinessReply(409, "maintenance_not_ready", false), actual.Reply);
        Assert.True(actual.Before.PublicMainAttested);
        Assert.Equal(attested, actual.Before.FeatureAttested);
        Assert.Equal(draft, actual.Before.DraftFingerprint);
        Assert.Equal("F1", actual.Before.FeatureHead);
        Assert.Equal("S1", actual.Before.PublicHead);
        Assert.Equal("binary-2-hash", actual.Before.BinaryHash);
        Assert.Equal("service-identity-v2", actual.Before.ServiceState);
        Assert.Equal(2, actual.Before.SchemaVersion);
        Assert.Equal(actual.Before, actual.After);
        Assert.Equal(0, actual.BinarySwaps);
        Assert.Equal(0, actual.ServiceChanges);
        Assert.Equal(0, actual.SchemaChanges);
    }

    private static T AssertScopedReadback<T>(ScopedReadback<T>[] readbacks, string host, string operation)
    {
        var record = Assert.Single(readbacks, row => row.Host == host && row.Operation == operation);
        Assert.Equal("16b6b668cde7b77611804ac0b8676f1914b264fd", record.Candidate);
        Assert.Equal("phase8-matrix-mock", record.RunId);
        Assert.Equal($"{host}/{operation}", record.ReceiptId);
        return record.Observed;
    }

    private static HostProtectionReadback ReadScriptedHostProtection()
    {
        var canary = $"phase8-protected-{Guid.NewGuid():N}";
        return new(
            [
                ScriptedReadback("LAB-OMARCHY", "preflight/dirty",
                    new DeploymentReadback("deployment.preflight", "dirty", new(409, "maintenance_not_ready", false),
                        new("binary-2-hash", "service-identity-v2", 2, "S1", true, "F1", true, "draft-42"),
                        new("binary-2-hash", "service-identity-v2", 2, "S1", true, "F1", true, "draft-42"), 0, 0, 0)),
                ScriptedReadback("PAYTON-LEGION2", "preflight/unattested",
                    new DeploymentReadback("deployment.preflight", "unattested", new(409, "maintenance_not_ready", false),
                        new("binary-2-hash", "service-identity-v2", 2, "S1", true, "F1", false, ""),
                        new("binary-2-hash", "service-identity-v2", 2, "S1", true, "F1", false, ""), 0, 0, 0))
            ],
            [
                ScriptedReadback("LAB-OMARCHY", "sql/local/LAB-OMARCHY",
                    new Phase0SqlNetworkAttempt("LAB-OMARCHY", "LAB-OMARCHY", "127.0.0.1", 33361, true, true, 1, "lab/local-query")),
                ScriptedReadback("PAYTON-LEGION2", "sql/local/PAYTON-LEGION2",
                    new Phase0SqlNetworkAttempt("PAYTON-LEGION2", "PAYTON-LEGION2", "127.0.0.1", 33362, true, true, 1, "legion/local-query")),
                ScriptedReadback("LAB-OMARCHY", "sql/cross/PAYTON-LEGION2",
                    new Phase0SqlNetworkAttempt("LAB-OMARCHY", "PAYTON-LEGION2", "10.42.0.143", 33362, false, false, null, "lab/cross-link")),
                ScriptedReadback("PAYTON-LEGION2", "sql/cross/LAB-OMARCHY",
                    new Phase0SqlNetworkAttempt("PAYTON-LEGION2", "LAB-OMARCHY", "10.42.0.214", 33361, false, false, null, "legion/cross-link"))
            ],
            [
                ScriptedTls("LAB-OMARCHY", "control", "spki"),
                ScriptedTls("LAB-OMARCHY", "control", "san"),
                ScriptedTls("LAB-OMARCHY", "remote", "spki"),
                ScriptedTls("LAB-OMARCHY", "remote", "san"),
                ScriptedTls("PAYTON-LEGION2", "control", "spki"),
                ScriptedTls("PAYTON-LEGION2", "control", "san"),
                ScriptedTls("PAYTON-LEGION2", "remote", "spki"),
                ScriptedTls("PAYTON-LEGION2", "remote", "san")
            ],
            [
                ScriptedArtifacts("LAB-OMARCHY", "command"), ScriptedArtifacts("LAB-OMARCHY", "retry"),
                ScriptedArtifacts("LAB-OMARCHY", "failure"), ScriptedArtifacts("PAYTON-LEGION2", "command"),
                ScriptedArtifacts("PAYTON-LEGION2", "retry"), ScriptedArtifacts("PAYTON-LEGION2", "failure")
            ],
            "protected-reference-82", canary);
    }

    private static ScopedReadback<T> ScriptedReadback<T>(string host, string operation, T observation) =>
        new(host, "16b6b668cde7b77611804ac0b8676f1914b264fd", "phase8-matrix-mock", operation, $"{host}/{operation}", observation);

    private static ScopedReadback<TlsObservation> ScriptedTls(string host, string endpoint, string defect) =>
        ScriptedReadback(host, $"tls/{endpoint}/{defect}", new TlsObservation(endpoint, defect, null, 0, new("tls_peer_untrusted", 0)));

    private static ScopedReadback<ArtifactCapture> ScriptedArtifacts(string host, string operation) =>
        ScriptedReadback(host, $"artifacts/{operation}", new ArtifactCapture("protected-reference-82", new()
        {
            ["argv"] = "run --protected-reference",
            ["receipts"] = "result=retained",
            ["logs"] = "redacted",
            ["chat_payloads"] = "summary-only",
            ["audit_payloads"] = "fixture-operation",
            ["memory_stores"] = "metadata-only",
            ["generated_files"] = "artifact-closure",
            ["git_staged_blobs"] = "no-credential-content",
            ["git_new_commits"] = "fixture-source",
            ["dolt_working_sets"] = "draft-readback",
            ["dolt_new_history"] = "history-readback",
            ["scanner_diagnostics"] = "capture scanned",
            ["rejected_commit_previews"] = "fixture preview redacted",
        }));

    private sealed record ScopedReadback<T>(string Host, string Candidate, string RunId, string Operation,
        string ReceiptId, T Observed);

    private sealed record DeploymentState(string BinaryHash, string ServiceState, int SchemaVersion, string PublicHead,
        bool PublicMainAttested, string FeatureHead, bool FeatureAttested, string DraftFingerprint);

    private sealed record DeploymentReadback(string Operation, string Reason, Phase0SchemaReadinessReply Reply,
        DeploymentState Before, DeploymentState After, int BinarySwaps, int ServiceChanges, int SchemaChanges);

    private sealed record TlsObservation(string Endpoint, string CertificateDefect, int? HttpStatus, int HttpRequests,
        Phase0TlsRefusal Tls);

    private sealed record ArtifactCapture(string Reference, Dictionary<string, string?> Channels);

    private sealed record HostProtectionReadback(ScopedReadback<DeploymentReadback>[] Preflights,
        ScopedReadback<Phase0SqlNetworkAttempt>[] Sql, ScopedReadback<TlsObservation>[] Tls,
        ScopedReadback<ArtifactCapture>[] Captures, string ProtectedReference, string Canary);

    /// <summary>Reads captured connection and SQL query observations via the existing Phase 0 seam.</summary>
    private sealed class SqlReadbacks(ScopedReadback<Phase0SqlNetworkAttempt>[] attempts) : IPhase0SqlNetworkProbe
    {
        private Phase0SqlNetworkAttempt? _attempt;

        public void Prepare() => _attempt = null;

        public void Probe(string sourceHost, string targetHost, bool localHealth)
        {
            var kind = localHealth ? "local" : "cross";
            _attempt = AssertScopedReadback(attempts, sourceHost, $"sql/{kind}/{targetHost}");
        }

        public Phase0SqlNetworkAttempt? ReadAttempt() => _attempt;
    }

    /// <summary>Returns the independent TLS outcome for the already selected host, endpoint and certificate fault.</summary>
    private sealed class TlsReadback(TlsObservation observed) : IPhase0TlsProbe
    {
        public Phase0TlsRefusal Attempt(string endpoint, string certificateFault)
        {
            Assert.Equal(endpoint, observed.Endpoint);
            Assert.Equal(certificateFault, observed.CertificateDefect);
            return observed.Tls;
        }
    }

    /// <summary>Supplies protected-reference capture rows to the existing Phase 0 scanner assertions.</summary>
    private sealed class ArtifactReadbacks(HostProtectionReadback evidence) : IPhase0CredentialCaptureProbe
    {
        public string PrepareProtectedReference(string canary)
        {
            Assert.True(evidence.Canary == canary, "Unexpected protected fixture.");
            return evidence.ProtectedReference;
        }

        public IReadOnlyDictionary<string, string?> Capture(string host, string operation, string reference)
        {
            var capture = AssertScopedReadback(evidence.Captures, host, $"artifacts/{operation}");
            Assert.True(capture.Reference == reference, "Capture has a different protected reference.");
            return capture.Channels;
        }
    }

    /// <summary>Checks independent path failures and the simultaneous U06 peer partition.</summary>
    /// <remarks>
    /// 2026-12-11: TASK-FEDPH8-003, FR-MCP-174 ac-NodeWorksWithHubUnavailable,
    /// TEST-MCP-222, and plan section 13. Each observation owns a link and a recovery receipt.
    /// </remarks>
    private static void AssertPartitionReadbacks(OfflineObservation actual)
    {
        var partition = actual.Partition;
        Assert.Equal(8, partition.Independent.Length);
        foreach (var host in new[] { "LAB-OMARCHY", "PAYTON-LEGION2" })
        {
            AssertPath("control", new("C0", "C0", 0, 7, 8, null, "remote_unavailable"),
                new("C0", "C0", 0, 8, 8, null, null));
            AssertPath("publication/history", new("A1", "C0", 0, 7, 8, null, "remote_unavailable"),
                new("A1", "A1", 0, 7, 8, "receipt-1", null));
            AssertPath("audit", new("C0", "C0", 0, 7, 8, null, "remote_unavailable"),
                new("C0", "C0", 1, 7, 8, "E1-receipt", null));
            AssertPath("identityserver", new("C0", "C0", 0, 7, 8, null, "identity_unavailable"),
                new("C0", "C0", 0, 7, 8, null, null));

            void AssertPath(string path, PathOutcome during, PathOutcome after)
            {
                var observed = AssertScopedReadback(partition.Independent, host, $"partition/{path}");
                Assert.Equal(host == actual.NodeHost ? actual.HubHost : actual.NodeHost, observed.OtherHost);
                Assert.Equal(new[] { path }, observed.PathsDisconnected);
                Assert.Empty(observed.PathsStillDisconnected);
                AssertFaultWindow(observed.Window);
                Assert.Equal(new OfflineEdit(17, "local", "draft-42", true, 0), observed.LocalEdit);
                Assert.Equal(observed.LocalEdit, observed.AfterEdit);
                Assert.Equal(during with { Error = null }, observed.Before);
                Assert.Equal(during, observed.During);
                Assert.Equal(after, observed.After);
                if (path == "audit") Assert.Equal(new[] { "E1" }, observed.OriginAuditIds);
                else Assert.Empty(observed.OriginAuditIds);
                Assert.Equal(observed.OtherProjectBefore, observed.OtherProjectAfter);
                Assert.False(string.IsNullOrWhiteSpace(observed.OtherProjectBefore));
            }
        }

        Assert.Single(partition.Simultaneous);
        var simultaneous = AssertScopedReadback(partition.Simultaneous, actual.NodeHost, "partition/peers-a-and-b");
        AssertFaultWindow(simultaneous.AWindow);
        AssertFaultWindow(simultaneous.BWindow);
        Assert.True(Math.Max(simultaneous.AWindow.FaultApplied, simultaneous.BWindow.FaultApplied)
            < Math.Min(simultaneous.AWindow.Restored, simultaneous.BWindow.Restored));
        Assert.Equal(new PeerPartition("FED-ATLAS-A", "A1", "A", 0, true), simultaneous.A);
        Assert.Equal(new PeerPartition("FED-ATLAS-B", "B1", "B", 0, true), simultaneous.B);
        Assert.Equal("FED-ATLAS-H", simultaneous.Hub);
        Assert.Equal("H1", simultaneous.PublishedWhilePeersOffline);
        Assert.Equal("M2", simultaneous.PublishedAfterReconnect);
        Assert.Equal(new[] { "C0", "H1", "A1", "B1", "M1", "M2" }, simultaneous.RecoveredHistory);
        Assert.Equal(new[] { "M1", "B1" }, simultaneous.MergedParents);
        Assert.Equal(new[] { "H1", "A1" }, simultaneous.FirstMergeParents);
        Assert.Equal(new PublishedValues("A", "B", "high"), simultaneous.ConvergedValues);
        Assert.Equal(new[] { "M2", "M2", "M2" }, simultaneous.PeerHeads);
    }

    /// <summary>Checks the persisted effects of each approved component restart at all three boundaries.</summary>
    /// <remarks>
    /// 2026-12-11: TASK-FEDPH8-003, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
    /// TEST-MCP-229 and plan section 13. Pair process replacement with ordered readbacks and retained receipts.
    /// </remarks>
    private static void AssertRestartReadbacks(ReplayObservation actual)
    {
        var rows = actual.Restarts;
        Assert.Equal(42, rows.Length);
        foreach (var host in new[] { "LAB-OMARCHY", "PAYTON-LEGION2" })
        foreach (var component in new[] { "application", "worker", "dolt", "gateway", "identityserver", "control-store", "audit-store" })
        {
            AssertBoundary("commit", "C0", null);
            AssertBoundary("publication", actual.DurableHead, actual.DurableReceipt);
            AssertBoundary("report", actual.DurableHead, actual.DurableReceipt);

            void AssertBoundary(string boundary, string publicHead, string? receipt)
            {
                var observed = AssertScopedReadback(rows, host, $"restart/{component}/{boundary}");
                Assert.Equal(component, observed.Component);
                Assert.Equal(boundary, observed.Boundary);
                AssertFaultWindow(observed.Window);
                Assert.True(observed.StoppedProcessId > 0);
                Assert.True(observed.StartedProcessId > 0);
                Assert.NotEqual(observed.StoppedProcessId, observed.StartedProcessId);
                Assert.Equal(observed.StoppedProcessId, observed.BeforeProcessId);
                Assert.Equal(observed.StartedProcessId, observed.AfterProcessId);

                Assert.Equal(actual.DurableHead, observed.Before.Head);
                Assert.Equal(publicHead, observed.Before.PublicHead);
                Assert.Equal(receipt, observed.Before.PublicationReceipt);
                Assert.Equal(new OfflineEdit(17, "local", "retained-draft", true, 0), observed.Before.RowAndDraft);
                Assert.Equal(OriginalEpoch, observed.Before.Epoch);
                Assert.Equal(7, observed.Before.ReportedGeneration);
                Assert.Equal(8, observed.Before.DesiredGeneration);
                Assert.Equal(1, observed.Before.BusinessEffectCount);
                Assert.Equal("E1-receipt", observed.Before.AcceptedAuditReceipt);
                Assert.Equal(observed.Before, observed.After);
                Assert.Equal(actual.CommittedHeads, observed.HistoryBefore);
                Assert.Equal(observed.HistoryBefore, observed.HistoryAfter);
                Assert.Equal(observed.OtherProjectBefore, observed.OtherProjectAfter);
                Assert.False(string.IsNullOrWhiteSpace(observed.OtherProjectBefore));

                if (boundary == "publication")
                {
                    Assert.Equal(actual.InitialRequest, observed.RepeatedRequest);
                    Assert.Equal(actual.DurableReceipt, observed.RepeatedReceipt);
                    Assert.Equal(actual.DurableHead, observed.RepeatedHead);
                    Assert.False(observed.InitialReplyDelivered);
                }
                else
                {
                    Assert.Null(observed.RepeatedRequest);
                    Assert.Null(observed.RepeatedReceipt);
                    Assert.Null(observed.RepeatedHead);
                }

                if (boundary == "report")
                    Assert.Equal(new ReportRefusal(4, 5, 409, "stale_worker_epoch"), observed.StaleReport);
                else
                    Assert.Null(observed.StaleReport);
            }
        }
    }

    private static void AssertFaultWindow(FaultWindow observed)
    {
        Assert.True(observed.BeforeRead < observed.FaultApplied);
        Assert.True(observed.FaultApplied < observed.DuringRead);
        Assert.True(observed.DuringRead < observed.Restored);
        Assert.True(observed.Restored < observed.AfterRead);
    }

    private static PartitionReadbacks ReadScriptedPartitions()
    {
        var independent = new List<ScopedReadback<IndependentPartition>>();
        foreach (var (host, other) in new[] { ("LAB-OMARCHY", "PAYTON-LEGION2"), ("PAYTON-LEGION2", "LAB-OMARCHY") })
        {
            AddPath("control", new("C0", "C0", 0, 7, 8, null, "remote_unavailable"),
                new("C0", "C0", 0, 8, 8, null, null), []);
            AddPath("publication/history", new("A1", "C0", 0, 7, 8, null, "remote_unavailable"),
                new("A1", "A1", 0, 7, 8, "receipt-1", null), []);
            AddPath("audit", new("C0", "C0", 0, 7, 8, null, "remote_unavailable"),
                new("C0", "C0", 1, 7, 8, "E1-receipt", null), ["E1"]);
            AddPath("identityserver", new("C0", "C0", 0, 7, 8, null, "identity_unavailable"),
                new("C0", "C0", 0, 7, 8, null, null), []);

            void AddPath(string path, PathOutcome during, PathOutcome after, string[] auditIds) =>
                independent.Add(ScriptedReadback(host, $"partition/{path}", new IndependentPartition(other, [path], [],
                    new(101, 105, 110, 115, 119), new(17, "local", "draft-42", true, 0),
                    new(17, "local", "draft-42", true, 0), during with { Error = null }, during, after,
                    auditIds, "other-project-retained", "other-project-retained")));
        }

        var simultaneous = ScriptedReadback("PAYTON-LEGION2", "partition/peers-a-and-b",
            new SimultaneousPartition(new(101, 105, 110, 115, 130), new(103, 107, 112, 117, 135),
                new("FED-ATLAS-A", "A1", "A", 0, true), new("FED-ATLAS-B", "B1", "B", 0, true),
                "FED-ATLAS-H", "H1", "M2", ["C0", "H1", "A1", "B1", "M1", "M2"], ["H1", "A1"], ["M1", "B1"],
                new("A", "B", "high"), ["M2", "M2", "M2"]));
        return new(independent.ToArray(), [simultaneous]);
    }

    private static ScopedReadback<RestartReadback>[] ReadScriptedRestarts()
    {
        var rows = new List<ScopedReadback<RestartReadback>>();
        var previousProcessId = 900;
        foreach (var host in new[] { "LAB-OMARCHY", "PAYTON-LEGION2" })
        foreach (var component in new[] { "application", "worker", "dolt", "gateway", "identityserver", "control-store", "audit-store" })
        {
            AddBoundary("commit", "C0", null, null, null, null, null);
            AddBoundary("publication", "A1", "receipt-1", "R1", "receipt-1", "A1", null);
            AddBoundary("report", "A1", "receipt-1", null, null, null, new(4, 5, 409, "stale_worker_epoch"));

            void AddBoundary(string boundary, string publicHead, string? receipt, string? repeatedRequest,
                string? repeatedReceipt, string? repeatedHead, ReportRefusal? report)
            {
                var stopped = ++previousProcessId;
                var started = ++previousProcessId;
                rows.Add(ScriptedReadback(host, $"restart/{component}/{boundary}",
                    new RestartReadback(component, boundary, new(301, 305, 306, 315, 320), stopped, stopped, started, started,
                        new("A1", publicHead, receipt, new(17, "local", "retained-draft", true, 0),
                            OriginalEpoch, 7, 8, 1, "E1-receipt"),
                        new("A1", publicHead, receipt, new(17, "local", "retained-draft", true, 0),
                            OriginalEpoch, 7, 8, 1, "E1-receipt"),
                        ["C0", "A1"], ["C0", "A1"], repeatedRequest, repeatedReceipt, repeatedHead, false, report,
                        "other-project-retained", "other-project-retained")));
            }
        }

        return rows.ToArray();
    }

    private sealed record FaultWindow(int BeforeRead, int FaultApplied, int DuringRead, int Restored, int AfterRead);

    private sealed record OfflineEdit(long TodoId, string Title, string DraftFingerprint, bool Applied, int HubCalls);

    private sealed record PathOutcome(string LocalHead, string PublishedHead, int HubAuditCount,
        long ReportedGeneration, long DesiredGeneration, string? AcceptedReceipt, string? Error);

    private sealed record IndependentPartition(string OtherHost, string[] PathsDisconnected, string[] PathsStillDisconnected,
        FaultWindow Window, OfflineEdit LocalEdit, OfflineEdit AfterEdit, PathOutcome Before, PathOutcome During,
        PathOutcome After, string[] OriginAuditIds,
        string OtherProjectBefore, string OtherProjectAfter);

    private sealed record PeerPartition(string Name, string Commit, string EditedValue, int SuccessfulHubCalls, bool PendingPublication);

    private sealed record PublishedValues(string Title, string Description, string Priority);

    private sealed record SimultaneousPartition(FaultWindow AWindow, FaultWindow BWindow, PeerPartition A, PeerPartition B,
        string Hub, string PublishedWhilePeersOffline, string PublishedAfterReconnect, string[] RecoveredHistory,
        string[] FirstMergeParents, string[] MergedParents, PublishedValues ConvergedValues, string[] PeerHeads);

    private sealed record PartitionReadbacks(ScopedReadback<IndependentPartition>[] Independent,
        ScopedReadback<SimultaneousPartition>[] Simultaneous);

    private sealed record BoundaryState(string Head, string PublicHead, string? PublicationReceipt, OfflineEdit RowAndDraft,
        Guid Epoch, long ReportedGeneration, long DesiredGeneration, int BusinessEffectCount, string AcceptedAuditReceipt);

    private sealed record ReportRefusal(long OldWorkerEpoch, long CurrentWorkerEpoch, int Status, string Code);

    private sealed record RestartReadback(string Component, string Boundary, FaultWindow Window, int BeforeProcessId,
        int StoppedProcessId, int StartedProcessId, int AfterProcessId, BoundaryState Before, BoundaryState After,
        string[] HistoryBefore, string[] HistoryAfter, string? RepeatedRequest, string? RepeatedReceipt,
        string? RepeatedHead, bool InitialReplyDelivered, ReportRefusal? StaleReport, string OtherProjectBefore, string OtherProjectAfter);

    /// <summary>Supplies the Phase 8 observations to the existing reusable restore assertions.</summary>
    private sealed class RestoreReadbacks(OlderBackupObservation evidence) : IPhase0RestoreProbe
    {
        public void Prepare(Guid rememberedEpoch) => Assert.Equal(OriginalEpoch, rememberedEpoch);

        public Phase0RestoreObservation RestoreAndReport() => evidence.Restore;

        public Phase0AncestryRecovery RecoverVerifiedAncestry() => evidence.Recovery;
    }
}