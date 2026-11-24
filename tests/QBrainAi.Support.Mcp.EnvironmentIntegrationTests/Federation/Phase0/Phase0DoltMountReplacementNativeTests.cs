using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Binds the mock-validated B1 retention assertions to Docker and SQL on the LAB host.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1; FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Replaces only its two disposable containers. The verified bind-mount data are retained in TestResults.</remarks>
/// <param name="output">The native evidence output included in the Nuke TRX.</param>
[Trait("Category", "Integration")]
[Trait("Platform", "Linux")]
public sealed class Phase0DoltMountReplacementNativeTests(ITestOutputHelper output)
{
    private const string ImageDigest = "sha256:6a2834e5fefc48faaa67d9a5c2708d1476336a5741189da55ae1c3436cf1edc0";
    private const string Image = "dolthub/dolt-sql-server@" + ImageDigest;
    private const string MountTarget = "/var/lib/dolt";
    private const string Database = "qbrain_b1_mount";
    private const int Marker = 4242;

    /// <summary>Replaces the owned container and observes the original committed SQL row and history.</summary>
    [Fact]
    public async Task LabDoltContainerReplacementRetainsFixtureCommit()
    {
        var owner = Guid.NewGuid().ToString("N");
        var label = "qbrain.phase0.b1.mount=" + owner;
        var root = Path.Combine(FindRepositoryRoot(), "TestResults", "task001-b1-mount-" + owner);
        Assert.False(Directory.Exists(root));
        Directory.CreateDirectory(root);
        output.WriteLine($"LAB Task 001 B1 fixture root: {root}");

        var original = await CreateAsync(label, owner + "-original", root);
        Phase0DoltMountWitness originalWitness;
        string head;
        try
        {
            await StartAsync(original);
            await QueryAsync(original, $"CREATE DATABASE {Database}", targetDatabase: null);
            await QueryAsync(original, "CREATE TABLE witness (id INT PRIMARY KEY, marker INT NOT NULL)");
            await QueryAsync(original, $"INSERT INTO witness VALUES (1, {Marker.ToString(CultureInfo.InvariantCulture)})");
            head = SingleValue(await QueryAsync(original,
                "CALL DOLT_COMMIT('-Am', 'Task 001 B1 committed fixture', '--author=QBrain Fixture <fixture@example.invalid>')"));
            originalWitness = await ReadWitnessAsync(original);
        }
        finally
        {
            await RemoveAsync(label, original);
        }

        var originalAbsent = (await DockerAsync("container", "ls", "--all", "--quiet", "--no-trunc", "--filter", "id=" + original))
            .RequireOutput("confirm original container absent").Length == 0;
        Assert.True(originalAbsent);

        var replacement = await CreateAsync(label, owner + "-replacement", root);
        Phase0DoltMountWitness replacementWitness;
        try
        {
            await StartAsync(replacement);
            replacementWitness = await ReadWitnessAsync(replacement);
        }
        finally
        {
            await RemoveAsync(label, replacement);
        }

        var remaining = (await OwnedAsync(label)).Length;
        output.WriteLine(JsonSerializer.Serialize(new
        {
            host = Environment.MachineName, owner, root, originalWitness, replacementWitness,
            committedHead = head, originalAbsent, remaining
        }));
        Phase0DoltMountReplacementContract.AssertRetainedCommit(
            ImageDigest, root, Marker, head, originalWitness, replacementWitness, originalAbsent, remaining);
    }

