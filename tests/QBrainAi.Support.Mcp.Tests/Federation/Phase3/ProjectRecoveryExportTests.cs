namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Tests recovery of all classified domains on all branches and the operational backup boundary.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-004; FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
public sealed class ProjectRecoveryExportTests
{
    /// <summary>Checks that accepted recovery retains unpublished refs and draft rows without making history.</summary>
    [Fact]
    public void FullProjectRecoveryPreservesAllDomains() =>
        ProjectRecoveryExportContract.AssertExport(VerifiedExport());

    /// <summary>Verifies missing memory or branch evidence blocks verification and routing changes.</summary>
    /// <param name="omission">The specific absence surfaced by the verification refusal.</param>
    [Theory]
    [InlineData("memories/W1")]
    [InlineData("branches/feature")]
    public void IncompleteRecoveryCannotSwitchRouting(string omission) =>
        ProjectRecoveryExportContract.AssertBlocked(
            omission,
            new("migration_verification_failed", omission, false, 0));

    /// <summary>Proves success assertions detect all-domain, branch and quiescence failures.</summary>
    /// <param name="fault">One omitted or corrupted independently observed output.</param>
    [Theory]
    [InlineData("missing-memory")]
    [InlineData("missing-branch")]
    [InlineData("lost-draft")]
    [InlineData("history-created")]
    [InlineData("new-routing")]
    [InlineData("mismatched-backup-boundary")]
    [InlineData("missing-archive-ref")]
    [InlineData("audit-unreconciled")]
    public void IncompleteExportReadbackIsDetected(string fault)
    {
        var export = VerifiedExport();
        var observation = fault switch
        {
            "missing-memory" => export with { VerifiedDomains = export.VerifiedDomains
                .Where(domain => domain != "memories").ToArray() },
            "missing-branch" => export with { VerifiedBranches = ["main"] },
            "lost-draft" => export with { DraftTitle = "published" },
            "history-created" => export with { CreatedDoltCommits = 1 },
            "new-routing" => export with { RoutingChanged = true },
            "mismatched-backup-boundary" => export with { OperationalBackupBoundary = "Q2" },
            "missing-archive-ref" => export with { ArchivedHeads = ["A1"] },
            "audit-unreconciled" => export with { AuditReconciled = false },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProjectRecoveryExportContract.AssertExport(observation));
    }

    /// <summary>Checks intact graph, tombstones and archive ancestry on both branch snapshots.</summary>
    [Fact]
    public void BranchSnapshotsRetainExactGraphAndTombstones() =>
        ProjectRecoveryBranchContract.AssertBranchSnapshots(ScriptedBranchSnapshots(), "original.sqlite");

    /// <summary>Checks independently corrupted branch outputs each invalidate acceptance.</summary>
    /// <param name="fault">The damaged recovery artifact selected for this run.</param>
    [Theory]
    [InlineData("missing-flow-step")]
    [InlineData("unlink-session-action")]
    [InlineData("lose-tombstone")]
    [InlineData("insert-foreign-project-row")]
    [InlineData("archive-missing-ancestor")]
    [InlineData("reuse-original-file")]
    [InlineData("same-sqlite-for-both-branches")]
    [InlineData("wrong-working-root")]
    [InlineData("foreign-key-check-fails")]
    public void UnsafeBranchSnapshotReadbackIsDetected(string fault)
    {
        var snapshots = ScriptedBranchSnapshots();
        var feature = snapshots[0];
        var main = snapshots[1];
        snapshots[0] = fault switch
        {
            "missing-flow-step" => feature with { Rows = feature.Rows.Where(row => row.Key != "U1/flow/F/step/1").ToArray() },
            "unlink-session-action" => feature with { Rows = feature.Rows.Select(row => row.Key == "S1/turn/1/action/1" ? row with { Parent = "S1" } : row).ToArray() },
            "lose-tombstone" => feature with { Rows = feature.Rows.Select(row => row.Key == "W1" ? row with { Deleted = false } : row).ToArray() },
            "insert-foreign-project-row" => feature with { Rows = [.. feature.Rows, new("todos", "OtherProject", null, "hidden")] },
            "archive-missing-ancestor" => feature with { ArchiveParent = "" },
            "reuse-original-file" => feature with { SqlitePath = "original.sqlite" },
            "same-sqlite-for-both-branches" => feature with { SqlitePath = main.SqlitePath },
            "wrong-working-root" => feature with { WorkingRoot = "F1-committed" },
            "foreign-key-check-fails" => feature with { ForeignKeyViolations = ["TodoRequirementLinks/R1"] },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            ProjectRecoveryBranchContract.AssertBranchSnapshots(snapshots, "original.sqlite"));
    }

