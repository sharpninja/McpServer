using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace QBrainAi.ProcessTree.TestHelper;

/// <summary>Executes deterministic history and receipt crash points in the disposable owner process.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-CommitRetryReturnsSameHash,
/// TR-MCP-FEDERATION-016 and TEST-MCP-237. No process controls are exposed through a product API.</remarks>
internal static class FederationCommitOwnerProcess
{
    private const string Request = "733477c8-974b-4877-9356-3a8b2ddcb948";
    private const string Branch = "main";

    /// <summary>Executes one commit attempt after the caller acquired the exclusive process ownership lock.</summary>
    /// <param name="dolt">The open nonpooled native Dolt connection.</param>
    /// <param name="mode">The targeted crash point or recovery operation.</param>
    /// <returns>Fixture process exit status after completion or application refusal.</returns>
    /// <remarks>2026-11-26: TEST-MCP-237, ac-CommitRetryReturnsSameHash. The optional
    /// supervisor barrier holds the actual owner before any history scan or ledger write.</remarks>
    internal static int Run(MySqlConnection dolt, string mode)
    {
        var parent = RequiredEnvironment("QBRAIN_TEST_FEDERATION_COMMIT_PARENT");
        var file = RequiredEnvironment("QBRAIN_TEST_FEDERATION_COMMIT_CONTROL");
        var payload = RequiredEnvironment("QBRAIN_TEST_FEDERATION_COMMIT_PAYLOAD");
        var message = $"A1\n\nRequestId: {Request}\nBranch: {Branch}\nParent: {parent}\nPayloadHash: {payload}";
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = file,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        using var control = new SqliteConnection(settings.ConnectionString);
        control.Open();
        ExecuteControl(control, null, "PRAGMA synchronous=FULL");

        if (Environment.GetEnvironmentVariable("QBRAIN_TEST_FEDERATION_COMMIT_BARRIER") == "required")
        {
            Report(new { processId = Environment.ProcessId, result = "owner-ready", mode });
            if (Console.ReadLine() != "go")
            {
                throw new InvalidOperationException("The disposable supervisor did not release the initial commit barrier.");
            }
        }

        if (mode == "commit-before-history")
        {
            Hold(mode, hash: null);
        }

        var history = ReadHistory(dolt);
        if (history.Count > 1)
        {
            throw new InvalidOperationException("The fixed request has duplicate history commits.");
        }

        if (history.Count == 1 && (history[0].Message != message || history[0].Parent != parent))
        {
            Report(new { processId = Environment.ProcessId, result = "request_id_conflict", status = 409, scanned = history.Count });
            return 0;
        }

        var hash = history.Count == 1 ? history[0].Hash : Commit(dolt, parent, message);
        if (mode == "commit-after-history")
        {
            Hold(mode, hash);
        }

        using (var transaction = control.BeginTransaction())
        {
            WriteTuple(control, transaction, "receipts", parent, payload, hash);
            WriteTuple(control, transaction, "intents", parent, payload, hash);
            transaction.Commit();
        }

        if (mode == "commit-after-receipt")
        {
            Hold(mode, hash);
        }

        Report(new { processId = Environment.ProcessId, result = "acknowledged", requestId = Request, branch = Branch,
            parent, payloadHash = payload, hash, scanned = history.Count, created = history.Count == 0 });
        return 0;
    }

