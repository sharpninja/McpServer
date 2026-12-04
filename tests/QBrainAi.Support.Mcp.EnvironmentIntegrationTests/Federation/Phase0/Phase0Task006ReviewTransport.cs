using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs pinned fixture child executables with private process and credential lifetimes.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// Adds native Linux backend and same-user socket transport for the same authenticated review scope.</remarks>
internal sealed class Phase0Task006ReviewTransport : IAsyncDisposable
{
    private readonly string root;
    private readonly string stock;
    private readonly string client;
    private readonly string pwsh;
    private readonly string dotnet;
    private readonly string helper;
    private readonly string runtime;
    private readonly string config;
    private readonly string? brokerDirectory;
    private readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly string reference = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private readonly CancellationTokenSource deadline;
    private readonly List<Process> children = [];
    private readonly List<object> trace = [];
    private Process? gateway;
    private Process? backend;
    private Uri? origin;
    private string? policy;
    private int commandIndex;
    private (string Source, string Remote)? offlineStockGcStores;

    /// <summary>Allocates case-local client state and retains the immutable executable paths.</summary>
    /// <param name="root">New owned case folder.</param><param name="stock">Pinned stock Dolt executable for the fixture host.</param>
    /// <param name="client">Pinned patched credential-capable client.</param><param name="pwsh">Pinned host for the broker.</param>
    /// <param name="dotnet">Dotnet host for typed gateway.</param><param name="helper">Pinned current-user credential broker.</param>
    /// <param name="runtime">Compiled test-only gateway and backend.</param>
    /// <param name="lifecycle">Whether the fixture continues into offline and reopened stock SQL observations.</param>
    internal Phase0Task006ReviewTransport(string root, string stock, string client, string pwsh, string dotnet, string helper,
        string runtime, bool lifecycle = false)
    {
        this.root = root;
        this.stock = stock;
        this.client = client;
        this.pwsh = pwsh;
        this.dotnet = dotnet;
        this.helper = helper;
        this.runtime = runtime;
        deadline = new(TimeSpan.FromMinutes(lifecycle ? 20 : 6));
        config = Path.Combine(root, "client-config");
        var path = Directory.CreateDirectory(Path.Combine(config, ".dolt"));
        File.WriteAllText(Path.Combine(path.FullName, "config_global.json"), "{\"metrics.disabled\":\"true\"}");
        if (OperatingSystem.IsLinux())
        {
            brokerDirectory = Path.Combine("/tmp", "qb3-" + Guid.NewGuid().ToString("N")[..24]);
            Directory.CreateDirectory(brokerDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(brokerDirectory));
        }
    }

    /// <summary>Returns the independently announced TLS loopback endpoint for this run.</summary>
    internal Uri Origin => origin ?? throw new InvalidOperationException("Fixture gateway not started.");

