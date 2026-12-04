using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dolt.Services.Remotesapi.V1Alpha1;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Derives invocation-scoped fixture identities from a secret passed only through stdin.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003, TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
internal static class FixtureCredentials
{
    public static string ForRole(string reference, string role) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(role + ":" + reference)))[..32];
}

/// <summary>Observes real HTTP/2 status, native gRPC terminal metadata, and response ordering without emitting credentials.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003; FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy,
/// ac-ForeignProjectCloneDenied, ac-RevokedCredentialFailsFetchAndPublish; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal static class WireObserver
{
    private sealed record HttpObservation(string Name, int HttpStatus, string Code, bool Passed);

    private sealed record Observation(string Name, int HttpStatus, string HttpVersion, int RawGrpcStatus,
        string TerminalStatus, string Code, bool TrailersOnly, int PayloadsBeforeStatus, string? PriorResponseHash, bool Passed);

    internal static async Task<int> RunAsync(string origin, X509Certificate2 rootCa, byte[] expectedPin, string reference, Action<string> output)
    {
        if (reference?.Length != 32 || !Uri.TryCreate(origin, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != "https" || endpoint.Host != "127.0.0.1" || endpoint.Port < 1024 ||
            endpoint.AbsolutePath != "/" || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 ||
            endpoint.Fragment.Length != 0)
            return 2;
        using var transport = new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, peer, _, errors) =>
            {
                if (peer is null || (errors & (SslPolicyErrors.RemoteCertificateNameMismatch |
                    SslPolicyErrors.RemoteCertificateNotAvailable)) != 0)
                    return false;
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(rootCa);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.DisableCertificateDownloads = true;
                using var key = peer.GetRSAPublicKey();
                return key is not null && chain.Build(peer) && CryptographicOperations.FixedTimeEquals(
                    SHA256.HashData(key.ExportSubjectPublicKeyInfo()), expectedPin);
            }
        };
        using var wire = new LastResponseHandler(transport);
        using var channel = GrpcChannel.ForAddress(endpoint, new GrpcChannelOptions { HttpHandler = wire });
        var api = new ChunkStoreService.ChunkStoreServiceClient(channel);
        var publisher = FixtureCredentials.ForRole(reference, "publisher");
        var unavailable = FixtureCredentials.ForRole(reference, "unavailable");
        var revoked = FixtureCredentials.ForRole(reference, "revoked");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = cts.Token;
        var results = new List<Observation>();
        var publicRoot = new RootRequest { RepoPath = "atlas/public" };

        await Denied("RevokedFetch", StatusCode.Unauthenticated, "invalid_token",
            async () => await api.RootAsync(publicRoot, Header(revoked), cancellationToken: token));
        await Denied("IdentityUnavailableFetch", StatusCode.Unavailable, "identity_unavailable",
            async () => await api.RootAsync(publicRoot, Header(unavailable), cancellationToken: token));
        var publicCommit = new CommitRequest { RepoPath = "atlas/public" };
        await Denied("ReadOnlyRawPush", StatusCode.PermissionDenied, "unauthorized_project",
            async () => await api.CommitAsync(publicCommit, Header(reference), cancellationToken: token));
        await Denied("PublisherRawPush", StatusCode.FailedPrecondition, "publication_required",
            async () => await api.CommitAsync(publicCommit, Header(publisher), cancellationToken: token));
        await Denied("RevokedPublish", StatusCode.Unauthenticated, "invalid_token",
            async () => await api.CommitAsync(publicCommit, Header(revoked), cancellationToken: token));
        await Denied("IdentityUnavailablePublish", StatusCode.Unavailable, "identity_unavailable",
            async () => await api.CommitAsync(publicCommit, Header(unavailable), cancellationToken: token));
        await Denied("ForeignFetch", StatusCode.PermissionDenied, "unauthorized_project",
            async () => await api.RootAsync(new RootRequest { RepoPath = "secret/public" }, Header(reference), cancellationToken: token));
        await Denied("MixedRepositorySelector", StatusCode.PermissionDenied, "unauthorized_project",
            async () => await api.RootAsync(new RootRequest
            {
                RepoPath = "atlas/public", RepoId = new RepoId { Org = "secret", RepoName = "public" }
            }, Header(reference), cancellationToken: token));
        var duplicated = Header(reference);
        duplicated.Add("proxy-authorization", "Bearer " + reference);
        await Denied("DuplicateNativeCredentials", StatusCode.Unauthenticated, "invalid_token",
            async () => await api.RootAsync(publicRoot, duplicated, cancellationToken: token));
        var mixed = Header(reference);
        mixed.Add("authorization", "Bearer " + reference);
        await Denied("MixedNativeCredentials", StatusCode.Unauthenticated, "invalid_token",
            async () => await api.RootAsync(publicRoot, mixed, cancellationToken: token));
        var root = await api.RootAsync(publicRoot, Header(reference), cancellationToken: token);
        if (root.RootHash.Length != 20) return 2;

        using (var stream = api.StreamDownloadLocations(Header(reference), cancellationToken: token))
        {
            var allowed = new GetDownloadLocsRequest { RepoPath = "atlas/public" };
            allowed.ChunkHashes.Add(root.RootHash);
            var forbidden = new GetDownloadLocsRequest { RepoPath = "secret/public" };
            forbidden.ChunkHashes.Add(root.RootHash);
            await LaterDenied("ForeignStreamV1", stream, allowed, forbidden, response => response.Locs.Count > 0);
        }
        using (var stream = api.StreamChunkLocations(Header(reference), cancellationToken: token))
        {
            var allowed = new StreamChunkLocationsRequest { RepoPath = "atlas/public", ChunkHashes = root.RootHash };
            var forbidden = new StreamChunkLocationsRequest { RepoPath = "secret/public", ChunkHashes = root.RootHash };
            await LaterDenied("ForeignStreamV2", stream, allowed, forbidden, response => response.Locations.Count > 0);
        }

        using var http = new HttpClient(transport, disposeHandler: false);
        var httpResults = await Task.WhenAll(
            HttpDenial("RevokedObject", revoked, 401, "invalid_token"),
            HttpDenial("IdentityUnavailableObject", unavailable, 503, "identity_unavailable"),
            HttpDenial("UnauthorizedObject", reference, 403, "unauthorized_project"));
        var passed = results.Count == 12 && httpResults.Length == 3
            && results.All(result => result.Passed) && httpResults.All(result => result.Passed);
        output(JsonSerializer.Serialize(new { passed, grpc = results, http = httpResults }));
        return passed ? 0 : 1;

        async Task Denied(string name, StatusCode expectedStatus, string expectedCode, Func<Task> invoke)
        {
            wire.Last = null;
            RpcException? error = null;
            var payloads = 0;
            try { await invoke(); payloads = 1; }
            catch (RpcException failure) { error = failure; }
            results.Add(Record(name, wire.Last, error, payloads, null, expectedStatus, expectedCode, trailersOnly: true));
        }

        async Task LaterDenied<TRequest, TResponse>(string name, AsyncDuplexStreamingCall<TRequest,TResponse> stream,
            TRequest allowed, TRequest forbidden, Func<TResponse,bool> isIntact)
            where TResponse : IMessage
        {
            RpcException? error = null;
            string? firstHash = null;
            var payloads = 0;
            try
            {
                await stream.RequestStream.WriteAsync(allowed, token);
                if (await stream.ResponseStream.MoveNext(token))
                {
                    var first = stream.ResponseStream.Current;
                    payloads++;
                    if (isIntact(first)) firstHash = Convert.ToHexString(SHA256.HashData(first.ToByteArray()));
                    await stream.RequestStream.WriteAsync(forbidden, token);
                    await stream.RequestStream.CompleteAsync();
                    while (await stream.ResponseStream.MoveNext(token)) payloads++;
                }
            }
            catch (RpcException failure) { error = failure; }
            results.Add(Record(name, wire.Last, error, payloads, firstHash,
                StatusCode.PermissionDenied, "unauthorized_project", trailersOnly: false));
        }

        async Task<HttpObservation> HttpDenial(string name, string bearer, int status, string code)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint,
                "/single_symmetric_key_sealed_request/fixture-denied"))
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            };
            request.Headers.TryAddWithoutValidation("Proxy-Authorization", "Bearer " + bearer);
            using var reply = await http.SendAsync(request, token);
            using var document = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(token));
            var actualCode = SafeCode(document.RootElement.GetProperty("code").GetString());
            var actual = (int)reply.StatusCode;
            return new HttpObservation(name, actual, actualCode, actual == status && code == actualCode);
        }
    }

    private static Observation Record(string name, HttpResponseMessage? response, RpcException? rpc,
        int payloads, string? hash, StatusCode expected, string code, bool trailersOnly)
    {
        var headerStatus = Single(response?.Headers, "grpc-status");
        var trailerStatus = Single(response?.TrailingHeaders, "grpc-status");
        var isInitialOnly = headerStatus is not null && trailerStatus is null;
        var raw = int.TryParse(headerStatus ?? trailerStatus, out var value) ? value : -1;
        var message = SafeCode(Single(response?.Headers, "grpc-message") ?? Single(response?.TrailingHeaders, "grpc-message"));
        var http = response is null ? 0 : (int)response.StatusCode;
        var version = response?.Version.ToString() ?? "";
        var accepted = http == 200 && version == "2.0" && raw == (int)expected && rpc?.StatusCode == expected &&
            rpc.Status.Detail == code && message == code && isInitialOnly == trailersOnly &&
            (trailersOnly ? payloads == 0 : payloads == 1 && hash is not null);
        return new Observation(name, http, version, raw, rpc?.StatusCode.ToString() ?? "", message,
            isInitialOnly, payloads, hash, accepted);
    }

    private static string? Single(System.Net.Http.Headers.HttpHeaders? headers, string name) =>
        headers is not null && headers.TryGetValues(name, out var values) && values.SingleOrDefault() is string value ? value : null;

    private static string SafeCode(string? value) => value is not null && Regex.IsMatch(value, "^[a-z_]{1,64}$")
        ? value : "";

    private static Metadata Header(string reference) => new() { { "proxy-authorization", "Bearer " + reference } };

    private sealed class LastResponseHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public HttpResponseMessage? Last { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            Last = response;
            return response;
        }
    }
}