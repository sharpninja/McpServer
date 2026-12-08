using System.Collections.Immutable;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Tests the seed planner's source inventory, immutable manifest and read-only boundaries.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-001, FR-MCP-187 ac-ChangedSnapshotRejected, FR-MCP-FED-BACKFILL-001 review20261110-1,
/// TR-MCP-FEDERATION-014, TR-MCP-FED-BACKFILL-001, TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.</remarks>
public sealed class MigrationPlannerTests
{
    /// <summary>Verifies that each supported source provider produces a complete, read-only plan.</summary>
    /// <param name="provider">Original source provider.</param>
    [Theory]
    [InlineData("sqlite")]
    [InlineData("postgresql")]
    [InlineData("sqlserver")]
    public void PlanAccountsForEverySourceTableWithoutMutations(string provider)
    {
        var probe = new ScriptedPlanner(provider);

        MigrationPlannerContract.AssertReadOnlyPlan(probe, provider);

        Assert.Equal(1, probe.PlanCalls);
    }

    /// <summary>Proves the assertion detects incomplete or unsafe planning observations.</summary>
    /// <param name="defect">One independently injected provider, data or side-effect defect.</param>
    [Theory]
    [InlineData("omitted-table")]
    [InlineData("wrong-destination")]
    [InlineData("row-count")]
    [InlineData("wrong-provider")]
    [InlineData("source-changed")]
    [InlineData("target-batch")]
    [InlineData("route-changed")]
    public void IncompleteOrMutatingPlanIsDetected(string defect)
    {
        var probe = new ScriptedPlanner("sqlite", defect);

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(
            () => MigrationPlannerContract.AssertReadOnlyPlan(probe, "sqlite"));

        Assert.Equal(1, probe.PlanCalls);
    }

    /// <summary>Verifies that unclassified source tables cannot silently enter or disappear from a seed plan.</summary>
    [Fact]
    public void UnknownSourceTableBlocksPlanning()
    {
        var probe = new ScriptedPlanner("sqlite", "unclassified-table");

        MigrationPlannerContract.AssertUnclassifiedSourceRefusal(probe);
    }

    /// <summary>Proves a successful plan for an unclassified table fails the refusal assertion.</summary>
    [Fact]
    public void AcceptedUnknownSourceTableIsDetected()
    {
        var probe = new ScriptedPlanner("sqlite", "unclassified-table-accepted");

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(
            () => MigrationPlannerContract.AssertUnclassifiedSourceRefusal(probe));

        Assert.Equal(1, probe.PlanCalls);
    }

    /// <summary>Checks the original frozen input and immutable reviewed rules across repeated dry runs.</summary>
    [Fact]
    public void DryRunPinsEveryWriterAndKeepsProjectsSeparate() =>
        SeedManifestContract.AssertDryRun(new ScriptedManifestProbe());

    /// <summary>Checks a newly discovered source writer blocks an executable manifest.</summary>
    [Fact]
    public void UnknownWriterBlocksTheManifest() =>
        SeedManifestContract.AssertRefusesUnknownWriter(new ScriptedManifestProbe("unknown-writer"));

