using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using MySqlConnector;

/// <summary>Owns the pinned, disposable SQL fixtures for the federation provider build target.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Image references are from the accepted Phase 0 B1 fixture inventory. Windows can use a configured WSL2 Docker engine.</remarks>
internal sealed class FederationProviderFixtures : IDisposable
{
    private const string RunLabel = "qbrain.federation-provider-run";
    private const string SqliteVersion = "3.53.3";
    // 2026-12-05, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    private const string NativeWindowsDoltIdentity =
        "dolt-windows-amd64@sha256:6738042061e4802f2afcbe35a79b0591fb94891fb1b3e22bff25b8c58abe016a";
    private readonly string _owner = Guid.NewGuid().ToString("N");
    private readonly string _password = "Qb9!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
    private readonly string? _wslDistribution = OperatingSystem.IsWindows()
        ? Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_DOCKER_WSL")
        : null;
    private readonly List<string> _ownedNames = [];
    private Process? _wslLease;

    private static readonly ImagePin[] s_images =
    [
        new("postgresql", "postgres:18.1", "postgres@sha256:1090bc3a8ccfb0b55f78a494d76f8d603434f7e4553543d6e807bc7bd6bbd17f", 5432),
        new("sqlserver", "mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04", "mcr.microsoft.com/mssql/server@sha256:05644dad1266ca3d445d1e8f6d2ebb9a6a03df9a39376e0f7b48917356dca9d9", 1433),
        new("dolt", "dolthub/dolt-sql-server:2.7.4", "dolthub/dolt-sql-server@sha256:6a2834e5fefc48faaa67d9a5c2708d1476336a5741189da55ae1c3436cf1edc0", 3306),
    ];

    /// <summary>Gets evidence for each authenticated health query and resolved immutable fixture identity.</summary>
    internal List<FixtureEvidence> Evidence { get; } = [];

    /// <summary>Gets process-scoped connection settings for the test runner.</summary>
    private Dictionary<string, string> EnvironmentVariables { get; } = new(StringComparer.Ordinal);

    /// <summary>Copies the native runner environment before overlaying the lease's connection settings.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve. Preserve inherited tool and temporary-directory settings when passing owned fixture connections to NUKE.</remarks>
    internal Dictionary<string, string> CreateTestProcessEnvironment()
    {
        // Nuke replaces the child's environment when explicit settings are supplied.
        // Preserve the operating system's temporary-directory and tool-resolution settings.
        var environment = new ProcessStartInfo().Environment
            .Where(variable => variable.Value is not null)
            .ToDictionary(variable => variable.Key, variable => variable.Value!, StringComparer.Ordinal);
        environment.Remove("QBRAIN_FEDERATION_NATIVE_FIXTURE_PASSWORD");
        foreach (var variable in EnvironmentVariables)
            environment[variable.Key] = variable.Value;
        return environment;
    }

    /// <summary>Verifies the SQLite runtime and provisions or binds the pinned provider fixtures.</summary>
    /// <returns>The fixture evidence and connection environment, including any owned containers.</returns>
    /// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// A supplied native Windows lease uses verified loopback endpoints through the same test target.</remarks>
    internal static FederationProviderFixtures Start()
    {
        var fixtures = new FederationProviderFixtures();
        try
        {
            fixtures.ProbeSqlite();
            var nativeReceipt = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_NATIVE_FIXTURE_RECEIPT");
            if (nativeReceipt is not null)
            {
                fixtures.BindNativeWindowsFixtures(nativeReceipt);
                return fixtures;
            }

            fixtures.HoldWslSession();
            var imageIds = s_images.Select(pin => fixtures.VerifyImage(pin)).ToArray();
            for (var index = 0; index < s_images.Length; index++)
                fixtures.StartContainer(s_images[index], imageIds[index]);
            return fixtures;
        }
        catch (Exception failure)
        {
            try
            {
                fixtures.Dispose();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Federation provider fixture preflight and cleanup failed.", failure, cleanup);
            }

            throw;
        }
    }

