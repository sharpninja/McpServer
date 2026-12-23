using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Dolt.Services.Remotesapi.V1Alpha1;
using Duende.IdentityServer;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Owns a replaceable process for native history or token issuance in the Federation fault fixture.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.
/// The selected component uses the retained stores and its real endpoints. Each child maps only the selected component.</remarks>
internal sealed class Phase8GatewayProcess(Phase8GatewayProcess.Input input, Func<Uri, HttpClient> connectGateway) : IAsyncDisposable
{
    private Process? _child;
    private Task<string>? _output;
    private Task<string>? _error;
    private int _nativeCommits;

    /// <summary>Identifies the private startup mode on the existing integration test executable.</summary>
    internal const string ChildMode = "QBRAIN_PHASE8_GATEWAY_CHILD";

    /// <summary>Transfers the disposable route, certificate, and retained catalog configuration through stdin.</summary>
    internal sealed record Input(string Directory, int Port, byte[] Certificate, FederationOptions Federation,
        Dictionary<string, string?> Configuration, string IdentityConfiguration, string IdentityOperational,
        string ControlConnection, string GateDirectory, string IssuerUri = "https://federation-phase8.test", bool IssuerOnly = false);

    /// <summary>Identifies the token issuance endpoint independently of the hub's other authenticated routes.</summary>
    internal static bool IsIssuerPath(PathString path) => path == "/connect/token";

    /// <summary>Gets the number of successful native commit calls relayed to the gateway child.</summary>
    internal int NativeCommits => Volatile.Read(ref _nativeCommits);

    /// <summary>Gets the private loopback listener used by the owned process.</summary>
    internal Uri Listener => new UriBuilder(input.Federation.HubGatewayOrigin!) { Port = input.Port }.Uri;

    /// <summary>Identifies the native routes that the ordinary hub origin must relay to the child process.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Identity, control, audit and HTTP publication stay on the hub.</remarks>
    internal static bool IsGatewayPath(PathString path) =>
        path.StartsWithSegments("/dolt.services.remotesapi.v1alpha1.ChunkStoreService") ||
        path.StartsWithSegments(FederationNativeRemoteCatalog.ObjectPathPrefix.TrimEnd('/'));

    /// <summary>Relays component requests between the pinned hub origin and the owned loopback process.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Native uploads keep their ordinary hub origin and policy.</remarks>
    internal async Task ForwardAsync(HttpContext context, HttpClient forwarder)
    {
        var request = context.Request;
        var token = context.RequestAborted;
        using var forward = new HttpRequestMessage(new HttpMethod(request.Method),
            new Uri(Listener, request.Path.ToUriComponent() + request.QueryString.ToUriComponent()))
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody is true)
            forward.Content = new StreamContent(request.Body);

