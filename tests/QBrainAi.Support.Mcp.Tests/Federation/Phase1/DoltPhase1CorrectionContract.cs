namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Observations made through independent connections before and after restart or a write.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected, ac-DoltBaselineAndUpgrade,
/// ac-VersionedProjectNotMigratedAtStartup; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Reuse these assertions against scripted and native observations.</remarks>
internal sealed record DoltCorrectionState(
    string CommittedHead, string WorkingSet, string[] Tables, string[] History, string[] Rows, int WriteCommands);

/// <summary>Tests the observable boundary for the three Phase 1 storage corrections.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected, ac-DoltBaselineAndUpgrade,
/// ac-VersionedProjectNotMigratedAtStartup; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal static class DoltPhase1CorrectionContract
{
    /// <summary>Returns the independently specified post-write rows when the operation has equivalent storage effects.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
    /// The compatible outcomes preserve the unrelated session, relationship, and product values.</remarks>
    public static string[]? ExpectedDomainRows(string condition) => condition switch
    {
        "compatible" => ["seed|updated", "untouched|linked", "turn|seed"],
        "renamed-equivalent-foreign-key" => ["seed|original", "untouched|linked", "turn|untouched"],
        "generated-unique-key-compatible" =>
            ["seed|original", "untouched|linked", "turn|seed", "product|updated-key|Original name"],
        "generated-unique-key-unrelated-update" =>
            ["seed|original", "untouched|linked", "turn|seed", "product|original-key|Updated name"],
        _ => null,
    };

    /// <summary>Requires an incompatible domain change to be refused before EF issues data writes.</summary>
    public static void AssertDomainWriteRefused(
        DoltCorrectionState before, DoltCorrectionState after, string? errorCode)
    {
        Assert.Equal("incompatible_schema", errorCode);
        AssertUnchanged(before, after);
    }

    /// <summary>Requires the compatible change to persist exactly the intended rows outside commit history.</summary>
    public static void AssertCompatibleDomainWrite(
        DoltCorrectionState before, DoltCorrectionState after, string? errorCode, string[] expectedRows)
    {
        Assert.Null(errorCode);
        Assert.NotEmpty(before.Rows);
        Assert.NotEqual(before.Rows, after.Rows);
        Assert.Equal(expectedRows, after.Rows);
        Assert.Equal(before.CommittedHead, after.CommittedHead);
        Assert.Equal(before.Tables, after.Tables);
        Assert.Equal(before.History, after.History);
        Assert.NotEqual(before.WorkingSet, after.WorkingSet);
        Assert.True(after.WriteCommands > before.WriteCommands);
    }

    /// <summary>Proves the baseline interruption occurred after DDL but before history ownership was recorded.</summary>
    public static void AssertInterruptedBaseline(
        DoltCorrectionState empty, DoltCorrectionState interrupted, DoltCorrectionState retry,
        DoltMigrationOutcome initialOutcome, DoltMigrationOutcome retryOutcome)
    {
        Assert.Equal(DoltMigrationOutcome.Interrupted, initialOutcome);
        Assert.Empty(empty.Tables);
        Assert.Empty(empty.History);
        Assert.Empty(interrupted.History);
        Assert.Empty(interrupted.Rows);
        Assert.Equal(empty.CommittedHead, interrupted.CommittedHead);
        Assert.True(interrupted.WriteCommands > empty.WriteCommands);

        if (interrupted.Tables.Any(table => table != "__EFMigrationsHistory"))
        {
            Assert.Equal(DoltMigrationOutcome.DriftRefused, retryOutcome);
            AssertUnchanged(interrupted, retry);
            return;
        }

        Assert.Equal(DoltMigrationOutcome.Succeeded, retryOutcome);
        Assert.Equal(new[] { "schema1", "schema2" }, retry.History);
        Assert.Contains("SessionLogs", retry.Tables);
        Assert.Equal(empty.CommittedHead, retry.CommittedHead);
        Assert.True(retry.WriteCommands > interrupted.WriteCommands);
    }

    /// <summary>Requires constraint drift to be refused before any migration DDL or history write.</summary>
    public static void AssertConstraintDriftRefused(
        DoltCorrectionState before, DoltCorrectionState after, DoltMigrationOutcome outcome)
    {
        Assert.Equal(new[] { "schema1" }, before.History);
        Assert.NotEmpty(before.Rows);
        Assert.Equal(DoltMigrationOutcome.DriftRefused, outcome);
        AssertUnchanged(before, after);
    }

    /// <summary>Requires a started HTTP host to keep both the enrolled history and its working data unchanged.</summary>
    public static void AssertEnrolledHttpStartup(
        DoltCorrectionState before, DoltCorrectionState after, bool ready, string importId, int migrationInvocations)
    {
        Assert.True(ready);
        Assert.Equal(0, migrationInvocations);
        Assert.NotEmpty(before.Rows);
        Assert.Equal(new[] { "schema1" }, before.History);
        Assert.DoesNotContain(before.Rows, row => row.StartsWith(importId + "|", StringComparison.Ordinal));
        AssertUnchanged(before, after);
    }

    /// <summary>Checks that the same nonempty bootstrap source is imported by standalone HTTP startup.</summary>
    public static void AssertStandaloneHttpStartup(
        bool ready, string expectedImport, string[] before, string[] after)
    {
        Assert.True(ready);
        Assert.DoesNotContain(expectedImport, before);
        Assert.Equal(before.Append(expectedImport).Order(StringComparer.Ordinal), after);
    }

    /// <summary>Checks the unchanged observations including issued DDL and DML, stable rows and both Dolt hashes.</summary>
    private static void AssertUnchanged(DoltCorrectionState before, DoltCorrectionState after)
    {
        Assert.NotEmpty(before.CommittedHead);
        Assert.NotEmpty(before.WorkingSet);
        Assert.Equal(before.CommittedHead, after.CommittedHead);
        Assert.Equal(before.WorkingSet, after.WorkingSet);
        Assert.Equal(before.Tables, after.Tables);
        Assert.Equal(before.History, after.History);
        Assert.Equal(before.Rows, after.Rows);
        Assert.Equal(before.WriteCommands, after.WriteCommands);
    }
}
