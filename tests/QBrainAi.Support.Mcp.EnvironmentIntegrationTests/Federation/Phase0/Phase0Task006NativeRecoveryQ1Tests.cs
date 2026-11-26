using System.Globalization;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Binds the common compound recovery contract to independent, disposable native stores.</summary>
public sealed partial class Phase0Task006NativeClassifiedProjectionTests
{
    /// <summary>Coordinates the Q1 observation inside the isolated migration fixture.</summary>
    private sealed partial class MigrationSupplementProbe
    {
        private const string RecoveryOutbox = "qoneoutbox";
        private const string RecoveryIdentity = "qoneidentity";
        private const string RecoveryHub = "qonehub";
        private const string ScopeQuery = "SELECT project,boundary,main_head,feature_head,feature_root FROM q1_scope";
        private const string RouteQuery = "SELECT provider,write_open,outcome,error,derived FROM route";
        private const string EventTuple = "id,domain,payload,sha";
        private const string PendingQuery = "SELECT id FROM outbox WHERE acknowledged=0 ORDER BY id";

        /// <summary>Captures the three typed operational databases at the same quiesced source boundary as the archive.</summary>
        /// <param name="branches">Independently read pristine native source branches.</param>
        /// <returns>The historical Q1 source tuple and independently addressed retained stores.</returns>
        /// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains,
        /// TR-MCP-FEDERATION-014 and TEST-MCP-235. All connections that can mutate the isolated source are closed before backup.</remarks>
        private Q1Source CaptureQ1(ArchiveBranch[] branches)
        {
            var scope = new Phase0Task006Q1Scope(_command!.Project, "Q1", branches[1].Head, branches[0].Head,
                branches[0].WorkingRoot);
            using (var control = _stores.OpenLocal(Control))
            {
                Phase0Task004NativeStateStore.Execute(control, "UPDATE route SET provider='dolt'");
                RecordQ1Scope(control, scope);
                Assert.Equal(new object?[] { "dolt", 0L, "pending", "none", "rebuild-required" },
                    Assert.Single(ReadRows(control, RouteQuery)));
            }

            Phase0Task006Q1Event[] sourceEvents;
            using (var source = OpenSource())
            {
                sourceEvents = ReadQ1Events(source, $"SELECT {EventTuple} FROM audit ORDER BY id");
            }
            using (var outbox = _stores.OpenLocal(RecoveryOutbox, create: true))
            using (var hub = _stores.OpenLocal(RecoveryHub, create: true))
            {
                Phase0Task004NativeStateStore.Execute(outbox, """
                    CREATE TABLE outbox (id TEXT PRIMARY KEY,domain TEXT NOT NULL,payload BLOB NOT NULL,sha TEXT NOT NULL,
                        acknowledged INTEGER NOT NULL CHECK(acknowledged IN (0,1)));
                    """);
                Phase0Task004NativeStateStore.Execute(hub, """
                    CREATE TABLE receipt (id TEXT PRIMARY KEY,domain TEXT NOT NULL,payload BLOB NOT NULL,sha TEXT NOT NULL);
                    """);
                RecordQ1Scope(outbox, scope);
                foreach (var item in sourceEvents)
                {
                    var payload = Convert.FromBase64String(item.PayloadBase64);
                    var pending = item.Id is "LA/audit/119" or "LA/audit/120";
                    Phase0Task004NativeStateStore.Execute(outbox, "INSERT INTO outbox VALUES (@p0,@p1,@p2,@p3,@p4)",
                        item.Id, item.Domain, payload, item.Sha256, pending ? 0 : 1);
                    if (item.Id != "LA/audit/120")
                    {
                        Phase0Task004NativeStateStore.Execute(hub, "INSERT INTO receipt VALUES (@p0,@p1,@p2,@p3)",
                            item.Id, item.Domain, payload, item.Sha256);
                    }
                }
            }

            using (var identity = _stores.OpenLocal(RecoveryIdentity, create: true))
            {
                Phase0Task004NativeStateStore.Execute(identity, """
                    CREATE TABLE node_identity(project TEXT PRIMARY KEY,node_tag TEXT NOT NULL,owner_id TEXT NOT NULL);
                    CREATE TABLE todo_allocator(allocation_scope TEXT PRIMARY KEY,high_water INTEGER NOT NULL);
                    INSERT INTO node_identity VALUES ('Atlas','LA','fixture-owner-LA');
                    INSERT INTO todo_allocator VALUES ('TODO',7);
                    """);
                RecordQ1Scope(identity, scope);
            }

            var stores = new[]
            {
                SnapshotOperational("control", Control, RouteQuery, "SELECT id FROM external_effects ORDER BY id"),
                SnapshotOperational("auditOutbox", RecoveryOutbox, $"SELECT {EventTuple},acknowledged FROM outbox ORDER BY id"),
                SnapshotOperational("nodeIdentity", RecoveryIdentity, "SELECT project,node_tag,owner_id FROM node_identity",
                    "SELECT allocation_scope,high_water FROM todo_allocator")
            };
            return new Q1Source(scope, sourceEvents, stores);
        }

