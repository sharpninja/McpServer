using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

public sealed partial class Phase0Task006NativeClassifiedProjectionTests
{
    /// <summary>Binds source-accounted join refusal, reviewed merge and unresolved final cutover to native Dolt.</summary>
    /// <param name="scenario">One exact existing B8 join fixture.</param>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor,
    /// ac-MigrationJoinDivergentRowRequiresReview and ac-JoinCutoverRequiresReviewedMain,
    /// TR-MCP-FEDERATION-014 and TEST-MCP-235. Uses native same-process independent database handles.</remarks>
    [Theory]
    [InlineData("b8-join-review-required")]
    [InlineData("b8-join-reviewed")]
    [InlineData("b8-join-cutover-unresolved")]
    public void NativeJoinExertsUnchangedSupplementFacts(string scenario) =>
        Phase0Task006SupplementContract.AssertScenario(scenario, new MigrationSupplementProbe(this));

    private sealed partial class MigrationSupplementProbe
    {
        private string? _joinCommit;
        private string? _reviewedMain;
        private string? _expectedJoinProjection;
        private bool IsJoin => _command!.Scenario.StartsWith("b8-join-", StringComparison.Ordinal);

        /// <summary>Creates the earlier common native seed and persists the independent source and final review decisions.</summary>
        /// <param name="command">The immutable approved case.</param>
        private void PrepareJoin(Phase0Task006Command command)
        {
            SeedTarget(initialJoinRoot: true);
            using (var write = _stores.OpenDolt(Target))
            {
                Host._sql.Read(write, "CALL DOLT_BRANCH('public', 'main')");
            }

            using var state = _stores.OpenLocal(Control);
            Phase0Task004NativeStateStore.Execute(state, """
                CREATE TABLE row_approval(canonical TEXT PRIMARY KEY,choice TEXT NOT NULL);
                CREATE TABLE main_review(decision TEXT NOT NULL);
                """);
            if (command.Scenario != "b8-join-review-required")
            {
                Phase0Task004NativeStateStore.Execute(state, "INSERT INTO row_approval VALUES ('canonical-A','take'),('canonical-B','keep')");
            }
            Phase0Task004NativeStateStore.Execute(state, "INSERT INTO main_review VALUES (@p0)",
                command.Scenario == "b8-join-reviewed" ? "authorized-take" : "pending");
        }

        /// <summary>Imports source-accounted divergence only after every row has a decision and opens only an approved M1 candidate.</summary>
        /// <param name="sourceFacts">The independently revalidated original and audit input.</param>
        /// <returns>Whether the disposable final-main validation accepted the candidate.</returns>
        private bool ApplyJoin(FixtureFacts sourceFacts)
        {
            using var original = OpenSource();
            using var state = _stores.OpenLocal(Control);
            var rules = ReadRows(state,"SELECT canonical,choice FROM row_approval ORDER BY canonical")
                .ToDictionary(row => (string)row[0]!, row => (string)row[1]!, StringComparer.Ordinal);
            using var native = _stores.OpenDolt(Target);
            var actual = TargetProjection(native, true);
            Assert.Equal(_expectedTargetProjection, actual.Hash);
            var originalTitles = ReadRows(original, """
                SELECT a.canonical,l.title,l.historical
                FROM aliases a JOIN legacy l ON a.node=l.node AND a.old_id=l.old_id ORDER BY a.canonical
                """);
            var storedTitles = ReadRows(native, "SELECT Id,Title FROM TodoItems WHERE Id IN ('canonical-A','canonical-B') ORDER BY Id")
                .ToDictionary(row => (string)row[0]!, row => (string)row[1]!, StringComparer.Ordinal);
            var divergent = originalTitles.Where(row => storedTitles[(string)row[0]!] != (string)row[1]!).ToArray();
            Assert.Equal(2, divergent.Length);
            if (rules.Count != divergent.Length || divergent.Any(row =>
                !rules.TryGetValue((string)row[0]!, out var rule) || rule is not ("take" or "keep")))
            {
                return false;
            }

            _expectedJoinProjection = ExpectedJoinProjection(actual.Raw, divergent, rules);
            Host._sql.Read(native, "CALL DOLT_CHECKOUT('-b','migration/join')");
            Host._sql.Read(native, "CREATE TABLE JoinSourceManifest (project varchar(64) PRIMARY KEY, source char(64), typed char(64), audit char(64), common_hash char(32))");
            Host._sql.Read(native, "CREATE TABLE JoinSourceDispositions (canonical varchar(64) PRIMARY KEY, choice varchar(8), title varchar(128), historical longblob)");
            Host._sql.Read(native, "INSERT INTO JoinSourceManifest VALUES (@p0,@p1,@p2,@p3,@p4)", sourceFacts.Project, sourceFacts.Source, sourceFacts.Typed, sourceFacts.Audit, _seed);
            foreach (var item in divergent)
            {
                var canonical = (string)item[0]!;
                var choice = rules[canonical];
                Host._sql.Read(native, "INSERT INTO JoinSourceDispositions VALUES (@p0,@p1,@p2,@p3)", canonical, choice, item[1], item[2]);
                if (choice == "take")
                {
                    Host._sql.Read(native, "UPDATE TodoItems SET Title=@p0 WHERE Id=@p1", item[1], canonical);
                }
            }
            Assert.Equal(_expectedJoinProjection, TargetProjection(native, false).Hash);
            Host.AssertLinks(native, _plan!);
            _joinCommit = Host._sql.Commit(native, "J1 source-accounted join");
            var review = (string)Assert.Single(Assert.Single(ReadRows(state, "SELECT decision FROM main_review")))!;
            if (review != "authorized-take")
            {
                return false;
            }

            using var main = _stores.OpenDolt(Target);
            Assert.Equal(_seed, Host._sql.Cell(main, "SELECT HASHOF('HEAD')"));
            Host._sql.Read(main, "CALL DOLT_MERGE('--no-ff','-m','M1 reviewed migration','migration/join')");
            _reviewedMain = Host._sql.Cell(main, "SELECT HASHOF('HEAD')");
            Assert.Equal(_expectedJoinProjection, TargetProjection(main, true).Hash);
            Host.AssertLinks(main, _plan!);
            return true;
        }