    /// <summary>Locates the current repository from the test assembly's worktree.</summary>
    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "build.ps1")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Task 001 mount proof requires its own repository worktree.");
    }

    /// <summary>Creates a single Docker instance using only the local digest and run-owned directory.</summary>
    private static async Task<string> CreateAsync(string label, string nameSuffix, string root)
    {
        Assert.Empty(await OwnedAsync(label));
        try
        {
            var result = await DockerAsync(TimeSpan.FromSeconds(60), "container", "create", "--pull", "never", "--platform", "linux/amd64", "--name", "qbrain-b1-dolt-" + nameSuffix,
                "--label", label, "--publish", "127.0.0.1::3306",
                "--mount", $"type=bind,source={root},target={MountTarget}", Image);
            var id = result.RequireOutput("create disposable Dolt");
            Assert.Matches("^[0-9a-f]{64}$", id);
            Assert.Equal(id, Assert.Single(await OwnedAsync(label)));
            return id;
        }
        catch
        {
            await RemoveAsync(label, expectedId: null);
            throw;
        }
    }

    /// <summary>Starts the exact fixture and waits for its SQL query within a finite deadline.</summary>
    private static async Task StartAsync(string id)
    {
        (await DockerAsync("container", "start", id)).RequireOutput("start disposable Dolt");
        var timer = Stopwatch.StartNew();
        DockerResult lastProbe;
        do
        {
            lastProbe = await InvokeSqlAsync(id, "SELECT 1 AS ready", targetDatabase: null);
            if (lastProbe.ExitCode == 0 && SingleValue(lastProbe.Stdout) == "1")
                return;

            await Task.Delay(250);
        } while (timer.Elapsed < TimeSpan.FromSeconds(30));

        var state = await DockerAsync("container", "inspect", "--format", "{{.State.Status}}", id);
        var logs = await DockerAsync("container", "logs", "--tail", "20", id);
        throw new InvalidOperationException(
            $"Dolt did not return SQL readiness within 30 seconds (state: {state.Stdout}). " +
            $"Probe exit {lastProbe.ExitCode}: {lastProbe.Stdout} {lastProbe.Stderr}\n" +
            $"Disposable server logs: {logs.Stdout}\n{logs.Stderr}");
    }

    /// <summary>Reads Docker's actual bind and listener followed by a separate live SQL HEAD and marker query.</summary>
    private static async Task<Phase0DoltMountWitness> ReadWitnessAsync(string id)
    {
        var raw = (await DockerAsync("container", "inspect", "--format",
            "{{json .Id}}{{println}}{{json .Image}}{{println}}{{json .Mounts}}{{println}}{{json .NetworkSettings.Ports}}", id))
            .RequireOutput("inspect disposable Docker identity and mounts");
        var fields = raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, fields.Length);
        var observedId = JsonSerializer.Deserialize<string>(fields[0])!;
        var image = JsonSerializer.Deserialize<string>(fields[1])!;
        using var mounts = JsonDocument.Parse(fields[2]);
        var mount = Assert.Single(mounts.RootElement.EnumerateArray(),
            item => item.GetProperty("Destination").GetString() == MountTarget);
        Assert.Equal("bind", mount.GetProperty("Type").GetString());
        using var ports = JsonDocument.Parse(fields[3]);
        var binding = Assert.Single(ports.RootElement.GetProperty("3306/tcp").EnumerateArray());
        var ip = binding.GetProperty("HostIp").GetString()!;
        var port = int.Parse(binding.GetProperty("HostPort").GetString()!, CultureInfo.InvariantCulture);
        Assert.Equal("127.0.0.1", ip);
        using var client = new TcpClient();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await client.ConnectAsync(ip, port, deadline.Token);
        var head = SingleValue(await QueryAsync(id, "SELECT HASHOF('HEAD') AS head"));
        var marker = int.Parse(SingleValue(await QueryAsync(id, "SELECT marker FROM witness WHERE id = 1")), CultureInfo.InvariantCulture);
        return new(observedId, image, mount.GetProperty("Source").GetString()!,
            mount.GetProperty("Destination").GetString()!, mount.GetProperty("RW").GetBoolean(), ip, port, head, marker);
    }

    /// <summary>Executes SQL using the fixture's local transport and reports deterministic output.</summary>
    private static async Task<string> QueryAsync(string id, string sql, string? targetDatabase = Database) =>
        (await InvokeSqlAsync(id, sql, targetDatabase)).RequireOutput("execute disposable Dolt SQL query");

    /// <summary>Uses Dolt's native client inside the exact container without exporting its local account.</summary>
    private static Task<DockerResult> InvokeSqlAsync(string id, string sql, string? targetDatabase)
    {
        string[] local = ["container", "exec", id, "dolt", "--host", "127.0.0.1", "--port", "3306", "--no-tls"];
        return targetDatabase is null
            ? DockerAsync([.. local, "sql", "-r", "csv", "-q", sql])
            : DockerAsync([.. local, "--use-db", targetDatabase, "sql", "-r", "csv", "-q", sql]);
    }

    /// <summary>Requires a single-column CSV header and exactly one unquoted scalar row.</summary>
    private static string SingleValue(string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.DoesNotContain(',', lines[1]);
        return lines[1];
    }

    /// <summary>Resolves the full container identities with the fresh run's ownership label.</summary>
    private static async Task<string[]> OwnedAsync(string label) =>
        (await DockerAsync("container", "ls", "--all", "--quiet", "--no-trunc", "--filter", "label=" + label))
            .RequireOutput("read Task 001 run label").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Stops and removes only the exact container identified by the run and verifies its absence.</summary>
    private static async Task RemoveAsync(string label, string? expectedId)
    {
        var owned = await OwnedAsync(label);
        if (owned.Length == 0)
            return;

        var id = Assert.Single(owned);
        Assert.Matches("^[0-9a-f]{64}$", id);
        if (expectedId is not null)
            Assert.Equal(expectedId, id);

        (await DockerAsync("container", "rm", "--force", id)).RequireOutput("remove only the verified run-owned fixture");
        Assert.Empty(await OwnedAsync(label));
    }

    /// <summary>Runs a bounded Docker command against the local Unix socket without a shell.</summary>
    private static Task<DockerResult> DockerAsync(params string[] arguments) =>
        DockerAsync(TimeSpan.FromSeconds(12), arguments);

    /// <summary>Runs a Docker operation and bounds process exit and both redirected streams.</summary>
    private static async Task<DockerResult> DockerAsync(TimeSpan timeout, params string[] arguments)
    {
        var command = new ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "--host", "unix:///var/run/docker.sock" }.Concat(arguments))
            command.ArgumentList.Add(argument);

        using var process = Process.Start(command) ?? throw new InvalidOperationException("Could not start Docker.");
        using var deadline = new CancellationTokenSource(timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Docker {arguments[0]} {arguments[1]} or captured output exceeded {timeout.TotalSeconds} seconds.");
        }

        return new(process.ExitCode, (await stdout).Trim(), (await stderr).Trim());
    }

    /// <summary>Holds the exit status and separate output streams from one Docker process.</summary>
    private sealed record DockerResult(int ExitCode, string Stdout, string Stderr)
    {
        /// <summary>Rejects a failed command without emitting its arguments or its environment.</summary>
        internal string RequireOutput(string stage)
        {
            if (ExitCode != 0)
                throw new InvalidOperationException($"Could not {stage} (Docker exit {ExitCode}): {Stderr}");
            return Stdout;
        }
    }
}