    /// <summary>Verifies the manifest contract detects corruption, project leakage and write effects.</summary>
    /// <param name="fault">Wrong manifest observation supplied from the independent fixture.</param>
    [Theory]
    [InlineData("missing-writer")]
    [InlineData("wrong-writer-disposition")]
    [InlineData("changed-manifest")]
    [InlineData("foreign-project-row")]
    [InlineData("missing-project-exclusion")]
    [InlineData("target-row")]
    [InlineData("changed-route")]
    public void UnsafeManifestIsDetected(string fault) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            SeedManifestContract.AssertDryRun(new ScriptedManifestProbe(fault)));

    /// <summary>Verifies silently accepting a plan with an unknown writer invalidates the refusal test.</summary>
    [Fact]
    public void AcceptedUnknownWriterIsDetected() =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            SeedManifestContract.AssertRefusesUnknownWriter(new ScriptedManifestProbe("accept-unknown-writer")));

    /// <summary>Independent fixed source-inventory and manifest fixture.</summary>
    private sealed class ScriptedManifestProbe(string fault = "") : ISeedManifestProbe
    {
        private int _plans;

        /// <inheritdoc />
        public SeedManifestReadback? DryRun()
        {
            _plans++;
            if (fault == "unknown-writer")
                return null;

            var writers = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["LegacyFederationOutbox"] = fault == "wrong-writer-disposition" ? "replay" : "archive-without-command-dispatch",
                ["MemoryIndex"] = "rebuild-after-verified-switch",
                ["SessionCapture"] = "operational-evidence-only",
                ["McpDbContext.SaveChanges"] = "project-data-only",
            };
            if (fault == "missing-writer")
                writers.Remove("SessionCapture");

            return new(
                MigrationId: "migration-1",
                Project: "Atlas",
                SourceSchema: 1,
                TargetSchema: 2,
                SourceFingerprint: "S0",
                TransformationRevision: fault == "changed-manifest" && _plans > 1 ? "M1" : "M0",
                WriterDispositions: writers,
                ProjectRowKeys: fault == "foreign-project-row" ? ["Atlas/T1", "Atlas/T2", "Borealis/T1"] : ["Atlas/T1", "Atlas/T2"],
                ExcludedRowKeys: fault == "missing-project-exclusion" ? [] : ["Borealis/T1"]);
        }

        /// <inheritdoc />
        public IReadOnlyList<string> ReadWriterInventory() =>
            fault is "unknown-writer" or "accept-unknown-writer"
                ? ["McpDbContext.SaveChanges", "SessionCapture", "MemoryIndex", "LegacyFederationOutbox", "NewDirectSqlWriter"]
                : ["McpDbContext.SaveChanges", "SessionCapture", "MemoryIndex", "LegacyFederationOutbox"];

        /// <inheritdoc />
        public IReadOnlyList<string> ReadUnclassifiedWriters() =>
            fault is "unknown-writer" or "accept-unknown-writer" ? ["NewDirectSqlWriter"] : [];

        /// <inheritdoc />
        public (IReadOnlyList<string> TargetKeys, string Route) ReadMutationState() =>
            (fault == "target-row" ? ["Atlas/T1"] : [], fault == "changed-route" ? "dolt" : "sqlite");
    }

    /// <summary>Binds the already exercised manifest assertions to the production planner's ordered inventory.</summary>
    /// <param name="provider">Original source kind.</param>
    [Theory]
    [InlineData(McpDatabaseProviderKind.Sqlite)]
    [InlineData(McpDatabaseProviderKind.PostgreSql)]
    [InlineData(McpDatabaseProviderKind.SqlServer)]
    public void PlannerBindsApprovedInventoryAndRejectsSourceRevisionChanges(McpDatabaseProviderKind provider)
    {
        var input = CreatePlannerInput() with { Provider = provider };
        var plan = FederationSeedMigrationPlanner.CreatePlan(input);
        var reordered = FederationSeedMigrationPlanner.CreatePlan(input with
        {
            Tables = [.. input.Tables.Reverse()],
            Writers = [.. input.Writers.Reverse()]
        });

        Assert.Equal(input.MigrationId, plan.MigrationId);
        Assert.Equal(input.ProjectId, plan.ProjectId);
        Assert.Equal("source-project-1", plan.SourceWorkspaceId);
        Assert.Equal(provider, plan.Provider);
        Assert.Equal("source-schema-1", plan.SourceSchema);
        Assert.Equal("target-schema-2", plan.TargetSchema);
        Assert.Equal("S0", plan.SourceFingerprint);
        Assert.Equal("M0", plan.TransformationRevision);
        Assert.Matches("^[0-9A-F]{64}$", plan.ManifestHash);
        Assert.Equal(
            new[] { "DataAuditLogs", "TodoItemListItems", "TodoItems" },
            plan.Tables.Select(table => table.Table.Name));
        Assert.Equal(new long[] { 20, 1, 2 }, plan.Tables.Select(table => table.Table.Rows));
        Assert.Equal(new long[] { 20, 1, 1 }, plan.Tables.Select(table => table.Table.ProjectRows));
        Assert.Equal(
            new[] { FederationMigrationDisposition.Audit, FederationMigrationDisposition.Project, FederationMigrationDisposition.Project },
            plan.Tables.Select(table => table.Policy.Disposition));
        Assert.Equal(FederationMigrationDisposition.Operational, plan.Writers["SessionCapture"].Disposition);
        Assert.Equal(plan.ManifestHash, reordered.ManifestHash);
        FederationSeedMigrationPlanner.RequireSamePlan(plan, reordered);

        var changedSource = FederationSeedMigrationPlanner.CreatePlan(input with { SourceFingerprint = "S1" });
        var changedRules = FederationSeedMigrationPlanner.CreatePlan(input with { TransformationRevision = "M1" });
        var changedScope = FederationSeedMigrationPlanner.CreatePlan(input with { SourceWorkspaceId = "source-project-2" });
        Assert.Equal("migration_verification_failed", Assert.Throws<InvalidOperationException>(
            () => FederationSeedMigrationPlanner.RequireSamePlan(plan, changedScope)).Message);

        var emptyProject = input.Tables[0] with
        {
            ProjectRows = 0,
            Projection = new("empty-table-v1",
                [new("Id", FederationMigrationValueKind.Text), new("Title", FederationMigrationValueKind.Text)], "WorkspaceId"),
        };
        var emptyPlan = FederationSeedMigrationPlanner.CreatePlan(input with { Tables = [emptyProject] });
        var reprojected = emptyProject with
        {
            Projection = new("empty-table-v1",
                [new("Id", FederationMigrationValueKind.Text), new("Status", FederationMigrationValueKind.Text)], "WorkspaceId")
        };
        var reprojectedPlan = FederationSeedMigrationPlanner.CreatePlan(input with { Tables = [reprojected] });
        Assert.Equal("migration_verification_failed", Assert.Throws<InvalidOperationException>(
            () => FederationSeedMigrationPlanner.RequireSamePlan(emptyPlan, reprojectedPlan)).Message);
        Assert.Equal("migration_source_changed", Assert.Throws<InvalidOperationException>(
            () => FederationSeedMigrationPlanner.RequireSamePlan(plan, changedSource)).Message);
        Assert.Equal("migration_verification_failed", Assert.Throws<InvalidOperationException>(
            () => FederationSeedMigrationPlanner.RequireSamePlan(plan, changedRules)).Message);
    }

    /// <summary>Binds unclassified-source rejection to the production planner.</summary>
    [Fact]
    public void PlannerRefusesUnclassifiedTableAndWriter()
    {
        var input = CreatePlannerInput();
        var table = input with { Tables = [.. input.Tables, new("UnknownTable", 1, 0, "fixture-hash")] };
        var writer = input with { Writers = [.. input.Writers, "UnclassifiedDirectWriter"] };
        Assert.Contains("UnknownTable", Assert.Throws<InvalidOperationException>(
            () => FederationSeedMigrationPlanner.CreatePlan(table)).Message, StringComparison.Ordinal);
        Assert.Contains("UnclassifiedDirectWriter", Assert.Throws<InvalidOperationException>(
            () => FederationSeedMigrationPlanner.CreatePlan(writer)).Message, StringComparison.Ordinal);
    }

    /// <summary>Creates the deterministic provider and classified inventory fixture for production binding.</summary>
    internal static FederationMigrationPlanInput CreatePlannerInput()
    {
        var project = new FederationMigrationPolicy(FederationMigrationDisposition.Project, "authored project data");
        var audit = new FederationMigrationPolicy(FederationMigrationDisposition.Audit, "historical audit content");
        var operational = new FederationMigrationPolicy(FederationMigrationDisposition.Operational, "host-local captures");
        return new(
            Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"),
            Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb"),
            "source-project-1",
            McpDatabaseProviderKind.Sqlite,
            "source-schema-1",
            "target-schema-2",
            "S0",
            "M0",
            [new("TodoItems", 2, 1, "todo-hash"), new("TodoItemListItems", 1, 1, "child-hash"), new("DataAuditLogs", 20, 20, "audit-hash")],
            ["SessionCapture", "McpDbContext.SaveChanges"],
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty.WithComparers(StringComparer.Ordinal)
                .Add("TodoItems", project)
                .Add("TodoItemListItems", project)
                .Add("DataAuditLogs", audit),
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty.WithComparers(StringComparer.Ordinal)
                .Add("SessionCapture", operational)
                .Add("McpDbContext.SaveChanges", project),
            [],
            []);
    }

    /// <summary>Supplies detached planner observations and independent single-fault controls.</summary>
    private sealed class ScriptedPlanner(string provider, string defect = "") : IMigrationPlannerProbe
    {
        /// <summary>Counts invocations so a fault cannot pass by bypassing the operation under test.</summary>
        internal int PlanCalls { get; private set; }

        /// <inheritdoc />
        public MigrationPlanObservation Plan()
        {
            PlanCalls++;
            MigrationSourceTable[] tables =
            [
                new("TodoItems", "project", 2),
                new("TodoItemListItems", "project", 1),
                new("DataAuditLogs", "audit-backfill", 20),
                new("TodoAuditHistory", "audit-backfill", 100),
                new("AgentEventLogs", "operational", 3),
                new("Chunks", "rebuild", 4)
            ];

            if (defect == "omitted-table")
                tables = tables.Skip(1).ToArray();
            if (defect == "wrong-destination")
                tables[2] = tables[2] with { Destination = "project" };
            if (defect == "row-count")
                tables[3] = tables[3] with { Rows = 99 };

            var unclassified = defect is "unclassified-table" or "unclassified-table-accepted";
            var refused = defect == "unclassified-table";
            return new(
                Provider: defect == "wrong-provider" ? "dolt" : provider,
                SourceFingerprint: "fixture-source-0",
                RetainedFingerprint: defect == "source-changed" ? "fixture-source-1" : "fixture-source-0",
                SourceReadOnly: true,
                RoutingProvider: defect == "route-changed" ? "dolt" : provider,
                AppliedTargetBatches: defect == "target-batch" ? 1 : 0,
                ManifestTables: refused ? [] : tables,
                UnclassifiedTables: unclassified ? ["UnclassifiedSourceRows"] : [],
                HasManifest: !refused);
        }
    }
}

