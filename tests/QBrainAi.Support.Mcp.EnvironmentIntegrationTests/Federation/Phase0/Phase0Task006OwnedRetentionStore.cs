using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Owns the exact Task001 lifecycle epochs for one disposable Task006 Windows store.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Consumes Task001's private held result and lease.
/// 2026-11-26 B6 checkpoint repair: honor worker attempt history and retain proof of the exact process closing.
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// Retains the native Windows owner behind the shared retention binding.</remarks>
internal sealed class Phase0Task006OwnedRetentionStore : IPhase0Task006RetentionStore
{
    private const string RuntimeHash = "6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A";
    private readonly string checkout;
    private readonly string fixtureRoot;
    private readonly string pwsh;
    private readonly string registry;
    private readonly string lease;
    private readonly string storeRoot;
    private readonly string identity;
    private readonly string originRun;
    private readonly string database;
    private readonly List<JsonElement> evidence = [];
    private Epoch current;
    private Phase0RetentionProcessExit? stoppedExit;

    /// <summary>Validates a freshly confirmed lifecycle epoch in the dedicated physical fixture.</summary>
    /// <param name="checkout">This review experiment's signed source worktree.</param>
    /// <param name="fixtureRoot">Physical E: workspace for the two disposable stores.</param>
    /// <param name="pwsh">Verified ordinary PowerShell 7 executable.</param>
    /// <param name="ownership">Exact public Ready ownership receipt.</param>
    /// <param name="database">Fixed review repository name for this independent side.</param>
    private Phase0Task006OwnedRetentionStore(string checkout, string fixtureRoot, string pwsh, string ownership, string database)
    {
        this.checkout = Path.GetFullPath(checkout);
        this.fixtureRoot = Path.GetFullPath(fixtureRoot);
        this.pwsh = pwsh;
        this.database = database;
        Assert.Matches("^[a-z][a-z0-9_]{0,31}$", database);
        registry = Registry(this.fixtureRoot);
        current = Read(Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(ownership))!));
        Assert.Equal(Path.GetFullPath(ownership), CurrentReceipt(current.Run));
        Assert.Equal("Ready", current.State);
        Assert.Equal(current.Run, current.StoreRun);
        Assert.Empty(current.Predecessor);
        var original = Path.Combine(registry, current.Run);
        storeRoot = Path.Combine(original, "data");
        Assert.Equal(storeRoot, current.StoreRoot);
        identity = current.Identity;
        Assert.False(string.IsNullOrWhiteSpace(identity));
        originRun = current.StoreRun;
        lease = Path.Combine(original, "store.lease");
        Assert.True(File.Exists(lease));
        Assert.True(Directory.Exists(storeRoot));
        VerifyRunning(current);
        Assert.Equal(RuntimeHash, HashFile(current.Image));
    }

    /// <summary>Starts stock SQL through the existing Task001 handoff in a distinct physical test fixture.</summary>
    /// <param name="checkout">Exact signed Task006 source worktree.</param><param name="fixtureRoot">Verified local fixed-drive test workspace.</param>
    /// <param name="pwsh">Ordinary PowerShell 7 binary.</param><param name="database">Synthetic repository name.</param>
    /// <remarks>2026-11-27: TASK-FEDPH0-006, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007, TEST-MCP-228. All receipt and physical-store identity checks apply on the selected fixed drive.</remarks>
    internal static async Task<Phase0Task006OwnedRetentionStore> StartAsync(string checkout, string fixtureRoot, string pwsh, string database)
    {
        var path = Path.GetFullPath(checkout);
        var root = Path.GetFullPath(fixtureRoot);
        var invocation = Guid.NewGuid().ToString("N");
        var receiptPath = Path.GetTempFileName();
        var harness = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string[] common = ["-InvocationId", invocation, "-CallerProcessId", harness];
        var ready = false;
        try
        {
            await InvokeWorkerProcessAsync(pwsh, path, root, "Start", [.. common, "-ResultPath", receiptPath]);
            var tuple = ReadTuple(receiptPath);
            var record = FindPrepared(Registry(root), invocation, tuple, predecessor: "", storeRun: null);
            await InvokeWorkerProcessAsync(pwsh, path, root, "Confirm", [.. common, "-ResultPath", receiptPath]);
            File.Delete(receiptPath);
            Assert.False(File.Exists(receiptPath));
            var store = new Phase0Task006OwnedRetentionStore(path, root, pwsh, record, database);
            Assert.Equal(tuple, (store.current.Pid, store.current.Port));
            ready = true;
            return store;
        }
        finally
        {
            if (!ready)
            {
                try { await InvokeWorkerProcessAsync(pwsh, path, root, "Abandon", common); }
                finally { File.Delete(receiptPath); }
            }
        }
    }

    /// <summary>Verifies that attached offline use holds this store's exclusive live handle.</summary>
    /// <param name="held">Open lease owned by this fixture.</param>
    public void AssertOfflineLease(FileStream held)
    {
        Assert.False(held.SafeFileHandle.IsClosed);
        Assert.Equal(lease, held.Name, ignoreCase: true);
        Assert.Equal(current, Read(current.Run));
        VerifyStopped(current);
    }

    /// <summary>Exact physical database root passed only to a leased offline stock or Go reader.</summary>
    public string Repository => Path.Combine(storeRoot, database);

    /// <summary>Returns the immutable readbacks retained after public and private lifecycle commands.</summary>
    public IReadOnlyList<JsonElement> Evidence => evidence;

    /// <summary>Independently counts any other open sessions on this dedicated owned epoch.</summary>
    public int ObserveOtherSessions()
    {
        if (current.State == "Stopped")
        {
            VerifyStopped(current);
            return 0;
        }
        using var connection = ReadSql();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE ID <> CONNECTION_ID()";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Whether this wrapper currently owns a Ready epoch.</summary>
    public bool IsRunning => current.State == "Ready";

    /// <summary>Opens a fresh independent SQL session on the current verified engine epoch.</summary>
    /// <param name="branch">Optional private branch or an immutable source branch.</param>
    /// <returns>Nonpooled connection owned by the caller.</returns>
    public MySqlConnection ReadSql(string? branch = null)
    {
        VerifyRunning(current);
        var config = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1", Port = (uint)current.Port, UserID = "root", SslMode = MySqlSslMode.Disabled,
            Pooling = false, Database = branch is null ? database : database + "/" + branch, ConnectionTimeout = 5
        };
        var connection = new MySqlConnection(config.ConnectionString);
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

    /// <summary>Stops only the current, independently verified fixture PID by the worker's public Stop operation.</summary>
    public async Task StopAsync()
    {
        var owner = current;
        VerifyRunning(owner);
        using var stopHandle = OpenOwnerForExit(owner);
        var receiptPath = Path.GetTempFileName();
        try
        {
            await RunWorkerAsync("Stop", "-ProcessId", current.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-ResultPath", receiptPath);
            Assert.Equal((current.Pid, current.Port), ReadTuple(receiptPath));
            current = Read(owner.Run);
            stoppedExit = new(owner.Run, owner.Pid, owner.Birth, ReadExitSignal(stopHandle));
            VerifyStopped(current);
        }
        finally
        {
            File.Delete(receiptPath);
        }
    }

    /// <summary>Acquires the original run's pre-created exclusive lease and verifies the last epoch is stopped.</summary>
    /// <returns>Caller-owned lease which must outlive all offline store use.</returns>
    public FileStream LeaseOffline()
    {
        var handle = new FileStream(lease, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var now = Read(current.Run);
            Assert.Equal(current, now);
            VerifyStopped(now);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Creates one fresh epoch over the same physical store and verifies the private result handoff.</summary>
    public async Task ReopenAsync()
    {
        var predecessor = Read(current.Run);
        VerifyStopped(predecessor);
        var predecessorPin = HashFile(CurrentReceipt(predecessor.Run));
        var invocation = Guid.NewGuid().ToString("N");
        var receiptPath = Path.GetTempFileName();
        var harness = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string[] common = ["-InvocationId", invocation, "-CallerProcessId", harness];
        var ready = false;
        try
        {
            await RunWorkerAsync("Restart", [.. common, "-StoppedRunId", predecessor.Run, "-ResultPath", receiptPath]);
            var (pid, port) = ReadTuple(receiptPath);
            var next = FindPrepared(registry, invocation, (pid, port), predecessor.Run, predecessor.StoreRun);
            var nextRun = Path.GetFileName(Path.GetDirectoryName(next)!);
            await RunWorkerAsync("Confirm", [.. common, "-ResultPath", receiptPath]);
            File.Delete(receiptPath);
            Assert.False(File.Exists(receiptPath));
            var published = Read(nextRun);
            Assert.NotEqual(predecessor.Pid, published.Pid);
            Assert.NotEqual(predecessor.Port, published.Port);
            Assert.NotEqual(predecessor.Birth, published.Birth);
            Assert.Equal(pid, published.Pid);
            Assert.Equal(port, published.Port);
            Assert.Equal(predecessor.Run, published.Predecessor);
            Assert.Equal(predecessorPin, published.PredecessorHash, ignoreCase: true);
            Assert.Equal(predecessorPin, HashFile(CurrentReceipt(predecessor.Run)));
            VerifyRunning(published);
            Assert.Equal(RuntimeHash, HashFile(published.Image));
            current = published;
            stoppedExit = null;
            ready = true;
        }
        finally
        {
            if (!ready)
            {
                try { await RunWorkerAsync("Abandon", common); }
                finally { File.Delete(receiptPath); }
            }
        }
    }

    /// <summary>Reads one stamped worker receipt and checks the exact run path before returning its typed fields.</summary>
    private Epoch Read(string run)
    {
        var path = CurrentReceipt(run);
        var record = ReadDocument(path);
        Assert.Equal(2, record.GetProperty("schema").GetInt32());
        Assert.Equal(run, record.GetProperty("runId").GetString());
        Assert.Equal(Path.GetDirectoryName(path), record.GetProperty("root").GetString());
        Assert.Equal(RuntimeHash, record.GetProperty("binarySha256").GetString());
        Assert.True(record.GetProperty("published").GetBoolean());
        evidence.Add(record);
        return new(run, record.GetProperty("state").GetString()!, record.GetProperty("processId").GetInt32(),
            record.GetProperty("port").GetInt32(), record.GetProperty("birth").GetInt64(),
            record.GetProperty("binary").GetString()!, record.GetProperty("storeRunId").GetString()!,
            record.GetProperty("storeRoot").GetString()!, record.GetProperty("storeIdentity").GetString()!,
            record.GetProperty("predecessorRunId").GetString()!,
            record.TryGetProperty("predecessorReceiptSha256", out var predecessor) ? predecessor.GetString() : null);
    }

    /// <summary>Verifies the published process birth, image and actual listener independently of its receipt.</summary>
    private void VerifyRunning(Epoch epoch)
    {
        Assert.Equal("Ready", epoch.State);
        VerifyStable(epoch);
        using var process = Process.GetProcessById(epoch.Pid);
        Assert.False(process.HasExited);
        Assert.Equal(epoch.Birth, process.StartTime.ToUniversalTime().Ticks);
        Assert.Equal(epoch.Image, process.MainModule?.FileName, ignoreCase: true);
        Assert.Contains(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(),
            endpoint => endpoint.Port == epoch.Port && System.Net.IPAddress.IsLoopback(endpoint.Address));
    }

    /// <summary>Checks the closed original process and independently reads current listener absence.</summary>
    private void VerifyStopped(Epoch epoch)
    {
        Assert.Equal("Stopped", epoch.State);
        VerifyStable(epoch);
        var listenerPresent = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(endpoint => endpoint.Port == epoch.Port);
        Phase0RetentionLifecycleAssertions.AssertStopped(epoch.Run, epoch.Pid, epoch.Birth, stoppedExit, listenerPresent);
    }

    /// <summary>Opens a read-only wait handle and pins the exact Ready epoch's creation time before Stop.</summary>
    /// <param name="epoch">The independently verified Ready owner.</param>
    /// <returns>Caller-owned handle for querying and waiting on this process only.</returns>
    private static SafeProcessHandle OpenOwnerForExit(Epoch epoch)
    {
        const uint synchronizeAndQueryLimited = 0x00101000;
        var handle = OpenProcess(synchronizeAndQueryLimited, inheritHandle: false, epoch.Pid);
        try
        {
            if (handle.IsInvalid || !GetProcessTimes(handle, out var creation, out _, out _, out _))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            Assert.Equal(epoch.Birth, DateTime.FromFileTimeUtc(creation).Ticks);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Reads completion of the original process object without reopening an OS PID.</summary>
    /// <param name="handle">The retained original process handle.</param>
    /// <returns>True when the original process has exited.</returns>
    private static bool ReadExitSignal(SafeProcessHandle handle) => WaitForSingleObject(handle, 0) switch
    {
        0 => true, // WAIT_OBJECT_0
        0x102 => false, // WAIT_TIMEOUT
        _ => throw new Win32Exception(Marshal.GetLastPInvokeError())
    };

    /// <summary>Opens the specified process with the requested query and wait rights.</summary>
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int pid);

    /// <summary>Reads Windows FILETIME values directly from the retained process object.</summary>
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    /// <summary>Checks whether the original process object is signaled without waiting for another epoch.</summary>
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    /// <summary>Rejects any store identity change or the previously active unrelated fixture selectors.</summary>
    private void VerifyStable(Epoch epoch)
    {
        Assert.Equal(originRun, epoch.StoreRun);
        Assert.Equal(storeRoot, epoch.StoreRoot);
        Assert.Equal(identity, epoch.Identity);
        Assert.NotEqual(6400, epoch.Pid);
        Assert.NotEqual(53885, epoch.Port);
        Assert.True(Directory.Exists(storeRoot));
        Assert.InRange(epoch.Port, 1024, 65535);
    }

    /// <summary>Invokes only the signed Task001 worker for the exact physical fixture root.</summary>
    private Task<string> RunWorkerAsync(string operation, params string[] arguments) =>
        InvokeWorkerProcessAsync(pwsh, checkout, fixtureRoot, operation, arguments);

    /// <summary>Runs the checkout worker against the separately owned artifact workspace.</summary>
    private static Task<string> InvokeWorkerProcessAsync(string pwsh, string checkout, string fixtureRoot, string operation, params string[] arguments)
    {
        var script = Path.Combine(checkout, "tools", "powershell", "federation", "Invoke-DoltTestInstance.ps1");
        return RunAsync(pwsh, checkout, ["-File", script, "-Operation", operation, "-RepositoryRoot", fixtureRoot, .. arguments]);
    }

    /// <summary>Reads exactly the worker's typed private selector pair.</summary>
    private static (int Pid, int Port) ReadTuple(string resultPath)
    {
        var tuple = ReadDocument(resultPath);
        Assert.Equal(new[] { "port", "processId" }, tuple.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        return (tuple.GetProperty("processId").GetInt32(), tuple.GetProperty("port").GetInt32());
    }

    /// <summary>Checks the one active worker handoff against the independently read private result and ownership chain.</summary>
    /// <param name="registry">Physical fixture registry directory.</param>
    /// <param name="invocation">Exact invocation used in the worker request.</param>
    /// <param name="tuple">Worker's private result selectors.</param>
    /// <param name="predecessor">Expected previously stopped run, or empty for a fresh store.</param>
    /// <param name="storeRun">Original store run when restarting, null for a fresh store.</param>
    /// <returns>Absolute path of the validated Prepared journal.</returns>
    private static string FindPrepared(string registry, string invocation, (int Pid, int Port) tuple,
        string predecessor, string? storeRun)
    {
        var rows = Directory.EnumerateDirectories(registry)
            .Where(folder => Regex.IsMatch(Path.GetFileName(folder), "^[0-9a-f]{32}$"))
            .Select(folder => Path.Combine(folder, "ownership.json")).Where(File.Exists)
            .Select(path =>
            {
                var record = ReadDocument(path);
                return new Phase0RetentionPreparedEpoch(
                    Path.GetFileName(Path.GetDirectoryName(path)!)!, record.GetProperty("runId").GetString()!,
                    record.GetProperty("schema").GetInt32(), record.GetProperty("invocation").GetString()!,
                    record.GetProperty("state").GetString()!, record.GetProperty("published").GetBoolean(),
                    record.GetProperty("processId").GetInt32(), record.GetProperty("port").GetInt32(),
                    record.GetProperty("callerId").GetInt32(), record.GetProperty("storeRunId").GetString()!,
                    record.GetProperty("predecessorRunId").GetString()!);
            });
        var match = Phase0RetentionLifecycleAssertions.SelectPrepared(
            rows, invocation, tuple, Environment.ProcessId, predecessor, storeRun);
        return Path.Combine(registry, match.Run, "ownership.json");
    }

    /// <summary>Locates the worker registry inside the owned, physical fixture workspace.</summary>
    internal static string Registry(string fixtureRoot) => Path.Combine(fixtureRoot, "TestResults", "dolt-test-instances");

    /// <summary>Runs only the exact configured PowerShell script with bounded owned process evidence.</summary>
    private static async Task<string> RunAsync(string pwsh, string checkout, string[] arguments)
    {
        var start = new ProcessStartInfo(pwsh)
        {
            UseShellExecute = false, WorkingDirectory = checkout, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive" }.Concat(arguments)) start.ArgumentList.Add(argument);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not invoke the owned Dolt worker.");
        child.StandardInput.Close();
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try
        {
            await child.WaitForExitAsync(limit.Token);
            var output = await stdout;
            Assert.True(child.ExitCode == 0, (await stderr) + output);
            return output;
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: false);
        }
    }

    /// <summary>Builds a path only for an exact registry-owned run identifier.</summary>
    private string CurrentReceipt(string run)
    {
        Assert.Matches("^[0-9a-f]{32}$", run);
        return Path.Combine(registry, run, "ownership.json");
    }

    /// <summary>Reads a complete native registry receipt into durable evidence.</summary>
    private static JsonElement ReadDocument(string file)
    {
        using var receipt = JsonDocument.Parse(File.ReadAllText(file));
        return receipt.RootElement.Clone();
    }

    /// <summary>Hashes the immutable receipt or stock image bytes.</summary>
    private static string HashFile(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>Typed independently re-read native epoch data.</summary>
    private sealed record Epoch(string Run, string State, int Pid, int Port, long Birth, string Image,
        string StoreRun, string StoreRoot, string Identity, string Predecessor, string? PredecessorHash);
}