    /// <summary>Starts the typed gateway and pins its ephemeral CA and SPKI for child client commands.</summary>
    internal async Task StartAsync()
    {
        var gatewayRelativePath = OperatingSystem.IsWindows() ? "gateway" : "src/gateway";
        var assembly = Path.Combine(runtime, gatewayRelativePath, "bin/Release/net10.0/NativeLoopbackGateway.dll");
        gateway = Launch(dotnet, root, [assembly, root], input: true);
        await gateway.StandardInput.WriteLineAsync(key);
        await gateway.StandardInput.WriteLineAsync(reference);
        await gateway.StandardInput.FlushAsync();
        var endpoint = await ReadAsync(gateway);
        origin = Loopback(endpoint.GetProperty("origin").GetString()!, Uri.UriSchemeHttps);
        var ca = endpoint.GetProperty("caPath").GetString();
        Assert.Equal(Path.Combine(root, "gateway-ca.pem"), ca);
        var pin = endpoint.GetProperty("pin").GetString();
        Assert.Equal(32, Convert.FromBase64String(pin!).Length);
        policy = Path.Combine(root, "transport-policy.json");
        await File.WriteAllTextAsync(policy, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, gatewayOrigin = Origin.GetLeftPart(UriPartial.Authority), caBundlePath = Forward(ca!),
            spkiSha256Pins = new[] { pin }, helperExecutable = Forward(pwsh),
            helperArguments = new[] { "-NoProfile", "-NonInteractive", "-File", Forward(helper) }
        }), deadline.Token);
        trace.Add(new { phase = "gateway", processId = gateway.Id, origin = Origin });
    }

    /// <summary>Opens only the dedicated case repository at the native backend between stock observer reads.</summary>
    /// <param name="noms">Exact nominated physical store path.</param>
    /// <param name="owner">Original same-store owner, when proceeding through lifecycle verification.</param>
    /// <param name="lease">Open exclusive owner lease covering this backend's full lifetime.</param>
    internal async Task AttachAsync(string noms, IPhase0Task006RetentionStore? owner = null, FileStream? lease = null)
    {
        Assert.Null(backend);
        if (owner is null)
        {
            Assert.Null(lease);
            Assert.StartsWith(root + Path.DirectorySeparatorChar, Path.GetFullPath(noms), StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            owner.AssertOfflineLease(Assert.IsType<FileStream>(lease));
            Assert.Equal(Path.Combine(owner.Repository, ".dolt", "noms"), Path.GetFullPath(noms), ignoreCase: true);
        }
        Assert.True(File.Exists(Path.Combine(noms, "manifest")));
        var executable = OperatingSystem.IsWindows() ? "owned-review-backend.exe" : "owned-review-backend";
        backend = Launch(Path.Combine(runtime, executable), root,
            [noms, Origin.GetLeftPart(UriPartial.Authority)], input: true, dolt: true);
        await TellAsync(backend, key);
        var behind = await ReadAsync(backend);
        var grpc = Loopback(behind.GetProperty("grpc").GetString()!, Uri.UriSchemeHttp);
        var objects = Loopback(behind.GetProperty("object").GetString()!, Uri.UriSchemeHttp);
        await TellAsync(gateway!, "attach", grpc.GetLeftPart(UriPartial.Authority), objects.GetLeftPart(UriPartial.Authority));
        Assert.Equal("ready", await LineAsync(gateway!));
        trace.Add(new { phase = "attach", processId = backend.Id, noms, grpc, objects });
    }

    /// <summary>Stops the backend before allowing the next independent stock-engine reader.</summary>
    internal Task DetachAsync() => DetachAsync(deadline.Token);

    /// <summary>Detaches the owned backend with either the operation or the independent cleanup deadline.</summary>
    private async Task DetachAsync(CancellationToken cancellationToken)
    {
        var owned = backend ?? throw new InvalidOperationException("Fixture backend not attached.");
        await TellAsync(gateway!, "detach");
        Assert.Equal("detached", await LineAsync(gateway!, cancellationToken));
        await TellAsync(owned, "stop");
        var stopped = await ReadAsync(owned, cancellationToken);
        await owned.WaitForExitAsync(cancellationToken);
        Assert.Equal(0, owned.ExitCode);
        trace.Add(new { phase = "detach", processId = owned.Id, stopped });
        backend = null;
    }

    /// <summary>Enables the native journal for GC and post-GC verification on the two retained stores.</summary>
    /// <param name="source">Exact owner-validated source repository path.</param>
    /// <param name="remote">Exact owner-validated remote repository path.</param>
    /// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
    /// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. The transport gateway and backend have exited
    /// before native GC can open their former repositories in the installed journal mode.</remarks>
    internal void BeginOfflineStockGc(string source, string remote)
    {
        Assert.Null(offlineStockGcStores);
        Assert.False(string.Equals(source, remote, StringComparison.OrdinalIgnoreCase));
        Assert.Null(backend);
        Assert.True(gateway is { HasExited: true, ExitCode: 0 });
        offlineStockGcStores = (source, remote);
    }

    /// <summary>Executes one local stock CLI read or disposable setup command for the fixture.</summary>
    /// <param name="store">Case-local repository.</param><param name="arguments">Stock CLI arguments with no credentials.</param>
    /// <returns>Exact stdout from the independent process.</returns>
    internal async Task<string> LocalAsync(string store, params string[] arguments)
    {
        var offlineRetention = offlineStockGcStores is { } retained
            && (string.Equals(store, retained.Source, StringComparison.OrdinalIgnoreCase)
                || string.Equals(store, retained.Remote, StringComparison.OrdinalIgnoreCase));
        using var command = Launch(stock, store, arguments, dolt: true, track: false, offlineRetention: offlineRetention);
        var stdout = command.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderr = command.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await command.WaitForExitAsync(deadline.Token);
            var captured = Safe(await stdout);
            var errors = Safe(await stderr);
            trace.Add(new
            {
                phase = "stock", processId = command.Id, store, arguments, exit = command.ExitCode, captured, errors,
                journalMode = offlineRetention ? "installed-default" : "transport-compatible"
            });
            Assert.True(command.ExitCode == 0, errors);
            return captured.Trim();
        }
        finally
        {
            if (!command.HasExited) command.Kill(entireProcessTree: true);
        }
    }

    /// <summary>Runs exactly one authenticated Dolt transfer with independent gateway/backend readbacks.</summary>
    /// <param name="store">Case-local repository.</param><param name="verb">Push or fetch.</param>
    /// <param name="branch">Exact source head, or null for isolated default discovery.</param>
    /// <returns>Correlated process, admission and backend evidence.</returns>
    internal async Task<Phase0ReviewTransferCommand> TransferAsync(string store, string verb, string? branch)
    {
        Assert.True(verb is "push" or "fetch");
        var owned = backend ?? throw new InvalidOperationException("Fixture backend not attached.");
        var selectedRole = verb == "push" ? Phase0ReviewTransportContract.Writer : Phase0ReviewTransportContract.Reader;
        var credential = verb == "push" ? WriterCredential() : reference;
        var pipeName = brokerDirectory is null
            ? "qbrain-task006-" + Guid.NewGuid().ToString("N")
            : Path.Combine(brokerDirectory, "broker");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(pipeName, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(pipeName));
        }
        var operationId = Path.GetFileName(root) + "/" + ++commandIndex;
        var before = await SnapshotAsync(owned);
        string[] arguments = branch is null ? [verb, "review"]
            : verb == "push" ? [verb, "review", branch]
            : [verb, "review", $"refs/heads/{branch}:refs/remotes/review/{branch}"];
        var child = Launch(client, store, arguments, dolt: true, pipeName: pipeName);
        trace.Add(new { phase = "authenticated-start", operationId, processId = child.Id, store, arguments });
        var stdout = child.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderr = child.StandardError.ReadToEndAsync(deadline.Token);
        var exited = child.WaitForExitAsync(deadline.Token);
        var helpers = 0;
        using var brokerLimit = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        while (!child.HasExited)
        {
            var connected = pipe.WaitForConnectionAsync(brokerLimit.Token);
            if (await Task.WhenAny(exited, connected) == exited)
            {
                await brokerLimit.CancelAsync();
                try { await connected; } catch (OperationCanceledException) { }
                break;
            }
            await connected;
            if (OperatingSystem.IsLinux())
                Assert.Equal(Environment.UserName, pipe.GetImpersonationUserName());
            using var request = new StreamReader(pipe, new UTF8Encoding(false, true), leaveOpen: true);
            using (var value = JsonDocument.Parse(Assert.IsType<string>(await request.ReadLineAsync(deadline.Token))))
            {
                Assert.Single(value.RootElement.EnumerateObject());
                Assert.Equal(Origin.GetLeftPart(UriPartial.Authority), value.RootElement.GetProperty("uri").GetString());
            }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { headers = new Dictionary<string, string[]>
                { ["Proxy-Authorization"] = ["Bearer " + credential] } });
            try
            {
                await pipe.WriteAsync(bytes, deadline.Token);
                await pipe.WriteAsync("\n"u8.ToArray(), deadline.Token);
                await pipe.FlushAsync(deadline.Token);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
            pipe.Disconnect();
            helpers++;
        }

        await exited;
        var after = await SnapshotAsync(owned);
        var gatewayFrames = Count(after.Gateway, "rpcFrames") - Count(before.Gateway, "rpcFrames");
        var backendFrames = Count(after.Backend, "unaryCalls") - Count(before.Backend, "unaryCalls")
            + Count(after.Backend, "streamFrames") - Count(before.Backend, "streamFrames");
        var reader = Count(after.Gateway, "readerAdmissions") - Count(before.Gateway, "readerAdmissions");
        var writer = Count(after.Gateway, "writerAdmissions") - Count(before.Gateway, "writerAdmissions");
        var captured = Safe(await stdout);
        var errors = Safe(await stderr);
        trace.Add(new { phase = "authenticated", operationId, processId = child.Id, store, arguments, helpers,
            gatewayBefore = before.Gateway, gatewayAfter = after.Gateway, backendBefore = before.Backend, backendAfter = after.Backend,
            exit = child.ExitCode, captured, errors });
        Assert.True(child.ExitCode == 0, errors.Length == 0 ? captured : errors);
        Assert.True(helpers > 0);
        Assert.True(verb == "push" ? writer > 0 && reader == 0 : reader > 0 && writer == 0);
        Assert.Equal(Count(before.Gateway, "denials"), Count(after.Gateway, "denials"));
        var observedRole = writer > 0 ? Phase0ReviewTransportContract.Writer : Phase0ReviewTransportContract.Reader;
        Assert.Equal(selectedRole, observedRole);
        return new(verb, branch is null ? "" : "refs/heads/" + branch, store, Origin,
            Phase0ReviewTransportContract.Repository, observedRole, child.Id, child.ExitCode, operationId, gatewayFrames, backendFrames);
    }

    /// <summary>Retains credential-free native command and physical fixture evidence.</summary>
    /// <param name="observed">Independent before/after observations available for this attempt.</param>
    internal async Task WriteReceiptAsync(object? observed)
    {
        var path = Path.Combine(root, "wire-receipt.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { observed, trace },
            new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Stops only child processes started by this fixture and records their exits.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (backend is { HasExited: false }) await DetachAsync(cleanup.Token);
            await StopGatewayAsync(cleanup.Token);
        }
        finally
        {
            foreach (var child in children)
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
                trace.Add(new { phase = "exit", processId = child.Id, exit = child.ExitCode });
                child.Dispose();
            }
            deadline.Dispose();
            if (brokerDirectory is not null) Directory.Delete(brokerDirectory);
        }
    }

    /// <summary>Retires the authenticated endpoint after the round trip, before native same-store reopens.</summary>
    internal async Task StopGatewayAsync(CancellationToken cancellationToken)
    {
        if (gateway is { HasExited: false } front)
        {
            Assert.Null(backend);
            await TellAsync(front, "stop");
            _ = await ReadAsync(front, cancellationToken);
            await front.WaitForExitAsync(cancellationToken);
            Assert.Equal(0, front.ExitCode);
            trace.Add(new { phase = "gateway-stopped", processId = front.Id, exit = front.ExitCode });
        }
    }

    /// <summary>Samples both independently instrumented fixtures after each command exits.</summary>
    private async Task<(JsonElement Gateway, JsonElement Backend)> SnapshotAsync(Process owned)
    {
        await TellAsync(gateway!, "snapshot");
        await TellAsync(owned, "snapshot");
        return (await ReadAsync(gateway!), await ReadAsync(owned));
    }

    /// <summary>Launches one exact executable with a scrubbed test-only environment and explicit argument list.</summary>
    private Process Launch(string executable, string directory, string[] arguments, bool input = false, bool dolt = false,
        bool track = true, string? pipeName = null, bool offlineRetention = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("DOLT_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("QBRAIN_PHASE0_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(name);
        start.Environment["TEMP"] = root;
        start.Environment["TMP"] = root;
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        if (dolt)
        {
            if (OperatingSystem.IsWindows())
                start.Environment["PATH"] = "C:/msys64/mingw64/bin;" + start.Environment["PATH"];
            start.Environment["DOLT_ROOT_PATH"] = config;
            start.Environment["DOLT_DISABLE_VERSION_CHECKS"] = "true";
            start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
            if (!offlineRetention) start.Environment["DOLT_DISABLE_CHUNK_JOURNAL"] = "true";
            Phase0ReviewTransportContract.AssertJournalEnvironment(start.Environment, offlineRetention);
        }
        if (pipeName is not null)
        {
            start.Environment["DOLT_FEDERATION_TRANSPORT_POLICY"] = policy!;
            start.Environment["QBRAIN_PHASE0_TOKEN_PIPE"] = pipeName;
        }
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start an owned fixture child.");
        if (track) children.Add(process);
        if (!input) process.StandardInput.Close();
        return process;
    }

    /// <summary>Sends a command only over the directly owned child's redirected control stream.</summary>
    private static async Task TellAsync(Process child, params string[] lines)
    {
        foreach (var line in lines) await child.StandardInput.WriteLineAsync(line);
        await child.StandardInput.FlushAsync();
    }

    /// <summary>Reads one bounded control frame.</summary>
    private async Task<string> LineAsync(Process child, CancellationToken? cancellationToken = null) =>
        await child.StandardOutput.ReadLineAsync(cancellationToken ?? deadline.Token)
            ?? throw new InvalidOperationException("Fixture control response was missing.");

    /// <summary>Reads an independent typed observation from the child control stream.</summary>
    private async Task<JsonElement> ReadAsync(Process child, CancellationToken? cancellationToken = null)
    {
        using var parsed = JsonDocument.Parse(await LineAsync(child, cancellationToken));
        return parsed.RootElement.Clone();
    }

    /// <summary>Checks the announced endpoint is on the initiating fixture host.</summary>
    private static Uri Loopback(string address, string scheme)
    {
        var uri = new Uri(address);
        Assert.Equal("127.0.0.1", uri.Host);
        Assert.Equal(scheme, uri.Scheme);
        Assert.InRange(uri.Port, 1024, 65535);
        Assert.Equal("/", uri.AbsolutePath);
        Assert.Empty(uri.UserInfo);
        Assert.Empty(uri.Query);
        Assert.Empty(uri.Fragment);
        return uri;
    }

    /// <summary>Derives the pinned Task003 fixture writer credential in memory only.</summary>
    private string WriterCredential() =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("publisher:" + reference)))[..32];

    /// <summary>Fails closed if a child tries to emit temporary authentication material.</summary>
    private string Safe(string text)
    {
        Assert.False(text.Contains(key, StringComparison.Ordinal) || text.Contains(reference, StringComparison.Ordinal)
            || text.Contains(WriterCredential(), StringComparison.Ordinal), "Credential appeared in fixture output.");
        return System.Text.RegularExpressions.Regex.Replace(text, "/single_symmetric_key_sealed_request/[^\\s]+",
            "/single_symmetric_key_sealed_request/[fixture-location-omitted]");
    }

    /// <summary>Reads one native frame counter without inferring it from client exit.</summary>
    private static int Count(JsonElement observation, string name) => observation.GetProperty(name).GetInt32();

    /// <summary>Uses the portable Windows path form required by the pinned transport client.</summary>
    private static string Forward(string path) => path.Replace('\\', '/');
}