        /// <summary>Computes the expected target from frozen C0 data and explicitly selected source cells.</summary>
        /// <param name="original">The independently read native C0 data.</param>
        /// <param name="incoming">The current immutable source rows requiring an explicit disposition.</param>
        /// <param name="rules">Independently read authorized choices for each native identity.</param>
        /// <returns>The typed projection hash that the new heads must reproduce.</returns>
        private string ExpectedJoinProjection(TargetData original, object?[][] incoming, Dictionary<string, string> rules)
        {
            var todo = _plan!.Tables.Single(table => table.Name == "TodoItems");
            var id = Array.FindIndex(todo.Columns, column => column.Name == "Id");
            var title = Array.FindIndex(todo.Columns, column => column.Name == "Title");
            var adopted = incoming.Where(row => rules[(string)row[0]!] == "take")
                .ToDictionary(row => (string)row[0]!, row => row[1], StringComparer.Ordinal);
            var typedRows = original.TypedRows.Select(table =>
            {
                if (table.Name != "TodoItems")
                {
                    return table;
                }

                var rows = table.Rows.Select(row =>
                {
                    var copy = row.ToArray();
                    if (adopted.TryGetValue((string)copy[id]!, out var value))
                    {
                        copy[title] = value;
                    }
                    return copy;
                });
                return table with { Rows = Ordered(rows) };
            }).ToArray();
            return JsonHash(new { typedRows, aliases = original.Aliases, legacy = original.Legacy, promoted = original.Promoted });
        }

