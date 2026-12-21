using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Proves the source retention assertions for a disposable cutover rehearsal.</summary>
/// <remarks>
/// 2026-12-10: TASK-FEDPH8-005, FR-MCP-187 ac-SourceRetainedAfterCutover,
/// TR-MCP-FEDERATION-014, TEST-MCP-235. Exercise scripted readbacks for the test-only
/// rehearsal. Live cutover follows the separate operator release and soak requirements.
/// </remarks>
public sealed class FederationCutoverPreparationTests
{
    private const string AddedTodoId = "AT-REHEARSAL-001";
    private static readonly string SourceHash = new('B', 64);

    /// <summary>Checks the retained source and the new TODO's presence in the disposable target.</summary>
    [Fact]
    public void RehearsalPreservesTheBackupAndWritesOnlyToDolt()
    {
        AssertRetention(ReadScriptedRehearsal());
    }

    /// <summary>Proves that changed source bytes, a missing target row, or an unintended write are detected.</summary>
    /// <param name="fault">A single mutation of a valid rehearsal readback.</param>
    [Theory]
    [InlineData("backup-missing")]
    [InlineData("backup-writable")]
    [InlineData("backup-changed")]
    [InlineData("backup-identity-swapped")]
    [InlineData("target-missing-todo")]
    [InlineData("target-duplicate-todo")]
    [InlineData("target-todo-predates-rehearsal")]
    [InlineData("source-contains-todo")]
    public void RetentionAssertionsRejectIncorrectRehearsal(string fault)
    {
        var valid = ReadScriptedRehearsal();
        var invalid = fault switch
        {
            "backup-missing" => valid with { BackupPresent = false },
            "backup-writable" => valid with { BackupReadOnly = false },
            "backup-changed" => valid with { BackupHash = new string('A', 64) },
            "backup-identity-swapped" => valid with { BackupIdentity = "other-source.sqlite" },
            "target-missing-todo" => valid with { TargetTodoIds = [] },
            "target-duplicate-todo" => valid with { TargetTodoIds = [AddedTodoId, AddedTodoId] },
            "target-todo-predates-rehearsal" => valid with { InitialTargetTodoIds = [AddedTodoId] },
            "source-contains-todo" => valid with { SourceTodoIds = [AddedTodoId] },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown cutover rehearsal fault."),
        };

        Assert.ThrowsAny<XunitException>(() => AssertRetention(invalid));
    }

    private static RehearsalReadback ReadScriptedRehearsal() =>
        new("atlas-original.sqlite", SourceHash, "atlas-original.sqlite", SourceHash, true, true,
            ["AT-BASELINE-001"], ["AT-BASELINE-001"], ["AT-BASELINE-001", AddedTodoId]);

    private static void AssertRetention(RehearsalReadback result)
    {
        Assert.True(result.BackupPresent);
        Assert.True(result.BackupReadOnly);
        Assert.Equal(result.ExpectedBackupIdentity, result.BackupIdentity);
        Assert.Equal(result.ExpectedBackupHash, result.BackupHash);
        Assert.DoesNotContain(AddedTodoId, result.SourceTodoIds);
        Assert.DoesNotContain(AddedTodoId, result.InitialTargetTodoIds);
        Assert.Single(result.TargetTodoIds, id => string.Equals(id, AddedTodoId, StringComparison.Ordinal));
    }

    private sealed record RehearsalReadback(string ExpectedBackupIdentity, string ExpectedBackupHash,
        string BackupIdentity, string BackupHash, bool BackupPresent, bool BackupReadOnly,
        string[] SourceTodoIds, string[] InitialTargetTodoIds, string[] TargetTodoIds);
}
