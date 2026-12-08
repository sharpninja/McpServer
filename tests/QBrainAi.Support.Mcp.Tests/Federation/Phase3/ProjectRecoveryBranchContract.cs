namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Independent application projection from one restored branch database.</summary>
/// <param name="Branch">The captured local branch name.</param>
/// <param name="Head">Immutable Dolt head read before capture.</param>
/// <param name="WorkingRoot">Dolt working-set fingerprint read while quiesced.</param>
/// <param name="SqlitePath">Fresh SQLite file opened through the recovery read adapter.</param>
/// <param name="ArchiveHead">The archived branch ref independently resolved after restore.</param>
/// <param name="ArchiveParent">The parent resolved from the retained history objects.</param>
/// <param name="Rows">Complete fixture graph read from the SQLite application schema.</param>
/// <param name="ForeignKeyViolations">Violations found after opening and checking the restored database.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-004; FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record RecoveryBranchSnapshot(
    string Branch,
    string Head,
    string WorkingRoot,
    string SqlitePath,
    string ArchiveHead,
    string ArchiveParent,
    IReadOnlyList<RecoveryGraphRow> Rows,
    IReadOnlyList<string> ForeignKeyViolations);

/// <summary>Fixture row keyed by its application graph, independent of provider serialization.</summary>
/// <param name="Graph">Application graph containing the row.</param>
/// <param name="Key">Full stable row identity within its graph.</param>
/// <param name="Parent">Stable application parent or related identity.</param>
/// <param name="Value">Canonical fixture content.</param>
/// <param name="Version">Persisted logical version or zero when the row has none.</param>
/// <param name="Deleted">Whether the row is a retained tombstone.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record RecoveryGraphRow(string Graph, string Key, string? Parent, string Value, int Version = 0, bool Deleted = false);

/// <summary>Checks per-branch recovery at independently observed storage and application boundaries.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-004; FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class ProjectRecoveryBranchContract
{
    /// <summary>Requires two fresh databases, exact per-branch graphs and preserved archive ancestry.</summary>
    /// <param name="snapshots">Actual readback from each branch's restored SQLite file.</param>
    /// <param name="originalSourcePath">Retained original SQLite file path.</param>
    internal static void AssertBranchSnapshots(IReadOnlyList<RecoveryBranchSnapshot> snapshots, string originalSourcePath)
    {
        var main = Assert.Single(snapshots, snapshot => snapshot.Branch == "main");
        var feature = Assert.Single(snapshots, snapshot => snapshot.Branch == "feature");
        Assert.Equal(2, snapshots.Count);
        Assert.All(snapshots, snapshot =>
        {
            Assert.DoesNotContain(originalSourcePath, new[] { snapshot.SqlitePath }, StringComparer.OrdinalIgnoreCase);
            Assert.False(string.IsNullOrWhiteSpace(snapshot.SqlitePath));
            Assert.Empty(snapshot.ForeignKeyViolations);
        });
        Assert.NotEqual(main.SqlitePath, feature.SqlitePath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("A1", main.Head);
        Assert.Equal("A1-clean", main.WorkingRoot);
        Assert.Equal("A1", main.ArchiveHead);
        Assert.Equal("C0", main.ArchiveParent);
        Assert.Equal("F1", feature.Head);
        Assert.Equal("F1-draft", feature.WorkingRoot);
        Assert.Equal("F1", feature.ArchiveHead);
        Assert.Equal("A1", feature.ArchiveParent);

        RecoveryGraphRow[] mainRows =
        [
            new("todos", "T1", null, "post-cutover", 2),
            new("todos", "T1/list/0", "T1", "list value"),
            new("todos", "T1/task/0", "T1", "native recovery test"),
            new("todos", "T1/document", "T1", "external document"),
            new("todos", "T1/requirement/R1", "T1", "R1"),
            new("todos", "T2", null, "accepted", 1),
            new("requirements", "R1", null, "functional requirement", 3),
            new("requirements", "R1/ac/1", "R1", "observable requirement"),
            new("requirements", "R1/map/TR1", "R1", "TR1"),
            new("use-cases", "U1", null, "operator recovery", 1),
            new("use-cases", "U1/actor/A", "U1", "operator"),
            new("use-cases", "U1/flow/F", "U1", "restore flow"),
            new("use-cases", "U1/flow/F/step/1", "U1/flow/F", "verify"),
            new("memories", "W1", null, "workspace mémoire", 4, true),
            new("memories", "W1/version/3", "W1", "previous mémoire", 3),
            new("portable-settings", "K1", null, "user-defined prompt"),
            new("promoted-sessions", "S1", null, "sanitized session"),
            new("promoted-sessions", "S1/turn/1", "S1", "restore request"),
            new("promoted-sessions", "S1/turn/1/action/1", "S1/turn/1", "local action"),
            new("aliases", "Atlas/LA/todo/legacy-1", "T1", "legacy-1"),
        ];
        AssertRows(mainRows, main.Rows);
        var featureRows = mainRows.Select(row => row.Key == "T2" ? row with { Value = "draft", Version = 2 } : row);
        AssertRows(featureRows, feature.Rows);
    }

    private static void AssertRows(IEnumerable<RecoveryGraphRow> expected, IEnumerable<RecoveryGraphRow> actual) =>
        Assert.Equal(
            expected.OrderBy(row => row.Graph, StringComparer.Ordinal).ThenBy(row => row.Key, StringComparer.Ordinal),
            actual.OrderBy(row => row.Graph, StringComparer.Ordinal).ThenBy(row => row.Key, StringComparer.Ordinal));
}