        /// <summary>Retains the same native source scope inside one operational database.</summary>
        /// <param name="store">The owned fixture SQLite store.</param>
        /// <param name="scope">The actual frozen native project scope.</param>
        private static void RecordQ1Scope(SqliteConnection store, Phase0Task006Q1Scope scope)
        {
            Phase0Task004NativeStateStore.Execute(store, """
                CREATE TABLE q1_scope(project TEXT PRIMARY KEY,boundary TEXT NOT NULL,main_head TEXT NOT NULL,
                    feature_head TEXT NOT NULL,feature_root TEXT NOT NULL);
                """);
            Phase0Task004NativeStateStore.Execute(store, "INSERT INTO q1_scope VALUES (@p0,@p1,@p2,@p3,@p4)",
                scope.Project, scope.Boundary, scope.MainHead, scope.FeatureHead, scope.FeatureWorkingRoot);
        }

        /// <summary>Reads real restored branch identities and the native draft root before the chosen damage control.</summary>
        /// <param name="stores">The independently running restoration owner.</param>
        /// <param name="database">The distinct restore-created database.</param>
        /// <returns>The archive-derived physical Q1 scope.</returns>
        private Phase0Task006Q1Scope ObserveArchiveScope(Phase0Task004NativeStateStore stores, string database)
        {
            using var observation = stores.OpenDolt(null);
            observation.ChangeDatabase(database);
            var main = Host._sql.Cell(observation, "SELECT HASHOF('main')");
            var feature = Host._sql.Cell(observation, "SELECT HASHOF('feature/unpublished')");
            Host._sql.Read(observation, "CALL DOLT_CHECKOUT('feature/unpublished')");
            return new(_command!.Project, "Q1", main, feature, Host._sql.Cell(observation, "SELECT DOLT_HASHOF_DB('WORKING')"));
        }

        /// <summary>Backs up a closed source through SQLite itself and captures the frozen typed preimage.</summary>
        /// <param name="kind">The exact operational store role.</param>
        /// <param name="name">The existing run-owned fixture database name.</param>
        /// <param name="queries">Ordered independently read native projections.</param>
        /// <returns>Paths, raw before rows and frozen source/backup digests.</returns>
        private Q1Local SnapshotOperational(string kind, string name, params string[] queries)
        {
            string path;
            using (var owner = _stores.OpenLocal(name))
            {
                path = owner.DataSource;
            }
            var originalHash = FileHash(path);
            using var original = OpenQ1File(path, SqliteOpenMode.ReadOnly);
            var projections = queries.Prepend(ScopeQuery).ToArray();
            var rows = projections.Select(query => ReadRows(original, query)).ToArray();
            var backupPath = Path.Combine(_directory!, $"{kind}-q1.backup.sqlite");
            using (var backup = OpenQ1File(backupPath, SqliteOpenMode.ReadWriteCreate))
            {
                original.BackupDatabase(backup);
            }
            var restoredPath = Path.Combine(_directory!, $"{kind}-q1.restored.sqlite");
            return new(kind, path, backupPath, restoredPath, originalHash, FileHash(backupPath), projections, rows);
        }

