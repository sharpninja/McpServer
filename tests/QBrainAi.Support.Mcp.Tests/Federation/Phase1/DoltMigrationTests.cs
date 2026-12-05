namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Discriminating mock tests for the Phase 1 Dolt migration and application-startup contract.</summary>
/// <remarks>
/// 2026-12-04: TASK-FEDPH1-002 / FR-MCP-186 ac-DoltBaselineAndUpgrade,
/// ac-OriginalProviderMigrationsUnchanged, ac-VersionedProjectNotMigratedAtStartup;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. The test-owned fake models durable observations without EF
/// or a database. The native adapter must exercise the same contract on owned provider fixtures.
/// </remarks>
public sealed class DoltMigrationTests
{
    /// <summary>Discovers a provider-specific EF assembly and snapshot in the mock catalog.</summary>
    [Fact]
    public void DoltHasSeparateMigrationCatalog()
        => DoltMigrationContract.AssertCatalog(new MigrationFixture());

    /// <summary>Creates from empty, upgrades a seeded baseline, runs typed CRUD, and reapplies with no change.</summary>
    [Fact]
    public void DoltBaselineAndUpgrade()
        => DoltMigrationContract.AssertBaselineAndUpgrade(new MigrationFixture());

    /// <summary>Verifies that both Dolt schema versions retain the existing TODO singleton constraint.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-UnsupportedSchemaRejected;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void DoltMigrationPreservesTodoSingleton(int schema)
        => DoltMigrationContract.AssertTodoSingleton(new MigrationFixture(), schema);

    /// <summary>Rejects lost writes, unenforced constraints and wrong persisted singleton keys.</summary>
    [Theory]
    [InlineData("valid-singleton-refused")]
    [InlineData("invalid-singleton-accepted")]
    [InlineData("wrong-singleton-key")]
    public void InvalidTodoSingletonObservationIsRejected(string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            DoltMigrationContract.AssertTodoSingleton(new MigrationFixture(fault), schema: 1));

    /// <summary>Retains durable data and completes a retried startup after the first startup is interrupted.</summary>
    [Fact]
    public void InterruptedStartupRetries()
        => DoltMigrationContract.AssertInterruptedStartupRetry(new MigrationFixture());

    /// <summary>Refuses an incompatible physical schema without writing history or changing data.</summary>
    [Fact]
    public void SchemaDriftIsRefused()
        => DoltMigrationContract.AssertDriftRefused(new MigrationFixture());

    /// <summary>Checks both host paths and both settings for all three store roles.</summary>
    /// <param name="host">Host composition under test.</param>
    /// <param name="context">Database role under test.</param>
    /// <param name="autoMigrate">Startup migration configuration.</param>
    [Theory]
    [InlineData("http", "versioned-project", true)]
    [InlineData("http", "versioned-project", false)]
    [InlineData("stdio", "versioned-project", true)]
    [InlineData("stdio", "versioned-project", false)]
    [InlineData("http", "standalone", true)]
    [InlineData("http", "standalone", false)]
    [InlineData("stdio", "standalone", true)]
    [InlineData("stdio", "standalone", false)]
    [InlineData("http", "control", true)]
    [InlineData("http", "control", false)]
    [InlineData("stdio", "control", true)]
    [InlineData("stdio", "control", false)]
    public void VersionedProjectNotMigratedAtStartup(string host, string context, bool autoMigrate)
        => DoltMigrationContract.AssertStartup(new MigrationFixture(), host, context, autoMigrate);

    /// <summary>Preserves the original provider's pinned source and final shipped upgrade fixture.</summary>
    /// <param name="provider">Existing provider key.</param>
    /// <param name="tree">Whole migration project tree ID from c16c4541.</param>
    [Theory]
    [InlineData("sqlite", "486669fe750ef6174b03388a47089836e1c854b6")]
    [InlineData("postgresql", "67d88fa7c6679ef931658b7f90366fb230ed9886")]
    [InlineData("sqlserver", "cae132d2dded7098ea5a1dce8c4ee44c9cee3f3f")]
    public void OriginalProviderMigrationsUnchanged(string provider, string tree)
        => DoltMigrationContract.AssertOriginalProvider(provider, tree, new MigrationFixture());

    /// <summary>Rejects fallback to a legacy assembly or a missing or foreign snapshot.</summary>
    /// <param name="fault">One wrong catalog observation.</param>
    [Theory]
    [InlineData("wrong-assembly")]
    [InlineData("wrong-snapshot")]
    [InlineData("missing-definition")]
    public void InvalidCatalogIsRejected(string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => DoltMigrationContract.AssertCatalog(new MigrationFixture(fault)));