        foreach (var header in request.Headers.Where(header => !IsHopHeader(header.Key)))
        {
            if (!forward.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()))
                forward.Content?.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
        }

        HttpResponseMessage result;
        try
        {
            result = await forwarder.SendAsync(forward, HttpCompletionOption.ResponseHeadersRead, token);
        }
        catch (HttpRequestException) when (!token.IsCancellationRequested)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        using (result)
        {
            var response = context.Response;
            response.StatusCode = (int)result.StatusCode;
            foreach (var header in result.Headers.Concat(result.Content.Headers).Where(header => !IsHopHeader(header.Key)))
                response.Headers.Append(header.Key, header.Value.ToArray());

            await result.Content.CopyToAsync(response.Body, token);
            foreach (var trailer in result.TrailingHeaders)
                response.AppendTrailer(trailer.Key, trailer.Value.ToArray());

            if (request.Path.Value?.EndsWith("/Commit", StringComparison.Ordinal) is true &&
                result.TrailingHeaders.TryGetValues("grpc-status", out var statuses) && statuses.Single() == "0")
                Interlocked.Increment(ref _nativeCommits);
        }
    }

    /// <summary>Identifies connection-specific headers that may not be forwarded by the fixture.</summary>
    private static bool IsHopHeader(string header) =>
        header.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
        header.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
        header.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
        header.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
        header.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
        header.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) ||
        header.Equals("Trailer", StringComparison.OrdinalIgnoreCase);

    /// <summary>Launches the actual native gateway and waits for its isolated listener to bind.</summary>
    internal async Task<int> StartAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        var ready = Path.Combine(input.Directory, $"gateway-ready-{Guid.NewGuid():N}");
        var entry = typeof(Phase8.Phase8GatewayReportRestartTests);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = input.Directory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(entry.Assembly.Location);
        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(entry.FullName + "." + nameof(Phase8.Phase8GatewayReportRestartTests.GatewayRestartAtReportReplaysCurrentAndRejectsSupersededClaim));
        start.Environment[ChildMode] = ready;
        var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the owned gateway.");
        _child = child;
        _output = child.StandardOutput.ReadToEndAsync();
        _error = child.StandardError.ReadToEndAsync();
        await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(input).AsMemory(), token);
        child.StandardInput.Close();
        while (!File.Exists(ready) && !child.HasExited)
            await Task.Delay(TimeSpan.FromMilliseconds(50), token);
        Assert.False(child.HasExited, "The gateway child exited before binding its isolated listener.");
        return child.Id;
    }

    /// <summary>Verifies the old process is gone and that the listener is unavailable before replacing it.</summary>
    internal async Task RestartAsync(Metadata authorization, Func<Task> observeUnavailable, CancellationToken cancellationToken,
        Uri? forwardedOrigin = null)
    {
        var origin = forwardedOrigin ?? Listener;
        var child = Assert.IsType<Process>(_child);
        Assert.False(child.HasExited);
        var originalId = child.Id;
        var before = await ReadRootAsync();
        await DisposeAsync();
        var stopped = DateTimeOffset.Now;
        using var probe = new TcpClient(AddressFamily.InterNetwork);
        var unavailable = await Assert.ThrowsAsync<SocketException>(async () =>
            await probe.ConnectAsync(IPAddress.Loopback, input.Port, cancellationToken));
        Assert.Equal(SocketError.ConnectionRefused, unavailable.SocketErrorCode);
        if (forwardedOrigin is not null)
        {
            var forwardedFailure = await Assert.ThrowsAsync<RpcException>(async () => await ReadRootAsync());
            Assert.Equal(StatusCode.Unavailable, forwardedFailure.StatusCode);
        }
        await observeUnavailable();
        var replacementId = await StartAsync(cancellationToken);
        Assert.NotEqual(originalId, replacementId);
        Assert.NotEqual(Environment.ProcessId, replacementId);
        Assert.Equal(before, await ReadRootAsync());
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Federation gateway process {originalId} stopped at {stopped:O}; loopback {input.Port} refused connection. " +
            $"Replacement gateway {replacementId} bound the same port at {DateTimeOffset.Now:O}, " +
            $"with identical authorized public native root {Convert.ToHexString(before.ToByteArray())}.");

        async Task<Google.Protobuf.ByteString> ReadRootAsync()
        {
            Assert.True(origin.IsLoopback);
            using var client = connectGateway(origin);
            using var channel = GrpcChannel.ForAddress(origin, new GrpcChannelOptions { HttpClient = client });
            var history = new ChunkStoreService.ChunkStoreServiceClient(channel);
            using var read = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
                authorization, cancellationToken: cancellationToken);
            var root = (await read.ResponseAsync).RootHash;
            Assert.NotEmpty(root);
            return root;
        }
    }

    /// <summary>Replaces the real token issuer after proving the original path is unreachable and other paths respond.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Both successful grants use the ordinary pinned origin.</remarks>
    internal async Task RestartIssuerAsync(Func<Task<string>> issueGrant, Func<Task> observeUnavailable,
        CancellationToken cancellationToken)
    {
        var child = Assert.IsType<Process>(_child);
        Assert.False(child.HasExited);
        var originalId = child.Id;
        var before = await issueGrant();
        Assert.False(string.IsNullOrEmpty(before), "The original IdentityServer did not issue a grant.");
        await DisposeAsync();
        var stopped = DateTimeOffset.Now;
        using var socket = new TcpClient(AddressFamily.InterNetwork);
        var refused = await Assert.ThrowsAsync<SocketException>(async () =>
            await socket.ConnectAsync(IPAddress.Loopback, input.Port, cancellationToken));
        Assert.Equal(SocketError.ConnectionRefused, refused.SocketErrorCode);
        await observeUnavailable();
        var replacementId = await StartAsync(cancellationToken);
        Assert.NotEqual(originalId, replacementId);
        Assert.NotEqual(Environment.ProcessId, replacementId);
        var after = await issueGrant();
        Assert.False(string.IsNullOrEmpty(after) || StringComparer.Ordinal.Equals(before, after),
            "The replacement IdentityServer did not issue a fresh grant.");
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"IdentityServer process {originalId} stopped at {stopped:O}; loopback {input.Port} refused connection. " +
            $"Replacement IdentityServer {replacementId} issued a fresh grant at {DateTimeOffset.Now:O} through the same pinned hub origin.");
    }

    /// <summary>Stops only the owned subprocess and discards its private diagnostic streams.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_child is not { } child)
            return;

        _child = null;
        using (child)
        {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(_output!, _error!);
        }
    }

    /// <summary>Builds only the real gateway endpoints with the fixture's persisted stores and credential validation.</summary>
    internal static async Task ServeAsync(string ready)
    {
        var token = TestContext.Current.CancellationToken;
        var input = Assert.IsType<Input>(JsonSerializer.Deserialize<Input>(
            Assert.IsType<string>(await Console.In.ReadLineAsync(token))));
        Assert.Equal(Path.GetFullPath(input.Directory), Path.GetDirectoryName(Path.GetFullPath(ready)));
        Assert.InRange(input.Port, 1024, 65535);
        var origin = new Uri(input.Federation.HubGatewayOrigin!);
        Assert.True(origin.IsLoopback);
        // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Schannel needs a user-store key for the listener.
        var storage = OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
        using var certificate = X509CertificateLoader.LoadPkcs12(input.Certificate, null, storage);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(input.Configuration).Build();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, input.Port, endpoint =>
        {
            endpoint.Protocols = HttpProtocols.Http1AndHttp2;
            endpoint.UseHttps(certificate);
        }));
        builder.Services.AddGrpc();
        var identity = builder.Services.AddIdentityServer(issuer =>
        {
            issuer.IssuerUri = input.IssuerUri;
            issuer.EmitStaticAudienceClaim = true;
            issuer.KeyManagement.Enabled = false;
        }).AddSigningCredential(certificate);
        new FederationIdentityStores(new IdentityServerOptions(), input.Federation,
            input.IdentityConfiguration, input.IdentityOperational).AddTo(identity);
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(input.Federation));
        builder.Services.AddSingleton(_ => new FederationNativeRemoteCatalog(input.Federation, configuration));
        builder.Services.AddSingleton(new FederationHubEnrollmentStore(
            McpDatabaseProviderFactory.CreateOptions("sqlite", input.ControlConnection), TimeProvider.System));
        builder.Services.AddScoped<FederationReferenceTokenAdmission>();
        builder.Services.AddSingleton(services => new FederationBranchEditLeaseStore(
            services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, input.GateDirectory));
        await using var app = builder.Build();
        if (input.IssuerOnly)
            app.UseIdentityServer();
        else
            FederationNativeRemoteGateway.Map(app);
        await app.StartAsync(token);
        await File.WriteAllTextAsync(ready, string.Empty, token);
        await app.WaitForShutdownAsync(token);
    }
}
