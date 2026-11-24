using System.Data.Common;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the Phase 0 allocator safety contracts against independent, run-owned Dolt and SQLite stores.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230. The allocator and storage schema are disposable test fixtures.</remarks>
internal sealed class Phase0Task004NativeAllocatorProbe(Phase0Task004NativeStateStore stores) : IPhase0AllocatorSafetyProbe, IDisposable
{
    private const string ProjectStore = "allocator";
    private const string ControlStore = "alloccontrol";
    private const string Project = "Atlas";
    private const string OldTag = "LA";
    private const string Kind = "Todo";
    private readonly Phase0Task004NativeGrammar _grammar = new(["EXEC-TODO"]);
    private Barrier? _concurrentRequests;
    private string? _projectRoot;

    /// <summary>Gets the number of independent database reopen checkpoints.</summary>
    internal int Reopens { get; private set; }

    /// <summary>Gets whether the native project database rejected the test insert with its own constraint.</summary>
    internal bool ProjectConstraintRejected { get; private set; }

    /// <summary>Gets whether the live control file was initialized by restoring the independently seeded SQLite snapshot.</summary>
    internal bool RestoredFromBackup { get; private set; }

    /// <inheritdoc />
    public void Prepare(string scenario)
    {
        stores.CreateDoltDatabase(ProjectStore);
        using (var project = stores.OpenDolt(ProjectStore))
        {
            Phase0Task004NativeStateStore.Execute(project, """
                CREATE TABLE project_content (
                    canonical_id VARCHAR(96) NOT NULL PRIMARY KEY,
                    legacy_anchor VARCHAR(96) NOT NULL UNIQUE,
                    original_alias VARCHAR(96) NOT NULL, content TEXT NOT NULL
                )
                """);
            Phase0Task004NativeStateStore.Execute(project, "INSERT INTO project_content VALUES (@p0,@p1,@p2,@p3)",
                "legacy", "IMPL-UNITGREEN-001", "TODO-7", "café 雪");
            Phase0Task004NativeStateStore.Execute(project, "CREATE TABLE project_history (slot INT PRIMARY KEY, original_text TEXT NOT NULL)");
            Phase0Task004NativeStateStore.Execute(project, "INSERT INTO project_history VALUES (1,@p0)",
                "commit IMPL-UNITGREEN-001\nPR TODO-7\nsession/memory/document TODO-7 café 雪");
            if (scenario == "Restore")
            {
                Phase0Task004NativeStateStore.Execute(project, """
                    CREATE TABLE reviewed_allocation_evidence (
                        project_id VARCHAR(32), creator_tag VARCHAR(2), entity_kind VARCHAR(32), high_water BIGINT NOT NULL,
                        PRIMARY KEY (project_id,creator_tag,entity_kind)
                    )
                    """);
                Phase0Task004NativeStateStore.Execute(project, "INSERT INTO reviewed_allocation_evidence VALUES (@p0,@p1,@p2,@p3)",
                    Project, OldTag, Kind, 100L);
            }

            Phase0Task004NativeStateStore.Execute(project, "CALL DOLT_COMMIT('-A','-m','Task004 allocator preserved project history')");
            _projectRoot = ProjectRoot(project, "HEAD");
        }

        using var control = stores.OpenLocal(ControlStore, create: true);
        if (scenario == "Restore")
        {
            using var backup = stores.OpenLocal("allocbackup", create: true);
            SeedControl(backup, 42, safe: false);
            backup.BackupDatabase(control);
            RestoredFromBackup = true;
        }
        else
        {
            SeedControl(control, scenario == "Exhausted" ? long.MaxValue : 42, safe: true);
        }

        if (scenario == "Concurrent")
        {
            _concurrentRequests = new Barrier(2);
        }
    }