        /// <summary>Reads real public/working history, imported source tuple, audit and final main independently.</summary>
        /// <param name="main">Independent live-branch observation connection.</param>
        /// <param name="local">Independent review decision reader.</param>
        /// <param name="input">The revalidated original and audit evidence.</param>
        /// <param name="mainHead">The physically queried live head.</param>
        /// <returns>Complete verified observations for the existing ordered facts.</returns>
        private JoinCapture ObserveJoin(MySqlConnection main, SqliteConnection local, FixtureFacts input, string mainHead)
        {
            var sourceRoot = Host._sql.Cell(main, "SELECT HASHOF('public')");
            Assert.Equal(_seed, sourceRoot);
            var mainProjection = TargetProjection(main, true);
            var refs = ReadRows(main, "SELECT name,hash FROM dolt_branches ORDER BY name");
            var import = (string?)refs.SingleOrDefault(row => Equals(row[0], "migration/join"))?[1];
            var review = (string)Assert.Single(Assert.Single(ReadRows(local, "SELECT decision FROM main_review")))!;
            var incomingTuple = Array.Empty<object?>();
            object?[][] observedDispositions = [];
            string[] ancestors = [];
            var sourceComplete = false;
            if (import is not null)
            {
                using var incoming = _stores.OpenDolt(Target);
                Host._sql.Read(incoming, "CALL DOLT_CHECKOUT('migration/join')");
                Assert.Equal(_joinCommit, import);
                Assert.Equal(import, Host._sql.Cell(incoming, "SELECT HASHOF('HEAD')"));
                ancestors = Parents(incoming, import);
                Assert.Equal(new[] { sourceRoot }, ancestors);
                incomingTuple = Assert.Single(ReadRows(incoming, "SELECT project,source,typed,audit,common_hash FROM JoinSourceManifest"));
                Assert.Equal(new object?[] { input.Project,input.Source,input.Typed,input.Audit,sourceRoot }, incomingTuple);

                using var original = OpenSource();
                observedDispositions = ReadRows(incoming, "SELECT canonical,choice,title,historical FROM JoinSourceDispositions ORDER BY canonical");
                var proposed = ReadRows(original, """
                    SELECT a.canonical,l.title,l.historical
                    FROM aliases a JOIN legacy l ON a.node=l.node AND a.old_id=l.old_id ORDER BY a.canonical
                    """);
                var originalRules = ReadRows(local, "SELECT canonical,choice FROM row_approval ORDER BY canonical");
                var accounted = proposed.Zip(originalRules, (row, rule) =>
                    new object?[] { row[0], rule[1], row[1], row[2] }).ToArray();
                Assert.Equal(accounted, observedDispositions);
                Assert.Equal(_expectedJoinProjection, TargetProjection(incoming, true).Hash);
                sourceComplete = true;
            }

            var finalParents = mainHead == sourceRoot ? Array.Empty<string>() : Parents(main, mainHead);
            var finalVerified = false;
            if (mainHead == sourceRoot)
            {
                Assert.Equal(_expectedTargetProjection, mainProjection.Hash);
            }
            else
            {
                Assert.Equal(_reviewedMain, mainHead);
                Assert.NotNull(import);
                Assert.Equal(new[] { sourceRoot, import }, finalParents);
                Assert.Equal("authorized-take", review);
                Assert.Equal(_expectedJoinProjection, mainProjection.Hash);
                Host.AssertLinks(main, _plan!);
                finalVerified = true;
            }
            Assert.Equal(Host._sql.Cell(main, "SELECT DOLT_HASHOF_DB('HEAD')"), Host._sql.Cell(main, "SELECT DOLT_HASHOF_DB('WORKING')"));

            var facts = new Phase0Task006Fact[]
            {
                new("seed.commonRoot","hash",Alias(sourceRoot,_seed!,"C0")),
                new("join.import","hash",import is null ? "absent" : Alias(import,_joinCommit!,"J1")),
                new("join.ancestors","vector",string.Join(",",ancestors.Select(parent => Alias(parent,sourceRoot,"C0")))),
                new("join.sourceAccounting","hash",sourceComplete ? "J1-source-complete" : "pending"),
                new("review.decision","id",review), new("final.main","hash",mainHead == sourceRoot ? "C0" : Alias(mainHead,_reviewedMain!,"M1")),
                new("final.parents","vector",string.Join(",",finalParents.Select(parent => parent == sourceRoot ? "C0" : Alias(parent,_joinCommit!,"J1")))),
                new("final.domainValidation","id",finalVerified ? "valid" : "pending")
            };
            return new JoinCapture(sourceRoot, import, mainHead, finalParents, observedDispositions, incomingTuple, finalVerified, mainProjection, facts);
        }

        /// <summary>Reads actual commit parents in the engine's parent order.</summary>
        /// <param name="native">The independent native observer.</param>
        /// <param name="head">The observed commit identity.</param>
        /// <returns>Ordered complete origin commits.</returns>
        private string[] Parents(DbConnection native, string head)
        {
            using var command = Phase0Task004NativeStateStore.Command(native,
                "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_index", head);
            using var read = command.ExecuteReader();
            var result = new List<string>();
            while (read.Read())
            {
                result.Add(read.GetString(0));
            }
            return result.ToArray();
        }

        /// <summary>Retains full independently observed import and live-main evidence.</summary>
        private sealed record JoinCapture(string SourceRoot, string? Imported, string MainHead, string[] MainParents,
            object?[][] SourceDispositions, object?[] SourceTuple, bool FinalValidated,
            TargetCapture MainProjection, Phase0Task006Fact[] Facts);
    }
}