        /// <summary>Restores and independently verifies all Q1 operational files and same-ID audit receipts.</summary>
        /// <param name="source">The physical frozen scope and all three original/backup identities.</param>
        /// <param name="archiveScope">The independently observed pre-damage native restored scope.</param>
        /// <param name="verified">The exact full native archive comparison result.</param>
        /// <param name="newSourceCommits">New committed identities observed in original native branch ancestry.</param>
        /// <param name="omission">The existing intact, missing memory or missing branch fixture.</param>
        /// <returns>The exact report accepted by the common compound oracle.</returns>
        private Phase0Task006Q1Evidence VerifyQ1(Q1Source source, Phase0Task006Q1Scope archiveScope, bool verified,
            long newSourceCommits, string omission)
        {
            Assert.Equal(source.Scope, archiveScope);
            var restored = source.Stores.Select(store =>
            {
                using (var backup = OpenQ1File(store.Backup, SqliteOpenMode.ReadOnly))
                using (var destination = OpenQ1File(store.Restored, SqliteOpenMode.ReadWriteCreate))
                {
                    backup.BackupDatabase(destination);
                }
                using var observe = OpenQ1File(store.Restored, SqliteOpenMode.ReadOnly);
                var rows = store.Queries.Select(query => ReadRows(observe, query)).ToArray();
                Assert.Equal(JsonHash(store.Rows), JsonHash(rows));
                return rows;
            }).ToArray();
            var outbox = source.Stores.Single(store => store.Kind == "auditOutbox").Restored;
            var control = source.Stores.Single(store => store.Kind == "control").Restored;
            var hubBefore = ReadHub();
            var pendingBefore = ReadPending(outbox);
            var first = verified ? Resend(outbox, pendingBefore) : new Phase0Task006Q1Resend([], [], []);
            var hubAfter = ReadHub();
            var pendingAfter = ReadPending(outbox);
            var retry = verified ? Resend(outbox, pendingBefore) : new Phase0Task006Q1Resend([], [], []);
            var hubAfterRetry = ReadHub();
            var pendingAfterRetry = ReadPending(outbox);

            string hubPath;
            using (var snapshot = _stores.OpenLocal(RecoveryHub))
            {
                hubPath = snapshot.DataSource;
            }
            var retainedHub = RetainStore(hubPath, "hub-q1.final.sqlite");
            var retainedHubPath = Path.Combine(_directory!, "hub-q1.final.sqlite");
            Phase0Task006Q1Event[] reopenedHub;
            using (var observer = OpenQ1File(retainedHubPath, SqliteOpenMode.ReadOnly))
            {
                reopenedHub = ReadQ1Events(observer, $"SELECT {EventTuple} FROM receipt ORDER BY id");
            }
            Assert.Equal(hubAfter, reopenedHub);
            Assert.Equal(hubAfterRetry, reopenedHub);
            Assert.Equal(pendingAfter, pendingAfterRetry);

            using (var route = OpenQ1File(control, SqliteOpenMode.ReadWrite))
            {
                Phase0Task004NativeStateStore.Execute(route, "UPDATE route SET outcome=@p0,error=@p1",
                    verified ? "verified" : "blocked", verified ? "none" : "migration_verification_failed");
            }
            var reopenedStores = source.Stores.Select((store, index) =>
            {
                using var observe = OpenQ1File(store.Restored, SqliteOpenMode.ReadOnly);
                var scope = Assert.Single(ReadRows(observe, ScopeQuery));
                return new Phase0Task006Q1Store(store.Kind, store.Original, store.Backup, store.Restored, store.OriginalHash,
                    FileHash(store.Original), store.BackupHash, FileHash(store.Backup), JsonHash(store.Rows), JsonHash(restored[index]),
                    new((string)scope[0]!, (string)scope[1]!, (string)scope[2]!, (string)scope[3]!, (string)scope[4]!));
            }).ToArray();
            object?[] routeState;
            long dispatched;
            using (var readRoute = OpenQ1File(control, SqliteOpenMode.ReadOnly))
            {
                routeState = Assert.Single(ReadRows(readRoute, RouteQuery));
                dispatched = Assert.IsType<long>(Assert.Single(Assert.Single(ReadRows(readRoute, "SELECT COUNT(*) FROM external_effects"))));
            }
            var originals = source.Stores.Select(store => RetainStore(store.Original, $"{store.Kind}-q1.original.sqlite")).ToArray();
            var reopenedRows = source.Stores.Select(store =>
            {
                using var read = OpenQ1File(store.Restored, SqliteOpenMode.ReadOnly);
                return new { store.Kind, store.Restored, sha256 = FileHash(store.Restored),
                    Rows = store.Queries.Select(query => ReadRows(read, query)).ToArray() };
            }).ToArray();
            var evidence = new Phase0Task006Q1Evidence(source.Scope, archiveScope, (string)routeState[0]!,
                Convert.ToInt64(routeState[1], CultureInfo.InvariantCulture) != 0,
                (string)routeState[4]!, (string)routeState[2]!, (string)routeState[3]!, dispatched, newSourceCommits, verified,
                reopenedStores, source.Events, hubBefore, pendingBefore, first, retry, hubAfter, pendingAfter,
                reopenedHub, ReadPending(outbox));
            Retain("q1-operational.json", new
            {
                evidence, initialStoreRows = source.Stores.Select(store => new { store.Kind, store.Queries, store.Rows }),
                restoredRowsBeforeResend = restored, reopenedRows, originals, retainedHub, hubAfterRetry, pendingAfterRetry,
                fixtureOwnsAllWriters = true, delivery = "independent local SQLite receipt store",
                originalNativeServerRestarted = false, productionIdentityServerExercised = false
            });
            Phase0Task006RecoveryQ1Contract.AssertRecovery(omission, evidence);
            return evidence;
        }