    /// <summary>Proves the exact portable field assertion against independent good and damaged storage replies.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-1/2/3; FR-MCP-187
    /// ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    [Theory]
    [InlineData("portable")]
    [InlineData("host-path")]
    [InlineData("protected-layer")]
    [InlineData("null-conflated")]
    [InlineData("unicode-changed")]
    [InlineData("wrong-project")]
    public void PortableWorkspaceConfigurationMatchesTheClassifiedFields(string fault)
    {
        const string project = "be523c80-5c55-4543-8a2b-de38db0150cb";
        Dictionary<string, string?> row = new(StringComparer.Ordinal)
        {
            ["WorkspaceId"] = project,
            ["ImplementPrompt"] = "",
            ["PlanPrompt"] = null,
            ["StatusPrompt"] = "verified",
            ["Name"] = "Atlas café",
            ["PromptTemplate"] = "portable κόσμος",
        };
        if (fault == "portable")
        {
            PortableWorkspaceSeedContract.AssertPortableConfiguration(row, project);
            return;
        }

        switch (fault)
        {
            case "host-path": row.Add("DataDirectory", "/host/private-data"); break;
            case "protected-layer": row.Add("CurrentRequirementLayerKey", "host-layer"); break;
            case "null-conflated": row["PlanPrompt"] = ""; break;
            case "unicode-changed": row["PromptTemplate"] = "portable"; break;
            case "wrong-project": row["WorkspaceId"] = "/machine/path"; break;
        }

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            PortableWorkspaceSeedContract.AssertPortableConfiguration(row, project));
    }

    private static RecoveryBranchSnapshot[] ScriptedBranchSnapshots()
    {
        RecoveryGraphRow[] feature =
        [
            new("aliases", "Atlas/LA/todo/legacy-1", "T1", "legacy-1"),
            new("promoted-sessions", "S1/turn/1/action/1", "S1/turn/1", "local action"),
            new("promoted-sessions", "S1/turn/1", "S1", "restore request"),
            new("promoted-sessions", "S1", null, "sanitized session"),
            new("portable-settings", "K1", null, "user-defined prompt"),
            new("memories", "W1/version/3", "W1", "previous mémoire", 3),
            new("memories", "W1", null, "workspace mémoire", 4, true),
            new("use-cases", "U1/flow/F/step/1", "U1/flow/F", "verify"),
            new("use-cases", "U1/flow/F", "U1", "restore flow"),
            new("use-cases", "U1/actor/A", "U1", "operator"),
            new("use-cases", "U1", null, "operator recovery", 1),
            new("requirements", "R1/map/TR1", "R1", "TR1"),
            new("requirements", "R1/ac/1", "R1", "observable requirement"),
            new("requirements", "R1", null, "functional requirement", 3),
            new("todos", "T2", null, "draft", 2),
            new("todos", "T1/requirement/R1", "T1", "R1"),
            new("todos", "T1/document", "T1", "external document"),
            new("todos", "T1/task/0", "T1", "native recovery test"),
            new("todos", "T1/list/0", "T1", "list value"),
            new("todos", "T1", null, "post-cutover", 2),
        ];
        var main = feature.Select(row => row.Key == "T2" ? row with { Value = "accepted", Version = 1 } : row).ToArray();
        return
        [
            new("feature", "F1", "F1-draft", "recovery-feature.sqlite", "F1", "A1", feature, []),
            new("main", "A1", "A1-clean", "recovery-main.sqlite", "A1", "C0", main, []),
        ];
    }

    private static ProjectRecoveryReadback VerifiedExport() =>
        new(["main", "feature"], ["A1", "F1"],
            ["todos", "requirements", "use-cases", "memories", "portable-settings", "promoted-sessions", "aliases"],
            "draft", "Q1", "Q1", true, true, 0, false);
}

