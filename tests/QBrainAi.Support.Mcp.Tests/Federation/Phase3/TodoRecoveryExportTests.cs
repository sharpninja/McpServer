namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Tests recovery of a post-cutover TODO while preserving the original source.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-004; FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-SourceRetainedAfterCutover;
/// TR-MCP-FEDERATION-014, TEST-MCP-235. Cutover in this fixture is disposable.</remarks>
public sealed class TodoRecoveryExportTests
{
    /// <summary>Checks the exported TODO, its child and alias in the fresh SQLite database.</summary>
    [Fact]
    public void DoltTodoExportPreservesNewWrites() =>
        TodoRecoveryExportContract.AssertExport(ExportedTodo());

    /// <summary>Proves a successful response alone cannot mask lost rows, links or original bytes.</summary>
    /// <param name="fault">One corrupted observation from the export fixture.</param>
    [Theory]
    [InlineData("lost-new-todo")]
    [InlineData("lost-link")]
    [InlineData("lost-alias")]
    [InlineData("changed-original")]
    [InlineData("opened-original-writes")]
    [InlineData("reused-file")]
    public void IncompleteTodoExportIsDetected(string fault)
    {
        var export = ExportedTodo();
        var observed = fault switch
        {
            "lost-new-todo" => export with { TodoId = "T1" },
            "lost-link" => export with { ChildParentId = "T1" },
            "lost-alias" => export with { AliasTarget = "" },
            "changed-original" => export with { RetainedDigest = "changed" },
            "opened-original-writes" => export with { OriginalReadOnly = false },
            "reused-file" => export with { FreshSqliteDatabase = false },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => TodoRecoveryExportContract.AssertExport(observed));
    }

    private static TodoRecoveryReadback ExportedTodo() =>
        new("T2", "T2", "T2", "snapshot-digest", "snapshot-digest", true, true, true);
}