/// <summary>Independent readback of one seed-planning outcome and its durable effects.</summary>
/// <param name="Provider">Original provider selected by the manifest.</param>
/// <param name="SourceFingerprint">Pinned source snapshot fingerprint.</param>
/// <param name="RetainedFingerprint">Fingerprint independently read from the retained source.</param>
/// <param name="SourceReadOnly">Whether source access was read-only.</param>
/// <param name="RoutingProvider">Provider independently read from current project routing.</param>
/// <param name="AppliedTargetBatches">Durable target batch count observed after planning.</param>
/// <param name="ManifestTables">Persisted source classification and row counts.</param>
/// <param name="UnclassifiedTables">Source tables identified as lacking an approved disposition.</param>
/// <param name="HasManifest">Whether an executable manifest was issued.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-187, FR-MCP-FED-BACKFILL-001 review20261110-1; TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record MigrationPlanObservation(
    string Provider,
    string SourceFingerprint,
    string RetainedFingerprint,
    bool SourceReadOnly,
    string RoutingProvider,
    int AppliedTargetBatches,
    IReadOnlyList<MigrationSourceTable> ManifestTables,
    IReadOnlyList<string> UnclassifiedTables,
    bool HasManifest);

/// <summary>Observed disposition for one table in the frozen source snapshot.</summary>
/// <param name="Table">Source table name.</param>
/// <param name="Destination">Approved destination or accounting category.</param>
/// <param name="Rows">Source row count accounted for by the disposition.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FED-BACKFILL-001.</remarks>
internal sealed record MigrationSourceTable(string Table, string Destination, int Rows);

