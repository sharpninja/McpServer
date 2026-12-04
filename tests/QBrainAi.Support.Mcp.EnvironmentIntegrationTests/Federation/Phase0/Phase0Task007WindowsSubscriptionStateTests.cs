using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Binds the B11 subscription-state assertions to freshly opened Windows SQLite and Dolt stores.</summary>
/// <remarks>2026-11-26: FR-MCP-179 ac-PollReadDoesNotAcknowledge, ac-AckOldGenerationPreservesNewRequest,
/// ac-MissedNotificationReconciles; TR-MCP-FEDERATION-006 and TEST-MCP-227. Uses the existing Nuke-owned Dolt instance.
/// 2026-12-04: FR-MCP-179 ac-PollReadDoesNotAcknowledge, ac-AckOldGenerationPreservesNewRequest and ac-MissedNotificationReconciles.
/// TR-MCP-FEDERATION-006/TEST-MCP-227. Bind the same persisted state assertions on Linux.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsSubscriptionStateTests(ITestOutputHelper output)
{
    /// <summary>Checks read-only polling, late reports and missed notifications using the unchanged assertion contract.</summary>
    /// <param name="scenario">One reviewed state interleaving with independently provisioned repositories.</param>
    [Theory]
    [InlineData("poll")]
    [InlineData("ack")]
    [InlineData("reconcile")]
    public void RetainsDurableSubscriptionsAndBranchHistory(string scenario)
    {
        var ownership = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK007_HUB_OWNERSHIP");
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Supply the run-owned Nuke Dolt ownership receipt.");
        using var probe = new NativeProbe(new Phase0Task004NativeStateStore(ownership), output);
        switch (scenario)
        {
            case "poll": Phase0SubscriptionStateContract.AssertPoll(probe); break;
            case "ack": Phase0SubscriptionStateContract.AssertLateReport(probe); break;
            case "reconcile": Phase0SubscriptionStateContract.AssertMissedNotification(probe); break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    /// <summary>Uses distinct physical repositories and tracks actual durable SQLite writes.</summary>
    private sealed class NativeProbe(Phase0Task004NativeStateStore store, ITestOutputHelper output)
        : IPhase0SubscriptionStateProbe, IDisposable
    {
        private const string Epoch = "0fe46144-51d8-43d7-9544-ddca4ae15f84";
        private const string Main = "published";
        private const string Peer = "replica";
        private const string Other = "unrelated";
        private const string Control = "subscriptions";
        private const string Selected = "node='A' AND project='Atlas' AND branch='main'";
        private const string Columns = "node,project,branch,epoch,published_head,published,desired,reported,worker,accepted_head";
        private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);
        private readonly Dictionary<string, string> labels = new(StringComparer.Ordinal);
        private readonly TaskCompletionSource<Phase0SubscriptionRow> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task<Phase0SubscriptionReply>? stagedReport;
        private HashSet<string>? initialHistory;
        private string? controlFile;

        /// <inheritdoc />
        public void Prepare(string scenario)
        {
            store.CreateDoltDatabase(Main);
            using (var published = store.OpenDolt(Main))
            {
                CreateRows(published);
                Remember(Commit(published, "C0"), "C0");
            }
            store.CloneDoltDatabase(Main, Peer);
            using (var published = store.OpenDolt(Main))
            {
                Execute(published, "UPDATE witness SET value='A1' WHERE id=1");
                Remember(Commit(published, "A1"), "A1");
                Execute(published, "CALL DOLT_CHECKOUT('-b','feature/search')");
                Execute(published, "UPDATE witness SET value='F1' WHERE id=1");
                Remember(Commit(published, "F1"), "F1");
                Execute(published, "CALL DOLT_CHECKOUT('main')");
                if (scenario == "ack")
                {
                    Execute(published, "CALL DOLT_CHECKOUT('-b','prepared')");
                    Execute(published, "UPDATE witness SET value='A2' WHERE id=1");
                    Remember(Commit(published, "A2"), "A2");
                    Execute(published, "CALL DOLT_CHECKOUT('main')");
                }
            }

            store.CreateDoltDatabase(Other);
            using (var other = store.OpenDolt(Other))
            {
                CreateRows(other);
                Remember(Commit(other, "X0"), "X0");
                Execute(other, "UPDATE witness SET value='X1' WHERE id=1");
                Remember(Commit(other, "X1"), "X1");
            }

            using var sqlite = store.OpenLocal(Control, create: true);
            controlFile = sqlite.DataSource;
            Execute(sqlite, """
                CREATE TABLE subscriptions (
                    node TEXT NOT NULL, project TEXT NOT NULL, branch TEXT NOT NULL, epoch TEXT NOT NULL,
                    published_head TEXT NOT NULL, published INTEGER NOT NULL, desired INTEGER NOT NULL,
                    reported INTEGER NOT NULL, worker INTEGER NOT NULL, accepted_head TEXT NOT NULL,
                    outcome TEXT NOT NULL, observed_utc TEXT NOT NULL, PRIMARY KEY (node,project,branch)
                ) STRICT;
                CREATE TABLE writes (count INTEGER NOT NULL) STRICT;
                INSERT INTO writes VALUES (0);
                CREATE TRIGGER watch_updates AFTER UPDATE ON subscriptions BEGIN UPDATE writes SET count=count+1; END;
                CREATE TRIGGER watch_inserts AFTER INSERT ON subscriptions BEGIN UPDATE writes SET count=count+1; END;
                CREATE TRIGGER watch_removes AFTER DELETE ON subscriptions BEGIN UPDATE writes SET count=count+1; END;
                """);
            var main = scenario == "reconcile" ? "C0" : "A1";
            var generation = scenario == "reconcile" ? 6 : 7;
            Seed(sqlite, "A", "Atlas", "main", main, generation, generation, 6, 4, "C0");
            Seed(sqlite, "A", "Atlas", "feature/search", "F1", 3, 3, 3, 2, "F1");
            Seed(sqlite, "B", "Other", "main", "X1", 11, 11, 10, 9, "X0");
            Execute(sqlite, "UPDATE writes SET count=0");
            initialHistory = ReadCommitInventory();
            output.WriteLine("Control store {0}. Physical commit labels {1}.", controlFile,
                string.Join(", ", labels.Select(pair => $"{pair.Value}={pair.Key}")));
        }

        /// <inheritdoc />
        public Phase0SubscriptionState ReadState()
        {
            using var sqlite = OpenControlReadOnly();
            var rows = QueryRows(sqlite, null);
            var references = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["local:Atlas/main"] = Label(ReadDoltHead(Peer, "main")),
                ["remote:Atlas/main"] = Label(ReadDoltHead(Main, "main")),
                ["remote:Atlas/feature/search"] = Label(ReadDoltHead(Main, "feature/search")),
                ["remote:Other/main"] = Label(ReadDoltHead(Other, "main"))
            };
            var inventory = ReadCommitInventory();
            Assert.Subset(inventory, initialHistory!);
            using var query = Phase0Task004NativeStateStore.Command(sqlite, "SELECT count FROM writes");
            using var file = File.OpenRead(controlFile!);
            var fingerprint = Convert.ToHexString(SHA256.HashData(file));
            var mutations = Convert.ToInt32(query.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            output.WriteLine("Control SHA256 {0}. Mutation count {1}. Native unique commit count {2}.", fingerprint, mutations, inventory.Count);
            return new(rows.Select(row => row with { PublishedHead = Label(row.PublishedHead), AcceptedHead = Label(row.AcceptedHead) }).ToArray(),
                references, inventory.Count - initialHistory!.Count, mutations, fingerprint);
        }

        /// <inheritdoc />
        public Phase0SubscriptionReply Poll()
        {
            using var sqlite = OpenControlReadOnly();
            return Reply(Assert.Single(QueryRows(sqlite, Selected)));
        }

        /// <inheritdoc />
        public void StageReport7()
        {
            stagedReport = Task.Run(ApplyStagedReport);
            var incoming = received.Task.WaitAsync(WaitLimit).GetAwaiter().GetResult();
            Assert.Equal(7, incoming.Desired);
            Assert.Equal(HashFor("A1"), incoming.PublishedHead);
            Assert.False(stagedReport.IsCompleted);
        }

        /// <inheritdoc />
        public void AdvanceDesired8()
        {
            using (var published = store.OpenDolt(Main))
            {
                Execute(published, "CALL DOLT_MERGE('--ff-only','prepared')");
            }
            var newHead = ReadDoltHead(Main, "main");
            Assert.Equal(HashFor("A2"), newHead);
            using var sqlite = store.OpenLocal(Control);
            Execute(sqlite, $"UPDATE subscriptions SET published_head=@p0,published=8,desired=8 WHERE {Selected} AND epoch=@p1",
                newHead, Epoch);
        }

        /// <inheritdoc />
        public Phase0SubscriptionReply CompleteReport7()
        {
            release.SetResult();
            return stagedReport!.WaitAsync(WaitLimit).GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public void Reconcile()
        {
            var actualHead = ReadDoltHead(Main, "main");
            using var sqlite = store.OpenLocal(Control);
            Execute(sqlite, $"""
                UPDATE subscriptions SET published_head=@p0, published=published+1, desired=MAX(desired,published+1)
                WHERE {Selected} AND epoch=@p1 AND published_head<>@p0
                """, actualHead, Epoch);
        }

        /// <inheritdoc />
        public void Reopen()
        {
            // Each path uses new nonpooled clients. This open checks the actual durable file after the operation.
            using var sqlite = OpenControlReadOnly();
            Assert.Equal(3, QueryRows(sqlite, null).Count);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            release.TrySetCanceled();
        }

        /// <summary>Holds an actual asynchronous report across the independent publisher advancement.</summary>
        private async Task<Phase0SubscriptionReply> ApplyStagedReport()
        {
            Phase0SubscriptionRow incoming;
            using (var sqlite = OpenControlReadOnly())
            {
                incoming = Assert.Single(QueryRows(sqlite, Selected));
            }
            received.SetResult(incoming);
            await release.Task.WaitAsync(WaitLimit);
            using var durable = store.OpenLocal(Control);
            using var transaction = durable.BeginTransaction();
            using var update = Phase0Task004NativeStateStore.Command(durable, $"""
                UPDATE subscriptions SET reported=@p0,accepted_head=@p1,outcome='accepted'
                WHERE {Selected} AND epoch=@p2 AND worker=@p3 AND reported<@p0 AND @p0<=published AND @p0<=desired
                """, incoming.Desired, incoming.PublishedHead, incoming.HubEpoch, incoming.WorkerEpoch);
            update.Transaction = transaction;
            Assert.Equal(1, update.ExecuteNonQuery());
            transaction.Commit();
            return Reply(Assert.Single(QueryRows(durable, Selected)));
        }

        /// <summary>Observes all real reachable commit identities, including pre-built branches hidden from main.</summary>
        private HashSet<string> ReadCommitInventory()
        {
            var hashes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (database, reference) in new[] { (Peer, "main"), (Main, "main"), (Main, "feature/search"), (Other, "main") })
            {
                using var connection = store.OpenDolt(database);
                using var query = Phase0Task004NativeStateStore.Command(connection, $"SELECT commit_hash FROM dolt_log AS OF '{reference}'");
                using var reader = query.ExecuteReader();
                while (reader.Read()) { hashes.Add(reader.GetString(0)); }
            }
            if (labels.ContainsValue("A2"))
            {
                using var connection = store.OpenDolt(Main);
                using var query = Phase0Task004NativeStateStore.Command(connection, "SELECT commit_hash FROM dolt_log AS OF 'prepared'");
                using var reader = query.ExecuteReader();
                while (reader.Read()) { hashes.Add(reader.GetString(0)); }
            }
            return hashes;
        }

        /// <summary>Obtains a branch head using a separate nonpooled SQL connection.</summary>
        private string ReadDoltHead(string database, string reference)
        {
            using var connection = store.OpenDolt(database);
            return Head(connection, reference);
        }

        /// <summary>Opens the existing control file in read-only mode, with pooling disabled.</summary>
        private SqliteConnection OpenControlReadOnly()
        {
            var options = new SqliteConnectionStringBuilder { DataSource = controlFile!, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            var sqlite = new SqliteConnection(options.ConnectionString);
            sqlite.Open();
            return sqlite;
        }

        /// <summary>Reads complete subscription tuples directly from SQLite.</summary>
        private static List<Phase0SubscriptionRow> QueryRows(SqliteConnection connection, string? where)
        {
            using var query = Phase0Task004NativeStateStore.Command(connection,
                $"SELECT {Columns} FROM subscriptions" + (where is null ? "" : $" WHERE {where}"));
            using var reader = query.ExecuteReader();
            var rows = new List<Phase0SubscriptionRow>();
            while (reader.Read())
            {
                rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8), reader.GetString(9)));
            }
            return rows;
        }

        /// <summary>Writes the pre-operation controlled subscription tuple with physically resolved heads.</summary>
        private void Seed(SqliteConnection target, string node, string project, string branch, string publishedHead,
            int published, int desired, int reported, int worker, string acceptedHead)
            => Execute(target, "INSERT INTO subscriptions VALUES (@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,'pending','2000-01-01T00:00:00Z')",
                node, project, branch, Epoch, HashFor(publishedHead), published, desired, reported, worker, HashFor(acceptedHead));

        /// <summary>Creates the small physical witness relation for an independent native repository.</summary>
        private static void CreateRows(DbConnection target)
        {
            Execute(target, "CREATE TABLE witness (id INT PRIMARY KEY, value VARCHAR(20) NOT NULL)");
            Execute(target, "INSERT INTO witness VALUES (1,'start')");
        }

        /// <summary>Creates an actual preparation commit and observes its physical identity.</summary>
        private static string Commit(DbConnection target, string message)
        {
            Execute(target, "CALL DOLT_COMMIT('-Am',@p0,'--author=Phase 0 Fixture <fixture@example.invalid>')", message);
            return Head(target, "HEAD");
        }

        /// <summary>Reads the exact selected native ref without deriving it from the fixture label.</summary>
        private static string Head(DbConnection target, string reference)
        {
            using var query = Phase0Task004NativeStateStore.Command(target, "SELECT DOLT_HASHOF(@p0)", reference);
            return Assert.IsType<string>(query.ExecuteScalar());
        }

        /// <summary>Registers the observed commit hash under its assigned assertion label.</summary>
        private void Remember(string hash, string label) => labels.Add(hash, label);

        /// <summary>Resolves a fixture label to its observed physical commit hash.</summary>
        private string HashFor(string label) => labels.Single(pair => pair.Value == label).Key;

        /// <summary>Converts an independently read hash to its fixture label for the retained assertion contract.</summary>
        private string Label(string hash) => labels[hash];

        /// <summary>Projects the selected transport response fields from the operation's own row.</summary>
        private static Phase0SubscriptionReply Reply(Phase0SubscriptionRow row)
            => new(row.Node, row.Project, row.Branch, row.HubEpoch, row.Desired, row.Reported, row.WorkerEpoch, 200);

        /// <summary>Executes a command on the scoped native provider using its existing parameter binder.</summary>
        private static void Execute(DbConnection connection, string sql, params object?[] arguments)
            => Phase0Task004NativeStateStore.Execute(connection, sql, arguments);
    }
}
