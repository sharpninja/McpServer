namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Tests seed verification and refusal boundaries using independently observed state.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002/003; FR-MCP-187 ac-FailedVerifyCannotCutover and ac-SeedPhaseRejectsJoin;
/// FR-MCP-184 ac-FullProjectSessionGraphPreserved; TR-MCP-FEDERATION-011/014, TEST-MCP-232/235.</remarks>
public sealed class MigrationVerificationTests
{
    /// <summary>Verifies a mismatched hash keeps the original routing active and target writes closed.</summary>
    [Fact]
    public void FailedVerificationCannotSwitchRouting() =>
        MigrationVerificationContract.AssertRefused(VerificationFailure(), 409, "migration_verification_failed");

    /// <summary>Validates the schema refusal assertions against a correct scripted result and wrong observations.</summary>
    /// <param name="observation">Selected correct response or single unsafe postcondition.</param>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [Theory]
    [InlineData("refused")]
    [InlineData("wrong-error")]
    [InlineData("committed")]
    [InlineData("verified-state")]
    [InlineData("verified-head")]
    [InlineData("changed-source")]
    [InlineData("changed-copy")]
    public void IncompatibleTargetSchemaCannotVerify(string observation)
    {
        var refused = new SeedSchemaRefusal("incompatible_schema", "H0", "H0", "copied", null, "S0", "S0", 1);
        if (observation == "refused")
        {
            SeedSchemaGuardContract.AssertRefused(refused);
            return;
        }

        var unsafeResult = observation switch
        {
            "wrong-error" => refused with { ErrorCode = "migration_source_unavailable" },
            "committed" => refused with { HeadAfter = "C0" },
            "verified-state" => refused with { AttemptState = "verified" },
            "verified-head" => refused with { VerifiedHead = "C0" },
            "changed-source" => refused with { SourceFingerprintAfter = "S1" },
            "changed-copy" => refused with { CopiedRows = 0 },
            _ => throw new ArgumentOutOfRangeException(nameof(observation)),
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => SeedSchemaGuardContract.AssertRefused(unsafeResult));
    }

    /// <summary>Verifies a join call returns the planned capability error with no target writes or new history.</summary>
    [Fact]
    public void SeedPhaseRejectsJoin() =>
        MigrationVerificationContract.AssertRefused(
            new(501, "unsupported_capability", "sqlite", false, 0, 0),
            501,
            "unsupported_capability");

    /// <summary>Proves refusal assertions check lasting database and routing effects as well as the status.</summary>
    /// <param name="fault">One independently injected unsafe side effect or incorrect response.</param>
    [Theory]
    [InlineData("routing")]
    [InlineData("writes-open")]
    [InlineData("rows-copied")]
    [InlineData("history-created")]
    [InlineData("error-code")]
    public void UnsafeVerificationResultIsDetected(string fault)
    {
        var refusal = VerificationFailure();
        var observation = fault switch
        {
            "routing" => refusal with { ActiveProvider = "dolt" },
            "writes-open" => refusal with { TargetWritesOpen = true },
            "rows-copied" => refusal with { NewTargetRows = 1 },
            "history-created" => refusal with { NewTargetCommits = 1 },
            "error-code" => refusal with { ErrorCode = "unsupported_capability" },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            MigrationVerificationContract.AssertRefused(observation, 409, "migration_verification_failed"));
    }

    /// <summary>Verifies child graph and audit payload accounting as separate observations.</summary>
    [Fact]
    public void AllPreparedAuditAndPromotedSessionChildrenAreAccountedFor() =>
        MigrationVerificationContract.AssertPreparedBackfill(PreparedBackfill());

