using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace QBrainAi.ProcessTree.TestHelper;

/// <summary>Runs the test-only admission comparison while the owner process holds its normal exclusive test lock.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-LeaseLostDuringWriteRejected and
/// ac-CommitRetryReturnsSameHash, TR-MCP-FEDERATION-016 and TEST-MCP-237. Replies are fixture dispositions.</remarks>
internal static class FederationGuardOwnerProcess
{
    /// <summary>Observes the original receipt and pending request before performing or replaying a single guard check.</summary>
    /// <param name="dolt">The exclusive owner's nonpooled native connection.</param>
    /// <param name="reopening">Whether to reread the receipt and completed attempt without executing the request.</param>
    /// <returns>Process status after the fixture supervisor closes input.</returns>
    internal static int Run(MySqlConnection dolt, bool reopening)
    {
        var file = Environment.GetEnvironmentVariable("QBRAIN_TEST_FEDERATION_GUARD_CONTROL")
            ?? throw new InvalidOperationException("The guard fixture requires its owned control database.");
        using var control = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ConnectionString);
        control.Open();

        using var read = new SqliteCommand("""
            SELECT s.project,s.branch,s.request,s.owner_session,s.fence,
                   q.project,q.branch,q.request,q.session,q.fence,q.preview,q.payload,
                   r.payload,r.hash
            FROM scope s CROSS JOIN request q JOIN original_receipt r ON r.request=q.request AND r.branch=q.branch
            """, control);
        using var row = read.ExecuteReader();
        if (!row.Read())
        {
            throw new InvalidOperationException("The original request receipt is required.");
        }

        var project = row.GetString(0);
        var branch = row.GetString(1);
        var request = row.GetString(2);
        var session = row.GetString(3);
        var fence = row.GetInt64(4);
        var targetProject = row.GetString(5);
        var targetBranch = row.GetString(6);
        var targetRequest = row.GetString(7);
        var suppliedSession = row.GetString(8);
        var suppliedFence = row.GetInt64(9);
        var preview = row.GetString(10);
        var payload = row.GetString(11);
        var originalPayload = row.GetString(12);
        var originalResult = row.GetString(13);
        if (row.Read() || project != targetProject || branch != targetBranch || request != targetRequest)
        {
            throw new InvalidOperationException("The guard fixture is limited to its original request and branch.");
        }
        row.Close();

        using var queryWorking = new MySqlCommand("SELECT DOLT_HASHOF_DB('WORKING')", dolt);
        if (reopening)
        {
            using var attempt = new SqliteCommand("SELECT owner_pid,status,code FROM attempt WHERE request=@request", control);
            attempt.Parameters.AddWithValue("@request", request);
            using var completed = attempt.ExecuteReader();
            if (!completed.Read())
            {
                throw new InvalidOperationException("The completed guard disposition is missing on reopen.");
            }

            Report("guard-reopened", new { working = queryWorking.ExecuteScalar(), originalResult,
                ownerPid = completed.GetInt32(0), status = completed.GetInt32(1), code = completed.GetString(2) });
            _ = Console.ReadLine();
            return 0;
        }

        Report("guard-ready", new { project, branch, request, originalResult });
        RequireInput("submit");
        Report("guard-held", new { targetRequest, suppliedSession, suppliedFence, preview, payload });
        RequireInput("go");

        var working = queryWorking.ExecuteScalar() as string
            ?? throw new InvalidOperationException("The guarded working set has no native fingerprint.");
        var code = suppliedFence != fence ? "lease_lost"
            : suppliedSession != session ? "branch_busy"
            : preview != working ? "working_set_changed"
            : payload != originalPayload ? "request_id_conflict"
            : "replayed";
        var status = code == "replayed" ? 200 : 409;
        using var record = new SqliteCommand("INSERT INTO attempt VALUES (@request,@pid,@status,@code)", control);
        record.Parameters.AddWithValue("@request", request);
        record.Parameters.AddWithValue("@pid", Environment.ProcessId);
        record.Parameters.AddWithValue("@status", status);
        record.Parameters.AddWithValue("@code", code);
        if (record.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("One guard disposition was expected.");
        }

        Report("guard-result", new { working, originalResult, ownerPid = Environment.ProcessId, status, code });
        _ = Console.ReadLine();
        return 0;
    }

    /// <summary>Requires the supervisor's exact boundary release before processing the pending request.</summary>
    /// <param name="expected">The next input in the deterministic test protocol.</param>
    private static void RequireInput(string expected)
    {
        if (Console.ReadLine() != expected)
        {
            throw new InvalidOperationException("Unexpected test guard barrier input.");
        }
    }

    /// <summary>Reports one measured boundary over the child process's output.</summary>
    /// <param name="result">The boundary at which this child observed the values.</param>
    /// <param name="observation">Values read from the isolated native stores and requests.</param>
    private static void Report(string result, object observation)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { processId = Environment.ProcessId, result, observation }));
        Console.Out.Flush();
    }
}
