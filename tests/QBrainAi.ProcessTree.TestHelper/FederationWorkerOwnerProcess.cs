using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace QBrainAi.ProcessTree.TestHelper;

/// <summary>Exercises the project gate with one native edit and one worker request in an exclusive disposable owner.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
/// TR-MCP-FEDERATION-016 and TEST-MCP-237. The control ledger records actual gate outcomes from the test process.</remarks>
internal static class FederationWorkerOwnerProcess
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private const string RootsQuery = "SELECT HASHOF('HEAD'), DOLT_HASHOF_DB('STAGED'), DOLT_HASHOF_DB('WORKING')";

    /// <summary>Holds a native transaction through the worker wait, then observes the post-edit working set under that same gate.</summary>
    /// <param name="dolt">The isolated nonpooled owner connection.</param>
    /// <param name="reopening">Whether to independently observe the durable result in a new owner process.</param>
    /// <returns>Zero after the fixture supervisor closes input.</returns>
    internal static int Run(MySqlConnection dolt, bool reopening)
    {
        using var control = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable("QBRAIN_TEST_FEDERATION_WORKER_CONTROL")
                ?? throw new InvalidOperationException("The isolated worker control database is required."),
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ConnectionString);
        control.Open();
        using var scope = new SqliteCommand("SELECT request,operation,fence,preview,head FROM scope", control);
        using var row = scope.ExecuteReader();
        if (!row.Read())
        {
            throw new InvalidOperationException("No fixed worker scope was provided.");
        }

        var requestId = row.GetString(0);
        var operation = row.GetString(1);
        var fence = row.GetInt64(2);
        var preview = row.GetString(3);
        var head = row.GetString(4);
        row.Close();
        if (reopening)
        {
            using var read = new SqliteCommand("SELECT owner_pid,working,outcome FROM observed_attempts WHERE request=@request", control);
            read.Parameters.AddWithValue("@request", requestId);
            using var saved = read.ExecuteReader();
            if (!saved.Read())
            {
                throw new InvalidOperationException("The isolated worker attempt was missing on reopen.");
            }

            var stored = new Attempt(saved.GetInt32(0), saved.GetString(1), saved.GetString(2));
            Report("worker-reopened", new { requestId, operation, fence, preview, head, stored, native = ReadRoots(dolt), gateHeld = false, waiting = false });
            _ = Console.ReadLine();
            return 0;
        }

        Report("worker-ready", new { requestId, operation, fence, preview, head, native = ReadRoots(dolt), gateHeld = false, waiting = false });
        RequireInput("edit");
        using var gate = new SemaphoreSlim(1, 1);
        gate.Wait();
        using var transaction = dolt.BeginTransaction();
        using var edit = new MySqlCommand("UPDATE todos SET title='admitted' WHERE id='T1'", dolt, transaction);
        var editedRows = edit.ExecuteNonQuery();
        RecordSql(control, "owner", "write", edit.CommandText);
        Report("owner-edit-admitted", new { ownerPid = Environment.ProcessId, command = edit.CommandText, editedRows });
        RequireInput($"{requestId}|{operation}|{head}|{preview}");

        var worker = RevalidateAsync(gate, dolt, head, preview);
        Report("worker-held", new { requestId, operation, fence, preview, head, gateHeld = gate.CurrentCount == 0, waiting = !worker.IsCompleted, editedRows });
        RequireInput("release");
        transaction.Commit();
        gate.Release();
        var revalidation = worker.WaitAsync(Deadline).GetAwaiter().GetResult();
        RecordSql(control, "owner-for-worker", "read", revalidation.Query);
        var observed = revalidation.Result;
        using var attempt = new SqliteCommand("INSERT INTO observed_attempts VALUES (@request,@pid,@working,@outcome)", control);
        attempt.Parameters.AddWithValue("@request", requestId);
        attempt.Parameters.AddWithValue("@pid", observed.OwnerPid);
        attempt.Parameters.AddWithValue("@working", observed.Working);
        attempt.Parameters.AddWithValue("@outcome", observed.Outcome);
        if (attempt.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("Exactly one observed worker result is required.");
        }

        Report("worker-result", new { requestId, operation, fence, preview, head, stored = observed, native = ReadRoots(dolt), gateHeld = false, waiting = false });
        _ = Console.ReadLine();
        return 0;
    }

    /// <summary>Fetches the actual owner roots only after the requested operation acquires the admitted edit's gate.</summary>
    /// <param name="gate">The same lock held over the actual native transaction.</param>
    /// <param name="owner">The only SQL write-capable owner connection in this fixture.</param>
    /// <param name="head">The previously observed head in the worker request.</param>
    /// <param name="preview">The previously observed working-set fingerprint.</param>
    /// <returns>The gate revalidation observation in the owner process.</returns>
    private static async Task<(Attempt Result, string Query)> RevalidateAsync(SemaphoreSlim gate, MySqlConnection owner, string head, string preview)
    {
        if (!await gate.WaitAsync(Deadline))
        {
            throw new InvalidOperationException("The admitted owner did not release the worker gate.");
        }

        try
        {
            var current = ReadRoots(owner);
            var result = new Attempt(Environment.ProcessId, current.Working,
                current.Head != head || current.Working != preview || current.Working != current.Staged
                    ? "waiting_local_work" : "ready_for_dispatch");
            return (result, RootsQuery);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Reads the native head and both working-set fingerprints before any action can dispatch.</summary>
    /// <param name="owner">The current exclusive owner SQL connection.</param>
    /// <returns>Current native identities, independent of the worker request.</returns>
    private static Roots ReadRoots(MySqlConnection owner)
    {
        using var query = new MySqlCommand(RootsQuery, owner);
        using var row = query.ExecuteReader();
        if (!row.Read())
        {
            throw new InvalidOperationException("The live worker target has no roots.");
        }
        return new Roots(row.GetString(0), row.GetString(1), row.GetString(2));
    }

    /// <summary>Records the actually executed owner or worker-mediated native SQL operation.</summary>
    /// <param name="control">The fixture-only SQLite action trace.</param>
    /// <param name="actor">The actor for whom the owner executed the statement.</param>
    /// <param name="access">Whether the native command read or modified data.</param>
    /// <param name="sql">The exact SQL command that reported success.</param>
    private static void RecordSql(SqliteConnection control, string actor, string access, string sql)
    {
        using var observation = new SqliteCommand("INSERT INTO observed_sql(actor, access, statement) VALUES (@actor,@access,@statement)", control);
        observation.Parameters.AddWithValue("@actor", actor);
        observation.Parameters.AddWithValue("@access", access);
        observation.Parameters.AddWithValue("@statement", sql);
        if (observation.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("The executed SQL command must have one trace row.");
        }
    }

    /// <summary>Requires the exact next input in the isolated test protocol.</summary>
    /// <param name="expected">The fixture barrier or selected worker operation.</param>
    private static void RequireInput(string expected)
    {
        if (Console.ReadLine() != expected)
        {
            throw new InvalidOperationException("Unexpected worker request sequence.");
        }
    }

    /// <summary>Emits the real process identity and its current observed state.</summary>
    /// <param name="result">The deterministic test boundary name.</param>
    /// <param name="observation">The actual reported values.</param>
    private static void Report(string result, object observation)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { processId = Environment.ProcessId, result, observation }));
        Console.Out.Flush();
    }

    /// <summary>The exact working-set revalidation and resulting gate disposition.</summary>
    private sealed record Attempt(int OwnerPid, string Working, string Outcome);

    /// <summary>The exact native branch targets read under the project gate.</summary>
    private sealed record Roots(string Head, string Staged, string Working);
}
