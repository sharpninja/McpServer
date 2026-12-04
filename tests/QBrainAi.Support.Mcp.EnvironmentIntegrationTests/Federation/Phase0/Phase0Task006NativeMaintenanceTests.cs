using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Binds maintenance readiness and all-local-branch revalidation to native states.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B7, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Uses a disposable admission guard without a product endpoint.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeMaintenanceTests(ITestOutputHelper output)
{
    /// <summary>Reuses the original test with a real unattested native feature branch.</summary>
    [Fact]
    public void UnattestedNativeBranchRefusesContract()
    {
        using var probe = new NativeMaintenanceProbe(new Phase0Task006NativeSql(output), output);
        Phase0SafetyBoundaryContract.AssertUnattestedContractRefused(probe);
    }

    /// <summary>Exercises successful native contract application and inventory-change refusal under the same fence.</summary>
    /// <param name="restoreAfterAttestation">Whether administrative restoration changes the preflight branch inventory.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttestedContractRevalidatesBranchInventoryUnderFence(bool restoreAfterAttestation)
    {
        using var probe = new NativeMaintenanceProbe(new Phase0Task006NativeSql(output), output);
        probe.Prepare(featureCaughtUp: true);
        var attested = probe.ReadInventory();
        probe.Attest(attested);
        Assert.All(attested.Keys, branch => Assert.True(probe.CanWrite(branch)));
        var observed = probe.RunContract(restoreAfterAttestation);

        var final = probe.ReadInventory();
        Assert.Equal(attested["feature/unpublished"], final["feature/unpublished"]);
        if (restoreAfterAttestation)
        {
            Assert.Equal(new(409, "maintenance_not_ready", 0, 0), observed);
            Assert.Equal(attested["main"], final["main"]);
            Assert.Equal(attested.Count + 1, final.Count);
            Assert.False(final["feature/restored"].IncludesExpand);
            Assert.False(probe.CanWrite("feature/restored"));
        }
        else
        {
            Assert.Equal(new(200, "applied", 1, 0), observed);
            Assert.Equal(attested.Count, final.Count);
            Assert.Equal(attested["main"].Head, final["main"].Head);
            Assert.False(final["main"].HasObsoleteColumn);
        }
    }

    /// <summary>One native branch with immutable history and independently read working facts.</summary>
    /// <param name="Head">Native commit hash.</param>
    /// <param name="Committed">Native committed root.</param>
    /// <param name="Working">Native working-set root.</param>
    /// <param name="Rows">Canonical ordered rows independent of mutation input.</param>
    /// <param name="IncludesExpand">Whether the exact hub expansion is reachable.</param>
    /// <param name="HasObsoleteColumn">Whether the schema contract column still exists.</param>
    private sealed record LocalBranch(string Head, string Committed, string Working, string Rows,
        bool IncludesExpand, bool HasObsoleteColumn);

    /// <summary>Disposable B7 preflight orchestrator over Dolt branch inventory and a persisted SQLite fence.</summary>
    private sealed class NativeMaintenanceProbe(Phase0Task006NativeSql sql, ITestOutputHelper output) : IPhase0SchemaSeedProbe, IDisposable
    {
        private const string Project = "maintenance";
        private const string Control = "attestation";
        private const long Epoch = 12;
        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();
        private readonly SemaphoreSlim _fence = new(1, 1);
        private string? _base;
        private string? _expand;

        /// <inheritdoc />
        public Phase0MaintenanceObservation RequestContract(bool allPublicBranchesCurrent, bool unpublishedBranchAttested)
        {
            Assert.True(allPublicBranchesCurrent);
            Assert.False(unpublishedBranchAttested);
            Prepare(featureCaughtUp: false);
            var inventory = ReadInventory();
            Assert.True(inventory["main"].IncludesExpand);
            Assert.False(inventory["feature/unpublished"].IncludesExpand);
            Attest(new SortedDictionary<string, LocalBranch>(StringComparer.Ordinal) { ["main"] = inventory["main"] });
            var result = RunContract(restoreAfterAttestation: false);
            Assert.Equal(inventory.ToArray(), ReadInventory().ToArray());
            return result;
        }

        /// <inheritdoc />
        public Phase0SeedObservation RequestMigration(string mode, string implementedPhase) =>
            throw new NotSupportedException("The isolated maintenance fixture has no migration routing.");

        /// <summary>Creates one authored schema expansion and a clean locally committed feature.</summary>
        /// <param name="featureCaughtUp">Whether the feature includes the exact hub expansion.</param>
        internal void Prepare(bool featureCaughtUp)
        {
            _stores.CreateDoltDatabase(Project);
            using (var writer = _stores.OpenDolt(Project))
            {
                sql.Read(writer, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, title varchar(256) NOT NULL, obsolete int NOT NULL DEFAULT 0)");
                sql.Read(writer, "INSERT INTO todos (id,title) VALUES ('T1','seed'), ('T2','base feature')");
                _base = sql.Commit(writer, "C0");
                sql.Read(writer, "CALL DOLT_CHECKOUT('-b', 'maintenance/schema-2')");
                sql.Read(writer, "ALTER TABLE todos ADD COLUMN schema_state varchar(20) NOT NULL DEFAULT 'pending'");
                sql.Read(writer, "CALL DOLT_COMMIT('-Am', 'S1 hub expand', '--author=Hub Maintenance <fixture@example.invalid>')");
                _expand = sql.Cell(writer, "SELECT HASHOF('HEAD')");
                sql.Read(writer, "CALL DOLT_CHECKOUT('main')");
                sql.Read(writer, "CALL DOLT_MERGE('maintenance/schema-2')");
                Assert.Equal(_expand, sql.Cell(writer, "SELECT HASHOF('HEAD')"));

                sql.Read(writer, "CALL DOLT_BRANCH('feature/unpublished', @p0)", featureCaughtUp ? _expand : _base);
                sql.Read(writer, "CALL DOLT_CHECKOUT('feature/unpublished')");
                sql.Read(writer, "UPDATE todos SET title='committed local draft' WHERE id='T2'");
                sql.Commit(writer, "F1 explicit draft disposition");
            }

            using var database = _stores.OpenLocal(Control, create: true);
            Phase0Task004NativeStateStore.Execute(database, """
                CREATE TABLE epoch(id INTEGER PRIMARY KEY CHECK(id=1), value INTEGER NOT NULL, fence INTEGER NOT NULL, fingerprint TEXT);
                CREATE TABLE attested(name TEXT PRIMARY KEY, branch_json TEXT NOT NULL);
                CREATE TABLE completed(operation TEXT PRIMARY KEY, result TEXT NOT NULL);
                INSERT INTO epoch (id, value, fence) VALUES (1, 12, 0);
                """);
        }

        /// <summary>Persists an exact branch-by-branch attestation before taking the contract fence.</summary>
        /// <param name="inventory">Independently observed branch identity and schema at preflight.</param>
        internal void Attest(SortedDictionary<string, LocalBranch> inventory)
        {
            using var database = _stores.OpenLocal(Control);
            using var transaction = database.BeginTransaction();
            using var mark = database.CreateCommand();
            mark.Transaction = transaction;
            mark.CommandText = "UPDATE epoch SET fingerprint=$fingerprint WHERE id=1 AND value=12 AND fence=0 AND fingerprint IS NULL";
            mark.Parameters.AddWithValue("$fingerprint", Fingerprint(inventory));
            Assert.Equal(1, mark.ExecuteNonQuery());
            foreach (var branch in inventory)
            {
                using var insert = database.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO attested (name,branch_json) VALUES ($name,$facts)";
                insert.Parameters.AddWithValue("$name", branch.Key);
                insert.Parameters.AddWithValue("$facts", JsonSerializer.Serialize(branch.Value));
                Assert.Equal(1, insert.ExecuteNonQuery());
            }

            transaction.Commit();
        }

        /// <summary>Fences local mutation, rechecks each branch under the gate and conditionally applies the actual DDL.</summary>
        /// <param name="restoreAfterAttestation">Whether to simulate independently restored old-schema history before revalidation.</param>
        /// <returns>The observed fixture disposition and durable operation counts.</returns>
        internal Phase0MaintenanceObservation RunContract(bool restoreAfterAttestation)
        {
            Assert.True(_fence.Wait(TimeSpan.FromSeconds(10)));
            try
            {
                using (var database = _stores.OpenLocal(Control))
                {
                    using var fence = Phase0Task004NativeStateStore.Command(database,
                        "UPDATE epoch SET fence=1 WHERE value=@p0 AND fence=0", Epoch);
                    Assert.Equal(1, fence.ExecuteNonQuery());
                }

                if (restoreAfterAttestation)
                {
                    using var restorer = _stores.OpenDolt(Project);
                    sql.Read(restorer, "CALL DOLT_BRANCH('feature/restored', @p0)", _base);
                    Assert.False(CanWrite("feature/restored"));
                }

                var actual = ReadInventory();
                Assert.All(actual.Keys, branch => Assert.False(CanWrite(branch)));
                var attestation = ReadAttestation();
                var readiness = attestation.Epoch == Epoch && attestation.Fenced &&
                    attestation.Fingerprint == Fingerprint(actual) &&
                    attestation.Inventory.SequenceEqual(actual) &&
                    actual.Values.All(branch => branch.IncludesExpand && branch.Committed == branch.Working);
                if (readiness)
                {
                    using var writer = _stores.OpenDolt(Project);
                    sql.Read(writer, "ALTER TABLE todos DROP COLUMN obsolete");
                    Assert.DoesNotContain("obsolete", sql.Cell(writer, "SELECT GROUP_CONCAT(column_name ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='todos'"));
                    using var record = _stores.OpenLocal(Control);
                    Phase0Task004NativeStateStore.Execute(record, "INSERT INTO completed VALUES ('contract', 'schema-applied')");
                }

                using var observer = _stores.OpenLocal(Control);
                var effects = Count(observer, "contract");
                var swaps = Count(observer, "binary-swap");
                var reply = readiness ? new Phase0MaintenanceObservation(200, "applied", effects, swaps)
                    : new Phase0MaintenanceObservation(409, "maintenance_not_ready", effects, swaps);
                output.WriteLine(JsonSerializer.Serialize(new { expected = attestation.Fingerprint, current = Fingerprint(actual), reply }));
                return reply;
            }
            finally
            {
                _fence.Release();
            }
        }

        /// <summary>Reads all live local branches and exact heads, roots, rows and schema through independent connections.</summary>
        /// <returns>Ordinal branch inventory, including unpublished and restored branches.</returns>
        internal SortedDictionary<string, LocalBranch> ReadInventory()
        {
            using var observer = _stores.OpenDolt(Project);
            var refs = sql.Read(observer, "SELECT name, hash FROM dolt_branches ORDER BY name").Single();
            Assert.Equal(_expand, Assert.Single(refs, row => (string)row[0]! == "maintenance/schema-2")[1]);
            var result = new SortedDictionary<string, LocalBranch>(StringComparer.Ordinal);
            foreach (var reference in refs.Where(row => (string)row[0]! != "maintenance/schema-2"))
            {
                var branch = (string)reference[0]!;
                using var branchReader = _stores.OpenDolt(Project);
                sql.Read(branchReader, "CALL DOLT_CHECKOUT(@p0)", branch);
                var head = sql.Cell(branchReader, "SELECT HASHOF('HEAD')");
                Assert.Equal(reference[1], head);
                var reachable = sql.Read(branchReader, "SELECT commit_hash FROM dolt_log").Single();
                var columns = sql.Cell(branchReader,
                    "SELECT GROUP_CONCAT(column_name ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='todos'");
                var rows = JsonSerializer.Serialize(sql.Read(branchReader, "SELECT * FROM todos ORDER BY id").Single());
                result.Add(branch, new LocalBranch(head, sql.Cell(branchReader, "SELECT DOLT_HASHOF_DB('HEAD')"),
                    sql.Cell(branchReader, "SELECT DOLT_HASHOF_DB('WORKING')"), rows,
                    reachable.Any(row => (string)row[0]! == _expand), columns.Split(',').Contains("obsolete")));
            }

            return result;
        }

        /// <summary>Probes admission using the current durable fence for any old or newly restored branch.</summary>
        /// <param name="branch">The exact live branch requested.</param>
        /// <returns>Whether the fixture owner is allowed to admit a domain write.</returns>
        internal bool CanWrite(string branch)
        {
            using var database = _stores.OpenLocal(Control);
            using var command = Phase0Task004NativeStateStore.Command(database,
                "SELECT COUNT(*) FROM epoch JOIN attested ON attested.name=@p0 WHERE epoch.fence=0", branch);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
        }

        /// <summary>Queries the persisted epoch and complete branch attestation through a fresh SQLite connection.</summary>
        /// <returns>The separately observed epoch, fence, fingerprint and attested per-branch bytes.</returns>
        private (long Epoch, bool Fenced, string Fingerprint, SortedDictionary<string, LocalBranch> Inventory) ReadAttestation()
        {
            using var database = _stores.OpenLocal(Control);
            using var epoch = Phase0Task004NativeStateStore.Command(database, "SELECT value,fence,fingerprint FROM epoch WHERE id=1");
            using var facts = epoch.ExecuteReader();
            Assert.True(facts.Read());
            var result = new SortedDictionary<string, LocalBranch>(StringComparer.Ordinal);
            var value = facts.GetInt64(0);
            var fenced = facts.GetBoolean(1);
            var fingerprint = facts.GetString(2);
            facts.Close();

            using var attested = Phase0Task004NativeStateStore.Command(database, "SELECT name,branch_json FROM attested ORDER BY name");
            using var rows = attested.ExecuteReader();
            while (rows.Read())
            {
                result.Add(rows.GetString(0), JsonSerializer.Deserialize<LocalBranch>(rows.GetString(1))!);
            }

            output.WriteLine(JsonSerializer.Serialize(new { value, fenced, fingerprint, inventory = result }));
            return (value, fenced, fingerprint, result);
        }

        /// <summary>Hashes the complete ordered independently observed inventory.</summary>
        /// <param name="inventory">All live local branch states.</param>
        /// <returns>The stable encounter fingerprint.</returns>
        private static string Fingerprint(SortedDictionary<string, LocalBranch> inventory) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(inventory))));

        /// <summary>Counts completed native operations observed independently in the durable control store.</summary>
        /// <param name="control">A separate control reader connection.</param>
        /// <param name="operation">Exact operation kind.</param>
        /// <returns>Number of durable matching operations.</returns>
        private static int Count(Microsoft.Data.Sqlite.SqliteConnection control, string operation)
        {
            using var query = Phase0Task004NativeStateStore.Command(control, "SELECT COUNT(*) FROM completed WHERE operation=@p0", operation);
            return Convert.ToInt32(query.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <inheritdoc />
        public void Dispose() => _fence.Dispose();
    }
}