    /// <summary>Rejects invalid schema, history, retained records, reapply changes and CRUD behavior.</summary>
    /// <param name="fault">One deliberately incorrect lifecycle interaction.</param>
    [Theory]
    [InlineData("not-empty")]
    [InlineData("wrong-baseline-schema")]
    [InlineData("missing-upgrade-history")]
    [InlineData("lost-upgrade-seed")]
    [InlineData("changed-reapply-head")]
    [InlineData("wrote-during-reapply")]
    [InlineData("wrong-create-text")]
    [InlineData("wrong-update-title")]
    [InlineData("delete-did-not-persist")]
    public void InvalidMigrationLifecycleIsRejected(string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => DoltMigrationContract.AssertBaselineAndUpgrade(new MigrationFixture(fault)));

    /// <summary>Rejects early success, premature history stamps and a retry that fails to upgrade.</summary>
    /// <param name="fault">One wrong interrupted-startup interaction.</param>
    [Theory]
    [InlineData("ignored-interruption")]
    [InlineData("premature-history")]
    [InlineData("retry-did-not-upgrade")]
    public void InvalidInterruptedStartupIsRejected(string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => DoltMigrationContract.AssertInterruptedStartupRetry(new MigrationFixture(fault)));

    /// <summary>Rejects accepting a drifted store and editing it during refusal.</summary>
    /// <param name="fault">One wrong drift interaction.</param>
    [Theory]
    [InlineData("accepted-drift")]
    [InlineData("mutated-on-refusal")]
    public void InvalidDriftHandlingIsRejected(string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => DoltMigrationContract.AssertDriftRefused(new MigrationFixture(fault)));

    /// <summary>Rejects misrouting at either startup path, including an EF call without a durable effect.</summary>
    /// <param name="host">Host composition under test.</param>
    /// <param name="context">Database role under test.</param>
    /// <param name="autoMigrate">Startup migration configuration.</param>
    /// <param name="fault">One wrong startup outcome or interaction.</param>
    [Theory]
    [InlineData("http", "versioned-project", true, "called-project-migrator")]
    [InlineData("stdio", "versioned-project", true, "called-project-migrator")]
    [InlineData("http", "versioned-project", false, "changed-project-head")]
    [InlineData("stdio", "versioned-project", false, "changed-project-head")]
    [InlineData("http", "versioned-project", true, "wrote-during-project-startup")]
    [InlineData("stdio", "versioned-project", true, "wrote-during-project-startup")]
    [InlineData("http", "standalone", true, "did-not-auto-migrate")]
    [InlineData("stdio", "control", true, "did-not-auto-migrate")]
    [InlineData("http", "control", false, "ignored-manual-setting")]
    [InlineData("stdio", "standalone", false, "ignored-manual-setting")]
    public void InvalidStartupPolicyIsRejected(string host, string context, bool autoMigrate, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            DoltMigrationContract.AssertStartup(new MigrationFixture(fault), host, context, autoMigrate));

    /// <summary>Rejects edited source, shortened history, a missing rename or a lost row flag.</summary>
    /// <param name="fault">One wrong original provider observation.</param>
    [Theory]
    [InlineData("changed-original-tree")]
    [InlineData("short-original-history")]
    [InlineData("wrong-original-column")]
    [InlineData("changed-original-row")]
    public void InvalidOriginalProviderUpgradeIsRejected(string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => DoltMigrationContract.AssertOriginalProvider(
            "sqlite", "486669fe750ef6174b03388a47089836e1c854b6", new MigrationFixture(fault)));

    /// <summary>Mutable test-owned storage and fault injection for one isolated scenario.</summary>
    /// <param name="fault">Optional wrong behavior exercised through the same contract as a positive case.</param>
    private sealed class MigrationFixture(string? fault = null) : IDoltMigrationProbe
    {
        private readonly List<string> _history = [];
        private readonly Dictionary<string, DoltMigrationRow> _rows = new(StringComparer.Ordinal);
        private int _schema = fault == "not-empty" ? 1 : 0;
        private int _head;
        private int _migrationWrites;
        private bool _drifted;

        /// <inheritdoc/>
        public (string Assembly, string SnapshotAssembly, string[] Definitions) ReadCatalog()
            => (fault == "wrong-assembly" ? "QBrainAi.Storage.SqliteMigrations" : "QBrainAi.Storage.DoltMigrations",
                fault == "wrong-snapshot" ? "" : "QBrainAi.Storage.DoltMigrations",
                fault == "missing-definition" ? ["schema1"] : ["schema1", "schema2"]);

        /// <inheritdoc/>
        public DoltMigrationState Inspect()
            => new(_schema, [.. _history], $"fixture-head-{_head}", _drifted, [.. _rows.Values], _migrationWrites);