    /// <summary>Reads an externally owned Windows test lease and binds each verified loopback address.</summary>
    /// <param name="receiptPath">The local non-secret fixture receipt produced by the lease launcher.</param>
    /// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Support the canonical Windows target with a native Dolt process and pinned standalone fixtures forwarded over loopback.</remarks>
    private void BindNativeWindowsFixtures(string receiptPath)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(receiptPath))
            throw new InvalidOperationException("Native fixture evidence requires a fully qualified Windows path.");

        var receipt = JsonSerializer.Deserialize<NativeWindowsFixtureReceipt>(File.ReadAllText(receiptPath))
            ?? throw new InvalidOperationException("The native provider receipt did not contain a lease.");
        ValidateNativeWindowsFixtureEvidence(receipt.Fixtures);
        var password = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_NATIVE_FIXTURE_PASSWORD");
        if (password is null || !Regex.IsMatch(password, @"\AQb9![A-F0-9]{36}\z", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("The native standalone fixture lease lacks its disposable authentication.");

        using var dolt = Process.GetProcessById(receipt.DoltProcessId);
        using var executable = File.OpenRead(dolt.MainModule?.FileName
            ?? throw new InvalidOperationException("The native Dolt process has no executable."));
        var identity = "dolt-windows-amd64@sha256:" + Convert.ToHexStringLower(SHA256.HashData(executable));
        if (identity != NativeWindowsDoltIdentity || dolt.HasExited)
            throw new InvalidOperationException("The running native Dolt executable did not match its pin.");

        foreach (var fixture in receipt.Fixtures)
        {
            var port = fixture.LoopbackPort.GetValueOrDefault();
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).AsTask().GetAwaiter().GetResult();
            if (fixture.Provider == "dolt" && ProbeDolt(port) != fixture.SqlReadiness)
                throw new InvalidOperationException("The native Dolt fixture did not report the pinned engine and readiness.");
            RecordTestAddress(fixture.Provider, port, password);
        }

        Evidence.AddRange(receipt.Fixtures);
    }

    /// <summary>Requires one distinct loopback lease endpoint for each pinned non-SQLite fixture.</summary>
    /// <param name="fixtures">Evidence produced independently of the Windows test process.</param>
    /// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Fail closed on missing, duplicate, unpinned or unhealthy evidence before discovering provider cases.</remarks>
    internal static void ValidateNativeWindowsFixtureEvidence(IReadOnlyList<FixtureEvidence> fixtures)
    {
        if (fixtures is null || fixtures.Count != 3 || fixtures.Any(fixture => fixture is null) ||
            fixtures.Any(fixture => fixture.LoopbackPort is null or < 1024 or > 65535) ||
            fixtures.Select(fixture => fixture.LoopbackPort).Distinct().Count() != fixtures.Count)
            throw new InvalidOperationException("The native provider receipt needs three distinct loopback ports.");

        foreach (var pin in s_images)
        {
            var fixture = fixtures.SingleOrDefault(item => item.Provider == pin.Provider);
            var isDolt = pin.Provider == "dolt";
            if (fixture is null || fixture.Version != (isDolt ? "dolt:2.7.4" : pin.Version) ||
                fixture.Identity != (isDolt ? NativeWindowsDoltIdentity : pin.Reference) ||
                fixture.SqlReadiness != RequiredSqlResult(pin.Provider) ||
                (isDolt ? fixture.ImageId is not null :
                    fixture.ImageId is null || !Regex.IsMatch(fixture.ImageId, @"\Asha256:[a-f0-9]{64}\z", RegexOptions.CultureInvariant)))
                throw new InvalidOperationException($"The native provider receipt does not match the {pin.Provider} fixture pin.");
        }
    }

    /// <summary>Captures native fixture identity while authentication remains in the current process environment.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    private sealed record NativeWindowsFixtureReceipt(FixtureEvidence[] Fixtures, int DoltProcessId);

    /// <summary>Gets the required authenticated version and scalar result for the pinned SQL fixture.</summary>
    /// <param name="provider">Canonical non-SQLite provider key.</param>
    /// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve. The Linux and native Windows fixtures use the same SQL observations.</remarks>
    private static string RequiredSqlResult(string provider) => provider switch
    {
        "postgresql" => "180001|1",
        "sqlserver" => "17.0.5065.9|1",
        _ => "2.7.4|1",
    };

    /// <summary>Closes only containers that still have this lease's exact ownership label.</summary>
    public void Dispose()
    {
        var failures = new List<Exception>();
        foreach (var name in _ownedNames)
        {
            try
            {
                var id = Docker("ps", "--all", "--quiet", "--no-trunc", "--filter", $"name=^/{name}$",
                    "--filter", $"label={RunLabel}={_owner}").Trim();
                if (id.Length > 0)
                {
                    if (id.Contains('\n', StringComparison.Ordinal))
                        throw new InvalidOperationException("The federation fixture name matched multiple owned containers.");
                    Docker("rm", "--force", "--volumes", id);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        try
        {
            ReleaseWslSession();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (failures.Count > 0)
            throw new AggregateException("Could not clean up all owned federation provider fixtures.", failures);
    }

    /// <summary>Keeps a foreground WSL process alive over the whole fixture lifetime.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve. Detached containers stopped after the WSL client disconnected between preflight and test execution. The redirected pipe gives the build process ownership of the foreground session.</remarks>
    private void HoldWslSession()
    {
        if (string.IsNullOrWhiteSpace(_wslDistribution))
            return;

        var start = new ProcessStartInfo("wsl.exe")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "--distribution", _wslDistribution, "--exec", "/usr/bin/cat" })
            start.ArgumentList.Add(argument);
        _wslLease = Process.Start(start) ?? throw new InvalidOperationException("Could not open the WSL fixture session.");
    }

    /// <summary>Closes the owned process input so the WSL foreground session can exit after cleanup.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve. Scope the WSL foreground session to the owned fixture lifetime.</remarks>
    private void ReleaseWslSession()
    {
        using var lease = _wslLease;
        if (lease is null)
            return;

        _wslLease = null;
        lease.StandardInput.Close();
        if (!lease.WaitForExit(5_000))
        {
            lease.Kill(entireProcessTree: true);
            throw new TimeoutException("The WSL fixture session did not close after its input was released.");
        }
        if (lease.ExitCode != 0)
            throw new InvalidOperationException($"The WSL fixture session exited with code {lease.ExitCode}.");
    }

    /// <summary>Executes a real SQLite probe before test discovery and verifies the pinned runtime version.</summary>
    private void ProbeSqlite()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var probe = connection.CreateCommand();
        probe.CommandText = "SELECT sqlite_version() || '|' || (SELECT 1)";
        var version = Convert.ToString(probe.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version != SqliteVersion + "|1")
            throw new InvalidOperationException($"SQLite fixture expected {SqliteVersion}|1 but observed '{version}'.");

        Evidence.Add(new FixtureEvidence("sqlite", "Microsoft.Data.Sqlite/10.0.0", "SQLitePCLRaw.lib.e_sqlite3/" + SqliteVersion,
            null, version, null));
    }

    /// <summary>Requires the immutable descriptor to be available before test discovery.</summary>
    private string VerifyImage(ImagePin pin)
    {
        try
        {
            var fields = Docker("image", "inspect", "--format", "{{.Id}}|{{json .RepoDigests}}", pin.Reference).Trim().Split('|', 2);
            if (fields.Length != 2)
                throw new InvalidOperationException($"Fixture inspect returned incomplete identity for {pin.Provider}.");
            var digests = JsonSerializer.Deserialize<string[]>(fields[1]) ?? [];
            var digest = pin.Reference[pin.Reference.IndexOf('@')..];
            if (!fields[0].StartsWith("sha256:", StringComparison.Ordinal)
                || !digests.Any(item => item.EndsWith(digest, StringComparison.Ordinal)))
                throw new InvalidOperationException($"Fixture image identity did not match {pin.Reference}.");
            return fields[0];
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"Missing or unverifiable federation fixture image for {pin.Provider}: {pin.Reference}.", error);
        }
    }

    /// <summary>Starts and verifies one digest-bound container and publishes its loopback endpoint to child tests.</summary>
    private void StartContainer(ImagePin pin, string imageId)
    {
        var name = $"qbrain-fed-{pin.Provider}-{_owner}";
        var hostNetwork = UsesHostNetwork(pin.Provider, OperatingSystem.IsLinux(), !string.IsNullOrWhiteSpace(_wslDistribution));
        var hostPort = hostNetwork ? GetAvailablePort() : 0;
        var sqlPort = hostNetwork ? hostPort : pin.Port;
        var sqlPortText = sqlPort.ToString(CultureInfo.InvariantCulture);
        var options = new List<string>
        {
            "run", "--detach", "--pull", "never", "--name", name, "--label", $"{RunLabel}={_owner}",
        };
        options.AddRange(hostNetwork ? ["--network", "host"] : ["--publish", "127.0.0.1::" + sqlPortText]);

        if (pin.Provider == "postgresql")
            options.AddRange(["--env", "POSTGRES_PASSWORD"]);
        if (pin.Provider == "sqlserver")
        {
            options.AddRange(["--env", "ACCEPT_EULA=Y", "--env", "MSSQL_PID=Developer", "--env", "MSSQL_SA_PASSWORD"]);
            if (hostNetwork)
                options.AddRange(["--env", "MSSQL_IP_ADDRESS=127.0.0.1", "--env", "MSSQL_TCP_PORT=" + sqlPortText]);
        }

        if (pin.Provider == "dolt")
            options.AddRange(["--entrypoint", "/usr/local/bin/dolt", "--workdir", "/var/lib/dolt"]);

        options.Add(pin.Reference);
        if (hostNetwork && pin.Provider == "postgresql")
            options.AddRange(["postgres", "-c", "port=" + sqlPortText, "-c", "listen_addresses=127.0.0.1"]);
        if (pin.Provider == "dolt")
            options.AddRange(["sql-server", "--host", hostNetwork ? "127.0.0.1" : "0.0.0.0", "--port", sqlPortText]);
        _ownedNames.Add(name);
        var id = Docker(options.ToArray()).Trim();
        var actual = Docker("inspect", "--format", "{{.Image}}", id).Trim();
        if (actual != imageId)
            throw new InvalidOperationException($"Running {pin.Provider} fixture has image {actual}, expected {imageId}.");

        var port = hostNetwork ? hostPort : GetPublishedPort(pin.Provider, id, sqlPortText);
        var readiness = WaitForSql(pin.Provider, id, port, sqlPortText);
        Evidence.Add(new FixtureEvidence(pin.Provider, pin.Version, pin.Reference, imageId, readiness, port));

        RecordTestAddress(pin.Provider, port, _password);
    }

    /// <summary>Publishes the fixture's private address to the selected test process only.</summary>
    /// <param name="provider">The canonical SQL provider key.</param>
    /// <param name="port">The verified host loopback port.</param>
    /// <param name="password">The disposable standalone fixture authentication.</param>
    /// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Both fixture routes publish the same connection environment.</remarks>
    private void RecordTestAddress(string provider, int port, string password)
    {
        switch (provider)
        {
            case "postgresql":
                EnvironmentVariables["MCP_TEST_POSTGRES_CONNECTION"] =
                    FormattableString.Invariant($"Host=127.0.0.1;Port={port};Username=postgres;Password={password};Database=postgres;Pooling=false");
                break;
            case "sqlserver":
                EnvironmentVariables["MCP_TEST_SQLSERVER_CONNECTION"] =
                    FormattableString.Invariant($"Server=127.0.0.1,{port};User ID=sa;Password={password};TrustServerCertificate=True;Pooling=False");
                break;
            case "dolt":
                EnvironmentVariables["QBRAIN_FEDERATION_DOLT_PORT"] = port.ToString(CultureInfo.InvariantCulture);
                break;
        }
    }

    /// <summary>Chooses network mode for one test fixture without changing its authentication boundary.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// A bridge-mapped native Linux connection reaches Dolt from the Docker gateway and cannot use root@localhost.
    /// The host-network lane binds Dolt directly to loopback, as the Windows WSL lane already does.</remarks>
    internal static bool UsesHostNetwork(string provider, bool isNativeLinux, bool isWsl) =>
        isWsl || (isNativeLinux && provider == "dolt");

    /// <summary>Chooses a free port for a fixture that binds directly to the host loopback.</summary>
    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Reads a single native Docker loopback mapping and rejects any other binding shape.</summary>
    private int GetPublishedPort(string provider, string id, string sqlPort)
    {
        var mapped = Docker("port", id, sqlPort + "/tcp").Trim();
        const string loopback = "127.0.0.1:";
        if (!mapped.StartsWith(loopback, StringComparison.Ordinal)
            || !int.TryParse(mapped.AsSpan(loopback.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1024 or > 65535)
        {
            throw new InvalidOperationException($"The {provider} fixture did not get one loopback port.");
        }

        return port;
    }

    /// <summary>Proves authenticated SQL readiness inside the container and reachability from the actual test host.</summary>
    private string WaitForSql(string provider, string id, int port, string sqlPort)
    {
        var readinessBudget = Stopwatch.StartNew();
        Exception? lastError = null;
        while (readinessBudget.Elapsed < TimeSpan.FromMinutes(2))
        {
            try
            {
                var output = provider switch
                {
                    "postgresql" => Docker("exec", "--env", "PGPASSWORD", id, "psql", "--host", "127.0.0.1",
                        "--port", sqlPort, "--username", "postgres", "--dbname", "postgres", "--tuples-only", "--no-align", "--command",
                        "SELECT current_setting('server_version_num') || '|' || (SELECT 1);").Trim(),
                    "sqlserver" => Docker("exec", "--env", "SQLCMDPASSWORD", id, "/opt/mssql-tools18/bin/sqlcmd",
                        "-S", "127.0.0.1," + sqlPort, "-U", "sa", "-C", "-b", "-l", "3", "-h", "-1", "-W", "-Q",
                        "SET NOCOUNT ON; SELECT CONVERT(varchar(32), SERVERPROPERTY('ProductVersion')) + '|1';").Trim(),
                    _ => ProbeDolt(port),
                };
                if (output != RequiredSqlResult(provider))
                    throw new InvalidOperationException($"Unexpected {provider} SQL readiness response: '{output}'.");

                using var tcp = new TcpClient();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                tcp.ConnectAsync("127.0.0.1", port, timeout.Token).AsTask().GetAwaiter().GetResult();
                return output;
            }
            catch (Exception error)
            {
                lastError = error;
                Thread.Sleep(TimeSpan.FromSeconds(1));
            }
        }

        throw new InvalidOperationException($"Unhealthy {provider} federation fixture on loopback port {port}.", lastError);
    }

    /// <summary>Verifies Dolt version and SQL execution from the native test host, without interactive CLI credentials.</summary>
    private static string ProbeDolt(int port)
    {
        var settings = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = checked((uint)port),
            UserID = "root",
            Pooling = false,
            ConnectionTimeout = 3,
            DefaultCommandTimeout = 3,
        };
        using var connection = new MySqlConnection(settings.ConnectionString);
        connection.Open();
        using var command = new MySqlCommand("SELECT CONCAT(DOLT_VERSION(),'|',1)", connection);
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
    }

    /// <summary>Invokes the configured Docker CLI without echoing the ephemeral authentication variables.</summary>
    private string Docker(params string[] arguments)
    {
        var start = new ProcessStartInfo(string.IsNullOrWhiteSpace(_wslDistribution) ? "docker" : "wsl.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        string[] secrets = ["POSTGRES_PASSWORD", "PGPASSWORD", "MSSQL_SA_PASSWORD", "SQLCMDPASSWORD"];
        foreach (var key in secrets)
            start.Environment[key] = _password;
        if (!string.IsNullOrWhiteSpace(_wslDistribution))
        {
            foreach (var argument in new[] { "--distribution", _wslDistribution, "--exec", "/usr/bin/docker" })
                start.ArgumentList.Add(argument);
            start.Environment.TryGetValue("WSLENV", out var previous);
            start.Environment["WSLENV"] = string.Join(':', new[] { previous }.Concat(secrets)
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Docker did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Docker '{arguments[0]}' timed out.");
        }

        if (process.ExitCode != 0)
        {
            var error = stderr.GetAwaiter().GetResult().Replace(_password, "<redacted>", StringComparison.Ordinal).Trim();
            throw new InvalidOperationException($"Docker '{arguments[0]}' exited {process.ExitCode}: {error}");
        }

        return stdout.GetAwaiter().GetResult();
    }

    /// <summary>Describes a Phase 0 B1 version, content-addressed image and private SQL port.</summary>
    private sealed record ImagePin(string Provider, string Version, string Reference, int Port);

    /// <summary>Captures the fixture identity and health without any connection credentials.</summary>
    internal sealed record FixtureEvidence(string Provider, string Version, string Identity, string? ImageId, string SqlReadiness, int? LoopbackPort);
}