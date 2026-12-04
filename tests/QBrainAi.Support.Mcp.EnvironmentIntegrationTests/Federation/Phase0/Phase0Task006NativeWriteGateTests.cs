using System.Text.Json;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Binds the existing admitted-write/takeover assertions to the disposable SQL owner prototype.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-LeaseLostDuringWriteRejected,
/// TR-MCP-FEDERATION-016 and TEST-MCP-237. Uses a real Dolt transaction, a file-backed SQLite
/// ownership row and a single shared gate. Process death and worker RPCs require separate bindings.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeWriteGateTests(ITestOutputHelper output)
{
    /// <summary>Runs the exact existing acceptance sequence against the native disposable boundary.</summary>
    [Fact]
    public void AdmittedDoltWriteFinishesBeforeNewFenceTakesOver()
    {
        using var probe = new NativeWriteGateProbe(new Phase0Task006NativeSql(output), output);
        Phase0SafetyBoundaryContract.AssertAdmittedWriteFinishesBeforeTakeover(probe);
        probe.AssertHistoryAndDraftBoundary();
    }

    /// <summary>Routes each worker move through the owner's gate and rechecks the real working root after admission.</summary>
    /// <param name="operation">The fixed worker live-branch operation.</param>
    [Theory]
    [InlineData("fast-forward")]
    [InlineData("merge")]
    [InlineData("resolve")]
    [InlineData("schema")]
    [InlineData("recovery")]
    public async Task WorkerMoveWaitsAndRevalidatesAdmittedDraft(string operation)
    {
        using var probe = new NativeWriteGateProbe(new Phase0Task006NativeSql(output), output);
        probe.Prepare();
        var before = probe.PrepareWorkerCandidate(operation);
        probe.AdmitFenceFourWrite();
        var request = probe.RequestWorkerMoveAsync(operation, before);
        string outcome;
        try
        {
            Assert.False(request.IsCompleted);
            Assert.Equal(new Phase0WriteGateState(4, true, false, "original"), probe.ReadState());
            Assert.Equal(before, probe.ReadWorkerSnapshot());
        }
        finally
        {
            probe.FinishAdmittedWrite();
            outcome = await request.WaitAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal("waiting_local_work", outcome);
        var after = probe.ReadWorkerSnapshot();
        Assert.Equal(before.Head, after.Head);
        Assert.Equal(before.Staged, after.Staged);
        Assert.NotEqual(before.Working, after.Working);
        Assert.Equal("admitted", after.Title);
        Assert.Equal(before.Refs, after.Refs);
        probe.AssertHistoryAndDraftBoundary();
    }

    /// <summary>Refuses the supplied stale or foreign request after a durable owner draft has changed the preview.</summary>
    /// <param name="suppliedFence">The caller's observed fence.</param>
    /// <param name="session">The caller's fixture session identity.</param>
    /// <param name="usesCurrentPreview">Whether the caller supplies the latest physical working-set hash.</param>
    /// <param name="expected">The exact logical fixture rejection code.</param>
    [Theory]
    [InlineData(4, "agent1", true, "lease_lost")]
    [InlineData(5, "agent1", false, "working_set_changed")]
    [InlineData(5, "agent2", true, "branch_busy")]
    public void OwnerAdmissionRejectsStaleOrForeignRequestsWithoutChangingDraft(
        int suppliedFence, string session, bool usesCurrentPreview, string expected)
    {
        using var probe = new NativeWriteGateProbe(new Phase0Task006NativeSql(output), output);
        probe.Prepare();
        var original = probe.ReadWorkerSnapshot();
        probe.AdmitFenceFourWrite();
        probe.ExpireLease();
        probe.RequestFenceFiveTakeover();
        probe.FinishAdmittedWrite();
        probe.FinishTakeover();
        var draft = probe.ReadWorkerSnapshot();
        Assert.NotEqual(original.Working, draft.Working);
        Assert.Equal(new Phase0WriteGateState(5, false, false, "admitted"), probe.ReadState());

        var result = probe.AttemptFencedRequest(session, suppliedFence, usesCurrentPreview ? draft.Working : original.Working);
        Assert.Equal(expected, result);
        Assert.Equal(draft, probe.ReadWorkerSnapshot());
        Assert.Equal(new Phase0WriteGateState(5, false, false, "admitted"), probe.ReadState());
        probe.AssertHistoryAndDraftBoundary();
    }


    /// <summary>Native branch facts used to check worker admission independently of its reply.</summary>
    /// <param name="Head">Original Dolt history.</param>
    /// <param name="Staged">Native staged root.</param>
    /// <param name="Working">Native working-set fingerprint.</param>
    /// <param name="Title">Exact committed or draft cell observed through another SQL connection.</param>
    /// <param name="Refs">All actual branch names and hashes in stable order.</param>
    private sealed record WorkerSnapshot(string Head, string Staged, string Working, string Title, string Refs);


    /// <summary>Coordinates one fixture's Dolt writer and persistent owner fence.</summary>
    private sealed class NativeWriteGateProbe(Phase0Task006NativeSql sql, ITestOutputHelper output) : IPhase0WriteGateProbe, IDisposable
    {
        private const string Project = "writegate";
        private const string Control = "ownership";
        private static readonly TimeSpan GateDeadline = TimeSpan.FromSeconds(10);
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Phase0Task004NativeStateStore _stores = Phase0Task006NativeSql.OpenOwnedStores();
        private MySqlConnection? _admittedWriter;
        private Task? _takeover;
        private string? _initialHead;
        private string? _initialWorkingRoot;

        /// <inheritdoc />
        public void Prepare()
        {
            _stores.CreateDoltDatabase(Project);
            using (var fixture = _stores.OpenDolt(Project))
            {
                sql.Read(fixture, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, title varchar(256) NOT NULL)");
                sql.Read(fixture, "INSERT INTO todos VALUES ('T1', 'original')");
                _initialHead = sql.Commit(fixture, "C0");
                _initialWorkingRoot = sql.Cell(fixture, "SELECT DOLT_HASHOF_DB('WORKING')");
            }

            using var control = _stores.OpenLocal(Control, create: true);
            Phase0Task004NativeStateStore.Execute(control,
                "CREATE TABLE owners (id INTEGER PRIMARY KEY CHECK (id=1), fence INTEGER NOT NULL, active INTEGER NOT NULL, pending_fence INTEGER NULL, owner_session TEXT NOT NULL)");
            Phase0Task004NativeStateStore.Execute(control, "INSERT INTO owners VALUES (1, 4, 1, NULL, 'agent1')");
        }

        /// <inheritdoc />
        public void AdmitFenceFourWrite() =>
            Assert.True(TryBeginWrite(4, "admitted"), "The original active fence was refused.");

        /// <inheritdoc />
        public void ExpireLease()
        {
            using var control = _stores.OpenLocal(Control);
            using var command = Phase0Task004NativeStateStore.Command(control, "UPDATE owners SET active=0 WHERE id=1 AND fence=4 AND active=1");
            Assert.Equal(1, command.ExecuteNonQuery());
            ReadOwnership();
        }

        /// <inheritdoc />
        public void RequestFenceFiveTakeover()
        {
            using (var control = _stores.OpenLocal(Control))
            {
                using var command = Phase0Task004NativeStateStore.Command(control,
                    "UPDATE owners SET pending_fence=5 WHERE id=1 AND fence=4 AND active=0 AND pending_fence IS NULL");
                Assert.Equal(1, command.ExecuteNonQuery());
            }

            _takeover = AdmitPendingOwnerAsync();
            Assert.False(_takeover.IsCompleted, "Takeover must wait while the admitted Dolt write holds the gate.");
        }

        /// <inheritdoc />
        public void FinishAdmittedWrite()
        {
            var writer = _admittedWriter ?? throw new InvalidOperationException("No admitted write holds the gate.");
            sql.Read(writer, "COMMIT");
            _admittedWriter = null;
            writer.Dispose();
            _gate.Release();
        }

        /// <inheritdoc />
        public void FinishTakeover() =>
            (_takeover ?? throw new InvalidOperationException("A new owner never requested admission."))
                .WaitAsync(GateDeadline).GetAwaiter().GetResult();

        /// <inheritdoc />
        public string AttemptStaleWrite() => TryBeginWrite(4, "stale") ? "admitted" : "rejected";

        /// <inheritdoc />
        public Phase0WriteGateState ReadState()
        {
            if (_takeover is { IsFaulted: true })
            {
                _takeover.GetAwaiter().GetResult();
            }

            var owner = ReadOwnership();
            using var observer = _stores.OpenDolt(Project);
            var title = sql.Cell(observer, "SELECT title FROM todos WHERE id='T1'");
            Assert.Equal(_initialHead, sql.Cell(observer, "SELECT HASHOF('HEAD')"));
            var state = new Phase0WriteGateState(owner.Fence, _admittedWriter is not null && _gate.CurrentCount == 0,
                owner.PendingFence.HasValue, title);
            output.WriteLine(JsonSerializer.Serialize(state));
            return state;
        }

        /// <summary>Checks that the new unversioned fence did not reset or commit the owner draft.</summary>
        internal void AssertHistoryAndDraftBoundary()
        {
            using var observer = _stores.OpenDolt(Project);
            Assert.Equal(_initialHead, sql.Cell(observer, "SELECT HASHOF('HEAD')"));
            Assert.Equal(_initialWorkingRoot, sql.Cell(observer, "SELECT DOLT_HASHOF_DB('STAGED')"));
            Assert.NotEqual(_initialWorkingRoot, sql.Cell(observer, "SELECT DOLT_HASHOF_DB('WORKING')"));
            Assert.Equal("admitted", sql.Cell(observer, "SELECT title FROM todos WHERE id='T1'"));
        }

        /// <summary>Prepares a transferable private worker candidate without changing its live parent.</summary>
        /// <param name="operation">The declared worker work type.</param>
        /// <returns>The independently observed original main and candidate refs.</returns>
        internal WorkerSnapshot PrepareWorkerCandidate(string operation)
        {
            using (var candidate = _stores.OpenDolt(Project))
            {
                sql.Read(candidate, "CALL DOLT_CHECKOUT('-b', 'worker/candidate')");
                sql.Read(candidate, "UPDATE todos SET title=@p0 WHERE id='T1'", operation + " candidate");
                sql.Commit(candidate, "worker candidate");
            }

            return ReadWorkerSnapshot();
        }

        /// <summary>Routes the worker's request through the same held gate as the owner SQL transaction.</summary>
        /// <param name="operation">The declared worker move, supplied without a SQL connection.</param>
        /// <param name="preview">The separately captured preview that the worker proposes to apply.</param>
        /// <returns>The logical disposition emitted by the disposable owner.</returns>
        internal async Task<string> RequestWorkerMoveAsync(string operation, WorkerSnapshot preview)
        {
            output.WriteLine(JsonSerializer.Serialize(new { operation, boundary = "request", preview = preview.Working,
                gateAvailable = _gate.CurrentCount }));
            Assert.True(await _gate.WaitAsync(GateDeadline), "The worker never reached the same owner gate.");
            try
            {
                var owner = ReadOwnership();
                var actual = ReadWorkerSnapshot();
                Assert.True(owner.Active);
                Assert.Equal(4, owner.Fence);
                if (actual.Head != preview.Head || actual.Working != preview.Working)
                {
                    output.WriteLine(JsonSerializer.Serialize(new { operation, boundary = "revalidated", actual.Head,
                        actual.Working, owner.Fence, result = "waiting_local_work" }));
                    return "waiting_local_work";
                }

                using var writer = _stores.OpenDolt(Project);
                output.WriteLine(JsonSerializer.Serialize(new { operation, boundary = "dispatch", actual.Head, actual.Working }));
                if (operation == "schema")
                {
                    sql.Read(writer, "ALTER TABLE todos ADD COLUMN review_state varchar(32) DEFAULT 'pending'");
                }
                else if (operation == "merge")
                {
                    sql.Read(writer, "CALL DOLT_MERGE('--no-ff', '-m', 'owner worker merge', 'worker/candidate')");
                }
                else
                {
                    sql.Read(writer, "CALL DOLT_MERGE('worker/candidate')");
                }

                return "applied";
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Checks current session, fence and actual working-set preview under the owner gate.</summary>
        /// <param name="session">The caller's fixture session identity.</param>
        /// <param name="fence">The caller's supplied durable ownership fence.</param>
        /// <param name="preview">The caller's exact previously observed native working root.</param>
        /// <returns>A logical fixture result from the protected admission boundary.</returns>
        internal string AttemptFencedRequest(string session, long fence, string preview)
        {
            Assert.True(_gate.Wait(GateDeadline), "The owner gate is unavailable.");
            try
            {
                var owner = ReadOwnership();
                var current = ReadWorkerSnapshot();
                var result = !owner.Active || owner.Fence != fence ? "lease_lost"
                    : session != owner.Session ? "branch_busy"
                    : current.Working != preview ? "working_set_changed"
                    : "admitted";
                output.WriteLine(JsonSerializer.Serialize(new { boundary = "fenced_admission", session, fence,
                    preview, current = current.Working, current.Staged, ownerFence = owner.Fence, ownerSession = owner.Session, owner.Active, result }));
                if (result == "admitted")
                {
                    using var writer = _stores.OpenDolt(Project);
                    sql.Read(writer, "START TRANSACTION");
                    sql.Read(writer, "UPDATE todos SET title='new admitted request' WHERE id='T1'");
                    sql.Read(writer, "COMMIT");
                }

                return result;
            }
            finally
            {
                _gate.Release();
            }
        }


        /// <summary>Queries the exact live/candidate refs, history, staged and working roots through another connection.</summary>
        /// <returns>Physical Dolt facts with no request-derived values.</returns>
        internal WorkerSnapshot ReadWorkerSnapshot()
        {
            using var observer = _stores.OpenDolt(Project);
            var refs = sql.Read(observer, "SELECT name,hash FROM dolt_branches ORDER BY name").Single();
            return new WorkerSnapshot(sql.Cell(observer, "SELECT HASHOF('HEAD')"),
                sql.Cell(observer, "SELECT DOLT_HASHOF_DB('STAGED')"),
                sql.Cell(observer, "SELECT DOLT_HASHOF_DB('WORKING')"),
                sql.Cell(observer, "SELECT title FROM todos WHERE id='T1'"), JsonSerializer.Serialize(refs));
        }


        /// <summary>Acquires the real write gate and opens the Dolt transaction only for the active fence.</summary>
        /// <param name="fence">The admission fence supplied by the caller.</param>
        /// <param name="title">The fixture change on admission.</param>
        /// <returns>True after a real SQL write is admitted while retaining its gate.</returns>
        private bool TryBeginWrite(long fence, string title)
        {
            Assert.True(_gate.Wait(GateDeadline), "The fixture did not make write admission available.");
            MySqlConnection? writer = null;
            try
            {
                var owner = ReadOwnership();
                if (owner.Fence != fence || !owner.Active)
                {
                    return false;
                }

                writer = _stores.OpenDolt(Project);
                sql.Read(writer, "START TRANSACTION");
                sql.Read(writer, "UPDATE todos SET title=@p0 WHERE id='T1'", title);
                _admittedWriter = writer;
                writer = null;
                return true;
            }
            finally
            {
                if (_admittedWriter is null)
                {
                    writer?.Dispose();
                    _gate.Release();
                }
            }
        }

        /// <summary>Waits for the same ownership boundary, then persists the new fence in SQLite.</summary>
        /// <returns>The completion of the actual gate wait and control write.</returns>
        private async Task AdmitPendingOwnerAsync()
        {
            Assert.True(await _gate.WaitAsync(GateDeadline), "The admitted SQL writer never released its gate.");
            try
            {
                using var control = _stores.OpenLocal(Control);
                using var command = Phase0Task004NativeStateStore.Command(control,
                    "UPDATE owners SET fence=pending_fence, active=1, pending_fence=NULL WHERE id=1 AND fence=4 AND active=0 AND pending_fence=5");
                Assert.Equal(1, command.ExecuteNonQuery());
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Queries the persisted fence, active flag and pending fence through a fresh control connection.</summary>
        /// <returns>The exact current owner row.</returns>
        private (long Fence, bool Active, long? PendingFence, string Session) ReadOwnership()
        {
            using var control = _stores.OpenLocal(Control);
            using var command = Phase0Task004NativeStateStore.Command(control, "SELECT fence, active, pending_fence, owner_session FROM owners WHERE id=1");
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            var fence = reader.GetInt64(0);
            var active = reader.GetBoolean(1);
            var pendingFence = reader.IsDBNull(2) ? (long?)null : reader.GetInt64(2);
            var session = reader.GetString(3);
            Assert.False(reader.Read());
            output.WriteLine(JsonSerializer.Serialize(new { fence, active, pendingFence, session }));
            return (fence, active, pendingFence, session);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_admittedWriter is { } writer)
            {
                writer.Dispose();
                _admittedWriter = null;
                _gate.Release();
            }

            _takeover?.WaitAsync(GateDeadline).GetAwaiter().GetResult();
            _gate.Dispose();
        }
    }
}