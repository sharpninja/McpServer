namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Observations shared by the independent mock and an eventual native migration fixture adapter.</summary>
/// <remarks>
/// 2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-OriginalProviderMigrationsUnchanged,
/// ac-VersionedProjectNotMigratedAtStartup; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Preserves Phase 0 de7e5ab9 Phase0StorageBoundaryContract's ordered migration and typed CRUD assertions.
/// </remarks>
internal interface IDoltMigrationProbe
{
    /// <summary>Reads the configured EF migration assembly, model snapshot and migration definitions.</summary>
    /// <returns>The owning assembly, snapshot assembly and ordered definitions.</returns>
    (string Assembly, string SnapshotAssembly, string[] Definitions) ReadCatalog();

    /// <summary>Observes the fixture on an independent connection.</summary>
    /// <returns>Schema, applied history, Dolt head and tracked rows.</returns>
    DoltMigrationState Inspect();

    /// <summary>Requests explicit migration to the specified target.</summary>
    /// <param name="schema">Target schema ordinal, independently mapped to the two fixture migrations.</param>
    /// <returns>Outcome of the migration attempt.</returns>
    DoltMigrationOutcome Apply(int schema);

    /// <summary>Adds a seeded typed row to the current schema.</summary>
    /// <param name="row">Independent fixture data.</param>
    void Seed(DoltMigrationRow row);

    /// <summary>Creates, updates, then deletes the row and rereads it between each operation.</summary>
    /// <param name="row">New record to create with all fixture values.</param>
    /// <param name="title">Title to persist during the update.</param>
    /// <returns>Independent create, update and delete readbacks.</returns>
    (DoltMigrationRow? Created, DoltMigrationRow? Updated, DoltMigrationRow? Deleted) ExerciseCrud(
        DoltMigrationRow row, string title);

    /// <summary>Exercises the migrated TODO singleton constraint through a valid domain write and an invalid SQL insert.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-UnsupportedSchemaRejected;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    /// <returns>Whether the domain save succeeded, whether the invalid key was refused, and independently read keys.</returns>
    (bool Saved, bool InvalidRefused, int[] StoredKeys) ExerciseTodoSingleton();

    /// <summary>Inserts known physical schema drift without changing recorded migration history.</summary>
    void IntroduceDrift();

    /// <summary>Runs the runtime startup path and observes entry into the EF migrator.</summary>
    /// <param name="host">HTTP or stdio composition.</param>
    /// <param name="context">Standalone, control or versioned-project store.</param>
    /// <param name="autoMigrate">Configured automatic migration setting.</param>
    /// <param name="interrupt">Interrupts the first eligible startup migration after it has begun.</param>
    /// <returns>Startup result and EF migration invocations during this call.</returns>
    (DoltMigrationOutcome Outcome, int Invocations) Start(
        string host, string context, bool autoMigrate, bool interrupt = false);

    /// <summary>Reads the original chain source pin and upgrades its pre-existing fixture.</summary>
    /// <param name="provider">One of the three original provider keys.</param>
    /// <returns>Observed source identity, both history lengths and row readbacks around the last migration.</returns>
    DoltMigrationOriginalUpgrade UpgradeOriginal(string provider);
}

/// <summary>Canonical outcomes used by the migration fixture adapter.</summary>
internal enum DoltMigrationOutcome
{
    /// <summary>The requested startup or explicit apply succeeded.</summary>
    Succeeded,

    /// <summary>The injected startup interruption was observed.</summary>
    Interrupted,

    /// <summary>Physical schema disagrees with the recorded history and was refused.</summary>
    DriftRefused,

    /// <summary>Manual migration configuration prevented startup at an outdated schema.</summary>
    Pending,
}

/// <summary>Independent typed fixture data retained from the Phase 0 migration proof.</summary>
/// <param name="Id">Stable row identifier.</param>
/// <param name="Title">Persisted title.</param>
/// <param name="Amount">Decimal value with scale.</param>
/// <param name="RecordedAt">UTC timestamp with seven fractional digits in the contract.</param>
/// <param name="Notes">Nullable Unicode text.</param>
internal sealed record DoltMigrationRow(string Id, string Title, decimal Amount, DateTimeOffset RecordedAt, string? Notes);

