using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.ProcessTree.TestHelper;

/// <summary>Runs a disposable Windows owner process against an existing Nuke-owned Dolt database.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-LeaseLostDuringWriteRejected,
/// TR-MCP-FEDERATION-016 and TEST-MCP-237. Tests the Windows handle, mutex, and SQL life cycle only.</remarks>
internal static class FederationOwnerProcess
{
    private const int SharingViolation = 32;
    private const int LockDenied = 73;
    private const string ConnectionVariable = "QBRAIN_TEST_FEDERATION_OWNER_CONNECTION";

    /// <summary>Attempts exclusive ownership before opening SQL, reporting concrete process and SQL observations.</summary>
    /// <param name="lockPath">The lock file under the calling test's owned evidence directory.</param>
    /// <param name="mutexName">The caller's unique local mutex name.</param>
    /// <param name="command">The disposable edit, observation, commit, or admission guard operation.</param>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-LeaseLostDuringWriteRejected and
    /// ac-CommitRetryReturnsSameHash, TR-MCP-FEDERATION-016 and TEST-MCP-237. Guard requests and reopened
    /// observations use the same exclusive file handle, mutex and loopback connection checks.
    /// 2026-11-26: FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit, TR-MCP-FEDERATION-016
    /// and TEST-MCP-237. Accepts the disposable worker wait and fresh owner read modes.</remarks>
    /// <returns>Zero on success or the owned fixture's lock-denial code.</returns>
    internal static int Run(string lockPath, string mutexName, string command)
    {
        try
        {
            using var lockFile = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var mutex = new Mutex(false, mutexName);
            if (!AcquireMutex(mutex))
            {
                Report(new { processId = Environment.ProcessId, result = "mutex_busy" });
                return LockDenied;
            }

            try
            {
                var settings = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable)
                    ?? throw new InvalidOperationException("The owned fixture did not supply a SQL connection."));
                if (settings.Server != "127.0.0.1" || settings.Pooling || string.IsNullOrEmpty(settings.Database))
                {
                    throw new InvalidOperationException("The owner process requires an isolated loopback fixture.");
                }

                using var connection = new MySqlConnection(settings.ConnectionString);
                connection.Open();
                if (command.StartsWith("commit-", StringComparison.Ordinal))
                {
                    return FederationCommitOwnerProcess.Run(connection, command);
                }

                if (command is "guard" or "guard-reopen")
                {
                    return FederationGuardOwnerProcess.Run(connection, command == "guard-reopen");
                }

                if (command is "worker" or "worker-reopen")
                {
                    return FederationWorkerOwnerProcess.Run(connection, command == "worker-reopen");
                }

                using var checkout = new MySqlCommand("CALL DOLT_CHECKOUT('owner/draft')", connection);
                checkout.ExecuteNonQuery();
                if (command == "edit")
                {
                    BeginEdit(connection);
                }
                else
                {
                    ReadDraft(connection);
                }

                return 0;
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
        catch (IOException error) when ((error.HResult & ushort.MaxValue) == SharingViolation)
        {
            Report(new { processId = Environment.ProcessId, result = "sharing_violation", error.HResult });
            return LockDenied;
        }
    }

    /// <summary>Obtains the named mutex, accepting abandonment only after the OS awarded exclusive acquisition.</summary>
    /// <param name="mutex">The uniquely named fixture mutex.</param>
    /// <returns>Whether this process acquired the mutex.</returns>
    private static bool AcquireMutex(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    /// <summary>Applies one real SQL update inside an open transaction and waits to be terminated by the fixture.</summary>
    /// <param name="connection">The exclusive owner's nonpooled connection.</param>
    private static void BeginEdit(MySqlConnection connection)
    {
        using var begin = new MySqlCommand("START TRANSACTION", connection);
        begin.ExecuteNonQuery();
        using var edit = new MySqlCommand("UPDATE todos SET title='uncommitted-owner-edit' WHERE id='T2'", connection);
        var rows = edit.ExecuteNonQuery();
        using var inspection = new MySqlCommand("SELECT title FROM todos WHERE id='T2'", connection);
        Report(new { processId = Environment.ProcessId, result = "held", fileHandle = true, mutex = true,
            begin = begin.CommandText, edit = edit.CommandText, query = inspection.CommandText, rows, title = inspection.ExecuteScalar() });
        _ = Console.ReadLine();
    }

    /// <summary>Reads the surviving unpublished history, committed root, dirty working set, and row value.</summary>
    /// <param name="connection">The restarted owner's exclusive nonpooled connection.</param>
    private static void ReadDraft(MySqlConnection connection)
    {
        using var query = new MySqlCommand("SELECT HASHOF('HEAD'), DOLT_HASHOF_DB('STAGED'), DOLT_HASHOF_DB('WORKING'), title FROM todos WHERE id='T2'", connection);
        using var result = query.ExecuteReader();
        if (!result.Read())
        {
            throw new InvalidOperationException("The reopened owner has no fixture row.");
        }

        Report(new { processId = Environment.ProcessId, result = "reopened", fileHandle = true, mutex = true,
            query = query.CommandText, head = result.GetString(0), staged = result.GetString(1),
            working = result.GetString(2), title = result.GetString(3) });
        _ = Console.ReadLine();
    }

    /// <summary>Flushes one boundary observation before the calling fixture steps to the next process.</summary>
    /// <param name="observation">Credential-free evidence for the exact command boundary.</param>
    private static void Report(object observation)
    {
        Console.WriteLine(JsonSerializer.Serialize(observation));
        Console.Out.Flush();
    }
}