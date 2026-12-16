namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Contract assertions shared by the clean merge, domain validation and branch gate scenarios.</summary>
/// <remarks>2026-12-10, TASK-FEDPH6-001. FR-MCP-178 ac-ThreeWriterCleanConvergence,
/// FR-MCP-180 ac-CleanMergeCanFailDomainValidation and FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit.
/// TEST-MCP-226, TEST-MCP-228 and TEST-MCP-237.</remarks>
internal static class FederationMergeReviewContract
{
    /// <summary>Requires both the selected incoming branch and its exact native head.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-DirtyBranchDefersApply and ac-IncompatibleSchemaDoesNotApply,
    /// FR-MCP-186 ac-FeatureBranchSchemaCatchUp, TR-MCP-FEDERATION-008/013 and TEST-MCP-229/234.</remarks>
    internal static async Task VerifyStageBranchAsync(string expectedBranch, string expectedHead,
        Func<Task<(string Branch, string Head)>> readSelected)
    {
        var selected = await readSelected().ConfigureAwait(true);
        Assert.Equal((expectedBranch, expectedHead), selected);
    }

    /// <summary>Requires a verified schema release diagnostic while protecting the exact local native roots.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// TR-MCP-FEDERATION-008, TEST-MCP-229.</remarks>
    internal static async Task VerifySchemaReleaseDiagnosticAsync(string scenario, Func<Task<SchemaReleaseDiagnostic>> run)
    {
        var result = await run().ConfigureAwait(true);
        var expected = scenario == "bound-release"
            ? new RequiredSchema("2", "maintenance/schema-2", "S1", "A1")
            : null;
        Assert.Equal("incompatible_schema", result.Outcome);
        Assert.Equal(expected, result.Required);
        Assert.Equal(expected, result.Reopened);
        Assert.Null(result.ReopenedAfterEpochChange);
        Assert.Equal(new MaintenanceBranchObservation("main", "B1", "owner-root", "owner-root", "owner-root", false),
            result.Owner);
    }

    /// <summary>Exact protected schema revision and subscribed target associated with an incompatible operation.</summary>
    internal sealed record RequiredSchema(string Version, string Ref, string Commit, string Target);

    /// <summary>Observed refusal, reopened diagnosis in the current epoch, and independent local native roots.</summary>
    /// <remarks>2026-12-15: FR-MCP-179 ac-HubRestoreFromOlderBackup, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// TR-MCP-FEDERATION-006/008, TEST-MCP-227/229. A restored hub may announce the same content hash under a new authority.</remarks>
    internal sealed record SchemaReleaseDiagnostic(string Outcome, RequiredSchema? Required,
        RequiredSchema? Reopened, MaintenanceBranchObservation Owner)
    {
        /// <summary>Diagnosis read after the same observed heads are advertised in a new epoch.</summary>
        public RequiredSchema? ReopenedAfterEpochChange { get; init; }
    }

    /// <summary>Verifies the exact durable refusal returned by the explicit sync mutation.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// TR-MCP-FEDERATION-008/010, TEST-MCP-229. Only the authenticated request's own generation may bind this outcome.</remarks>
    internal static void VerifySyncConflict(SyncConflict expected, SyncConflict actual)
    {
        Assert.Equal(409, actual.Status);
        Assert.Equal("incompatible_schema", actual.Code);
        Assert.Equal(expected.RequestId, actual.RequestId);
        Assert.Equal(expected.ReceiptId, actual.ReceiptId);
        Assert.Equal(expected.Epoch, actual.Epoch);
        Assert.Equal(expected.Generation, actual.Generation);
        Assert.Equal(expected.Target, actual.Target);
        Assert.Equal(expected.RequiredVersion, actual.RequiredVersion);
        Assert.Equal(expected.RequiredCommit, actual.RequiredCommit);
    }

    /// <summary>Observed HTTP conflict and the independent identifiers of the excluded native change.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
    internal sealed record SyncConflict(int Status, string Code, Guid RequestId, Guid ReceiptId, Guid Epoch, long Generation,
        string Target, string RequiredVersion, string RequiredCommit);

    /// <summary>Checks production or scripted observations at the approved elapsed-time boundaries.</summary>
    internal static async Task VerifyDirtyWaitingAgeAsync(Func<Task<IReadOnlyList<WaitingAgeSample>>> observe)
    {
        var samples = await observe().ConfigureAwait(true);
        Assert.Collection(samples,
            initial => CheckWaitingAge(initial, 0, "waiting_local_work", []),
            early => CheckWaitingAge(early, 899, "waiting_local_work", []),
            warning => CheckWaitingAge(warning, 900, "warning", [900]),
            sameHour => CheckWaitingAge(sameHour, 920, "warning", [900]),
            reopened => CheckWaitingAge(reopened, 86_400, "critical", [900, 86_400]),
            earlyRepeat => CheckWaitingAge(earlyRepeat, 86_420, "critical", [900, 86_400]),
            hourly => CheckWaitingAge(hourly, 90_000, "critical", [900, 86_400, 90_000]));
    }

