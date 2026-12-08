namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Original-source protection and database-level readback from TODO recovery export.</summary>
/// <param name="TodoId">Post-cutover TODO key read from the fresh SQLite database.</param>
/// <param name="ChildParentId">The associated child's stored foreign key.</param>
/// <param name="AliasTarget">Permanent alias resolution read from the export.</param>
/// <param name="OriginalDigest">Digest of the original source before disposable cutover.</param>
/// <param name="RetainedDigest">Digest independently measured after recovery export.</param>
/// <param name="OriginalReadOnly">Whether the original source remains read-only.</param>
/// <param name="FreshSqliteDatabase">Whether the destination is a different, freshly created database.</param>
/// <param name="TypedHashesMatch">Whether the fresh export independently matches the selected Dolt snapshot.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-SourceRetainedAfterCutover; TEST-MCP-235.</remarks>
internal sealed record TodoRecoveryReadback(
    string TodoId,
    string ChildParentId,
    string AliasTarget,
    string OriginalDigest,
    string RetainedDigest,
    bool OriginalReadOnly,
    bool FreshSqliteDatabase,
    bool TypedHashesMatch);

/// <summary>Shared assertion for the post-cutover TODO recovery fixture.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-SourceRetainedAfterCutover; TEST-MCP-235.</remarks>
internal static class TodoRecoveryExportContract
{
    /// <summary>Checks the independent export and original-source observations.</summary>
    /// <param name="observed">Readback from both retained and newly created stores.</param>
    /// <param name="expectedTodoId">Independently selected post-cutover fixture identity.</param>
    internal static void AssertExport(TodoRecoveryReadback observed, string expectedTodoId = "T2")
    {
        Assert.Equal(expectedTodoId, observed.TodoId);
        Assert.Equal(observed.TodoId, observed.ChildParentId);
        Assert.Equal(observed.TodoId, observed.AliasTarget);
        Assert.False(string.IsNullOrWhiteSpace(observed.OriginalDigest));
        Assert.Equal(observed.OriginalDigest, observed.RetainedDigest);
        Assert.True(observed.OriginalReadOnly);
        Assert.True(observed.FreshSqliteDatabase);
        Assert.True(observed.TypedHashesMatch);
    }
}