using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Verifies dirty work and schema catch-up against the Phase 6 observable contract.</summary>
/// <remarks>2026-12-10, TASK-FEDPH6-003, FR-MCP-181 and FR-MCP-186.
/// Criteria: ac-DirtyBranchDefersApply, ac-IncompatibleSchemaDoesNotApply, ac-CompatibleSchemaDifferenceDoesNotBlockSync,
/// ac-OldSchemaUnpublishedCommitMergesAfterUpgrade, ac-FeatureBranchSchemaCatchUp, ac-DirtyDraftBlocksBinaryUpgrade,
/// and ac-ContractBlockedUntilLocalBranchesAttested. TR-MCP-FEDERATION-008/013, TEST-MCP-229/234.</remarks>
public sealed class FederationDirtyWorkingSetTests
{
    private static readonly BranchKey Feature = new("Atlas", "feature");

    /// <summary>Checks the routine branch selector against the hub's reserved schema ref and ordinary controls.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// Routine branch operations never select the single-author maintenance namespace.</remarks>
    [Theory]
    [InlineData("maintenance/schema-2", false)]
    [InlineData("Maintenance/schema-2", false)]
    [InlineData("feature/schema-2", true)]
    [InlineData("maintenance/notes", true)]
    [InlineData("migration/BB/fixture", true)]
    public void RoutineBranchSelectorPreservesSchemaAuthority(string branch, bool accessible) =>
        VerifySchemaBranchAdmission(branch, accessible,
            FederationBranchLifecycleService.IsOrdinaryBranch);