    /// <summary>Requires exact elapsed status and all durable reminder offsets collected independently.</summary>
    private static void CheckWaitingAge(WaitingAgeSample actual, int age, string severity, int[] offsets)
    {
        Assert.Equal("waiting_local_work", actual.Outcome);
        Assert.Equal(age, actual.AgeSeconds);
        Assert.Equal(severity, actual.Severity);
        Assert.Equal(offsets, actual.NoticeOffsets);
    }

    /// <summary>One branch's current wait state and its separately observed durable notice history.</summary>
    internal sealed record WaitingAgeSample(string Outcome, int AgeSeconds, string Severity, IReadOnlyList<int> NoticeOffsets);

    /// <summary>Checks the independently captured refs and roots before and after a maintenance inventory read.</summary>
    /// <remarks>2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    internal static async Task VerifyMaintenanceInventoryAsync(Func<Task<MaintenanceInventoryObservation>> inspect)
    {
        var observed = await inspect().ConfigureAwait(true);
        var expected = new MaintenanceBranchObservation[]
        {
            new("feature/unpublished", "F1", "working-feature", "committed-feature", "committed-feature", true),
            new("main", "C0", "main-root", "main-root", "main-root", false),
        };
        Assert.Equal(expected, observed.Inventory);
        Assert.Equal(expected, observed.After);
    }

    /// <summary>A native branch observation read independently of publication state.</summary>
    internal sealed record MaintenanceBranchObservation(string Branch, string Head, string WorkingRoot,
        string StagedRoot, string CommittedRoot, bool Dirty);

    /// <summary>The inventory returned by maintenance and an independent reread of the protected native state.</summary>
    internal sealed record MaintenanceInventoryObservation(IReadOnlyList<MaintenanceBranchObservation> Inventory,
        IReadOnlyList<MaintenanceBranchObservation> After);

    /// <summary>Checks the exact status, code and reported branch for private deployment/contract readiness.</summary>
    /// <remarks>2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    internal static async Task VerifyMaintenancePreflightAsync(Func<Task<IReadOnlyList<MaintenancePreflightSample>>> run)
    {
        var observations = await run().ConfigureAwait(true);
        MaintenancePreflightSample[] expected =
        [
            new("verified", 200, null, null),
            new("dirty", 409, "maintenance_not_ready", "feature/unpublished"),
            new("unattested", 409, "maintenance_not_ready", null),
            new("inventory-changed", 409, "maintenance_not_ready", null),
            new("epoch-changed", 409, "maintenance_not_ready", null),
            new("expand-not-ancestor", 409, "maintenance_not_ready", "feature/unpublished"),
            new("binary-missing-expand", 409, "maintenance_not_ready", null),
            new("binary-unknown-expand", 409, "maintenance_not_ready", null),
        ];
        Assert.Equal(expected, observations);
    }

    /// <summary>One independent maintenance readiness observation at the reviewed boundary.</summary>
    internal sealed record MaintenancePreflightSample(string Scenario, int Status, string? Code, string? BlockedBranch);