/// <summary>Executes a plan against a disposable source and reads its source, manifest and routing independently.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-187, FR-MCP-FED-BACKFILL-001 review20261110-1; TEST-MCP-235.</remarks>
internal interface IMigrationPlannerProbe
{
    /// <summary>Runs the seed planner for the agreed fixture and returns independent observations.</summary>
    /// <returns>The manifest and the relevant side effects inspected after planning.</returns>
    MigrationPlanObservation Plan();
}

/// <summary>Assertions used by the scripted probe before production binding and by native adapters afterwards.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-187, FR-MCP-FED-BACKFILL-001 review20261110-1; TEST-MCP-235.</remarks>
internal static class MigrationPlannerContract
{
    /// <summary>Checks exact source dispositions, counts, stable source and unchanged routing.</summary>
    /// <param name="probe">Planner and independent readback for the agreed fixture.</param>
    /// <param name="provider">Expected original provider.</param>
    internal static void AssertReadOnlyPlan(IMigrationPlannerProbe probe, string provider)
    {
        var plan = probe.Plan();
        AssertSourceUnchanged(plan, provider);

        Assert.True(plan.HasManifest);
        Assert.Empty(plan.UnclassifiedTables);
        Assert.Collection(
            plan.ManifestTables.OrderBy(table => table.Table, StringComparer.Ordinal),
            table => Assert.Equal(new("AgentEventLogs", "operational", 3), table),
            table => Assert.Equal(new("Chunks", "rebuild", 4), table),
            table => Assert.Equal(new("DataAuditLogs", "audit-backfill", 20), table),
            table => Assert.Equal(new("TodoAuditHistory", "audit-backfill", 100), table),
            table => Assert.Equal(new("TodoItemListItems", "project", 1), table),
            table => Assert.Equal(new("TodoItems", "project", 2), table));
    }

    /// <summary>Checks that the approved inventory must account for every observed source table.</summary>
    /// <param name="probe">SQLite fixture whose schema has one unclassified table.</param>
    internal static void AssertUnclassifiedSourceRefusal(IMigrationPlannerProbe probe)
    {
        var plan = probe.Plan();
        AssertSourceUnchanged(plan, "sqlite");

        Assert.False(plan.HasManifest);
        Assert.Empty(plan.ManifestTables);
        Assert.Equal("UnclassifiedSourceRows", Assert.Single(plan.UnclassifiedTables));
    }

    private static void AssertSourceUnchanged(MigrationPlanObservation plan, string provider)
    {
        Assert.Equal(provider, plan.Provider);
        Assert.False(string.IsNullOrWhiteSpace(plan.SourceFingerprint));
        Assert.Equal(plan.SourceFingerprint, plan.RetainedFingerprint);
        Assert.True(plan.SourceReadOnly);
        Assert.Equal(provider, plan.RoutingProvider);
        Assert.Equal(0, plan.AppliedTargetBatches);
    }
}