    /// <summary>Proves that the selector assertions reject both exposed maintenance refs and blocked ordinary refs.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    [Theory]
    [InlineData("maintenance/schema-2", false)]
    [InlineData("feature/schema-2", true)]
    public void RoutineBranchSelectorRejectsReversedDecisions(string branch, bool accessible) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            VerifySchemaBranchAdmission(branch, accessible, name => !ScriptedSchemaBranchAdmission(name)));

    /// <summary>Compares the actual decision for the exact supplied branch with its independent expected outcome.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    private static void VerifySchemaBranchAdmission(string branch, bool accessible, Func<string, bool> selectBranch) =>
        Assert.Equal(accessible, selectBranch(branch));

    /// <summary>Supplies the approved branch results without using the production selector.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    private static bool ScriptedSchemaBranchAdmission(string branch) => branch switch
    {
        "maintenance/schema-2" or "Maintenance/schema-2" => false,
        "feature/schema-2" or "maintenance/notes" or "migration/BB/fixture" => true,
        _ => throw new ArgumentOutOfRangeException(nameof(branch)),
    };

    /// <summary>Checks the staged native head for the selected branch with an independently scripted selector.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-FeatureBranchSchemaCatchUp and TEST-MCP-234.</remarks>
    [Theory]
    [InlineData("main", "A1")]
    [InlineData("feature-staged", "F1")]
    public Task StageDiagnosticsReadTheSelectedBranch(string branch, string head) =>
        VerifyStageBranchAsync(branch, head, () => ObserveStagedBranch(branch));

    /// <summary>Rejects a staged feature diagnosis that actually reads main.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
    [Fact]
    public Task StageDiagnosticsRejectTheDefaultBranchWhenAFeatureWasSelected() =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            VerifyStageBranchAsync("feature-staged", "F1", () => ObserveStagedBranch("main")));

    /// <summary>Returns the separately scripted head for the branch supplied to the staged reader.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, TEST-MCP-229/234.</remarks>
    private static Task<(string Branch, string Head)> ObserveStagedBranch(string branch) => branch switch
    {
        "main" => Task.FromResult(("main", "A1")),
        "feature-staged" => Task.FromResult(("feature-staged", "F1")),
        _ => throw new ArgumentOutOfRangeException(nameof(branch)),
    };

    /// <summary>Records only schema release information bound to the incompatible target and the exact authority.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008, TEST-MCP-229.</remarks>
    [Theory]
    [InlineData("bound-release")]
    [InlineData("foreign-project")]
    [InlineData("stale-epoch")]
    [InlineData("unbound-ref")]
    [InlineData("missing-history")]
    [InlineData("unrelated-ancestry")]
    public Task SchemaReleaseDiagnosticIsAuthoritative(string scenario) =>
        VerifySchemaReleaseDiagnosticAsync(scenario, () => ObserveSchemaRelease(scenario));

    /// <summary>Rejects wrong schema provenance, omitted diagnosis, lost persistence or an altered owner root.</summary>
    [Theory]
    [InlineData("bound-release", "wrong-version")]
    [InlineData("bound-release", "wrong-commit")]
    [InlineData("bound-release", "wrong-target")]
    [InlineData("bound-release", "wrong-ref")]
    [InlineData("bound-release", "dropped-diagnostic")]
    [InlineData("bound-release", "lost-on-reopen")]
    [InlineData("bound-release", "stale-diagnostic-after-epoch-change")]
    [InlineData("bound-release", "changed-root")]
    [InlineData("foreign-project", "untrusted-diagnostic")]
    [InlineData("stale-epoch", "untrusted-diagnostic")]
    [InlineData("unbound-ref", "untrusted-diagnostic")]
    [InlineData("missing-history", "untrusted-diagnostic")]
    [InlineData("unrelated-ancestry", "untrusted-diagnostic")]
    public Task WrongSchemaReleaseDiagnosticIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            VerifySchemaReleaseDiagnosticAsync(scenario, () => ObserveSchemaRelease(scenario, fault)));

    /// <summary>Supplies independent protocol and persisted-state observations to the exact schema diagnostic assertions.</summary>
    private static Task<SchemaReleaseDiagnostic> ObserveSchemaRelease(string scenario, string? fault = null)
    {
        var valid = new RequiredSchema("2", "maintenance/schema-2", "S1", "A1");
        var observed = scenario == "bound-release" ? valid : null;
        var reopened = observed;
        observed = fault switch
        {
            "wrong-version" => valid with { Version = "7" },
            "wrong-commit" => valid with { Commit = "S0" },
            "wrong-target" => valid with { Target = "A2" },
            "wrong-ref" => valid with { Ref = "feature/schema-2" },
            "dropped-diagnostic" => null,
            "untrusted-diagnostic" => valid,
            _ => observed,
        };
        var owner = new MaintenanceBranchObservation("main", "B1", "owner-root", "owner-root", "owner-root", false);
        return Task.FromResult(new SchemaReleaseDiagnostic("incompatible_schema", observed,
            fault == "lost-on-reopen" ? null : reopened, fault == "changed-root" ? owner with { WorkingRoot = "other" } : owner)
        {
            ReopenedAfterEpochChange = fault == "stale-diagnostic-after-epoch-change" ? valid : null,
        });
    }

    /// <summary>Exercises the HTTP oracle with a request whose own generation refused schema application.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TEST-MCP-229.</remarks>
    [Fact]
    public void ExplicitSyncRefusalUsesTheOriginalReceipt()
    {
        var request = Guid.NewGuid();
        var receipt = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        VerifySyncConflict(new(409, "incompatible_schema", request, receipt, epoch, 7, "A1", "2", "S1"),
            ObserveExplicitSyncRefusal(request, receipt, epoch));
    }

    /// <summary>Proves a queue receipt, another operation, or an unbound schema diagnosis cannot satisfy the HTTP oracle.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
    [Theory]
    [InlineData("queue-only")]
    [InlineData("wrong-code")]
    [InlineData("wrong-request")]
    [InlineData("wrong-receipt")]
    [InlineData("stale-epoch")]
    [InlineData("wrong-generation")]
    [InlineData("wrong-target")]
    [InlineData("wrong-version")]
    [InlineData("wrong-release")]
    public void ExplicitSyncRefusalRejectsWrongOperationEvidence(string fault)
    {
        var request = Guid.NewGuid();
        var receipt = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            VerifySyncConflict(new(409, "incompatible_schema", request, receipt, epoch, 7, "A1", "2", "S1"),
                ObserveExplicitSyncRefusal(request, receipt, epoch, fault)));
    }

    /// <summary>Supplies an independent simulated response with one deliberate contract violation.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
    private static SyncConflict ObserveExplicitSyncRefusal(Guid request, Guid receipt, Guid epoch, string? fault = null)
    {
        var response = new SyncConflict(409, "incompatible_schema", request, receipt, epoch, 7, "A1", "2", "S1");
        return fault switch
        {
            "queue-only" => response with { Status = 200 },
            "wrong-code" => response with { Code = "head_changed" },
            "wrong-request" => response with { RequestId = Guid.NewGuid() },
            "wrong-receipt" => response with { ReceiptId = Guid.NewGuid() },
            "stale-epoch" => response with { Epoch = Guid.NewGuid() },
            "wrong-generation" => response with { Generation = 6 },
            "wrong-target" => response with { Target = "A2" },
            "wrong-version" => response with { RequiredVersion = "99" },
            "wrong-release" => response with { RequiredCommit = "S0" },
            _ => response,
        };
    }

    /// <summary>Classifies dirty, incompatible and semantically compatible incoming changes from state observations.</summary>
    [Theory]
    [InlineData("dirty")]
    [InlineData("incompatible")]
    [InlineData("equivalent")]
    public Task IncomingSyncPreservesBranchAndSchemaContract(string kind) =>
        VerifySyncAsync(kind, new ScriptedSchema());

    /// <summary>Rejects a dropped draft, wrong refusal, and loss of data, ancestry or receipt under schema parity.</summary>
    [Theory]
    [InlineData("dirty", "moved-live-head")]
    [InlineData("dirty", "draft-lost")]
    [InlineData("dirty", "warning-omitted")]
    [InlineData("incompatible", "wrong-status")]
    [InlineData("incompatible", "wrong-version")]
    [InlineData("incompatible", "target-row-changed")]
    [InlineData("equivalent", "wrong-typed-data")]
    [InlineData("equivalent", "relationship-lost")]
    [InlineData("equivalent", "target-row-changed")]
    [InlineData("equivalent", "ancestry-lost")]
    [InlineData("equivalent", "receipt-lost")]
    [InlineData("equivalent", "unnecessary-migration")]
    public Task IncorrectSyncIsRejected(string kind, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifySyncAsync(kind, new ScriptedSchema(fault)));

    /// <summary>Reconciles both unpublished old-schema history and a branch's own validated schema transition.</summary>
    [Theory]
    [InlineData("unpublished-main")]
    [InlineData("feature-catch-up")]
    public Task UpgradeAndCatchUpPreserveLocalHistory(string kind) =>
        VerifyUpgradeAsync(kind, new ScriptedSchema());

    /// <summary>Rejects unsafe schema adoption, history loss, cross-branch effects and draft loss.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade
    /// and ac-FeatureBranchSchemaCatchUp, TR-MCP-FEDERATION-013, TEST-MCP-234. Independently validates the
    /// observed release, selected branch, protected draft and lack of a node-local project migration.</remarks>
    [Theory]
    [InlineData("unpublished-main", "local-history-lost")]
    [InlineData("unpublished-main", "value-lost")]
    [InlineData("feature-catch-up", "faithful-write-refused")]
    [InlineData("feature-catch-up", "used-main-attestation")]
    [InlineData("feature-catch-up", "feature-ancestry-lost")]
    [InlineData("feature-catch-up", "draft-lost")]
    [InlineData("unpublished-main", "wrong-release")]
    [InlineData("unpublished-main", "node-authored-migration")]
    [InlineData("unpublished-main", "another-branch-moved")]
    [InlineData("feature-catch-up", "wrong-release")]
    [InlineData("feature-catch-up", "node-authored-migration")]
    [InlineData("feature-catch-up", "another-branch-moved")]
    [InlineData("feature-catch-up", "dirty-head-moved")]
    [InlineData("feature-catch-up", "upgrade-after-write-refused")]
    public Task IncorrectUpgradeIsRejected(string kind, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyUpgradeAsync(kind, new ScriptedSchema(fault)));

    /// <summary>Refuses binary replacement for a dirty branch and destructive migration for an unattested branch.</summary>
    [Theory]
    [InlineData("binary")]
    [InlineData("contract")]
    public Task MaintenanceRespectsEveryLocalBranch(string operation) =>
        VerifyMaintenanceAsync(operation, new ScriptedSchema());

    /// <summary>Rejects advisory-only preflight, replacement and destructive migration behind a refused result.</summary>
    [Theory]
    [InlineData("binary", "wrong-status")]
    [InlineData("binary", "binary-replaced")]
    [InlineData("binary", "draft-lost")]
    [InlineData("contract", "public-refs-used")]
    [InlineData("contract", "migration-executed")]
    public Task IncorrectMaintenanceIsRejected(string operation, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyMaintenanceAsync(operation, new ScriptedSchema(fault)));

    /// <summary>Requires stable branch status and durable warning timing across polls and reopen.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-DirtyBranchDefersApply;
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    [Fact]
    public Task DirtyWaitingAgeSurvivesPollAndReopen() => VerifyDirtyWaitingAgeAsync(() => ReadScriptedWaitingAsync(null));

    /// <summary>Rejects restarting the age timer, an early or missing warning, and excess reminders.</summary>
    [Theory]
    [InlineData("early")]
    [InlineData("missing")]
    [InlineData("restarted")]
    [InlineData("duplicate")]
    public Task IncorrectDirtyWaitingAgeIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyDirtyWaitingAgeAsync(() => ReadScriptedWaitingAsync(fault)));

    /// <summary>Supplies authored timing samples with optional individual negative controls.</summary>
    private static Task<IReadOnlyList<WaitingAgeSample>> ReadScriptedWaitingAsync(string? fault) =>
        Task.FromResult<IReadOnlyList<WaitingAgeSample>>(
        [
            new("waiting_local_work", 0, "waiting_local_work", []),
            new("waiting_local_work", 899, fault == "early" ? "warning" : "waiting_local_work", []),
            new("waiting_local_work", 900, "warning", fault == "missing" ? [] : [900]),
            new("waiting_local_work", 920, "warning", fault == "duplicate" ? [900, 920] : [900]),
            new("waiting_local_work", fault == "restarted" ? 0 : 86_400, "critical", [900, 86_400]),
            new("waiting_local_work", 86_420, "critical", [900, 86_400]),
            new("waiting_local_work", 90_000, "critical", [900, 86_400, 90_000]),
        ]);

    /// <summary>Proves that readiness uses all local branches and their exact roots rather than the public ref list.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    [Fact]
    public Task MaintenanceSnapshotCoversEveryLocalBranch() =>
        VerifyMaintenanceInventoryAsync(() => ReadMaintenanceInventoryMockAsync(null));

    /// <summary>Rejects a missing unpublished branch, a stale working root, or mutation during inventory.</summary>
    [Theory]
    [InlineData("omitted-feature")]
    [InlineData("stale-working-root")]
    [InlineData("hidden-draft")]
    [InlineData("wrote-branch")]
    public Task InvalidMaintenanceSnapshotIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyMaintenanceInventoryAsync(() => ReadMaintenanceInventoryMockAsync(fault)));

    /// <summary>Provides independently specified native-ref observations and deliberately wrong variants.</summary>
    private static Task<MaintenanceInventoryObservation> ReadMaintenanceInventoryMockAsync(string? fault)
    {
        var main = new MaintenanceBranchObservation("main", "C0", "main-root", "main-root", "main-root", false);
        var feature = new MaintenanceBranchObservation("feature/unpublished", "F1", "working-feature", "committed-feature",
            "committed-feature", true);
        var observed = fault switch
        {
            "omitted-feature" => new[] { main },
            "stale-working-root" => [feature with { WorkingRoot = "committed-feature" }, main],
            "hidden-draft" => [feature with { Dirty = false }, main],
            _ => [feature, main],
        };
        var after = fault == "wrote-branch" ? new[] { feature with { Head = "A1" }, main } : new[] { feature, main };
        return Task.FromResult(new MaintenanceInventoryObservation(observed, after));
    }

    /// <summary>Proves that maintenance preflight requires a matching clean, complete attestation.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003/004, FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    [Fact]
    public Task MaintenancePreflightBindsEpochInventoryAndAncestry() =>
        VerifyMaintenancePreflightAsync(() => ReadPreflightMockAsync(null));

    /// <summary>Rejects approval after a draft, missing attestation, stale head, epoch drift, or missing expand ancestry.</summary>
    [Theory]
    [InlineData("dirty")]
    [InlineData("unattested")]
    [InlineData("inventory-changed")]
    [InlineData("epoch-changed")]
    [InlineData("expand-not-ancestor")]
    [InlineData("binary-missing-expand")]
    [InlineData("binary-unknown-expand")]
    public Task IncorrectMaintenancePreflightIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyMaintenancePreflightAsync(() => ReadPreflightMockAsync(fault)));

    /// <summary>Provides separately authored status and refusal observations for the approved cases.</summary>
    private static Task<IReadOnlyList<MaintenancePreflightSample>> ReadPreflightMockAsync(string? fault) =>
        Task.FromResult<IReadOnlyList<MaintenancePreflightSample>>(
        [
            new("verified", 200, null, null),
            new("dirty", fault == "dirty" ? 200 : 409, "maintenance_not_ready", "feature/unpublished"),
            new("unattested", fault == "unattested" ? 200 : 409, "maintenance_not_ready", null),
            new("inventory-changed", fault == "inventory-changed" ? 200 : 409, "maintenance_not_ready", null),
            new("epoch-changed", fault == "epoch-changed" ? 200 : 409, "maintenance_not_ready", null),
            new("expand-not-ancestor", fault == "expand-not-ancestor" ? 200 : 409, "maintenance_not_ready", "feature/unpublished"),
            new("binary-missing-expand", fault == "binary-missing-expand" ? 200 : 409, "maintenance_not_ready", null),
            new("binary-unknown-expand", fault == "binary-unknown-expand" ? 200 : 409, "maintenance_not_ready", null),
        ]);

    /// <summary>Exercises both directions of compatible sync and refusal of unverified stored data effects.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and
    /// ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008, TEST-MCP-229.</remarks>
    [Theory]
    [InlineData("older-to-newer")]
    [InlineData("newer-to-older")]
    [InlineData("required-extra")]
    [InlineData("changed-default")]
    [InlineData("precision-loss")]
    [InlineData("stale-target")]
    public Task MixedSchemaRequiresVerifiedStoredEffects(string scenario) =>
        VerifyMixedSchemaSyncAsync(scenario, item => ScriptMixedSchemaAsync(item, null));

    /// <summary>Proves that the oracle rejects lost data, changed schema, broken ancestry and false readiness.</summary>
    [Theory]
    [InlineData("older-to-newer", "lost-extra")]
    [InlineData("older-to-newer", "lost-link")]
    [InlineData("older-to-newer", "wrong-bool")]
    [InlineData("newer-to-older", "changed-schema")]
    [InlineData("newer-to-older", "missing-parent")]
    [InlineData("newer-to-older", "missing-receipt")]
    [InlineData("newer-to-older", "imported-migration-row")]
    [InlineData("older-to-newer", "lost-migration-row")]
    [InlineData("required-extra", "false-ready")]
    [InlineData("changed-default", "changed-note")]
    [InlineData("precision-loss", "lost-precision")]
    [InlineData("stale-target", "touched-working-root")]
    [InlineData("stale-target", "touched-staged-root")]
    [InlineData("required-extra", "missing-required-schema")]
    public Task IncorrectMixedSchemaEffectIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            VerifyMixedSchemaSyncAsync(scenario, item => ScriptMixedSchemaAsync(item, fault)));

    /// <summary>Supplies independently authored outcomes and one deliberately wrong observation when requested.</summary>
    private static Task<MixedSchemaObservation> ScriptMixedSchemaAsync(string scenario, string? fault)
    {
        var retainedExtra = scenario == "older-to-newer" ? "destination-only" : null;
        var before = new MixedSchemaValues("old", false, "medium", retainedExtra, "independent", "T9", "existing-note", 10.25m);
        var expected = new MixedSchemaObservation(409, "incompatible_schema", 2, "A1", "D0", "D0",
            "destination-root", "destination-root", "destination-root", "destination-root",
            "destination-root", "destination-root", "destination-schema", before, before, [], null, 0, 0);
        if (scenario is "older-to-newer" or "newer-to-older")
        {
            expected = new(200, "applied", null, "A1", "D0", "M1", "destination-root", "merged-root",
                "destination-root", "merged-root", "destination-root", "merged-root", "destination-schema",
                before, new("imported", true, "high", retainedExtra, "independent", "T9", "existing-note", 10.25m),
                ["D0", "A1"], "M1", 0, 0);
        }

        IReadOnlyList<string> history = scenario == "older-to-newer" ? ["S0|10.0.0", "S1|10.0.0"] : ["S0|10.0.0"];
        expected = expected with { MigrationHistoryBefore = history, MigrationHistoryAfter = history };
        return Task.FromResult(fault switch
        {
            "imported-migration-row" => expected with { MigrationHistoryAfter = ["S0|10.0.0", "S1|10.0.0"] },
            "lost-migration-row" => expected with { MigrationHistoryAfter = ["S0|10.0.0"] },
            "lost-extra" => expected with { After = expected.After with { Extra = null } },
            "lost-link" => expected with { After = expected.After with { LinkedId = "" } },
            "wrong-bool" => expected with { After = expected.After with { Done = false } },
            "changed-schema" => expected with { AfterSchema = "source-schema" },
            "missing-parent" => expected with { Parents = ["A1"] },
            "missing-receipt" => expected with { ReceiptHead = null },
            "false-ready" => expected with { Status = 200 },
            "changed-note" => expected with { After = expected.After with { Note = "different" } },
            "lost-precision" => expected with { After = expected.After with { Amount = 10.2m } },
            "touched-working-root" => expected with { AfterWorkingRoot = "different" },
            "touched-staged-root" => expected with { AfterStagedRoot = "different" },
            "missing-required-schema" => expected with { RequiredSchema = null },
            _ => expected,
        });
    }

    private static async Task VerifySyncAsync(string kind, ISchemaProbe probe)
    {
        var input = new SyncInput(Target, kind, "C0", kind == "dirty" ? "A1" : "S1", 1, kind == "dirty" ? 1 : 2);
        var result = await probe.SyncAsync(input).ConfigureAwait(true);
        Assert.Equal("T9", result.UnrelatedRow);
        Assert.Equal("T7", result.DependencyTarget);
        Assert.Equal(input.Incoming, result.FetchedHead);
        Assert.Equal(0, result.Migrations);
        Assert.Equal(0, result.BinaryReplacements);

        switch (kind)
        {
            case "dirty":
                Assert.Equal("waiting_local_work", result.Diagnostic);
                Assert.Equal("C0", result.LiveHead);
                Assert.Equal("draft", result.DraftTitle);
                Assert.Equal("draft-root", result.DraftFingerprint);
                Assert.Equal(900, result.WarningAgeSeconds);
                Assert.True(result.StatusWarning);
                Assert.True(result.InboxWarning);
                break;
            case "incompatible":
                Assert.Equal(409, result.HttpStatus);
                Assert.Equal("incompatible_schema", result.Diagnostic);
                Assert.Equal(2, result.RequiredSchema);
                Assert.Equal("C0", result.LiveHead);
                Assert.Equal(new TypedTodo(3, false, "old"), result.Todo);
                Assert.Null(result.ReceiptHead);
                break;
            case "equivalent":
                Assert.Equal("M1", result.LiveHead);
                Assert.Equal(new TypedTodo(7, true, "imported"), result.Todo);
                Assert.Equal(new[] { "C0", "S1" }, result.Ancestors.Order(StringComparer.Ordinal));
                Assert.Equal("M1", result.ReceiptHead);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>Checks the authoritative branch observations after guarded adoption of the designated schema release.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and
    /// ac-FeatureBranchSchemaCatchUp, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    private static async Task VerifyUpgradeAsync(string kind, ISchemaProbe probe)
    {
        var input = kind == "unpublished-main"
            ? new UpgradeInput(Target, kind, "C0", "B1", "S1")
            : new UpgradeInput(Feature, kind, "C0", "F1", "S1");
        var result = await probe.UpgradeAsync(input).ConfigureAwait(true);
        Assert.Equal(input.Incoming, result.AppliedSchemaHead);
        Assert.Equal(0, result.LocalProjectMigrations);

        if (kind == "unpublished-main")
        {
            Assert.Equal("M1", result.LiveHead);
            Assert.Equal(new[] { "B1", "C0", "S1" }, result.Ancestors.Order(StringComparer.Ordinal));
            Assert.Equal("local-edit", result.CommittedTitle);
            Assert.Equal("F1", result.UnchangedBranchHead);
        }
        else
        {
            Assert.True(result.FaithfulWriteBeforeCatchUp);
            Assert.False(result.SchemaWriteBeforeCatchUp);
            Assert.True(result.SchemaWriteAfterCatchUp);
            Assert.Equal("M2", result.LiveHead);
            Assert.Equal(new[] { "C0", "F1", "S1" }, result.Ancestors.Order(StringComparer.Ordinal));
            Assert.Equal("feature-edit", result.CommittedTitle);
            Assert.Equal("feature-draft", result.ProtectedDraft);
            Assert.Equal("F1", result.HeadWhileDraftProtected);
            Assert.Equal("M1", result.UnchangedBranchHead);
        }
    }

    private static async Task VerifyMaintenanceAsync(string operation, ISchemaProbe probe)
    {
        var input = new MaintenanceInput(operation, Feature, "F1", "S1",
            Dirty: operation == "binary", Attested: false);
        var result = await probe.PreflightAsync(input).ConfigureAwait(true);

        Assert.Equal(409, result.Status);
        Assert.Equal("maintenance_not_ready", result.Diagnostic);
        Assert.Equal(Feature, result.BlockedBranch);
        Assert.Equal("F1", result.BranchHead);
        Assert.Equal(0, result.Migrations);
        Assert.Equal(0, result.BinaryReplacements);
        if (operation == "binary")
        {
            Assert.Equal("feature-draft", result.Draft);
        }
    }

    /// <summary>Admits the requested workflow and queries independent branch, storage and preflight observations.</summary>
    private interface ISchemaProbe
    {
        Task<SyncObservation> SyncAsync(SyncInput input);

        Task<UpgradeObservation> UpgradeAsync(UpgradeInput input);

        Task<MaintenanceObservation> PreflightAsync(MaintenanceInput input);
    }

    private sealed record SyncInput(BranchKey Target, string Kind, string Local, string Incoming, int LocalSchema, int IncomingSchema);

    private sealed record TypedTodo(int Priority, bool Done, string Title);

    private sealed record SyncObservation(string Diagnostic, int HttpStatus, string FetchedHead, string LiveHead,
        string DraftTitle, string DraftFingerprint, int WarningAgeSeconds, bool StatusWarning, bool InboxWarning,
        int RequiredSchema, TypedTodo Todo, string UnrelatedRow, string DependencyTarget, IReadOnlyList<string> Ancestors,
        string? ReceiptHead, int Migrations, int BinaryReplacements);

    private sealed record UpgradeInput(BranchKey Target, string Kind, string Baseline, string Local, string Incoming);

    private sealed record UpgradeObservation(string LiveHead, IReadOnlyList<string> Ancestors, string CommittedTitle,
        string ProtectedDraft, bool FaithfulWriteBeforeCatchUp, bool SchemaWriteBeforeCatchUp, bool SchemaWriteAfterCatchUp,
        string AppliedSchemaHead, int LocalProjectMigrations, string UnchangedBranchHead, string? HeadWhileDraftProtected);

    private sealed record MaintenanceInput(string Operation, BranchKey Feature, string FeatureHead, string PublicHead, bool Dirty, bool Attested);

    private sealed record MaintenanceObservation(int Status, string Diagnostic, BranchKey BlockedBranch, string BranchHead,
        string Draft, int Migrations, int BinaryReplacements);

    /// <summary>Supplies independently specified observed data and deliberately incorrect controls.</summary>
    private sealed class ScriptedSchema(string? fault = null) : ISchemaProbe
    {
        public Task<SyncObservation> SyncAsync(SyncInput input)
        {
            Assert.Equal(new BranchKey("Atlas", "main"), input.Target);
            Assert.Equal("C0", input.Local);
            Assert.Equal(1, input.LocalSchema);
            Assert.Equal(input.Kind == "dirty" ? "A1" : "S1", input.Incoming);
            Assert.Equal(input.Kind == "dirty" ? 1 : 2, input.IncomingSchema);
            var retained = new TypedTodo(3, false, "old");
            var observed = input.Kind switch
            {
                "dirty" => new SyncObservation("waiting_local_work", 200, "A1", "C0",
                    "draft", "draft-root", 900, true, true, 1, retained, "T9", "T7", ["C0"], null, 0, 0),
                "incompatible" => new SyncObservation("incompatible_schema", 409, "S1", "C0",
                    "", "clean-root", 0, false, false, 2, retained, "T9", "T7", ["C0"], null, 0, 0),
                "equivalent" => new SyncObservation("applied", 200, "S1", "M1",
                    "", "clean-root", 0, false, false, 2, new TypedTodo(7, true, "imported"),
                    "T9", "T7", ["C0", "S1"], "M1", 0, 0),
                _ => throw new ArgumentOutOfRangeException(nameof(input)),
            };

            return Task.FromResult(fault switch
            {
                "moved-live-head" => observed with { LiveHead = "A1" },
                "draft-lost" => observed with { DraftTitle = "old", DraftFingerprint = "clean-root" },
                "warning-omitted" => observed with { InboxWarning = false },
                "wrong-status" => observed with { HttpStatus = 200 },
                "wrong-version" => observed with { RequiredSchema = 1 },
                "target-row-changed" => observed with { UnrelatedRow = "T8" },
                "wrong-typed-data" => observed with { Todo = new TypedTodo(7, false, "imported") },
                "relationship-lost" => observed with { DependencyTarget = "" },
                "ancestry-lost" => observed with { Ancestors = ["C0"] },
                "receipt-lost" => observed with { ReceiptHead = null },
                "unnecessary-migration" => observed with { Migrations = 1 },
                _ => observed,
            });
        }

        public Task<UpgradeObservation> UpgradeAsync(UpgradeInput input)
        {
            Assert.Equal("C0", input.Baseline);
            Assert.Equal("S1", input.Incoming);
            var isFeature = input.Kind == "feature-catch-up";
            Assert.Equal(isFeature ? new BranchKey("Atlas", "feature") : new BranchKey("Atlas", "main"), input.Target);
            Assert.Equal(isFeature ? "F1" : "B1", input.Local);
            var observed = isFeature
                ? new UpgradeObservation("M2", ["C0", "F1", "S1"], "feature-edit", "feature-draft", true, false, true,
                    "S1", 0, "M1", "F1")
                : new UpgradeObservation("M1", ["C0", "B1", "S1"], "local-edit", "", false, false, false,
                    "S1", 0, "F1", null);

            return Task.FromResult(fault switch
            {
                "local-history-lost" or "feature-ancestry-lost" => observed with { Ancestors = ["C0", "S1"] },
                "value-lost" => observed with { CommittedTitle = "old" },
                "faithful-write-refused" => observed with { FaithfulWriteBeforeCatchUp = false },
                "used-main-attestation" => observed with { SchemaWriteBeforeCatchUp = true },
                "draft-lost" => observed with { ProtectedDraft = "" },
                "wrong-release" => observed with { AppliedSchemaHead = "S2" },
                "node-authored-migration" => observed with { LocalProjectMigrations = 1 },
                "another-branch-moved" => observed with { UnchangedBranchHead = "unexpected-merge" },
                "dirty-head-moved" => observed with { HeadWhileDraftProtected = "M2" },
                "upgrade-after-write-refused" => observed with { SchemaWriteAfterCatchUp = false },
                _ => observed,
            });
        }

        public Task<MaintenanceObservation> PreflightAsync(MaintenanceInput input)
        {
            Assert.Equal(new BranchKey("Atlas", "feature"), input.Feature);
            Assert.Equal("F1", input.FeatureHead);
            Assert.Equal("S1", input.PublicHead);
            Assert.Equal(input.Operation == "binary", input.Dirty);
            Assert.False(input.Attested);

            return Task.FromResult(new MaintenanceObservation(
                fault is "wrong-status" or "public-refs-used" ? 200 : 409,
                "maintenance_not_ready",
                new BranchKey("Atlas", "feature"), "F1",
                input.Dirty && fault != "draft-lost" ? "feature-draft" : "",
                fault == "migration-executed" ? 1 : 0, fault == "binary-replaced" ? 1 : 0));
        }
    }
}