        /// <summary>Replays the same pending identities against the independent fixture receipt store and records actual insert counts.</summary>
        /// <param name="outbox">The isolated restored outbox path.</param>
        /// <param name="ids">The original pending identity set bound before the first attempt.</param>
        /// <returns>Actual insertion and equality-confirmed prior receipt dispositions.</returns>
        private Phase0Task006Q1Resend Resend(string outbox, string[] ids)
        {
            using var copy = OpenQ1File(outbox, SqliteOpenMode.ReadWrite);
            using var hub = _stores.OpenLocal(RecoveryHub);
            var items = ReadQ1Events(copy, $"SELECT {EventTuple} FROM outbox ORDER BY id")
                .Where(item => ids.Contains(item.Id, StringComparer.Ordinal)).ToArray();
            Assert.Equal(ids, items.Select(item => item.Id));
            var inserted = new List<string>();
            var alreadyPresent = new List<string>();
            foreach (var item in items)
            {
                using var insert = Phase0Task004NativeStateStore.Command(hub, """
                    INSERT INTO receipt VALUES (@p0,@p1,@p2,@p3) ON CONFLICT(id) DO NOTHING
                    """, item.Id, item.Domain, Convert.FromBase64String(item.PayloadBase64), item.Sha256);
                var change = insert.ExecuteNonQuery();
                Assert.InRange(change, 0, 1);
                Assert.Equal(item, Assert.Single(ReadQ1Events(hub, $"SELECT {EventTuple} FROM receipt ORDER BY id"),
                    observed => observed.Id == item.Id));
                (change == 1 ? inserted : alreadyPresent).Add(item.Id);

                using var mark = Phase0Task004NativeStateStore.Command(copy,
                    "UPDATE outbox SET acknowledged=1 WHERE id=@p0 AND sha=@p1", item.Id, item.Sha256);
                Assert.Equal(1, mark.ExecuteNonQuery());
            }
            return new(items.Select(item => item.Id).ToArray(), inserted.ToArray(), alreadyPresent.ToArray());
        }

        /// <summary>Opens an independent receipt connection and reads exact persisted tuples.</summary>
        private Phase0Task006Q1Event[] ReadHub()
        {
            using var hub = _stores.OpenLocal(RecoveryHub);
            return ReadQ1Events(hub, $"SELECT {EventTuple} FROM receipt ORDER BY id");
        }

        /// <summary>Reads actual outbox pending identities from a newly opened restored file.</summary>
        private static string[] ReadPending(string path)
        {
            using var reader = OpenQ1File(path, SqliteOpenMode.ReadOnly);
            return ReadRows(reader, PendingQuery).Select(row => Assert.IsType<string>(Assert.Single(row))).ToArray();
        }

        /// <summary>Retains exact native event field types, payload bytes and separately read stored digest.</summary>
        private static Phase0Task006Q1Event[] ReadQ1Events(SqliteConnection store, string query) =>
            ReadRows(store, query).Select(row => new Phase0Task006Q1Event((string)row[0]!, (string)row[1]!,
                Convert.ToBase64String(Assert.IsType<byte[]>(row[2])), (string)row[3]!)).ToArray();

        /// <summary>Opens one already allocated fixture-local SQLite path with pooling explicitly disabled.</summary>
        private static SqliteConnection OpenQ1File(string path, SqliteOpenMode mode)
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = mode, Pooling = false
            }.ConnectionString);
            try
            {
                connection.Open();
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>Retains the actual source Q1 identity and immutable audit and store observations.</summary>
        private sealed record Q1Source(Phase0Task006Q1Scope Scope, Phase0Task006Q1Event[] Events, Q1Local[] Stores);

        /// <summary>Identifies the three physical assets and typed source rows of one closed operational store.</summary>
        private sealed record Q1Local(string Kind, string Original, string Backup, string Restored, string OriginalHash,
            string BackupHash, string[] Queries, object?[][][] Rows);
    }
}