    /// <summary>Checks the independent native effect, normal ancestry and receipt or the exact refusal and unmodified target.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and
    /// ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008, TEST-MCP-229. The observer supplies measured rows and pins.</remarks>
    internal static async Task VerifyMixedSchemaSyncAsync(string scenario, Func<string, Task<MixedSchemaObservation>> observe)
    {
        var result = await observe(scenario).ConfigureAwait(true);
        var retainedExtra = scenario == "older-to-newer" ? "destination-only" : null;
        Assert.Equal(new MixedSchemaValues("old", false, "medium", retainedExtra, "independent", "T9", "existing-note", 10.25m), result.Before);
        Assert.Equal("D0", result.BeforeHead);
        Assert.Equal("A1", result.FetchedHead);
        Assert.Equal("destination-schema", result.AfterSchema);
        Assert.Equal(0, result.Migrations);
        Assert.Equal(0, result.BinaryReplacements);
        // 2026-12-15: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync, TEST-MCP-229.
        // Retaining the destination schema also retains its exact installed migration ledger.
        Assert.Equal(result.MigrationHistoryBefore, result.MigrationHistoryAfter);

        if (scenario is "older-to-newer" or "newer-to-older")
        {
            Assert.Equal(200, result.Status);
            Assert.Equal("applied", result.Code);
            Assert.Null(result.RequiredSchema);
            Assert.Equal(new MixedSchemaValues("imported", true, "high", retainedExtra, "independent", "T9", "existing-note", 10.25m), result.After);
            Assert.Equal("M1", result.AfterHead);
            Assert.Equal(new[] { "A1", "D0" }, result.Parents.Order(StringComparer.Ordinal));
            Assert.Equal("M1", result.ReceiptHead);
            return;
        }

        Assert.Equal(409, result.Status);
        Assert.Equal("incompatible_schema", result.Code);
        Assert.Equal(2, result.RequiredSchema);
        Assert.Equal(result.Before, result.After);
        Assert.Equal(result.BeforeHead, result.AfterHead);
        Assert.Equal(result.BeforeCommittedRoot, result.AfterCommittedRoot);
        Assert.Equal(result.BeforeWorkingRoot, result.AfterWorkingRoot);
        Assert.Equal(result.BeforeStagedRoot, result.AfterStagedRoot);
        Assert.Empty(result.Parents);
        Assert.Null(result.ReceiptHead);
    }

    /// <summary>Explicit typed values, retained unrelated data and the independently read relationship.</summary>
    internal sealed record MixedSchemaValues(string Title, bool Done, string Priority, string? Extra,
        string Unrelated, string LinkedId, string Note, decimal Amount);

    /// <summary>One exact mixed-schema operation's outcome, physical schema, native pins, rows, ancestry and receipt.</summary>
    internal sealed record MixedSchemaObservation(int Status, string Code, int? RequiredSchema, string FetchedHead,
        string BeforeHead, string AfterHead, string BeforeCommittedRoot, string AfterCommittedRoot,
        string BeforeWorkingRoot, string AfterWorkingRoot, string BeforeStagedRoot, string AfterStagedRoot,
        string AfterSchema, MixedSchemaValues Before, MixedSchemaValues After, IReadOnlyList<string> Parents, string? ReceiptHead,
        int Migrations, int BinaryReplacements)
    {
        /// <summary>Exact ordered native migration ledger of the owning branch before policy evaluation.</summary>
        /// <remarks>2026-12-15: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync, TEST-MCP-229.</remarks>
        public IReadOnlyList<string> MigrationHistoryBefore { get; init; } = [];

        /// <summary>Exact ordered migration ledger read independently after the sync outcome.</summary>
        /// <remarks>2026-12-15: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync, TEST-MCP-229.</remarks>
        public IReadOnlyList<string> MigrationHistoryAfter { get; init; } = [];
    }

    internal static readonly BranchKey Target = new("Atlas", "main");

    internal static Task VerifyThreeWriterConvergenceAsync(IMergeReviewProbe probe) =>
        VerifyThreeWriterConvergenceAsync(probe.MergeThreeWritersAsync);