    /// <inheritdoc />
    public Task<Phase0SafetyReply?> ExecuteAsync(Phase0SafetyCommand command)
        => Task.Run<Phase0SafetyReply?>(() =>
        {
            using var control = stores.OpenLocal(ControlStore);
            if (_concurrentRequests is { } concurrent && !concurrent.SignalAndWait(TimeSpan.FromSeconds(15)))
            {
                throw new TimeoutException("Task004 allocator requests did not reach the native transaction boundary together.");
            }

            return command.Action switch
            {
                "Allocate" => Allocate(control, command),
                "AllocateLoseReply" => LoseReplyAfterCommit(control, command),
                "FailProjectContent" => RejectProjectContent(control, command),
                "EstablishAuthoritativeHighWater" => EstablishHighWater(control, command),
                "EnrollFreshNeverReusedTag" => Enroll(control, command),
                _ => throw new ArgumentOutOfRangeException(nameof(command), command.Action, "Unknown Task004 allocator command.")
            };
        });

    /// <inheritdoc />
    public Phase0SafetyState ReadState()
    {
        using var control = stores.OpenLocal(ControlStore);
        using var snapshot = control.BeginTransaction(deferred: true);
        var counters = Read(snapshot, "SELECT project_id,creator_tag,entity_kind,high_water FROM allocator_counter",
            row => new Phase0SafetyCounter(row.GetString(0), row.GetString(1), row.GetString(2), row.GetInt64(3)));
        var receipts = Read(snapshot, "SELECT request_id,project_id,creator_tag,entity_kind,issued_sequence,canonical_id FROM allocator_receipt",
            ReadAllocation);
        using var authority = Command(snapshot, """
            SELECT authority FROM allocator_counter WHERE project_id=@p0 AND creator_tag=@p1 AND entity_kind=@p2
            """, Project, OldTag, Kind);
        var safe = Convert.ToInt64(authority.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
        snapshot.Commit();

        using var project = stores.OpenDolt(ProjectStore);
        Assert.NotNull(_projectRoot);
        Assert.Equal(_projectRoot, ProjectRoot(project, "WORKING"));
        Assert.Equal(_projectRoot, ProjectRoot(project, "STAGED"));
        using var history = Phase0Task004NativeStateStore.Command(project, "SELECT original_text FROM project_history WHERE slot=1");
        var historicalText = Assert.IsType<string>(history.ExecuteScalar());
        using var rows = Phase0Task004NativeStateStore.Command(project,
            "SELECT canonical_id,legacy_anchor,original_alias,content FROM project_content ORDER BY canonical_id");
        using var reader = rows.ExecuteReader();
        var content = new List<string>();
        while (reader.Read())
        {
            content.Add(string.Join('|', reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        }

        return new Phase0SafetyState(safe, counters, receipts, content, historicalText);
    }

    /// <inheritdoc />
    public void Reopen()
    {
        // ReadState opens and closes all reader connections with pooling disabled.
        ReadState();
        Reopens++;
    }

    /// <inheritdoc />
    public void Dispose() => _concurrentRequests?.Dispose();

    /// <summary>Creates the durable scoped counter and request receipt schema, with no coupling to Dolt.</summary>
    private static void SeedControl(SqliteConnection connection, long initial, bool safe)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        Execute(transaction, """
            CREATE TABLE allocator_counter (
                project_id TEXT NOT NULL, creator_tag TEXT NOT NULL, entity_kind TEXT NOT NULL,
                high_water INTEGER NOT NULL CHECK (high_water >= 0), authority INTEGER NOT NULL CHECK (authority IN (0,1)),
                PRIMARY KEY (project_id,creator_tag,entity_kind)
            )
            """);
        Execute(transaction, """
            CREATE TABLE allocator_receipt (
                project_id TEXT NOT NULL, creator_tag TEXT NOT NULL, entity_kind TEXT NOT NULL, request_id TEXT NOT NULL,
                issued_sequence INTEGER NOT NULL, canonical_id TEXT NOT NULL,
                PRIMARY KEY (project_id,creator_tag,entity_kind,request_id),
                UNIQUE (project_id,creator_tag,entity_kind,issued_sequence),
                FOREIGN KEY (project_id,creator_tag,entity_kind) REFERENCES allocator_counter(project_id,creator_tag,entity_kind)
            )
            """);
        Execute(transaction, "INSERT INTO allocator_counter VALUES (@p0,@p1,@p2,@p3,@p4)", Project, OldTag, Kind, initial, safe ? 1 : 0);
        Execute(transaction, "INSERT INTO allocator_counter VALUES (@p0,@p1,@p2,9,1)", "Other", OldTag, Kind);
        transaction.Commit();
    }

    /// <summary>Issues or replays a receipt in a single native SQLite transaction with writer serialization.</summary>
    private Phase0SafetyReply Allocate(SqliteConnection connection, Phase0SafetyCommand input)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        if (FindReceipt(transaction, input) is { } prior)
        {
            transaction.Commit();
            return new Phase0SafetyReply("Issued", prior);
        }

        var highWater = ReadCounter(transaction, input);
        if (highWater is null || highWater.Value == long.MaxValue)
        {
            transaction.Commit();
            return new Phase0SafetyReply("Refused", null);
        }

        var next = checked(highWater.Value + 1);
        var id = _grammar.Format("EXEC-TODO", input.Tag, next)
            ?? throw new InvalidOperationException("The Task004 allocator could not format the issued identity.");
        var affected = Execute(transaction, """
            UPDATE allocator_counter SET high_water=@p3
            WHERE project_id=@p0 AND creator_tag=@p1 AND entity_kind=@p2 AND authority=1 AND high_water=@p4
            """, input.Project, input.Tag, input.Kind, next, highWater.Value);
        if (affected != 1)
        {
            throw new InvalidOperationException("The checked Task004 allocation did not update exactly one durable counter.");
        }

        Execute(transaction, "INSERT INTO allocator_receipt VALUES (@p0,@p1,@p2,@p3,@p4,@p5)",
            input.Project, input.Tag, input.Kind, input.RequestId, next, id);
        transaction.Commit();
        return new Phase0SafetyReply("Issued", new Phase0SafetyAllocation(input.RequestId, input.Project, input.Tag, input.Kind, next, id));
    }

    /// <summary>Discards an issuance reply only after the native allocation transaction succeeds.</summary>
    private Phase0SafetyReply LoseReplyAfterCommit(SqliteConnection connection, Phase0SafetyCommand input)
    {
        Assert.Equal("Issued", Allocate(connection, input).Outcome);
        return new Phase0SafetyReply("ReplyLost", null);
    }

    /// <summary>Attempts a real independent Dolt write that violates a unique domain key after allocation is durable.</summary>
    private Phase0SafetyReply RejectProjectContent(SqliteConnection control, Phase0SafetyCommand input)
    {
        using var snapshot = control.BeginTransaction(deferred: true);
        var saved = FindReceipt(snapshot, input) ?? throw new InvalidOperationException("A failed project write must have a durable allocation first.");
        snapshot.Commit();

        using var project = stores.OpenDolt(ProjectStore);
        using var transaction = project.BeginTransaction();
        using var command = Phase0Task004NativeStateStore.Command(project, "INSERT INTO project_content VALUES (@p0,@p1,@p2,@p3)",
            saved.Id, "IMPL-UNITGREEN-001", "TODO-7", "rejected fixture content");
        command.Transaction = transaction;
        try
        {
            command.ExecuteNonQuery();
        }
        catch (MySqlException failure) when (failure.Number == (int)MySqlErrorCode.DuplicateKeyEntry)
        {
            transaction.Rollback();
            ProjectConstraintRejected = true;
            return new Phase0SafetyReply("ContentRejected", null);
        }

        throw new InvalidOperationException("Dolt unexpectedly accepted a duplicate project domain key.");
    }

    /// <summary>Checks independently recorded recovery evidence before enabling the quarantined old tag.</summary>
    private Phase0SafetyReply EstablishHighWater(SqliteConnection connection, Phase0SafetyCommand input)
    {
        using var project = stores.OpenDolt(ProjectStore);
        using var evidence = Phase0Task004NativeStateStore.Command(project, """
            SELECT high_water FROM reviewed_allocation_evidence
            WHERE project_id=@p0 AND creator_tag=@p1 AND entity_kind=@p2
            """, input.Project, input.Tag, input.Kind);
        if (evidence.ExecuteScalar() is not long approved || approved != input.HighWater)
        {
            return new Phase0SafetyReply("Refused", null);
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        var updated = Execute(transaction, """
            UPDATE allocator_counter SET high_water=@p3,authority=1
            WHERE project_id=@p0 AND creator_tag=@p1 AND entity_kind=@p2 AND high_water<=@p3 AND authority=0
            """, input.Project, input.Tag, input.Kind, approved);
        transaction.Commit();
        return new Phase0SafetyReply(updated == 1 ? "Applied" : "Refused", null);
    }

    /// <summary>Atomically enrolls a new fixture scope without resetting a previous allocator row.</summary>
    private static Phase0SafetyReply Enroll(SqliteConnection connection, Phase0SafetyCommand input)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        var inserted = Execute(transaction, """
            INSERT INTO allocator_counter VALUES (@p0,@p1,@p2,0,1)
            ON CONFLICT(project_id,creator_tag,entity_kind) DO NOTHING
            """, input.Project, input.Tag, input.Kind);
        transaction.Commit();
        return new Phase0SafetyReply(inserted == 1 ? "Applied" : "Refused", null);
    }

    /// <summary>Reads the stable native counter only when its issuer is authoritative.</summary>
    private static long? ReadCounter(SqliteTransaction transaction, Phase0SafetyCommand input)
    {
        using var command = Command(transaction, """
            SELECT high_water FROM allocator_counter WHERE project_id=@p0 AND creator_tag=@p1 AND entity_kind=@p2 AND authority=1
            """, input.Project, input.Tag, input.Kind);
        return command.ExecuteScalar() as long?;
    }

    /// <summary>Reads a prior durable receipt by the complete project, creator, kind and request key.</summary>
    private static Phase0SafetyAllocation? FindReceipt(SqliteTransaction transaction, Phase0SafetyCommand input)
    {
        using var command = Command(transaction, """
            SELECT request_id,project_id,creator_tag,entity_kind,issued_sequence,canonical_id FROM allocator_receipt
            WHERE project_id=@p0 AND creator_tag=@p1 AND entity_kind=@p2 AND request_id=@p3
            """, input.Project, input.Tag, input.Kind, input.RequestId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAllocation(reader) : null;
    }

    /// <summary>Reads a receipt directly from a native result row.</summary>
    private static Phase0SafetyAllocation ReadAllocation(DbDataReader row)
        => new(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetInt64(4), row.GetString(5));

    /// <summary>Opens and materializes a native snapshot query within the caller's transaction.</summary>
    private static List<T> Read<T>(SqliteTransaction transaction, string sql, Func<DbDataReader, T> map)
    {
        using var command = Command(transaction, sql);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (reader.Read())
        {
            result.Add(map(reader));
        }

        return result;
    }

    /// <summary>Reads a specific database root directly through Dolt.</summary>
    private static string ProjectRoot(MySqlConnection connection, string revision)
    {
        using var command = Phase0Task004NativeStateStore.Command(connection, "SELECT DOLT_HASHOF_DB(@p0)", revision);
        return Assert.IsType<string>(command.ExecuteScalar());
    }

    /// <summary>Executes a parameterized statement in the caller's native transaction.</summary>
    private static int Execute(SqliteTransaction transaction, string sql, params object?[] values)
    {
        using var command = Command(transaction, sql, values);
        return command.ExecuteNonQuery();
    }

    /// <summary>Creates a parameterized command that cannot escape the supplied control connection and transaction.</summary>
    private static DbCommand Command(SqliteTransaction transaction, string sql, params object?[] values)
    {
        var command = Phase0Task004NativeStateStore.Command(transaction.Connection!, sql, values);
        command.Transaction = transaction;
        return command;
    }
}