    /// <summary>Scans actual branch history for the full request trailer before replay is allowed.</summary>
    /// <param name="connection">The Dolt connection on the fixed branch.</param>
    /// <returns>History entries claiming this request, with actual direct ancestry.</returns>
    private static List<(string Hash, string Message, string Parent)> ReadHistory(MySqlConnection connection)
    {
        using var lookup = new MySqlCommand("""
            SELECT l.commit_hash, l.message, a.parent_hash
            FROM dolt_log AS l
            JOIN dolt_commit_ancestors AS a ON a.commit_hash=l.commit_hash
            WHERE l.message LIKE @trailer
            """, connection);
        lookup.Parameters.AddWithValue("@trailer", $"%\nRequestId: {Request}\n%");
        using var reader = lookup.ExecuteReader();
        var result = new List<(string Hash, string Message, string Parent)>();
        while (reader.Read())
        {
            result.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        Report(new { processId = Environment.ProcessId, observation = "history_scan", command = lookup.CommandText,
            branch = Branch, requestId = Request, rows = result.Select(row => new { row.Hash, row.Message, row.Parent }).ToArray() });
        return result;
    }

    /// <summary>Creates one real history commit only when the live branch still has the original parent.</summary>
    /// <param name="connection">The process-owned native connection.</param>
    /// <param name="parent">The exact expected parent.</param>
    /// <param name="message">The commit text with fixed request tuple trailers.</param>
    /// <returns>The actual created Dolt hash.</returns>
    private static string Commit(MySqlConnection connection, string parent, string message)
    {
        using var head = new MySqlCommand("SELECT HASHOF('HEAD')", connection);
        if (!string.Equals(head.ExecuteScalar() as string, parent, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The pinned parent changed before the fixed fixture commit.");
        }

        using var stage = new MySqlCommand("CALL DOLT_ADD('todos')", connection);
        stage.ExecuteNonQuery();
        using var commit = new MySqlCommand("CALL DOLT_COMMIT('-m', @message)", connection);
        commit.Parameters.AddWithValue("@message", message);
        commit.ExecuteNonQuery();
        var hash = head.ExecuteScalar() as string ?? throw new InvalidOperationException("The created history has no head.");
        Report(new { processId = Environment.ProcessId, observation = "history_write", stage = stage.CommandText,
            command = commit.CommandText, message, hash });
        return hash;
    }

    /// <summary>Persists or verifies exactly one request tuple inside the control transaction.</summary>
    /// <param name="connection">The fixture-local durable control database.</param>
    /// <param name="transaction">The transaction shared by the single receipt and publication intent.</param>
    /// <param name="table">The fixed receipt or intent table.</param>
    /// <param name="parent">The verified native parent.</param>
    /// <param name="payload">The fixture's immutable payload hash.</param>
    /// <param name="hash">The independently identifiable result commit.</param>
    private static void WriteTuple(SqliteConnection connection, SqliteTransaction transaction, string table,
        string parent, string payload, string hash)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"INSERT INTO {table}(request,branch,parent,payload,hash) VALUES ($request,$branch,$parent,$payload,$hash) ON CONFLICT(request) DO NOTHING";
        insert.Parameters.AddWithValue("$request", Request);
        insert.Parameters.AddWithValue("$branch", Branch);
        insert.Parameters.AddWithValue("$parent", parent);
        insert.Parameters.AddWithValue("$payload", payload);
        insert.Parameters.AddWithValue("$hash", hash);
        var writes = insert.ExecuteNonQuery();

        using var verify = connection.CreateCommand();
        verify.Transaction = transaction;
        verify.CommandText = $"SELECT branch,parent,payload,hash FROM {table} WHERE request=$request";
        verify.Parameters.AddWithValue("$request", Request);
        using var reader = verify.ExecuteReader();
        if (!reader.Read() || reader.GetString(0) != Branch || reader.GetString(1) != parent ||
            reader.GetString(2) != payload || reader.GetString(3) != hash || reader.Read())
        {
            throw new InvalidOperationException($"The retained {table} tuple differs from the verified native commit.");
        }

        Report(new { processId = Environment.ProcessId, observation = "control_write", table, command = insert.CommandText,
            request = Request, branch = Branch, parent, payload, hash, writes });
    }

    /// <summary>Executes a fixed connection-level control command.</summary>
    /// <param name="connection">The fixture-local durable control database.</param>
    /// <param name="transaction">Its optional current transaction.</param>
    /// <param name="sql">The fixed connection command.</param>
    private static void ExecuteControl(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>Signals a durable boundary then waits for the supervisor to terminate the process before reply.</summary>
    /// <param name="boundary">The fixed crash-point name.</param>
    /// <param name="hash">The native result if history is durable.</param>
    private static void Hold(string boundary, string? hash)
    {
        Report(new { processId = Environment.ProcessId, result = boundary, hash });
        _ = Console.ReadLine();
        throw new InvalidOperationException("The intended crash boundary was released without a supervisor termination.");
    }

    /// <summary>Reads one required fixture argument from the inherited process environment.</summary>
    /// <param name="name">The environment key.</param>
    /// <returns>The caller's fixture argument.</returns>
    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Missing fixture variable {name}.");

    /// <summary>Flushes a credential-free native observation to the supervisor.</summary>
    /// <param name="observation">The command or durable boundary evidence.</param>
    private static void Report(object observation)
    {
        Console.WriteLine(JsonSerializer.Serialize(observation));
        Console.Out.Flush();
    }
}