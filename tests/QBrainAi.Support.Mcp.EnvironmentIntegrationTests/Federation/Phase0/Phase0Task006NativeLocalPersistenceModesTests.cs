using System.Text.Json;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Measures previously unbound local persistence configurations on the exact B6 artifacts.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B6 design line 67, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview and the schema/named unique supplements.</remarks>
[Trait("Category", "EnvironmentIntegration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task006NativeLocalPersistenceModesTests(ITestOutputHelper output)
{
    private const string Review = Phase0Task006NativeLocalRetentionFixture.Review;
    private readonly Phase0Task006NativeLocalRetentionFixture _fixture = new(output);
    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Lists only missing local line-67 comparisons, with explicit and implicit SQL modes.</summary>
    /// <remarks>The previous exact local run covers explicit SQL with allowance and explicit force with allowance.
    /// Earlier native same-cell tests cover default SQL and ordinary Dolt commit with allowance.
    /// An autocommit merge is observed before its separate Dolt commit comparison, so it needs no duplicate standalone case.</remarks>
    public static TheoryData<string, string, bool, bool> MissingModes
    {
        get
        {
            var cases = new TheoryData<string, string, bool, bool>();
            foreach (var kind in new[] { "cell", "delete", "schema", "constraint" })
            {
                if (kind != "cell")
                {
                    cases.Add(kind, "sql", false, true);
                    cases.Add(kind, "ordinary", true, true);
                }

                cases.Add(kind, "ordinary", false, true);
                cases.Add(kind, "force", false, true);
                foreach (var allow in new[] { false, true })
                {
                    cases.Add(kind, "ordinary", allow, false);
                    cases.Add(kind, "force", allow, false);
                }
            }

            return cases;
        }
    }

    /// <summary>Probes the actual command and reads the resulting commit and working roots from new connections.</summary>
    /// <param name="kind">One fixed retention fixture.</param>
    /// <param name="operation">SQL, ordinary Dolt commit, or the approved private forced comparison.</param>
    /// <param name="allow">Whether to enable the private SQL allow-conflicts setting in this connection.</param>
    /// <param name="explicitTransaction">Whether to start a transaction before the no-commit merge.</param>
    [Theory]
    [MemberData(nameof(MissingModes))]
    public void ObservePrivateCandidatePersistence(string kind, string operation, bool allow, bool explicitTransaction)
    {
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        var (common, local, incoming) = _fixture.Seed(stores, kind);
        var before = _fixture.ReadProtected(stores);
        _fixture.CheckSources(stores, kind, common, local, incoming, local);

        MySqlException? mergeError;
        MySqlException? commitError;
        using (var candidate = _fixture.Open(stores, "atlas", Review + "/candidate"))
        {
            _fixture.CheckSettings(candidate);
            if (allow)
            {
                _sql.Read(candidate, "SET SESSION dolt_allow_commit_conflicts=1");
            }

            Assert.Equal(allow ? "1" : "0", _sql.Cell(candidate, "SELECT @@SESSION.dolt_allow_commit_conflicts"));
            Assert.Equal("1", _sql.Cell(candidate, "SELECT @@SESSION.autocommit"));
            if (explicitTransaction)
            {
                _sql.Read(candidate, "START TRANSACTION");
            }

            mergeError = Observe(candidate, "CALL DOLT_MERGE('--no-commit', '--no-ff', @p0)", Review + "/incoming");
            Assert.Equal(explicitTransaction || (allow && kind != "constraint"), mergeError is null);
            Phase0CandidateRetentionContract.AssertObject(kind, mergeError is null ? "K1" : "B1", local,
                _fixture.ReadObject(candidate, kind));

            var statement = operation switch
            {
                "sql" => "COMMIT",
                "ordinary" => "CALL DOLT_COMMIT('-a', '-m', 'ordinary candidate experiment')",
                "force" => "CALL DOLT_COMMIT('-a', '--force', '-m', 'forced candidate experiment')",
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
            commitError = Observe(candidate, statement);
            if (mergeError is not null)
            {
                CheckRefusal(kind, mergeError, false);
            }

            if (commitError is not null)
            {
                CheckRefusal(kind, commitError, mergeError is not null);
            }

            _sql.Read(candidate, "SELECT @@SESSION.autocommit,@@SESSION.dolt_transaction_commit,@@SESSION.dolt_allow_commit_conflicts,@@SESSION.dolt_force_transaction_commit");
            if (explicitTransaction && commitError is not null)
            {
                _sql.Read(candidate, "ROLLBACK");
            }
        }

        var advanced = operation == "force" && mergeError is null;
        var workingOnly = !advanced && !explicitTransaction && mergeError is null;
        if (mergeError is null)
        {
            Assert.Equal(advanced, commitError is null);
        }

        string afterHead;
        string? immutableRoot = null;
        using (var reader = _fixture.Open(stores, "atlas", Review + "/candidate"))
        {
            _fixture.CheckSettings(reader);
            afterHead = _sql.Cell(reader, "SELECT HASHOF('HEAD')");
            if (advanced)
            {
                Assert.NotEqual(local, afterHead);
            }
            else
            {
                Assert.Equal(local, afterHead);
            }

            var exactLabel = workingOnly || (advanced && kind != "schema") ? "K1" : "B1";
            Phase0CandidateRetentionContract.AssertObject(kind, exactLabel, afterHead, _fixture.ReadObject(reader, kind));
            if (advanced)
            {
                const string readback = "private-mode-readback";
                _sql.Read(reader, "CALL DOLT_BRANCH(@p0, @p1)", readback, afterHead);
                using var immutable = _fixture.Open(stores, "atlas", readback);
                _fixture.CheckSettings(immutable);
                immutableRoot = _sql.Cell(immutable, "SELECT DOLT_HASHOF_DB('HEAD')");
                Assert.Equal(immutableRoot, _sql.Cell(immutable, "SELECT DOLT_HASHOF_DB('STAGED')"));
                Assert.Equal(immutableRoot, _sql.Cell(immutable, "SELECT DOLT_HASHOF_DB('WORKING')"));
                Phase0CandidateRetentionContract.AssertObject(kind, exactLabel, afterHead, _fixture.ReadObject(immutable, kind));
            }
        }

        _fixture.CheckSources(stores, kind, common, local, incoming, afterHead);
        Assert.Equal(before, _fixture.ReadProtected(stores));
        output.WriteLine(JsonSerializer.Serialize(new
        {
            kind, operation, allow, explicitTransaction, common, local, incoming, candidate = afterHead,
            mergeError = mergeError?.Message, commitError = commitError?.Message, advanced, workingOnly,
            immutableRoot, protectedStateEqual = true
        }));
    }

    /// <summary>Retains the exact server result or typed error before checking its meaning.</summary>
    /// <param name="connection">Private experiment connection.</param><param name="command">Fixture SQL.</param>
    /// <param name="parameters">Parameters in native order.</param><returns>Native refusal, or null on success.</returns>
    private MySqlException? Observe(MySqlConnection connection, string command, params object?[] parameters) =>
        Record.Exception(() => _sql.Read(connection, command, parameters)) switch
        {
            null => null,
            MySqlException error => error,
            var unexpected => throw unexpected
        };

    /// <summary>Rejects unrelated SQL failures as fixture errors rather than treating them as valid refusals.</summary>
    /// <param name="kind">The expected native artifact type.</param><param name="error">The actual server refusal.</param>
    /// <param name="emptyAllowed">A preceding rejected merge may leave no changes to commit.</param>
    private static void CheckRefusal(string kind, MySqlException error, bool emptyAllowed)
    {
        Assert.Equal("HY000", error.SqlState);
        if (emptyAllowed && (error.Message.Contains("nothing to commit", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("no changes", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        Assert.Contains(kind == "constraint" ? "constraint" : "conflict", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}