/// <summary>Durable effects of a migration attempt as observed by a fresh reader.</summary>
/// <param name="Schema">Physical schema ordinal.</param>
/// <param name="Applied">Ordered applied migration suffixes.</param>
/// <param name="Head">Dolt commit hash as observed by the provider fixture.</param>
/// <param name="DriftPresent">Whether the injected physical schema mismatch still exists.</param>
/// <param name="Rows">Rows read from the current database.</param>
/// <param name="MigrationWrites">Cumulative schema and migration-history writes observed by the fixture.</param>
internal sealed record DoltMigrationState(
    int Schema, string[] Applied, string Head, bool DriftPresent, DoltMigrationRow[] Rows, int MigrationWrites);

/// <summary>Source pin and actual pre/post observations of the original providers' final shipped rename.</summary>
/// <param name="Tree">Git tree identity of the provider's migration project at the pinned baseline.</param>
/// <param name="HistoryBefore">Applied EF migration IDs at the penultimate version.</param>
/// <param name="HistoryAfter">Applied EF migration IDs at the last version.</param>
/// <param name="BeforeColumn">Actual pre-upgrade triage relation column.</param>
/// <param name="AfterColumn">Actual post-upgrade triage relation column.</param>
/// <param name="BeforeRow">Stable row ID and relation flag physically read before upgrade.</param>
/// <param name="AfterRow">Stable row ID and relation flag physically read after upgrade.</param>
internal sealed record DoltMigrationOriginalUpgrade(
    string Tree,
    string[] HistoryBefore,
    string[] HistoryAfter,
    string BeforeColumn,
    string AfterColumn,
    (string Id, bool IsRelated) BeforeRow,
    (string Id, bool IsRelated) AfterRow);

