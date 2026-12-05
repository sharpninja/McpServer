namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Proves Phase 1 correction assertions on a test-owned scripted store before real bindings.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected, ac-DoltBaselineAndUpgrade,
/// ac-VersionedProjectNotMigratedAtStartup; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
public sealed class DoltPhase1CorrectionMockTests
{
    private const string ImportId = "startup-proof";
    private const string ImportRow = ImportId + "|Bootstrap title";
    private static DoltCorrectionState Baseline =>
        new("c1", "w1", ["SessionLogs", "__EFMigrationsHistory"], ["schema1"], ["seed|original", "untouched|linked"], 0);

    /// <summary>Allows the compatible observation and refuses each changed persistence contract.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
    /// Adds independent outcomes for equivalent references and generated-key updates.</remarks>
    [Theory]
    [InlineData("compatible")]
    [InlineData("changed-foreign-key-action")]
    [InlineData("extra-unique-index")]
    [InlineData("missing-mapped-unique-index")]
    [InlineData("renamed-equivalent-foreign-key")]
    [InlineData("generated-unique-key-missing")]
    [InlineData("generated-unique-key-compatible")]
    [InlineData("generated-unique-key-unrelated-update")]
    public void DomainWritesRequireFaithfulConstraintEffects(string condition)
        => AssertDomainWrite(condition);

    /// <summary>Rejects incorrect codes, statements before refusal, changed rows and lost preserved values.</summary>
    [Theory]
    [InlineData("changed-foreign-key-action", "wrong-code")]
    [InlineData("changed-foreign-key-action", "issued-write")]
    [InlineData("extra-unique-index", "wrote-working-set")]
    [InlineData("missing-mapped-unique-index", "lost-unrelated-row")]
    [InlineData("compatible", "lost-unrelated-row")]
    [InlineData("compatible", "changed-head")]
    [InlineData("renamed-equivalent-foreign-key", "lost-unrelated-row")]
    [InlineData("generated-unique-key-missing", "issued-write")]
    [InlineData("generated-unique-key-missing", "wrong-code")]
    [InlineData("generated-unique-key-compatible", "lost-unrelated-row")]
    [InlineData("generated-unique-key-unrelated-update", "changed-head")]
    public void BadDomainWriteObservationsAreRejected(string condition, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertDomainWrite(condition, fault));

    /// <summary>Covers both permissible recovery outcomes contingent on actual durability at interruption.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedBaselineRetriesOrRefusesAnUnownedPartialCatalog(bool partial)
        => AssertBaseline(partial);

    /// <summary>Rejects early history recording, refusal after writes, and falsely reported success.</summary>
    [Theory]
    [InlineData(false, "premature-history")]
    [InlineData(false, "skipped-ddl")]
    [InlineData(false, "missing-retry-history")]
    [InlineData(true, "premature-history")]
    [InlineData(true, "extra-retry-ddl")]
    [InlineData(true, "accepted-partial")]
    public void BadInterruptedBaselineObservationsAreRejected(bool partial, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertBaseline(partial, fault));

    /// <summary>Refuses applicable CHECK and column default drift before advancing migration history.</summary>
    [Theory]
    [InlineData("check")]
    [InlineData("column-default")]
    public void MigrationRefusesConstraintDrift(string change)
        => AssertMigrationDrift(change);

    /// <summary>Rejects success and writes on either constraint drift.</summary>
    [Theory]
    [InlineData("check", "accepted-drift")]
    [InlineData("column-default", "history-written")]
    [InlineData("check", "issued-write")]
    public void BadMigrationDriftObservationsAreRejected(string change, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertMigrationDrift(change, fault));

    /// <summary>Requires a healthy enrolled host and proves the same fixture imports in standalone mode.</summary>
    [Fact]
    public void HttpHostImportFollowsStorageOwnership()
        => AssertHttpStartup();

    /// <summary>Rejects skipped startup, a no-op migrator invocation, and durable or transient project writes.</summary>
    [Theory]
    [InlineData("not-ready")]
    [InlineData("migration-attempted")]
    [InlineData("loaded-project-import")]
    [InlineData("issued-write")]
    [InlineData("wrote-working-set")]
    [InlineData("skipped-standalone-import")]
    public void BadHttpStartupObservationsAreRejected(string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertHttpStartup(fault));

