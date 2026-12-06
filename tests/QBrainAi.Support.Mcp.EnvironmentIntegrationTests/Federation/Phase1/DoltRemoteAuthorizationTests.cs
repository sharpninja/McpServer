using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Dolt.Services.Remotesapi.V1Alpha1;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Exercises the accepted Phase 0 denial and stream response contract over real loopback TLS.</summary>
/// <remarks>2026-12-04: FR-MCP-185 ac-ForeignProjectCloneDenied, ac-RawRemoteCannotBypassPublicationPolicy,
/// ac-RevokedCredentialFailsFetchAndPublish; TR-MCP-FEDERATION-012/013, TEST-MCP-233/234.
/// The disposable private service reads independent native Dolt catalogs. The public gateway has no write path.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationProviders")]
public sealed class DoltRemoteAuthorizationTests(ITestOutputHelper output)
{
    /// <summary>Requires 12 gRPC denials and three HTTP denials with independently unchanged Dolt heads.</summary>
    [Fact]
    public async Task TypedDenialsAndStreamTerminationPreserveProtectedRefs()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var store = new FederationDoltContractStore();
        var publicCatalog = Seed(store, "protected public");
        var foreignCatalog = Seed(store, "protected foreign");
        var initialPublicHead = ReadHead(store, publicCatalog);
        var initialForeignHead = ReadHead(store, foreignCatalog);
        Assert.NotEqual(initialPublicHead, initialForeignHead);

        using var cert = new LoopbackCertificate();
        var privateCredential = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var reference = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var backend = new DoltProtectedReadService(privateCredential, () => ReadHead(store, publicCatalog));
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var gateway = new FixtureState(http, privateCredential, reference);

        await using var backendHost = BuildHost(HttpProtocols.Http2, backend, certificate: null);
        backendHost.MapGrpcService<DoltProtectedReadService>();
        await backendHost.StartAsync(cancellationToken);
        var backendAddress = GetAddress(backendHost);
        using var channel = GrpcChannel.ForAddress(backendAddress,
            new GrpcChannelOptions { HttpHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false } });
        gateway.ConfigureBackend(new ChunkStoreService.ChunkStoreServiceClient(channel), new Uri(backendAddress));

        await using var gatewayHost = BuildHost(HttpProtocols.Http1AndHttp2, gateway, cert.Leaf);
        gatewayHost.MapGrpcService<FixtureGateway>();
        gatewayHost.MapGet("/single_symmetric_key_sealed_request/{**rest}", gateway.ReadObjectAsync);
        await gatewayHost.StartAsync(cancellationToken);
        gateway.Origin = GetAddress(gatewayHost);
        backend.PublicPort = new Uri(gateway.Origin).Port;
        string? wireReceipt = null;
        var exitCode = await WireObserver.RunAsync(gateway.Origin, cert.Root, cert.PublicKeyPin, reference, observed =>
        {
            output.WriteLine(observed);
            wireReceipt = observed;
        });
        Assert.Equal(0, exitCode);
        Assert.NotNull(wireReceipt);
        using var wire = JsonDocument.Parse(wireReceipt);

        var observed = gateway.Observe();
        var foreign = Assert.Single(wire.RootElement.GetProperty("grpc").EnumerateArray(),
            row => row.GetProperty("Name").GetString() == "ForeignFetch");
        var foreignObject = Assert.Single(wire.RootElement.GetProperty("http").EnumerateArray(),
            row => row.GetProperty("Name").GetString() == "UnauthorizedObject");
        FederationLocalExecutionContract.AssertForeignCloneDenied(new CloneObservation(
            Assert.IsType<string>(foreignObject.GetProperty("Code").GetString()),
            foreignObject.GetProperty("HttpStatus").GetInt32(),
            Assert.IsType<string>(foreign.GetProperty("TerminalStatus").GetString()),
            foreign.GetProperty("PayloadsBeforeStatus").GetInt32() + observed.ObjectReads));
        Assert.Equal(16, observed.Introspections);
        Assert.Equal(3, observed.RpcFrames);
        Assert.Equal(0, observed.ObjectReads);
        Assert.Equal(12, observed.Denials);
        Assert.Equal(3, backend.ReadCount);
        AssertStreamHash(wire.RootElement, "ForeignStreamV1", backend.StreamV1Hash);
        AssertStreamHash(wire.RootElement, "ForeignStreamV2", backend.StreamV2Hash);
        Assert.Equal(initialPublicHead, ReadHead(store, publicCatalog));
        Assert.Equal(initialForeignHead, ReadHead(store, foreignCatalog));
        output.WriteLine(JsonSerializer.Serialize(new
        {
            initialPublicHead, initialForeignHead, observed.Introspections, observed.RpcFrames,
            observed.ObjectReads, observed.Denials, backend.ReadCount,
        }));
    }

    /// <summary>Seeds and commits a distinct owned Dolt branch for this run.</summary>
    private static string Seed(FederationDoltContractStore store, string value)
    {
        var catalog = store.Create();
        using var connection = store.OpenDolt(catalog);
        FederationDoltContractStore.Execute(connection, "CREATE TABLE proof (id INT PRIMARY KEY, description VARCHAR(64))");
        FederationDoltContractStore.Execute(connection, "INSERT INTO proof VALUES (1, @p0)", value);
        Phase0Task002BranchProbe.Commit(connection, value);
        return catalog;
    }

    /// <summary>Reads the live native Dolt ref using an independent SQL connection.</summary>
    private static string ReadHead(FederationDoltContractStore store, string catalog)
    {
        using var connection = store.OpenDolt(catalog);
        return Assert.IsType<string>(FederationDoltContractStore.Scalar(connection, "SELECT DOLT_HASHOF('HEAD')"));
    }

    /// <summary>Confirms the client retained the complete response bytes independently observed at the private service.</summary>
    private static void AssertStreamHash(JsonElement receipt, string name, string? hash)
    {
        Assert.NotNull(hash);
        var row = Assert.Single(receipt.GetProperty("grpc").EnumerateArray(), row => row.GetProperty("Name").GetString() == name);
        Assert.Equal(hash, row.GetProperty("PriorResponseHash").GetString());
    }

    /// <summary>Creates one random-port Kestrel host with a loopback-only listener.</summary>
    private static WebApplication BuildHost<T>(HttpProtocols protocol, T state, X509Certificate2? certificate) where T : class
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listener =>
        {
            listener.Protocols = protocol;
            if (certificate is not null)
                listener.UseHttps(certificate);
        }));
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(state);
        return builder.Build();
    }

    /// <summary>Reads a bound loopback address from the started host.</summary>
    private static string GetAddress(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    /// <summary>Owns a short-lived CA, leaf key and pin for exactly one test.</summary>
    private sealed class LoopbackCertificate : IDisposable
    {
        internal LoopbackCertificate()
        {
            using var caKey = RSA.Create(2048);
            var caRequest = new CertificateRequest("CN=QBrain Federation Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));

            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=QBrain Federation Wire Test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));

            using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddHours(1));
            using var issued = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(45),
                RandomNumberGenerator.GetBytes(16));
            using var withKey = issued.CopyWithPrivateKey(key);
            var passphrase = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var pfx = withKey.Export(X509ContentType.Pkcs12, passphrase);
            try
            {
                Leaf = X509CertificateLoader.LoadPkcs12(pfx, passphrase, X509KeyStorageFlags.UserKeySet);
                Root = X509CertificateLoader.LoadCertificate(ca.RawData);
                PublicKeyPin = SHA256.HashData(key.ExportSubjectPublicKeyInfo());
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }

        internal X509Certificate2 Leaf { get; }
        internal X509Certificate2 Root { get; }
        internal byte[] PublicKeyPin { get; }

        /// <inheritdoc />
        public void Dispose()
        {
            Leaf.Dispose();
            Root.Dispose();
        }
    }
}