        /// <inheritdoc/>
        public DoltMigrationOutcome Apply(int schema)
        {
            if (_drifted && fault != "accepted-drift")
            {
                if (fault == "mutated-on-refusal")
                    _history.Add("schema2");

                return DoltMigrationOutcome.DriftRefused;
            }

            if (_history.Count == schema)
            {
                if (fault == "changed-reapply-head")
                    _head++;
                if (fault == "wrote-during-reapply")
                    _migrationWrites++;

                return DoltMigrationOutcome.Succeeded;
            }

            while (_history.Count < schema)
            {
                var next = _history.Count + 1;
                _schema = fault == "wrong-baseline-schema" && next == 1 ? 0 : next;
                if (fault == "missing-upgrade-history" && next == 2)
                    break;

                _history.Add(next == 1 ? "schema1" : "schema2");
                _migrationWrites += 2;
                _head++;
            }

            if (fault == "lost-upgrade-seed" && schema == 2)
                _rows.Clear();

            return DoltMigrationOutcome.Succeeded;
        }

        /// <inheritdoc/>
        public void Seed(DoltMigrationRow row) => _rows.Add(row.Id, row);

        /// <inheritdoc/>
        public (DoltMigrationRow? Created, DoltMigrationRow? Updated, DoltMigrationRow? Deleted) ExerciseCrud(
            DoltMigrationRow row, string title)
        {
            _rows.Add(row.Id, fault == "wrong-create-text" ? row with { Notes = "changed" } : row);
            var created = _rows[row.Id];
            if (fault != "wrong-update-title")
                _rows[row.Id] = _rows[row.Id] with { Title = title };

            var updated = _rows[row.Id];
            if (fault != "delete-did-not-persist")
                _rows.Remove(row.Id);

            return (created, updated, _rows.GetValueOrDefault(row.Id));
        }

        /// <inheritdoc/>
        public (bool Saved, bool InvalidRefused, int[] StoredKeys) ExerciseTodoSingleton()
            => (fault != "valid-singleton-refused", fault != "invalid-singleton-accepted",
                fault == "wrong-singleton-key" ? [2] : [1]);

        /// <inheritdoc/>
        public void IntroduceDrift() => _drifted = true;

        /// <inheritdoc/>
        public (DoltMigrationOutcome Outcome, int Invocations) Start(
            string host, string context, bool autoMigrate, bool interrupt = false)
        {
            if (host is not ("http" or "stdio"))
                throw new ArgumentOutOfRangeException(nameof(host));

            if (context == "versioned-project")
            {
                if (fault == "changed-project-head")
                    _head++;
                if (fault == "wrote-during-project-startup")
                    _migrationWrites++;

                return (DoltMigrationOutcome.Succeeded, fault == "called-project-migrator" ? 1 : 0);
            }

            if (!autoMigrate && fault != "ignored-manual-setting")
                return (_history.Count == 2 ? DoltMigrationOutcome.Succeeded : DoltMigrationOutcome.Pending, 0);

            if (interrupt && fault != "ignored-interruption")
            {
                // Model additive DDL already applied, with durable history still at baseline.
                _schema = 2;
                _migrationWrites++;
                if (fault == "premature-history")
                {
                    _history.Add("schema2");
                    _migrationWrites++;
                }

                return (DoltMigrationOutcome.Interrupted, 1);
            }

            if (fault is "did-not-auto-migrate" or "retry-did-not-upgrade")
                return (DoltMigrationOutcome.Succeeded, 1);

            return (Apply(2), 1);
        }

        /// <inheritdoc/>
        public DoltMigrationOriginalUpgrade UpgradeOriginal(string provider)
        {
            var tree = provider switch
            {
                "sqlite" => "486669fe750ef6174b03388a47089836e1c854b6",
                "postgresql" => "67d88fa7c6679ef931658b7f90366fb230ed9886",
                "sqlserver" => "cae132d2dded7098ea5a1dce8c4ee44c9cee3f3f",
                _ => throw new ArgumentOutOfRangeException(nameof(provider)),
            };
            var history = Enumerable.Range(1, fault == "short-original-history" ? 38 : 39)
                .Select(ordinal => $"scripted-legacy-{ordinal}")
                .Append("20260929140000_VersionedAuditPayloads")
                .ToArray();
            var row = (Id: "legacy-triage", Related: true);
            return new(
                fault == "changed-original-tree" ? "changed-tree" : tree,
                history,
                [.. history, "20261005170000_RenameTriageIsMcpServerRelatedColumn"],
                "IsMcpServerRelated",
                fault == "wrong-original-column" ? "IsMcpServerRelated" : "IsQBrainAiRelated",
                row,
                fault == "changed-original-row" ? (row.Id, false) : row);
        }
    }
}
