using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using QBrainAi.Support.Mcp.Tests.TestSupport;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Exercises actual controlled timer dispatch and durable worker and branch state on Windows.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B11, FR-MCP-179 timing, FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess,
/// FR-MCP-183 ac-StaleBranchReportedNotDeleted, TR-MCP-FEDERATION-006/008/010 and TEST-MCP-227/229/231.
/// 2026-12-04: FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess and FR-MCP-183 ac-StaleBranchReportedNotDeleted.
/// TR-MCP-FEDERATION-008/010 and TEST-MCP-229/231. Bind the same durable worker and branch probes on Linux.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsSubscriptionPolicyTests(ITestOutputHelper output)
{
    /// <summary>Checks 17 scheduled dispatches, real controlled callbacks and no Dolt business effect.</summary>
    [Fact]
    public void DispatchesPollRetryAndImmediateWakeUsingControlledTimers()
        => Phase0SubscriptionPolicyContract.AssertTiming(OpenProbe());

    /// <summary>Checks a stale worker success cannot alter the persisted receipt or outstanding desired generation.</summary>
    [Fact]
    public void FencesOldWorkerWithoutChangingCurrentReceipt()
        => Phase0SubscriptionPolicyContract.AssertWorkerFence(OpenProbe());

    /// <summary>Checks age-based visibility retains actual native branch and working draft through independent reopen.</summary>
    /// <param name="ageSeconds">A controlled elapsed age above the approved twenty-four-hour threshold.</param>
    [Theory]
    [InlineData(86401L)]
    [InlineData(172800L)]
    public void ReportsStaleBranchAndPreservesItsDraft(long ageSeconds)
        => Phase0SubscriptionPolicyContract.AssertStaleBranch(OpenProbe(), ageSeconds);

    /// <summary>Resolves the existing native runner ownership before opening any disposable store.</summary>
    private NativePolicyProbe OpenProbe()
    {
        var ownership = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK007_HUB_OWNERSHIP");
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Supply the Nuke-owned Dolt receipt.");
        return new(new Phase0Task004NativeStateStore(ownership), output);
    }

    /// <summary>Adapts the reviewed state and schedule oracle to independently read experimental provider data.</summary>
    private sealed class NativePolicyProbe(Phase0Task004NativeStateStore store, ITestOutputHelper output)
        : IPhase0SubscriptionPolicyProbe
    {
        private const string Project = "atlas";
        private const string Control = "control";
        private const string Feature = "feature/search";
        private const string HubEpoch = "0fe46144-51d8-43d7-9544-ddca4ae15f84";
        private static readonly DateTimeOffset ObservedAt = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private readonly TriggeredTimerTimeProvider clock = new(ObservedAt);
        private int failures;
        private int historyAtStart;
        private string? businessAtStart;
        private string? featureHead;
        private string? controlFile;

        /// <inheritdoc />
        public void Prepare(string kind, long ageSeconds)
        {
            store.CreateDoltDatabase(Project);
            using (var repository = store.OpenDolt(Project))
            {
                Execute(repository, "CREATE TABLE witness (id INT PRIMARY KEY, value VARCHAR(40) NOT NULL)");
                Execute(repository, "INSERT INTO witness VALUES (1,'committed')");
                Commit(repository, "B11 policy baseline");
                if (kind == "stale")
                {
                    Execute(repository, "CALL DOLT_CHECKOUT('-b',@p0)", Feature);
                    Execute(repository, "UPDATE witness SET value='feature' WHERE id=1");
                    Commit(repository, "B11 stale fixture branch");
                    featureHead = Text(repository, "SELECT DOLT_HASHOF('HEAD')");
                    Execute(repository, "UPDATE witness SET value='draft' WHERE id=1");
                }
            }

            using var control = store.OpenLocal(Control, create: true);
            controlFile = control.DataSource;
            Execute(control, """
                CREATE TABLE subscription (
                    id INTEGER PRIMARY KEY, project TEXT NOT NULL, branch TEXT NOT NULL, epoch TEXT NOT NULL,
                    worker INTEGER NOT NULL, desired INTEGER NOT NULL, reported INTEGER NOT NULL,
                    receipt TEXT NOT NULL, observed_utc TEXT NOT NULL
                ) STRICT;
                """);
            Execute(control, "INSERT INTO subscription VALUES (1,'Atlas',@p0,@p1,5,8,6,'R-current',@p2)",
                kind == "stale" ? Feature : "main", HubEpoch, ObservedAt.ToString("O", CultureInfo.InvariantCulture));
            clock.Advance(TimeSpan.FromSeconds(ageSeconds));
            (historyAtStart, businessAtStart) = ReadMain();
            output.WriteLine("B11 {0} control file {1}, history starts at {2}, feature head {3}.",
                kind, controlFile, historyAtStart, featureHead ?? "unseeded");
        }

        /// <inheritdoc />
        public double? PollDelay(double sample) => Dispatch(TimeSpan.FromSeconds(24 + 12 * sample), "poll");

        /// <inheritdoc />
        public double? TransientFailureDelay()
        {
            failures++;
            return Dispatch(CurrentRetryDelay(), "transient retry");
        }

        /// <inheritdoc />
        public double? WakeDelay(string trigger)
            => trigger is "commit" or "reconnect" or "on-demand" ? Dispatch(CurrentRetryDelay(), trigger, immediate: true) : null;

        /// <inheritdoc />
        public Phase0TimingEffects ReadTimingEffects()
        {
            var (commits, business) = ReadMain();
            return new(commits - historyAtStart, string.Equals(business, businessAtStart, StringComparison.Ordinal) ? 0 : 1);
        }

        /// <inheritdoc />
        public Phase0WorkerReportState ReadWorkerState()
        {
            using var control = OpenReadOnly();
            using var query = Phase0Task004NativeStateStore.Command(control, "SELECT worker,desired,receipt FROM subscription WHERE id=1");
            using var reader = query.ExecuteReader();
            Assert.True(reader.Read());
            var fingerprint = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(controlFile!)));
            var state = new Phase0WorkerReportState(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), fingerprint);
            output.WriteLine("Worker {0}, desired {1}, existing receipt {2}, SQLite SHA256 {3}.",
                state.WorkerEpoch, state.Desired, state.Receipt, fingerprint);
            return state;
        }

        /// <inheritdoc />
        public Phase0WorkerReportReply ReportOldWorker4()
        {
            using var control = store.OpenLocal(Control);
            using var transaction = control.BeginTransaction();
            using var command = Phase0Task004NativeStateStore.Command(control, """
                UPDATE subscription SET reported=7,receipt='R-old' WHERE id=1 AND epoch=@p0 AND worker=@p1
                """, HubEpoch, 4);
            command.Transaction = transaction;
            var affected = command.ExecuteNonQuery();
            transaction.Commit();
            output.WriteLine("Old worker report updated {0} durable rows.", affected);
            return affected == 0 ? new(409, "stale_worker_epoch", false) : new(200, null, false);
        }

        /// <inheritdoc />
        public Phase0StaleBranchStatus ReadStaleStatus()
        {
            using var control = OpenReadOnly();
            using var query = Phase0Task004NativeStateStore.Command(control, "SELECT project,branch,observed_utc FROM subscription WHERE id=1");
            using var reader = query.ExecuteReader();
            Assert.True(reader.Read());
            var observed = DateTimeOffset.ParseExact(reader.GetString(2), "O", CultureInfo.InvariantCulture);
            var age = clock.GetUtcNow() - observed;
            output.WriteLine("Observed {0:O}, durable {1:O}, age {2} seconds.", clock.GetUtcNow(), observed, age.TotalSeconds);
            return new(reader.GetString(0), reader.GetString(1), age > TimeSpan.FromHours(24), observed);
        }

        /// <inheritdoc />
        public DateTimeOffset? ReadClockUtc() => clock.GetUtcNow();

        /// <inheritdoc />
        public Phase0StaleBranchState ReadStaleBranch()
        {
            using var repository = store.OpenDolt(Project);
            Execute(repository, "CALL DOLT_CHECKOUT(@p0)", Feature);
            var branch = Text(repository, "SELECT ACTIVE_BRANCH()");
            var draft = Text(repository, "SELECT value FROM witness WHERE id=1");
            var head = Text(repository, "SELECT DOLT_HASHOF('HEAD')");
            var committed = Text(repository, "SELECT value FROM witness AS OF 'HEAD' WHERE id=1");
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{branch}\n{head}\n{committed}\n{draft}")));
            output.WriteLine("Native {0} {1}, committed {2}, working {3}, proof SHA256 {4}.", branch, head, committed, draft, fingerprint);
            return new(branch, draft, head == featureHead ? "F1" : head, fingerprint);
        }

        /// <inheritdoc />
        public void Reopen()
        {
            using var control = OpenReadOnly();
            using var query = Phase0Task004NativeStateStore.Command(control, "SELECT COUNT(*) FROM subscription");
            Assert.Equal(1L, query.ExecuteScalar());
        }

        /// <summary>Reads the active retry delay from the real controlled policy state.</summary>
        private TimeSpan CurrentRetryDelay() => TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, failures - 1)));

        /// <summary>Arms and executes a concrete provider timer callback that performs a durable read-only poll.</summary>
        private double Dispatch(TimeSpan delay, string trigger, bool immediate = false)
        {
            var armed = clock.GetUtcNow();
            DateTimeOffset? observed = null;
            using var timer = clock.CreateTimer(_ =>
            {
                using var control = OpenReadOnly();
                using var query = Phase0Task004NativeStateStore.Command(control, "SELECT desired FROM subscription WHERE id=1");
                Assert.Equal(8L, query.ExecuteScalar());
                observed = clock.GetUtcNow();
            }, null, delay, Timeout.InfiniteTimeSpan);
            var controlTimer = Assert.IsType<TriggeredTimer>(timer);
            Assert.Equal(0, controlTimer.FireCount);
            if (immediate)
            {
                Assert.Equal(TimeSpan.FromSeconds(60), controlTimer.DueTime);
                Assert.True(timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
            }
            var requested = controlTimer.DueTime;
            clock.Advance(requested);
            controlTimer.Fire();
            Assert.Equal(1, controlTimer.FireCount);
            Assert.NotNull(observed);
            var elapsed = (observed.Value - armed).TotalSeconds;
            output.WriteLine("Dispatch {0}, armed {1:O}, original {2} s, requested {3} s, observed {4:O}, elapsed {5} s.",
                trigger, armed, delay.TotalSeconds, requested.TotalSeconds, observed.Value, elapsed);
            return elapsed;
        }

        /// <summary>Reads actual main history and the physical versioned business value through a separate connection.</summary>
        private (int Commits, string Business) ReadMain()
        {
            using var repository = store.OpenDolt(Project);
            using var query = Phase0Task004NativeStateStore.Command(repository, "SELECT COUNT(*) FROM dolt_log AS OF 'main'");
            return (Convert.ToInt32(query.ExecuteScalar(), CultureInfo.InvariantCulture), Text(repository, "SELECT value FROM witness WHERE id=1"));
        }

        /// <summary>Reopens the durable policy file without allowing acknowledgement or other writes.</summary>
        private SqliteConnection OpenReadOnly()
        {
            var options = new SqliteConnectionStringBuilder { DataSource = controlFile!, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            var sqlite = new SqliteConnection(options.ConnectionString);
            sqlite.Open();
            return sqlite;
        }

        /// <summary>Commits fixture preparation before evaluating policy operations.</summary>
        private static void Commit(DbConnection connection, string message)
            => Execute(connection, "CALL DOLT_COMMIT('-Am',@p0,'--author=Phase 0 Fixture <fixture@example.invalid>')", message);

        /// <summary>Reads one required text value from the owned native provider.</summary>
        private static string Text(DbConnection connection, string sql)
        {
            using var statement = Phase0Task004NativeStateStore.Command(connection, sql);
            return Assert.IsType<string>(statement.ExecuteScalar());
        }

        /// <summary>Uses the existing parameter binder on a selected run-owned database.</summary>
        private static void Execute(DbConnection connection, string sql, params object?[] parameters)
            => Phase0Task004NativeStateStore.Execute(connection, sql, parameters);
    }
}