/// <summary>Implements only the three admitted reads over a private, read-only fixture boundary.</summary>
/// <remarks>2026-12-04: TEST-MCP-233 and TEST-MCP-234. Live SQL supplies the protected read witness.
/// Each response hash is observed independently of the public gateway.</remarks>
internal sealed class DoltProtectedReadService(string credential, Func<string> readProtectedHead) : ChunkStoreService.ChunkStoreServiceBase
{
    private int _readCount;
    internal int ReadCount => Volatile.Read(ref _readCount);
    internal string? StreamV1Hash { get; private set; }
    internal string? StreamV2Hash { get; private set; }

    /// <inheritdoc />
    public override Task<RootResponse> Root(RootRequest request, ServerCallContext context)
    {
        var hash = ReadProtectedWitness(request.RepoPath, context);
        return Task.FromResult(new RootResponse { RootHash = hash });
    }

    /// <inheritdoc />
    public override async Task StreamDownloadLocations(IAsyncStreamReader<GetDownloadLocsRequest> incoming,
        IServerStreamWriter<GetDownloadLocsResponse> outgoing, ServerCallContext context)
    {
        while (await incoming.MoveNext(context.CancellationToken))
        {
            var request = incoming.Current;
            var hash = ReadProtectedWitness(request.RepoPath, context);
            Assert.Equal(hash, Assert.Single(request.ChunkHashes));
            var location = new HttpGetRange { Url = "https://127.0.0.1:" + GatewayPort() + "/single_symmetric_key_sealed_request/proof" };
            var response = new GetDownloadLocsResponse { Locs = { new DownloadLoc { HttpGetRange = location } } };
            StreamV1Hash = Convert.ToHexString(SHA256.HashData(response.ToByteArray()));
            await outgoing.WriteAsync(response, context.CancellationToken);
        }
    }

    /// <inheritdoc />
    public override async Task StreamChunkLocations(IAsyncStreamReader<StreamChunkLocationsRequest> incoming,
        IServerStreamWriter<StreamChunkLocationsResponse> outgoing, ServerCallContext context)
    {
        while (await incoming.MoveNext(context.CancellationToken))
        {
            var request = incoming.Current;
            var hash = ReadProtectedWitness(request.RepoPath, context);
            Assert.Equal(hash, request.ChunkHashes);
            var response = new StreamChunkLocationsResponse
            {
                Locations = { new StreamChunkLocationsResponse.Types.ChunkLocation { Length = (uint)hash.Length } },
            };
            StreamV2Hash = Convert.ToHexString(SHA256.HashData(response.ToByteArray()));
            await outgoing.WriteAsync(response, context.CancellationToken);
        }
    }

    /// <summary>Reads a protected ref over real SQL and returns a deterministic binary read witness.</summary>
    private ByteString ReadProtectedWitness(string repository, ServerCallContext context)
    {
        if (!string.Equals("Bearer " + credential, context.RequestHeaders.GetValue("authorization"), StringComparison.Ordinal)
            || repository != "atlas/public")
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "private_fixture_denied"));
        }

        Interlocked.Increment(ref _readCount);
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(readProtectedHead()));
        return ByteString.CopyFrom(hash, 0, 20);
    }

    /// <summary>Supplies the explicit loopback advertised-origin port set by the public test host.</summary>
    internal int PublicPort { get; set; }

    /// <summary>Builds the private witness URL using only the test-owned listener.</summary>
    private string GatewayPort()
    {
        if (PublicPort < 1024)
            throw new RpcException(new Status(StatusCode.Internal, "fixture_gateway_not_ready"));
        return PublicPort.ToString(CultureInfo.InvariantCulture);
    }
}