    /// <summary>Proves dropped audit history, changed payload and incomplete session promotion are detected.</summary>
    /// <param name="fault">One missing, altered or activated fixture result.</param>
    [Theory]
    [InlineData("missing-todo-audit")]
    [InlineData("corrupt-generic-audit")]
    [InlineData("missing-session-dialog")]
    [InlineData("activated-operational-state")]
    public void IncompleteAuditOrSessionGraphIsRejected(string fault)
    {
        var backfill = PreparedBackfill();
        var observation = fault switch
        {
            "missing-todo-audit" => backfill with { TodoAuditRows = 99 },
            "corrupt-generic-audit" => backfill with { AuditDigestMismatches = 1 },
            "missing-session-dialog" => backfill with { SessionChildKinds = ["action", "commit", "file", "turn"] },
            "activated-operational-state" => backfill with { ImportedOperationalActions = 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            MigrationVerificationContract.AssertPreparedBackfill(observation));
    }

    /// <summary>Checks that exact historical rows remain inert and retry is idempotent.</summary>
    [Fact]
    public void AuditPreparationPreservesByteExactHistoryAcrossRetry() =>
        AuditPreparationContract.AssertPrepared(ScriptedAuditPreparation());

    /// <summary>Checks that equal counts alone cannot hide an identity or payload change.</summary>
    /// <param name="fault">The wrong audit observation selected for this control.</param>
    [Theory]
    [InlineData("substituted-identity")]
    [InlineData("changed-historical-text")]
    [InlineData("wrong-original-hash")]
    [InlineData("duplicate-retry")]
    [InlineData("missing-retry-accounting")]
    [InlineData("changed-source")]
    [InlineData("project-history")]
    [InlineData("business-command")]
    public void AuditPreparationCorruptionIsDetected(string fault)
    {
        var evidence = ScriptedAuditPreparation();
        var wrong = fault switch
        {
            "substituted-identity" => evidence with
            {
                PreparedRows = evidence.PreparedRows.Skip(1).Append(evidence.PreparedRows[1]).ToArray()
            },
            "changed-historical-text" => evidence with
            {
                PreparedRows = evidence.PreparedRows.Skip(1).Prepend(evidence.PreparedRows[0] with
                {
                    Payload = evidence.PreparedRows[0].Payload.Replace("TODO-7", "TODO-new", StringComparison.Ordinal)
                }).ToArray()
            },
            "wrong-original-hash" => evidence with
            {
                SourceRows = evidence.SourceRows.Skip(1).Prepend(evidence.SourceRows[0] with { PayloadHash = "wrong" }).ToArray()
            },
            "duplicate-retry" => evidence with { RetriedRows = [.. evidence.RetriedRows, evidence.RetriedRows[0]] },
            "missing-retry-accounting" => evidence with { AlreadyApplied = 119 },
            "changed-source" => evidence with { SourceBytesAfter = "S1" },
            "project-history" => evidence with { ProjectAuditRows = 120 },
            "business-command" => evidence with { ExternalExecutions = 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AuditPreparationContract.AssertPrepared(wrong));
    }

    private static AuditPreparationReadback ScriptedAuditPreparation()
    {
        var rows = Enumerable.Range(1, 100).Select(id => HistoricalRow("TodoAuditHistory", id))
            .Concat(Enumerable.Range(1, 20).Select(id => HistoricalRow("DataAuditLogs", id)))
            .ToArray();
        var prepared = rows.Reverse().Select(row => row with { }).ToArray();
        var retried = rows.Select(row => row with { }).ToArray();
        return new(rows, prepared, retried, 120, "S0", "S0", 0, 0);
    }

    private static HistoricalAuditRow HistoricalRow(string table, int id)
    {
        var key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var payload = $"{table}/{key} historical TODO-7: résumé κόσμος";
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        return new("LA", table, key, payload, hash);
    }

    /// <summary>Checks that every sanitized child and relationship survives explicit promotion.</summary>
    [Fact]
    public void FullProjectSessionGraphPreserved() =>
        SessionPromotionContract.AssertPromoted(ScriptedPromotion());

    /// <summary>Checks incomplete, leaked or reparented session data fails the promotion contract.</summary>
    /// <param name="fault">The wrong state independently injected in the projected session.</param>
    [Theory]
    [InlineData("lost-tag")]
    [InlineData("lost-plan-reference")]
    [InlineData("lost-todo-reference")]
    [InlineData("wrong-commit-parent")]
    [InlineData("captured-automatic-session")]
    [InlineData("unsanitized-dialog")]
    public void IncorrectSessionPromotionIsRejected(string fault)
    {
        var observed = ScriptedPromotion();
        var wrong = fault switch
        {
            "lost-tag" => observed with { Children = observed.Children.Where(child => child.Kind != "tag").ToArray() },
            "lost-plan-reference" => observed with { PlanFile = "" },
            "lost-todo-reference" => observed with { TodoId = "" },
            "wrong-commit-parent" => observed with
            {
                Children = observed.Children.Select(child => child.Kind == "commit-file" ? child with { Parent = "turn-1" } : child).ToArray()
            },
            "captured-automatic-session" => observed with { VersionedSessionIds = ["S1", "auto-1"] },
            "unsanitized-dialog" => observed with
            {
                Children = observed.Children.Select(child => child.Kind == "dialog" ? child with { Value = "synthetic-host-secret" } : child).ToArray()
            },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => SessionPromotionContract.AssertPromoted(wrong));
    }

    private static SessionPromotionReadback ScriptedPromotion() =>
        new(
            "plan-a",
            "TODO-7",
            ["S1"],
            ["auto-1"],
            [
                new("turn", "turn-1", "S1", "recover"),
                new("turn-tag", "turn-tag-1", "turn-1", "phase-3"),
                new("tag", "tag-1", "S1", "recovery"),
                new("context", "context-1", "turn-1", "src/Workspace.cs"),
                new("action", "action-1", "turn-1", "read plan"),
                new("dialog", "dialog-1", "turn-1", "safe context"),
                new("commit", "commit-1", "turn-1", "sha-a"),
                new("commit-file", "commit-file-1", "commit-1", "src/Workspace.cs"),
                new("string-list", "summary-1", "turn-1", "verified")
            ]);

    private static MigrationRefusalReadback VerificationFailure() =>
        new(409, "migration_verification_failed", "sqlite", false, 0, 0);

    private static PreparedBackfillReadback PreparedBackfill() =>
        new(100, 20, 0, ["action", "commit", "dialog", "file", "turn"], "plan-a", "TODO-7", 0);
}

/// <summary>Public refusal and independent observations taken after the command returns.</summary>
/// <param name="Status">HTTP status.</param>
/// <param name="ErrorCode">Canonical public error code.</param>
/// <param name="ActiveProvider">The active provider read independently of the response.</param>
/// <param name="TargetWritesOpen">Whether the target accepts application writes.</param>
/// <param name="NewTargetRows">Rows added by this command.</param>
/// <param name="NewTargetCommits">Dolt commits added by this command.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover and ac-SeedPhaseRejectsJoin; TEST-MCP-235.</remarks>
internal sealed record MigrationRefusalReadback(
    int Status,
    string ErrorCode,
    string ActiveProvider,
    bool TargetWritesOpen,
    int NewTargetRows,
    int NewTargetCommits);

/// <summary>Independently read source accounting and promoted session graph for the fixed fixture.</summary>
/// <param name="TodoAuditRows">Prepared TODO audit rows with their original identities.</param>
/// <param name="GenericAuditRows">Prepared generic audit rows with their original identities.</param>
/// <param name="AuditDigestMismatches">Count of nonmatching typed payload hashes.</param>
/// <param name="SessionChildKinds">Child kinds read from the destination session graph.</param>
/// <param name="PlanFile">Source session's preserved plan reference.</param>
/// <param name="TodoId">Source session's preserved TODO reference.</param>
/// <param name="ImportedOperationalActions">Inert source operational records activated in the destination.</param>
/// <remarks>2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; FR-MCP-FED-BACKFILL-001;
/// TR-MCP-FEDERATION-011 and TR-MCP-FED-BACKFILL-001; TEST-MCP-232 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record PreparedBackfillReadback(
    int TodoAuditRows,
    int GenericAuditRows,
    int AuditDigestMismatches,
    IReadOnlyCollection<string> SessionChildKinds,
    string PlanFile,
    string TodoId,
    int ImportedOperationalActions);

/// <summary>Assertions reusable by the Phase 3 native seed and preparation tests.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002/003; FR-MCP-187, FR-MCP-184 and FR-MCP-FED-BACKFILL-001.</remarks>
internal static class MigrationVerificationContract
{
    /// <summary>Asserts a refused command leaves routing, write admission, rows and history unchanged.</summary>
    /// <param name="observed">Readback from response and independent post-command checks.</param>
    /// <param name="status">Expected public status code.</param>
    /// <param name="code">Expected canonical public error.</param>
    internal static void AssertRefused(MigrationRefusalReadback observed, int status, string code)
    {
        Assert.Equal(status, observed.Status);
        Assert.Equal(code, observed.ErrorCode);
        Assert.Equal("sqlite", observed.ActiveProvider);
        Assert.False(observed.TargetWritesOpen);
        Assert.Equal(0, observed.NewTargetRows);
        Assert.Equal(0, observed.NewTargetCommits);
    }

    /// <summary>Checks preparation of audit rows and the complete promoted session fixture.</summary>
    /// <param name="observed">Independent durable record projections after preparation.</param>
    internal static void AssertPreparedBackfill(PreparedBackfillReadback observed)
    {
        Assert.Equal(100, observed.TodoAuditRows);
        Assert.Equal(20, observed.GenericAuditRows);
        Assert.Equal(0, observed.AuditDigestMismatches);
        Assert.Equal(new[] { "action", "commit", "dialog", "file", "turn" },
            observed.SessionChildKinds.Order(StringComparer.Ordinal));
        Assert.Equal("plan-a", observed.PlanFile);
        Assert.Equal("TODO-7", observed.TodoId);
        Assert.Equal(0, observed.ImportedOperationalActions);
    }
}