/// <summary>Independent readback of fresh snapshots, retained refs and protected backup state.</summary>
/// <param name="VerifiedBranches">Branches whose snapshots passed typed row and relational verification.</param>
/// <param name="ArchivedHeads">Heads independently reachable in the retained Dolt archive.</param>
/// <param name="VerifiedDomains">Domains verified on every captured branch.</param>
/// <param name="DraftTitle">Uncommitted feature TODO title read from the recovered working set.</param>
/// <param name="ProjectCaptureBoundary">Identifier of the actual project freeze.</param>
/// <param name="OperationalBackupBoundary">Identifier of the operational store capture.</param>
/// <param name="OperationalRestoreVerified">Control, audit/outbox and identity backups passed restore readback.</param>
/// <param name="AuditReconciled">All audit state and corresponding receipts reconcile.</param>
/// <param name="CreatedDoltCommits">New Dolt commits produced by export.</param>
/// <param name="RoutingChanged">Whether active routing was changed by the export command.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
internal sealed record ProjectRecoveryReadback(
    IReadOnlyCollection<string> VerifiedBranches,
    IReadOnlyCollection<string> ArchivedHeads,
    IReadOnlyCollection<string> VerifiedDomains,
    string DraftTitle,
    string ProjectCaptureBoundary,
    string OperationalBackupBoundary,
    bool OperationalRestoreVerified,
    bool AuditReconciled,
    int CreatedDoltCommits,
    bool RoutingChanged);

/// <summary>Verification refusal and independent measurement of forbidden side effects.</summary>
/// <param name="Code">Canonical refusal code.</param>
/// <param name="MissingEvidence">Branch, table or row that failed verification.</param>
/// <param name="RoutingChanged">Whether the command changed the active route.</param>
/// <param name="CreatedDoltCommits">Commits created by the command.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
internal sealed record RecoveryRefusal(string Code, string MissingEvidence, bool RoutingChanged, int CreatedDoltCommits);

/// <summary>Fixed-fixture assertions shared by mock and native entire-project recovery tests.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
internal static class ProjectRecoveryExportContract
{
    /// <summary>Verifies all outputs and the preserved working-set boundary.</summary>
    /// <param name="observed">Independently measured capture, export, archive and restore evidence.</param>
    internal static void AssertExport(ProjectRecoveryReadback observed)
    {
        Assert.Equal(new[] { "feature", "main" }, observed.VerifiedBranches.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "A1", "F1" }, observed.ArchivedHeads.Order(StringComparer.Ordinal));
        Assert.Equal(
            new[] { "aliases", "memories", "portable-settings", "promoted-sessions", "requirements", "todos", "use-cases" },
            observed.VerifiedDomains.Order(StringComparer.Ordinal));
        Assert.Equal("draft", observed.DraftTitle);
        Assert.False(string.IsNullOrWhiteSpace(observed.ProjectCaptureBoundary));
        Assert.Equal(observed.ProjectCaptureBoundary, observed.OperationalBackupBoundary);
        Assert.True(observed.OperationalRestoreVerified);
        Assert.True(observed.AuditReconciled);
        Assert.Equal(0, observed.CreatedDoltCommits);
        Assert.False(observed.RoutingChanged);
    }

    /// <summary>Checks the missing evidence causes fail-closed verification with no commit or routing change.</summary>
    /// <param name="omission">The fixture branch or row intentionally omitted.</param>
    /// <param name="observed">The refusal and independently read store state.</param>
    internal static void AssertBlocked(string omission, RecoveryRefusal observed)
    {
        Assert.Equal("migration_verification_failed", observed.Code);
        Assert.Equal(omission, observed.MissingEvidence);
        Assert.False(observed.RoutingChanged);
        Assert.Equal(0, observed.CreatedDoltCommits);
    }
}
