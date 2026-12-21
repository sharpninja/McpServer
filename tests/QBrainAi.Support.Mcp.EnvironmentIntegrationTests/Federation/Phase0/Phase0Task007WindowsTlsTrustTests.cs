using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Tests.Federation.Phase8;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Uses an owned TLS listener to observe refusal before any protected request reaches it.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12, FR-MCP-185 ac-UnknownCertificatePinRejected,
/// TR-MCP-FEDERATION-012 and TEST-MCP-233. The remote client is Task003's pinned native R2 executable;
/// the control client is a disposable .NET trust-policy fixture.
/// 2026-12-04: FR-MCP-185 ac-UnknownCertificatePinRejected, TR-MCP-FEDERATION-012, TEST-MCP-233.
/// Binds the same offered pin and SAN cases to the pinned Linux client and current-user socket.
/// 2026-12-20: TASK-FEDPH8-002, TEST-MCP-233. Pin the installed Phase 8 broker runtimes separately from the historical fixtures.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsTlsTrustTests(ITestOutputHelper output)
{
    private const string DoltSha256 = "A14186182672279AAA5DF8E88ADFCCB56922A74B7BF1FFD40CB411D306E59820";
    private const string HelperSha256 = "65CC9BD606C7DE06854B25ABF8C978B7AD077EA31FC11F91192D56FA778C2A72";
    private const string PwshSha256 = "2A6769A3330DC1084D0154BFDE7D164AB750CA7F700F313F9D417C1BE78B2233";
    private const string LinuxDoltSha256 = "17A1414D6887B6691E0D16CF344119FCEE47E050C961073BD1572101D0A75834";
    private const string LinuxHelperSha256 = "E3A065E1938786FF7C9D87A1AEC322BB2EFDFE834EBDC2105DC7868422F7B998";
    private const string LinuxPwshSha256 = "96B64E757C0005892C00793A0B0F1CC55E35AA6797D2BF0667443F2E06C5A9EC";
    private const string Phase8WindowsPwshSha256 = "F2833E07A5A7D59153FFC63DB83BD6B62F6C63FFD8B5B5099A2FEADF6B605336";
    private const string Phase8LinuxPwshSha256 = "879A4DB1AEFB97A15C4E6C350B13EE9520EEB219737361F288FD492B2F4322BA";

    /// <summary>Proves an accepted neighbor and then changes only the permitted pin or the expected SAN.</summary>
    [Theory]
    [InlineData("control", "spki")]
    [InlineData("control", "san")]
    [InlineData("remote", "spki")]
    [InlineData("remote", "san")]
    public async Task RejectsUnapprovedTlsPeerBeforeBearerTransmission(string endpoint, string fault) =>
        _ = await ObserveTlsRefusal(endpoint, fault, phase8: false);

    /// <summary>Captures the actual native refusal and the owned endpoint's HTTP and handshake counters.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
    internal async Task<NativeHistoryTlsContract.Readback> ObserveTlsRefusal(
        string endpoint, string fault, bool phase8)
    {
        Assert.Equal(OperatingSystem.IsWindows() ? "PAYTON-LEGION2" : "LAB-OMARCHY", Environment.MachineName);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var work = Directory.CreateTempSubdirectory("qbrain-task007-tls-").FullName;
        var fixtureValue = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        await using var server = await OwnedTlsListener.Start(timeout.Token);
        using (var healthy = CreateControlClient(server.Root, server.Pin))
            Assert.Equal("ready", await healthy.GetStringAsync(server.Origin, timeout.Token));

        var requests = server.Requests;
        var handshakes = server.Handshakes;
        Assert.Equal(1, requests);
        Assert.Equal(0, server.BearerSends);
        var pin = server.Pin.ToArray();
        var origin = server.Origin;
        if (fault == "spki")
            pin[0] ^= 1;
        else
        {
            var addresses = await Dns.GetHostAddressesAsync("localhost", timeout.Token);
            Assert.NotEmpty(addresses);
            Assert.All(addresses, address => Assert.True(IPAddress.IsLoopback(address)));
            origin = new UriBuilder(origin) { Host = "localhost" }.Uri;
        }

        var error = "";
        if (endpoint == "remote")
            error = await AssertNativeRefusal(work, server.Root, origin, pin, fixtureValue, phase8, timeout.Token);
        else
        {
            using var client = CreateControlClient(server.Root, pin);
            using var request = new HttpRequestMessage(HttpMethod.Get, origin);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fixtureValue);
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request, timeout.Token));
            Assert.Equal(HttpRequestError.SecureConnectionError, failure.HttpRequestError);
        }

        Assert.True(server.Handshakes > handshakes, "The wrong-certificate attempt must reach the owned TLS server.");
        Assert.Equal(requests, server.Requests);
        Assert.Equal(0, server.BearerSends);
        output.WriteLine(JsonSerializer.Serialize(new
        {
            endpoint, fault, origin = origin.AbsoluteUri, tlsAttempts = server.Handshakes - handshakes,
            serverRequestsBefore = requests, serverRequestsAfter = server.Requests, bearerSends = server.BearerSends,
            rootSha256 = Convert.ToHexString(server.Root.GetCertHash(HashAlgorithmName.SHA256)),
            issuedPin = Convert.ToBase64String(server.Pin), allowedPin = Convert.ToBase64String(pin), sans = new[] { "127.0.0.1" }
        }));
        return new(fault, requests, server.Handshakes - handshakes, server.Requests, server.BearerSends, error);
    }

    /// <summary>Uses the frozen CLI, transport policy and current-user broker while retaining only safe diagnostics.</summary>
    /// <remarks>2026-12-21: TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan. Return the observed diagnostic.</remarks>
    private async Task<string> AssertNativeRefusal(string work, X509Certificate2 root, Uri origin, byte[] pin,
        string fixtureValue, bool phase8, CancellationToken cancellation)
    {
        var windows = OperatingSystem.IsWindows();
        var doltHash = windows ? DoltSha256 : LinuxDoltSha256;
        var pwshHash = phase8 || Environment.GetEnvironmentVariable("QBRAIN_PHASE8_NATIVE_TLS") == "1"
            ? windows ? Phase8WindowsPwshSha256 : Phase8LinuxPwshSha256
            : windows ? PwshSha256 : LinuxPwshSha256;
        var helperHash = windows ? HelperSha256 : LinuxHelperSha256;
        var dolt = PinnedFile("QBRAIN_PHASE0_TASK007_TLS_DOLT", doltHash);
        var pwsh = PinnedFile("QBRAIN_PHASE0_TASK007_TLS_PWSH", pwshHash);
        var helper = PinnedFile("QBRAIN_PHASE0_TASK007_TLS_HELPER", helperHash);
        var config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
        var repository = Directory.CreateDirectory(Path.Combine(work, "repository")).FullName;
        var pem = Path.Combine(work, "ca.pem");
        await File.WriteAllTextAsync(pem, root.ExportCertificatePem(), cancellation);
        var policy = Path.Combine(work, "policy.json");
        var document = new
        {
            schemaVersion = 1,
            gatewayOrigin = origin.GetLeftPart(UriPartial.Authority),
            caBundlePath = ForwardPath(pem),
            spkiSha256Pins = new[] { Convert.ToBase64String(pin) },
            helperExecutable = ForwardPath(pwsh),
            helperArguments = new[] { "-NoProfile", "-NonInteractive", "-File", ForwardPath(helper) }
        };
        await File.WriteAllTextAsync(policy, JsonSerializer.Serialize(document), cancellation);
        var initialized = await RunDolt(dolt, repository, config, cancellation,
            ["init", "--name", "Phase0 Fixture", "--email", "fixture@example.invalid"]);
        Assert.Equal(0, initialized.ExitCode);
        var remote = new Uri(origin, "/atlas/public").AbsoluteUri;
        var remoteAdded = await RunDolt(dolt, repository, config, cancellation, ["remote", "add", "owned", remote]);
        Assert.Equal(0, remoteAdded.ExitCode);

        var unique = Guid.NewGuid().ToString("N");
        var brokerRoot = OperatingSystem.IsLinux() ? Path.Combine("/tmp", "qb3-" + unique[..24]) : null;
        var pipeName = brokerRoot is null ? "qbrain-task007-tls-" + unique : Path.Combine(brokerRoot, "broker");
        NativeOutput result;
        bool helperConnected;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var permissions = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                Directory.CreateDirectory(brokerRoot!, permissions);
                Assert.Equal(permissions, File.GetUnixFileMode(brokerRoot!));
            }

            using var broker = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            if (OperatingSystem.IsLinux())
            {
                const UnixFileMode permissions = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                File.SetUnixFileMode(pipeName, permissions);
                Assert.Equal(permissions, File.GetUnixFileMode(pipeName));
            }

            using var brokerStop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var observedBroker = ObserveBroker(broker, document.gatewayOrigin, fixtureValue, brokerStop.Token);
            try
            {
                result = await RunDolt(dolt, repository, config, cancellation, ["fetch", "owned", "main"], policy, pipeName);
            }
            finally
            {
                await brokerStop.CancelAsync();
                helperConnected = await observedBroker;
            }
        }
        finally
        {
            if (brokerRoot is not null && Directory.Exists(brokerRoot)) Directory.Delete(brokerRoot);
        }
        Assert.False(result.Out.Contains(fixtureValue, StringComparison.Ordinal) || result.Error.Contains(fixtureValue, StringComparison.Ordinal),
            "The fixture bearer appeared in captured native CLI output.");
        output.WriteLine(JsonSerializer.Serialize(new { executable = doltHash, helper = helperHash, pwsh = pwshHash,
            result.ExitCode, helperConnected, stdout = result.Out, stderr = result.Error }));
        Assert.NotEqual(0, result.ExitCode);
        var diagnostic = System.Text.RegularExpressions.Regex.Match(result.Out + result.Error, @"\btls_peer_untrusted\b");
        Assert.True(diagnostic.Success, "The native client must report its certificate refusal.");
        return diagnostic.Value;
    }

    /// <summary>Uses the selected CA and expected hostname, then verifies the exact permitted leaf public key.</summary>
    private static HttpClient CreateControlClient(X509Certificate2 root, byte[] pin)
    {
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (certificate is not X509Certificate2 leaf || (errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
                return false;

            using var trust = new X509Chain();
            trust.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            trust.ChainPolicy.CustomTrustStore.Add(root);
            trust.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            trust.ChainPolicy.DisableCertificateDownloads = true;
            trust.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
            using var key = leaf.GetRSAPublicKey();
            return key is not null && trust.Build(leaf) &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(key.ExportSubjectPublicKeyInfo()), pin);
        };
        return new HttpClient(handler);
    }

    /// <summary>Only answers the owned helper if it reaches the run-specific current-user broker.</summary>
    private static async Task<bool> ObserveBroker(NamedPipeServerStream broker, string origin, string fixtureValue,
        CancellationToken cancellation)
    {
        try
        {
            await broker.WaitForConnectionAsync(cancellation);
            if (OperatingSystem.IsLinux())
                Assert.Equal(Environment.UserName, broker.GetImpersonationUserName());
            using var reader = new StreamReader(broker, leaveOpen: true);
            using var writer = new StreamWriter(broker, leaveOpen: true);
            var line = await reader.ReadLineAsync(cancellation);
            Assert.NotNull(line);
            using var request = JsonDocument.Parse(line);
            Assert.Equal(origin, request.RootElement.GetProperty("uri").GetString());
            var response = new { headers = new Dictionary<string, string[]> { ["Proxy-Authorization"] = ["Bearer " + fixtureValue] } };
            await writer.WriteLineAsync(JsonSerializer.Serialize(response).AsMemory(), cancellation);
            await writer.FlushAsync(cancellation);
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return broker.IsConnected;
        }
    }

    /// <summary>Starts only the run-owned native CLI with bounded time, local configuration and no inherited federation options.</summary>
    private static async Task<NativeOutput> RunDolt(string executable, string repository, string config,
        CancellationToken cancellation, string[] arguments, string? policy = null, string? broker = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = repository, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        foreach (var key in start.Environment.Keys.Where(candidate => candidate.StartsWith("DOLT_", StringComparison.OrdinalIgnoreCase)
                     || candidate.StartsWith("QBRAIN_PHASE0_", StringComparison.OrdinalIgnoreCase)
                     || candidate.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        if (OperatingSystem.IsWindows())
            start.Environment["PATH"] = "C:/msys64/mingw64/bin;" + start.Environment["PATH"];
        start.Environment["DOLT_ROOT_PATH"] = ForwardPath(config);
        start.Environment["DOLT_DISABLE_VERSION_CHECKS"] = "true";
        start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
        if (policy is not null && broker is not null)
        {
            start.Environment["DOLT_FEDERATION_TRANSPORT_POLICY"] = ForwardPath(policy);
            start.Environment["QBRAIN_PHASE0_TOKEN_PIPE"] = broker;
        }

        using var process = Process.Start(start);
        Assert.NotNull(process);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            await process.WaitForExitAsync(cancellation);
            return new(process.ExitCode, await stdout, await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    /// <summary>Reads only an exact pinned absolute runtime input.</summary>
    private static string PinnedFile(string variable, string expected)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        Assert.False(string.IsNullOrWhiteSpace(path));
        Assert.True(Path.IsPathFullyQualified(path));
        using var file = File.OpenRead(path);
        Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(file)));
        return path;
    }

    /// <summary>Canonicalizes paths for the original cross-language native transport policy.</summary>
    private static string ForwardPath(string path) => path.Replace('\\', '/');

    /// <summary>Captures the native CLI process result prior to scanning/redaction.</summary>
    private sealed record NativeOutput(int ExitCode, string Out, string Error);

    /// <summary>Run-owned same-CA, single IP-SAN HTTPS server with independently counted TLS and HTTP observations.</summary>
    private sealed class OwnedTlsListener(WebApplication app, X509Certificate2 root, X509Certificate2 leaf, byte[] pin) : IAsyncDisposable
    {
        private int handshakes;
        private int requests;
        private int bearerSends;

        /// <summary>Public self-issued trust root held in the fixture only.</summary>
        internal X509Certificate2 Root { get; } = root;

        /// <summary>SHA-256 of the issued server SPKI.</summary>
        internal byte[] Pin { get; } = pin;

        /// <summary>Exact owned IPv4 origin carrying the certificate's sole IP SAN.</summary>
        internal Uri Origin => new(Assert.Single(app.Urls));

        /// <summary>Server-side TLS handshakes observed before request decoding.</summary>
        internal int Handshakes => Volatile.Read(ref handshakes);

        /// <summary>Actual HTTP requests observed by the native server runtime.</summary>
        internal int Requests => Volatile.Read(ref requests);

        /// <summary>Requests carrying either authorization header, with values never retained.</summary>
        internal int BearerSends => Volatile.Read(ref bearerSends);

        /// <summary>Issues a short-lived local certificate and binds the server to a new loopback port.</summary>
        /// <remarks>Server key loading follows the retained Task003 R2 NativeLoopbackGateway fixture.</remarks>
        internal static async Task<OwnedTlsListener> Start(CancellationToken cancellation)
        {
            using var caKey = RSA.Create(2048);
            var caRequest = new CertificateRequest("CN=Task007 Disposable CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            var now = DateTimeOffset.UtcNow;
            using var authority = caRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
            using var leafKey = RSA.Create(2048);
            var request = new CertificateRequest("CN=Task007 Disposable Gateway", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
            using var issued = request.Create(authority, now.AddMinutes(-1), now.AddMinutes(45), RandomNumberGenerator.GetBytes(16));
            using var withKey = issued.CopyWithPrivateKey(leafKey);
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var pfx = withKey.Export(X509ContentType.Pkcs12, password);
            OwnedTlsListener? instance = null;
            try
            {
                var publicRoot = X509Certificate2.CreateFromPem(authority.ExportCertificatePem());
                var serverLeaf = X509CertificateLoader.LoadPkcs12(pfx, password, X509KeyStorageFlags.UserKeySet);
                var builder = WebApplication.CreateSlimBuilder();
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listener =>
                {
                    listener.Protocols = HttpProtocols.Http1AndHttp2;
                    listener.UseHttps(https =>
                    {
                        https.ServerCertificate = serverLeaf;
                        https.OnAuthenticate = (_, _) => Interlocked.Increment(ref instance!.handshakes);
                    });
                }));
                var app = builder.Build();
                instance = new(app, publicRoot, serverLeaf, SHA256.HashData(leafKey.ExportSubjectPublicKeyInfo()));
                app.Run(instance.Observe);
                await app.StartAsync(cancellation);
                Assert.Equal("127.0.0.1", instance.Origin.Host);
                return instance;
            }
            catch
            {
                if (instance is not null)
                    await instance.DisposeAsync();
                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }

        /// <summary>Counts sensitive header presence without retaining its text or serving private content.</summary>
        private Task Observe(HttpContext context)
        {
            Interlocked.Increment(ref requests);
            if (context.Request.Headers.ContainsKey("Authorization") || context.Request.Headers.ContainsKey("Proxy-Authorization"))
                Interlocked.Increment(ref bearerSends);
            return context.Response.WriteAsync("ready");
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            try
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
            finally
            {
                Root.Dispose();
                leaf.Dispose();
            }
        }
    }
}