/// <summary>Requirements-derived migration assertions reusable with the native provider fixture.</summary>
/// <remarks>
/// 2026-12-04: TASK-FEDPH1-002 / FR-MCP-186 ac-DoltBaselineAndUpgrade,
/// ac-OriginalProviderMigrationsUnchanged, ac-VersionedProjectNotMigratedAtStartup;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Original source pins identify provider project trees at c16c4541.
/// </remarks>
internal static class DoltMigrationContract
{
    private static readonly DateTimeOffset Timestamp =
        new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero).AddTicks(1234567);

    private static readonly DoltMigrationRow Seed = new("T1", "seed", 12.3400m, Timestamp, null);
    private static readonly DoltMigrationRow Created = new("T2", "created", 12.3400m, Timestamp, "Ångström 文");

    /// <summary>Requires a Dolt-owned assembly, its own EF model snapshot and two ordered migrations.</summary>
    /// <param name="probe">Configured migration metadata observer.</param>
    internal static void AssertCatalog(IDoltMigrationProbe probe)
    {
        var catalog = probe.ReadCatalog();
        Assert.Equal("QBrainAi.Storage.DoltMigrations", catalog.Assembly);
        Assert.Equal(catalog.Assembly, catalog.SnapshotAssembly);
        Assert.Equal(new[] { "schema1", "schema2" }, catalog.Definitions);
    }

    /// <summary>Preserves the pinned baseline-through-upgrade lifecycle and exact typed CRUD data.</summary>
    /// <param name="probe">Independent migration fixture.</param>
    internal static void AssertBaselineAndUpgrade(IDoltMigrationProbe probe)
    {
        AssertStage(probe.Inspect(), 0, []);
        Assert.Equal(DoltMigrationOutcome.Succeeded, probe.Apply(1));
        AssertStage(probe.Inspect(), 1, ["schema1"]);
        probe.Seed(Seed);
        AssertCrud(probe);

        Assert.Equal(DoltMigrationOutcome.Succeeded, probe.Apply(2));
        var upgraded = probe.Inspect();
        AssertStage(upgraded, 2, ["schema1", "schema2"], Seed);
        AssertCrud(probe);

        var beforeReapply = probe.Inspect();
        Assert.Equal(DoltMigrationOutcome.Succeeded, probe.Apply(2));
        AssertUnchanged(beforeReapply, probe.Inspect());
    }

    /// <summary>Requires the migrated schema to store the valid singleton and enforce its existing key constraint.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-UnsupportedSchemaRejected;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234. Verify both shipped Dolt schema versions.</remarks>
    internal static void AssertTodoSingleton(IDoltMigrationProbe probe, int schema)
    {
        Assert.Equal(DoltMigrationOutcome.Succeeded, probe.Apply(schema));
        probe.Seed(Seed);
        var observed = probe.ExerciseTodoSingleton();
        Assert.True(observed.Saved);
        Assert.True(observed.InvalidRefused);
        Assert.Equal([1], observed.StoredKeys);
    }

    /// <summary>Requires an interrupted startup to retain the row and permit a clean next startup.</summary>
    /// <param name="probe">Fixture capable of interrupting one startup migration.</param>
    internal static void AssertInterruptedStartupRetry(IDoltMigrationProbe probe)
    {
        Assert.Equal(DoltMigrationOutcome.Succeeded, probe.Apply(1));
        probe.Seed(Seed);

        Assert.Equal((DoltMigrationOutcome.Interrupted, 1), probe.Start("http", "standalone", true, interrupt: true));
        // A provider can leave partial DDL. Durable history cannot record a completed schema2 until recovery succeeds.
        var interrupted = probe.Inspect();
        Assert.Equal(new[] { "schema1" }, interrupted.Applied);
        AssertRow(Seed, Assert.Single(interrupted.Rows));
        Assert.Equal((DoltMigrationOutcome.Succeeded, 1), probe.Start("http", "standalone", true));
        AssertStage(probe.Inspect(), 2, ["schema1", "schema2"], Seed);
        AssertCrud(probe);
    }

    /// <summary>Requires drift refusal and verifies that refusal preserves physical data and metadata.</summary>
    /// <param name="probe">Fixture capable of injecting physical drift without changing history.</param>
    internal static void AssertDriftRefused(IDoltMigrationProbe probe)
    {
        Assert.Equal(DoltMigrationOutcome.Succeeded, probe.Apply(1));
        probe.Seed(Seed);
        probe.IntroduceDrift();
        var before = probe.Inspect();
        Assert.True(before.DriftPresent);

        Assert.Equal(DoltMigrationOutcome.DriftRefused, probe.Apply(2));
        AssertUnchanged(before, probe.Inspect());
    }

    /// <summary>Observes startup exclusion and approved automatic/manual behavior of startup controls.</summary>
    /// <param name="probe">Fixture bound to the requested host startup path.</param>
    /// <param name="host">HTTP or stdio composition.</param>
    /// <param name="context">Configured store role.</param>
    /// <param name="autoMigrate">Configured automatic migration setting.</param>
    internal static void AssertStartup(IDoltMigrationProbe probe, string host, string context, bool autoMigrate)
    {
        var before = PrepareStartupWitness(probe);
        var started = probe.Start(host, context, autoMigrate);
        if (context == "versioned-project")
        {
            Assert.Equal((DoltMigrationOutcome.Succeeded, 0), started);
            AssertVersionedProjectUnchanged(before, probe.Inspect());
            return;
        }

        if (autoMigrate)
        {
            Assert.Equal((DoltMigrationOutcome.Succeeded, 1), started);
            AssertStage(probe.Inspect(), 2, ["schema1", "schema2"], Seed);
            return;
        }

        Assert.Equal((DoltMigrationOutcome.Pending, 0), started);
        AssertUnchanged(before, probe.Inspect());
    }

    /// <summary>Creates the schema-one project with a committed, typed migration witness.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Use one startup witness for the individual-host cases and the same-host SQLite/Dolt proof.</remarks>
    internal static DoltMigrationState PrepareStartupWitness(IDoltMigrationProbe probe)
    {
        Assert.Equal(DoltMigrationOutcome.Succeeded, probe.Apply(1));
        probe.Seed(Seed);
        var before = probe.Inspect();
        AssertStage(before, 1, ["schema1"], Seed);
        return before;
    }

    /// <summary>Checks that startup preserves a project’s commit, migration catalog, data and physical schema.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    internal static void AssertVersionedProjectUnchanged(DoltMigrationState before, DoltMigrationState after)
    {
        Assert.False(string.IsNullOrWhiteSpace(before.Head));
        AssertUnchanged(before, after);
    }

    /// <summary>Checks an original chain source pin and a real fixture-shaped upgrade observation.</summary>
    /// <param name="provider">Original provider key.</param>
    /// <param name="expectedTree">Pinned provider migration project tree from c16c4541.</param>
    /// <param name="probe">Scripted or live source and migration observer.</param>
    internal static void AssertOriginalProvider(string provider, string expectedTree, IDoltMigrationProbe probe)
    {
        var observed = probe.UpgradeOriginal(provider);
        Assert.Equal(expectedTree, observed.Tree);
        Assert.Equal(40, observed.HistoryBefore.Length);
        Assert.Equal("20260929140000_VersionedAuditPayloads", observed.HistoryBefore[^1]);
        Assert.Equal(observed.HistoryBefore.Append("20261005170000_RenameTriageIsMcpServerRelatedColumn"),
            observed.HistoryAfter);
        Assert.Equal(observed.HistoryAfter.Length, observed.HistoryAfter.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("IsMcpServerRelated", observed.BeforeColumn);
        Assert.Equal("IsQBrainAiRelated", observed.AfterColumn);
        Assert.Equal(("legacy-triage", true), observed.BeforeRow);
        Assert.Equal(observed.BeforeRow, observed.AfterRow);
    }

    /// <summary>Checks a schema and history stage with or without its retained record.</summary>
    private static void AssertStage(DoltMigrationState observed, int schema, string[] history, DoltMigrationRow? row = null)
    {
        Assert.Equal(schema, observed.Schema);
        Assert.Equal(history, observed.Applied);
        Assert.False(observed.DriftPresent);
        if (row is null)
            Assert.Empty(observed.Rows);
        else
            AssertRow(row, Assert.Single(observed.Rows));
    }

    /// <summary>Compares durable state across an operation that must make no changes.</summary>
    private static void AssertUnchanged(DoltMigrationState before, DoltMigrationState after)
    {
        Assert.Equal(before.Schema, after.Schema);
        Assert.Equal(before.Applied, after.Applied);
        Assert.Equal(before.Head, after.Head);
        Assert.Equal(before.DriftPresent, after.DriftPresent);
        Assert.Equal(before.MigrationWrites, after.MigrationWrites);
        Assert.Equal(before.Rows.Length, after.Rows.Length);
        for (var index = 0; index < before.Rows.Length; index++)
            AssertRow(before.Rows[index], after.Rows[index]);
    }

    /// <summary>Checks all reopened CRUD values and verifies the baseline seed remains.</summary>
    private static void AssertCrud(IDoltMigrationProbe probe)
    {
        var readbacks = probe.ExerciseCrud(Created, "updated");
        AssertRow(Created, readbacks.Created);
        AssertRow(Created with { Title = "updated" }, readbacks.Updated);
        Assert.Null(readbacks.Deleted);
        AssertRow(Seed, Assert.Single(probe.Inspect().Rows));
    }

    /// <summary>Preserves the Phase 0 byte precision, null and Unicode comparisons.</summary>
    private static void AssertRow(DoltMigrationRow expected, DoltMigrationRow? observed)
    {
        Assert.NotNull(observed);
        Assert.Equal(expected.Id, observed.Id);
        Assert.Equal(expected.Title, observed.Title);
        Assert.Equal(decimal.GetBits(expected.Amount), decimal.GetBits(observed.Amount));
        Assert.Equal(expected.RecordedAt.Ticks, observed.RecordedAt.Ticks);
        Assert.Equal(expected.RecordedAt.Offset, observed.RecordedAt.Offset);
        Assert.Equal(expected.Notes, observed.Notes);
    }
}