    /// <summary>Returns scripted domain results and exercises the shared native assertions.</summary>
    private static void AssertDomainWrite(string condition, string? fault = null)
    {
        var domainRows = Baseline.Rows.Append("turn|seed");
        if (condition.StartsWith("generated-unique-key-", StringComparison.Ordinal))
            domainRows = domainRows.Append("product|original-key|Original name");
        var before = Baseline with { Rows = [.. domainRows] };
        if (DoltPhase1CorrectionContract.ExpectedDomainRows(condition) is { } expected)
        {
            var after = Inject(before with { WorkingSet = "w2", Rows = expected, WriteCommands = 1 }, fault);
            DoltPhase1CorrectionContract.AssertCompatibleDomainWrite(before, after, null, expected);
            return;
        }

        DoltPhase1CorrectionContract.AssertDomainWriteRefused(before, Inject(before, fault),
            fault == "wrong-code" ? "internal_server_error" : "incompatible_schema");
    }

    /// <summary>Scripts both durable interruption timelines independently of EF.</summary>
    private static void AssertBaseline(bool partial, string? fault = null)
    {
        var empty = new DoltCorrectionState("c0", "w0", [], [], [], 0);
        var interrupted = empty with
        {
            Tables = partial ? ["SessionLogs", "__EFMigrationsHistory"] : [],
            WorkingSet = partial ? "w-partial" : empty.WorkingSet,
            History = fault == "premature-history" ? ["schema1"] : [],
            WriteCommands = fault == "skipped-ddl" ? 0 : 1,
        };
        var retry = partial
            ? interrupted with { WriteCommands = fault == "extra-retry-ddl" ? 2 : interrupted.WriteCommands }
            : interrupted with
            {
                Tables = ["SessionLogs", "__EFMigrationsHistory"],
                WorkingSet = "w2",
                History = fault == "missing-retry-history" ? ["schema1"] : ["schema1", "schema2"],
                WriteCommands = 3,
            };
        DoltPhase1CorrectionContract.AssertInterruptedBaseline(empty, interrupted, retry, DoltMigrationOutcome.Interrupted,
            partial && fault != "accepted-partial" ? DoltMigrationOutcome.DriftRefused : DoltMigrationOutcome.Succeeded);
    }

    /// <summary>Scripts two distinct changed schemas and their independent visible observations.</summary>
    private static void AssertMigrationDrift(string change, string? fault = null)
    {
        var before = Baseline with { WorkingSet = "drift-" + change };
        DoltPhase1CorrectionContract.AssertConstraintDriftRefused(before, Inject(before, fault),
            fault == "accepted-drift" ? DoltMigrationOutcome.Succeeded : DoltMigrationOutcome.DriftRefused);
    }

    /// <summary>Exercises both role outcomes against the same deterministic import item.</summary>
    private static void AssertHttpStartup(string? fault = null)
    {
        var before = Baseline;
        DoltPhase1CorrectionContract.AssertEnrolledHttpStartup(before, Inject(before, fault),
            fault != "not-ready", ImportId, fault == "migration-attempted" ? 1 : 0);
        DoltPhase1CorrectionContract.AssertStandaloneHttpStartup(true, ImportRow, [],
            fault == "skipped-standalone-import" ? [] : [ImportRow]);
    }

    /// <summary>Changes one independent observation for a discriminating negative control.</summary>
    private static DoltCorrectionState Inject(DoltCorrectionState state, string? fault)
        => fault switch
        {
            "changed-head" => state with { CommittedHead = "unexpected-commit" },
            "history-written" => state with { History = ["schema1", "schema2"] },
            "issued-write" => state with { WriteCommands = state.WriteCommands + 1 },
            "loaded-project-import" => state with { Rows = [.. state.Rows, ImportRow] },
            "lost-unrelated-row" => state with { Rows = state.Rows[..1] },
            "wrote-working-set" => state with { WorkingSet = "mutated" },
            _ => state,
        };
}
