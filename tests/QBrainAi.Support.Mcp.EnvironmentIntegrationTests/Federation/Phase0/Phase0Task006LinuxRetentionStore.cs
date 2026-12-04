using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Owns the ordinary-account stock Dolt processes over one disposable Linux review store.</summary>
/// <remarks>2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Preserves the store's device and inode
/// across exclusive offline intervals and successive native process epochs.</remarks>
internal sealed class Phase0Task006LinuxRetentionStore : IPhase0Task006RetentionStore
{
    private const int Terminate = 15;
    private const int Kill = 9;
    private readonly string root;
    private readonly string stock;
    private readonly string database;
    private readonly string data;
    private readonly string leasePath;
    private readonly string storeIdentity;
    private readonly List<JsonElement> evidence = [];
    private string? repositoryIdentity;
    private Process? child;
    private SafeFileHandle? descriptor;
    private FileStream? onlineLease;
    private Task<string>? stdout;
    private Task<string>? stderr;
    private Epoch? current;
    private string? stoppedProof;

    /// <summary>Creates one new private case directory and pins its physical data root.</summary>
    private Phase0Task006LinuxRetentionStore(string parent, string stock, string database)
    {
        Assert.True(OperatingSystem.IsLinux());
        Assert.NotEqual(0u, GetEffectiveUserId());
        this.stock = stock;
        this.database = database;
        root = Directory.CreateDirectory(Path.Combine(parent, database + "-owner")).FullName;
        data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        leasePath = Path.Combine(root, "store.lease");
        using var created = new FileStream(leasePath, FileMode.CreateNew);
        storeIdentity = PhysicalIdentity(data);
    }

    /// <inheritdoc />
    public string Repository => Path.Combine(data, database);

    /// <inheritdoc />
    public IReadOnlyList<JsonElement> Evidence => evidence;

    /// <inheritdoc />
    public bool IsRunning => child is not null;

    /// <summary>Starts the initial stock engine before the first offline initialization.</summary>
    internal static async Task<Phase0Task006LinuxRetentionStore> StartAsync(string parent, string stock, string database)
    {
        var owner = new Phase0Task006LinuxRetentionStore(parent, stock, database);
        await owner.StartEpochAsync();
        return owner;
    }

    /// <inheritdoc />
    public void AssertOfflineLease(FileStream held)
    {
        Assert.False(held.SafeFileHandle.IsClosed);
        Assert.Equal(leasePath, held.Name);
        VerifyStopped();
    }