    /// <summary>Runs the same assertions when the native binding supplies only the convergence scenario.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence and TEST-MCP-226.</remarks>
    internal static async Task VerifyThreeWriterConvergenceAsync(Func<ThreeWriterInput, Task<ThreeWriterObservation>> run)
    {
        var input = new ThreeWriterInput(Target, "C0", new TodoValues("old", "old", "low"),
            new WriterChange("A1", "T1.title", "A"),
            new WriterChange("B1", "T1.description", "B"),
            new WriterChange("H1", "T2.priority", "high"));

        var observed = await run(input).ConfigureAwait(true);

        Assert.Equal("M1", observed.First.Head);
        Assert.Equal(new[] { "A1", "B1" }, observed.First.Parents.Order(StringComparer.Ordinal));
        Assert.Equal("M2", observed.Second.Head);
        Assert.Equal(new[] { "H1", "M1" }, observed.Second.Parents.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "A", "B", "H" }, observed.Peers.Select(peer => peer.Node).Order(StringComparer.Ordinal));
        Assert.All(observed.Peers, peer =>
        {
            Assert.Equal("M2", peer.Head);
            Assert.Equal(new TodoValues("A", "B", "high"), peer.Values);
            Assert.Equal(new[] { "A1", "B1", "C0", "H1", "M1" }, peer.Ancestors.Order(StringComparer.Ordinal));
        });
    }

    internal static Task VerifyDependencyCycleAsync(IMergeReviewProbe probe) =>
        VerifyDependencyCycleAsync(probe.MergeDependenciesAsync);

    /// <summary>Runs the retained dependency-cycle assertions with independently observed native state.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-180 ac-CleanMergeCanFailDomainValidation and TEST-MCP-228.</remarks>
    internal static async Task VerifyDependencyCycleAsync(Func<DependencyInput, Task<DependencyObservation>> run)
    {
        var input = new DependencyInput(Target, "C0", "B1", "A1",
            new DependencyEdge("T1", "T2"),
            new DependencyEdge("T2", "T1"));

        var observed = await run(input).ConfigureAwait(true);

        Assert.Empty(observed.CellConflicts);
        Assert.Equal(new[] { input.LocalEdge, input.IncomingEdge },
            observed.CandidateEdges.OrderBy(edge => edge.Source, StringComparer.Ordinal));
        Assert.Equal("dependency_cycle", observed.Diagnostic);
        Assert.Equal("B1", observed.LiveHeadBefore);
        Assert.Equal(observed.LiveHeadBefore, observed.LiveHeadAfter);
        Assert.Equal("B1", observed.PublicHeadAfter);
        Assert.Equal(0, observed.LiveHeadWrites);
    }

    internal static Task VerifyAdmittedEditAsync(IMergeReviewProbe probe) =>
        VerifyAdmittedEditAsync(probe.IntegrateDuringEditAsync);

    /// <summary>Runs the retained admission ordering assertions against a native owner-gate observation.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit and TEST-MCP-237.</remarks>
    internal static async Task VerifyAdmittedEditAsync(Func<AdmittedEditInput, Task<AdmittedEditObservation>> run)
    {
        var input = new AdmittedEditInput(Target, "B1", "A1", "clean-root", "draft-root", "changed");

        var observed = await run(input).ConfigureAwait(true);

        Assert.Equal(new[] { "edit-admitted", "integration-waiting", "edit-released", "fingerprint-reread" },
            observed.GateEvents);
        Assert.Equal("B1", observed.HeadDuringEdit);
        Assert.Equal("clean-root", observed.InitialFingerprint);
        Assert.Equal("draft-root", observed.RevalidatedFingerprint);
        Assert.Equal("waiting_local_work", observed.Diagnostic);
        Assert.Equal("B1", observed.LiveHeadAfter);
        Assert.Equal("draft-root", observed.DraftFingerprintAfter);
        Assert.Equal("changed", observed.DraftTitleAfter);
        Assert.Equal(0, observed.LiveHeadWrites);
    }

    /// <summary>Runs each contract step and reads independent history, domain and branch observations.</summary>
    internal interface IMergeReviewProbe
    {
        Task<ThreeWriterObservation> MergeThreeWritersAsync(ThreeWriterInput input);

        Task<DependencyObservation> MergeDependenciesAsync(DependencyInput input);

        Task<AdmittedEditObservation> IntegrateDuringEditAsync(AdmittedEditInput input);
    }

    internal sealed record BranchKey(string Project, string Branch);

    internal sealed record TodoValues(string Title, string Description, string Priority);

    internal sealed record WriterChange(string Head, string Field, string Value);

    internal sealed record ThreeWriterInput(BranchKey Target, string Baseline, TodoValues BaselineValues,
        WriterChange First, WriterChange Second, WriterChange Hub);

    internal sealed record MergeCommit(string Head, IReadOnlyList<string> Parents);

    internal sealed record PeerHead(string Node, string Head, TodoValues Values, IReadOnlyList<string> Ancestors);

    internal sealed record ThreeWriterObservation(MergeCommit First, MergeCommit Second, IReadOnlyList<PeerHead> Peers);

    internal sealed record DependencyEdge(string Source, string Target);

    internal sealed record DependencyInput(BranchKey Target, string CommonAncestor, string LocalHead, string IncomingHead,
        DependencyEdge LocalEdge, DependencyEdge IncomingEdge);

    internal sealed record DependencyObservation(IReadOnlyList<string> CellConflicts,
        IReadOnlyList<DependencyEdge> CandidateEdges, string Diagnostic, string LiveHeadBefore,
        string LiveHeadAfter, string PublicHeadAfter, int LiveHeadWrites);

    internal sealed record AdmittedEditInput(BranchKey Target, string LocalHead, string IncomingHead,
        string InitialFingerprint, string NewFingerprint, string NewTitle);

    internal sealed record AdmittedEditObservation(IReadOnlyList<string> GateEvents, string HeadDuringEdit,
        string InitialFingerprint, string RevalidatedFingerprint, string Diagnostic, string LiveHeadAfter,
        string DraftFingerprintAfter, string DraftTitleAfter, int LiveHeadWrites);
}