    /// <inheritdoc />
    public FileStream LeaseOffline()
    {
        var lease = OpenLease();
        try
        {
            AssertOfflineLease(lease);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public int ObserveOtherSessions()
    {
        if (!IsRunning)
        {
            VerifyStopped();
            return 0;
        }

        using var connection = ReadSql();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE ID <> CONNECTION_ID()";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public MySqlConnection ReadSql(string? branch = null)
    {
        var epoch = Assert.IsType<Epoch>(current);
        VerifyProcess(Assert.IsType<Process>(child), epoch);
        VerifyStore();
        var config = ConnectionConfig(epoch.Port);
        config.Database = branch is null ? database : database + "/" + branch;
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

    /// <inheritdoc />
    public async Task StopAsync()
    {
        var epoch = Assert.IsType<Epoch>(current);
        var process = Assert.IsType<Process>(child);
        try
        {
            VerifyProcess(process, epoch);
            await SignalAndWaitAsync(process);
            Assert.Equal(0, process.ExitCode);
            Assert.False(HasListener(epoch.Port));
            VerifyStore();
            stoppedProof = WriteProof(epoch, "Stopped", process.ExitCode);
        }
        finally
        {
            await DrainAsync();
        }
        VerifyStopped();
    }

    /// <inheritdoc />
    public Task ReopenAsync()
    {
        VerifyStopped();
        return StartEpochAsync();
    }

    /// <summary>Starts one native loopback server and proves its listener and physical-store identities.</summary>
    private async Task StartEpochAsync()
    {
        Assert.Null(child);
        var previous = current;
        var predecessor = stoppedProof;
        var predecessorHash = predecessor is null ? null : HashFile(predecessor);
        onlineLease = OpenLease();
        try
        {
            VerifyStore();
            var run = Guid.NewGuid().ToString("N");
            var epochRoot = Directory.CreateDirectory(Path.Combine(root, run)).FullName;
            var port = AvailablePort(previous?.Port);
            var serverLog = Path.Combine(epochRoot, "server.log");
            var start = new ProcessStartInfo(stock)
            {
                WorkingDirectory = epochRoot,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("DOLT_", StringComparison.Ordinal)
                || name.StartsWith("QBRAIN_PHASE0_", StringComparison.Ordinal)).ToArray())
                start.Environment.Remove(name);
            start.Environment["DOLT_ROOT_PATH"] = root;
            start.Environment["DOLT_DISABLE_VERSION_CHECKS"] = "true";
            start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
            foreach (var token in new[] { "--out-and-err", serverLog, "sql-server", "--host", "127.0.0.1",
                "--port", port.ToString(CultureInfo.InvariantCulture), "--data-dir", data, "--socket", "dolt.sock" })
                start.ArgumentList.Add(token);
            var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the owned Dolt process.");
            child = process;
            var birth = ReadBirth(process.Id);
            var fd = OpenProcessDescriptor(process.Id, 0);
            if (fd < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            descriptor = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
            process.StandardInput.Close();
            stdout = process.StandardOutput.ReadToEndAsync();
            stderr = process.StandardError.ReadToEndAsync();
            var epoch = new Epoch(run, process.Id, port, birth, previous?.Run, predecessorHash, HashFile(stock), epochRoot);
            Assert.NotEqual(previous?.Pid, epoch.Pid);
            Assert.NotEqual(previous?.Port, epoch.Port);
            Assert.NotEqual(previous?.Birth, epoch.Birth);
            VerifyProcess(process, epoch);
            await WaitForListenerAsync(process, epoch, serverLog);
            VerifyProcess(process, epoch);
            VerifyStore();
            if (predecessor is not null) Assert.Equal(predecessorHash, HashFile(predecessor));
            _ = WriteProof(epoch, "Ready", null);
            current = epoch;
            stoppedProof = null;
        }
        catch
        {
            await DrainAsync();
            throw;
        }
    }

    /// <summary>Waits for a SQL query and an independently identified TCP socket owned by this child.</summary>
    private static async Task WaitForListenerAsync(Process process, Epoch epoch, string serverLog)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (!timeout.IsCancellationRequested && !process.HasExited)
        {
            if (OwnsListener(epoch.Pid, epoch.Port))
            {
                using var candidate = new MySqlConnection(ConnectionConfig(epoch.Port).ConnectionString);
                await candidate.OpenAsync(timeout.Token);
                using var query = candidate.CreateCommand();
                query.CommandText = "SELECT 1";
                Assert.Equal(1, Convert.ToInt32(await query.ExecuteScalarAsync(timeout.Token), CultureInfo.InvariantCulture));
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }

        throw new InvalidOperationException("Owned Dolt server failed before the SQL readiness probe: " + serverLog);
    }

    /// <summary>Stops only the child bound to the saved process descriptor and closes every owned resource.</summary>
    private async Task DrainAsync()
    {
        try
        {
            if (child is { } process)
            {
                if (!process.HasExited) await SignalAndWaitAsync(process);
                if (stdout is not null && stderr is not null && current is { } epoch && epoch.Pid == process.Id)
                {
                    await File.WriteAllTextAsync(Path.Combine(epoch.Root, "stdout.log"), await stdout);
                    await File.WriteAllTextAsync(Path.Combine(epoch.Root, "stderr.log"), await stderr);
                }
            }
        }
        finally
        {
            child?.Dispose();
            child = null;
            descriptor?.Dispose();
            descriptor = null;
            onlineLease?.Dispose();
            onlineLease = null;
            stdout = null;
            stderr = null;
        }
    }

    /// <summary>Waits for graceful termination before attempting forced cleanup of the same child.</summary>
    private async Task SignalAndWaitAsync(Process process)
    {
        if (process.HasExited) return;
        if (descriptor is not { } handle)
        {
            process.Kill();
        }
        else if (SendSignal(handle, Terminate, IntPtr.Zero, 0) != 0 && !process.HasExited)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        using var graceful = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            await process.WaitForExitAsync(graceful.Token);
        }
        catch (OperationCanceledException) when (descriptor is { } owned && !process.HasExited)
        {
            if (SendSignal(owned, Kill, IntPtr.Zero, 0) != 0 && !process.HasExited)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            using var forced = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(forced.Token);
            throw new InvalidOperationException("The owned Dolt server required forced cleanup.");
        }
    }

    /// <summary>Independently pins the live image, owner and birth ticks.</summary>
    private void VerifyProcess(Process process, Epoch epoch)
    {
        Assert.False(process.HasExited);
        Assert.Equal(epoch.Birth, ReadBirth(epoch.Pid));
        var proc = FormattableString.Invariant($"/proc/{epoch.Pid}");
        var image = new FileInfo(Path.Combine(proc, "exe")).ResolveLinkTarget(returnFinalTarget: true);
        Assert.Equal(Path.GetFullPath(stock), image?.FullName);
        _ = PhysicalIdentity(proc);
    }

    /// <summary>Proves that neither the engine nor its listener can own the offline store.</summary>
    private void VerifyStopped()
    {
        Assert.Null(child);
        Assert.Null(onlineLease);
        var epoch = Assert.IsType<Epoch>(current);
        Assert.False(HasListener(epoch.Port));
        Assert.True(File.Exists(stoppedProof));
        VerifyStore();
    }

    /// <summary>Pins the data directory and, once initialized, its exact repository directory.</summary>
    private void VerifyStore()
    {
        Assert.Equal(storeIdentity, PhysicalIdentity(data));
        if (repositoryIdentity is null && Directory.Exists(Repository))
            repositoryIdentity = PhysicalIdentity(Repository);
        if (repositoryIdentity is not null)
            Assert.Equal(repositoryIdentity, PhysicalIdentity(Repository));
    }

    /// <summary>Writes one immutable observed epoch record.</summary>
    private string WriteProof(Epoch epoch, string state, int? exit)
    {
        var value = JsonSerializer.SerializeToElement(new
        {
            schema = 2, state, epoch.Run, epoch.Pid, epoch.Port, epoch.Birth, epoch.Predecessor,
            epoch.PredecessorHash, epoch.ImageSha256, image = stock, store = data, storeIdentity,
            repository = Repository, repositoryIdentity, exit, timestamp = DateTime.Now
        });
        var proof = Path.Combine(epoch.Root, state + ".json");
        using var file = new FileStream(proof, FileMode.CreateNew);
        JsonSerializer.Serialize(file, value);
        evidence.Add(value);
        return proof;
    }

    /// <summary>Acquires the same lease for either an online engine or an offline observer.</summary>
    private FileStream OpenLease() => new(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    /// <summary>Builds the nonpooled stock SQL probe for the verified loopback endpoint.</summary>
    private static MySqlConnectionStringBuilder ConnectionConfig(int port) => new()
    {
        Server = "127.0.0.1", Port = (uint)port, UserID = "root", SslMode = MySqlSslMode.Disabled,
        Pooling = false, ConnectionTimeout = 5
    };

    /// <summary>Gets a fresh loopback port distinct from its predecessor.</summary>
    private static int AvailablePort(int? previous)
    {
        using var first = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        var port = ((IPEndPoint)first.LocalEndpoint).Port;
        if (port != previous) return port;
        using var second = new TcpListener(IPAddress.Loopback, 0);
        second.Start();
        return ((IPEndPoint)second.LocalEndpoint).Port;
    }

    /// <summary>Checks whether this exact port has a live TCP listener on the fixture host.</summary>
    private static bool HasListener(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);

    /// <summary>Correlates the announced loopback socket inode to the owned native process descriptors.</summary>
    private static bool OwnsListener(int pid, int port)
    {
        var address = FormattableString.Invariant($"0100007F:{port:X4}");
        var sockets = File.ReadLines("/proc/net/tcp").Skip(1)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(fields => fields[1] == address && fields[3] == "0A")
            .Select(fields => $"socket:[{fields[9]}]").ToHashSet(StringComparer.Ordinal);
        if (sockets.Count != 1) return false;
        var fdRoot = FormattableString.Invariant($"/proc/{pid}/fd");
        return new DirectoryInfo(fdRoot).EnumerateFileSystemInfos().Any(fd => fd.LinkTarget is { } target && sockets.Contains(target));
    }

    /// <summary>Reads Linux process birth ticks from the native process table.</summary>
    private static long ReadBirth(int pid)
    {
        var stat = File.ReadAllText(FormattableString.Invariant($"/proc/{pid}/stat"));
        var fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return long.Parse(fields[19], CultureInfo.InvariantCulture);
    }

    /// <summary>Reads and checks the native device, inode and effective owner tuple.</summary>
    private static string PhysicalIdentity(string path)
    {
        Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), path);
        var start = new ProcessStartInfo("/usr/bin/stat") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in new[] { "--format=%d:%i:%u", "--", path }) start.ArgumentList.Add(arg);
        using var observer = Process.Start(start) ?? throw new InvalidOperationException("Cannot read the physical store identity.");
        var value = observer.StandardOutput.ReadToEnd().Trim();
        Assert.True(observer.WaitForExit(5000));
        Assert.Equal(0, observer.ExitCode);
        Assert.EndsWith(":" + GetEffectiveUserId().ToString(CultureInfo.InvariantCulture), value, StringComparison.Ordinal);
        return value;
    }

    /// <summary>Hashes an original image or predecessor observation without mutating it.</summary>
    private static string HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    /// <summary>Opens a kernel handle tied to a single Linux process lifetime.</summary>
    [DllImport("libc", EntryPoint = "pidfd_open", SetLastError = true)]
    private static extern int OpenProcessDescriptor(int pid, uint flags);

    /// <summary>Signals the lifetime represented by the handle without targeting a recycled PID.</summary>
    [DllImport("libc", EntryPoint = "pidfd_send_signal", SetLastError = true)]
    private static extern int SendSignal(SafeFileHandle process, int signal, IntPtr info, uint flags);

    /// <summary>Reads the kernel's effective user ID for owner verification.</summary>
    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();

    /// <summary>Records the exact native identity and closed predecessor for one launch.</summary>
    private sealed record Epoch(string Run, int Pid, int Port, long Birth, string? Predecessor, string? PredecessorHash,
        string ImageSha256, string Root);
}
