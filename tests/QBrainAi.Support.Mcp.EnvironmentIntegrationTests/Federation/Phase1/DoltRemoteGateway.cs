using System.Collections;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Claims;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;
using System.Text;
using Dolt.Services.Remotesapi.V1Alpha1;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Positive read path for the owned Task003 native smoke, with independent backend identity.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003, FR-MCP-185, TR-MCP-FEDERATION-012, TEST-MCP-233. 2026-12-04: retain the fixture under TEST-MCP-234.</remarks>
internal sealed class FixtureState(HttpClient http, string key, string reference)
{
    internal const string ForeignObjectPath = "/single_symmetric_key_sealed_request/fixture-denied";

    private static readonly ClaimsPrincipal s_atlasPeer = new(new ClaimsIdentity(
        [new Claim("scope", $"fed.project.{FederationLocalExecutionContract.Atlas:D}.read")], "ValidatedFixtureReference"));

    private readonly ConcurrentDictionary<string, Uri> locations = new(StringComparer.Ordinal);
    private int introspections;
    private int rpcFrames;
    private int denials;
    private int objectReads;
    private sealed record Backend(ChunkStoreService.ChunkStoreServiceClient Rpc, Uri Objects);
    private Backend? backend;
    public ChunkStoreService.ChunkStoreServiceClient Rpc =>
        Volatile.Read(ref backend)?.Rpc ?? throw new RpcException(new Status(StatusCode.Unavailable, "backend_unavailable"));
    public string Origin { get; set; } = string.Empty;

    public void ConfigureBackend(ChunkStoreService.ChunkStoreServiceClient rpc, Uri objects)
    {
        if (Interlocked.CompareExchange(ref backend, new Backend(rpc, objects), null) is not null)
            throw new InvalidOperationException("The fixture backend is already configured.");
    }

    /// <summary>Returns measured policy, forwarding and object observations for the full wire sequence.</summary>
    internal (int Introspections, int RpcFrames, int ObjectReads, int Denials) Observe() =>
        (introspections, rpcFrames, objectReads, denials);

    public enum Identity { Reader, Publisher, Invalid, Unavailable }

    public Identity Admit(HttpContext context)
    {
        Interlocked.Increment(ref introspections);
        var headers = context.Request.Headers;
        var values = headers["Proxy-Authorization"];
        if (headers.ContainsKey("Authorization") || values.Count != 1)
            return Identity.Invalid;
        var supplied = values[0] ?? string.Empty;
        if (Matches(supplied, reference)) return Identity.Reader;
        if (Matches(supplied, FixtureCredentials.ForRole(reference, "publisher"))) return Identity.Publisher;
        if (Matches(supplied, FixtureCredentials.ForRole(reference, "unavailable"))) return Identity.Unavailable;
        return Identity.Invalid;
    }

    private static bool Matches(string supplied, string expected) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(supplied), Encoding.ASCII.GetBytes("Bearer " + expected));

    public RpcException Deny(StatusCode status, string code)
    {
        Interlocked.Increment(ref denials);
        return new RpcException(new Status(status, code));
    }

    public void CheckRepository(IMessage request)
    {
        var descriptor = request.Descriptor;
        var id = descriptor.FindFieldByName("repo_id")?.Accessor.GetValue(request) as RepoId;
        var path = descriptor.FindFieldByName("repo_path")?.Accessor.GetValue(request) as string;
        var token = descriptor.FindFieldByName("repo_token")?.Accessor.GetValue(request) as string;
        // 2026-12-06: FR-MCP-185 ac-ForeignProjectCloneDenied. Every supplied selector must be authorized.
        if (id is not null && !CanReadRepository($"{id.Org}/{id.RepoName}") ||
            !string.IsNullOrEmpty(path) && !CanReadRepository(path) ||
            !string.IsNullOrEmpty(token) && (token != "rt-atlas-public" || !CanReadRepository("atlas/public")) ||
            id is null && string.IsNullOrEmpty(path) && string.IsNullOrEmpty(token))
            throw Deny(StatusCode.PermissionDenied, "unauthorized_project");
    }

    /// <summary>Maps a wire repository selector to the production scoped read policy.</summary>
    private static bool CanReadRepository(string repository)
    {
        var project = repository switch
        {
            "atlas/public" => FederationLocalExecutionContract.Atlas,
            "secret/public" => FederationLocalExecutionContract.SecretProject,
            _ => Guid.Empty,
        };
        return FederationProjectAuthorization.HasReadScope(project, s_atlasPeer);
    }

    public void ObserveForward() => Interlocked.Increment(ref rpcFrames);

    public Metadata BackendIdentity() => new() { { "authorization", "Bearer " + key } };

    public void Advertise(IMessage message)
    {
        foreach (var field in message.Descriptor.Fields.InFieldNumberOrder())
        {
            if (field.FieldType == FieldType.Message)
            {
                var value = field.Accessor.GetValue(message);
                if (value is IMessage child) Advertise(child);
                else if (value is IEnumerable items)
                    foreach (var item in items.OfType<IMessage>()) Advertise(item);
            }
            else if (field.Name == "url" && !field.IsRepeated &&
                field.Accessor.GetValue(message) is string original && original.Length != 0)
            {
                var prefix = Origin + "/single_symmetric_key_sealed_request/";
                if (!original.StartsWith(prefix, StringComparison.Ordinal))
                    throw new RpcException(new Status(StatusCode.Internal, "backend_location_invalid"));
                var suffix = original[Origin.Length..];
                var authority = (Volatile.Read(ref backend)?.Objects ??
                    throw new RpcException(new Status(StatusCode.Unavailable, "backend_unavailable"))).GetLeftPart(UriPartial.Authority);
                locations.TryAdd(suffix, new Uri(authority + suffix, UriKind.Absolute));
            }
        }
    }

    public async Task ReadObjectAsync(HttpContext context)
    {
        var identity = Admit(context);
        if (identity is Identity.Invalid or Identity.Unavailable)
        {
            var unavailable = identity == Identity.Unavailable;
            context.Response.StatusCode = unavailable ? 503 : 401;
            await context.Response.WriteAsJsonAsync(new { code = unavailable ? "identity_unavailable" : "invalid_token" },
                context.RequestAborted);
            return;
        }
        var target = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        var repository = target == ForeignObjectPath ? "secret/public" : "atlas/public";
        if (!CanReadRepository(repository) || target is null || !locations.TryGetValue(target, out var location))
        {
            context.Response.StatusCode = 403;
            await context.Response.WriteAsJsonAsync(new { code = "unauthorized_project" }, context.RequestAborted);
            return;
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, location);
        request.Headers.Authorization = new("Bearer", key);
        if (context.Request.Headers.TryGetValue("Range", out var range))
            request.Headers.TryAddWithoutValidation("Range", range.ToArray());
        using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        Interlocked.Increment(ref objectReads);
        context.Response.StatusCode = (int)reply.StatusCode;
        context.Response.ContentLength = reply.Content.Headers.ContentLength;
        if (reply.Content.Headers.ContentRange is { } contentRange)
            context.Response.Headers.ContentRange = contentRange.ToString();
        if (reply.Headers.AcceptRanges.Count > 0)
            context.Response.Headers.AcceptRanges = reply.Headers.AcceptRanges.ToArray();
        await reply.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }
}

/// <summary>Typed read-only subset used for the first native-to-backend clone.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003, TEST-MCP-233. Mutation methods are outside this checkpoint.</remarks>
internal sealed class FixtureGateway(FixtureState state) : ChunkStoreService.ChunkStoreServiceBase
{
    private FixtureState.Identity Admit(ServerCallContext context) => state.Admit(context.GetHttpContext()) switch
    {
        FixtureState.Identity.Invalid => throw state.Deny(StatusCode.Unauthenticated, "invalid_token"),
        FixtureState.Identity.Unavailable => throw state.Deny(StatusCode.Unavailable, "identity_unavailable"),
        var allowed => allowed
    };

    private Task<TResponse> RejectPublicMutation<TResponse>(IMessage request, ServerCallContext context)
    {
        var identity = Admit(context);
        state.CheckRepository(request);
        if (identity == FixtureState.Identity.Reader)
            throw state.Deny(StatusCode.PermissionDenied, "unauthorized_project");
        throw state.Deny(StatusCode.FailedPrecondition, "publication_required");
    }

    public override Task<GetUploadLocsResponse> GetUploadLocations(GetUploadLocsRequest request, ServerCallContext context) =>
        RejectPublicMutation<GetUploadLocsResponse>(request, context);

    public override Task<CommitResponse> Commit(CommitRequest request, ServerCallContext context) =>
        RejectPublicMutation<CommitResponse>(request, context);

    public override Task<AddTableFilesResponse> AddTableFiles(AddTableFilesRequest request, ServerCallContext context) =>
        RejectPublicMutation<AddTableFilesResponse>(request, context);

    private async Task<TResponse> Read<TRequest, TResponse>(TRequest request, ServerCallContext context,
        Func<TRequest, Metadata, DateTime?, CancellationToken, AsyncUnaryCall<TResponse>> call)
        where TRequest : IMessage where TResponse : IMessage
    {
        Admit(context);
        state.CheckRepository(request);
        state.ObserveForward();
        using var backend = call(request, state.BackendIdentity(), context.Deadline, context.CancellationToken);
        var response = await backend.ResponseAsync;
        state.Advertise(response);
        return response;
    }

    public override Task<GetRepoMetadataResponse> GetRepoMetadata(GetRepoMetadataRequest request, ServerCallContext context) =>
        Read(request, context, state.Rpc.GetRepoMetadataAsync);

    public override Task<RootResponse> Root(RootRequest request, ServerCallContext context) =>
        Read(request, context, state.Rpc.RootAsync);

    public override Task<HasChunksResponse> HasChunks(HasChunksRequest request, ServerCallContext context) =>
        Read(request, context, state.Rpc.HasChunksAsync);

    public override Task<RebaseResponse> Rebase(RebaseRequest request, ServerCallContext context) =>
        Read(request, context, state.Rpc.RebaseAsync);

    public override Task<ListTableFilesResponse> ListTableFiles(ListTableFilesRequest request, ServerCallContext context) =>
        Read(request, context, state.Rpc.ListTableFilesAsync);

    public override Task<GetDownloadLocsResponse> GetDownloadLocations(GetDownloadLocsRequest request, ServerCallContext context) =>
        Read(request, context, state.Rpc.GetDownloadLocationsAsync);

    public override Task<RefreshTableFileUrlResponse> RefreshTableFileUrl(RefreshTableFileUrlRequest request, ServerCallContext context) =>
        Read(request, context, state.Rpc.RefreshTableFileUrlAsync);

    private async Task ReadStream<TRequest, TResponse>(IAsyncStreamReader<TRequest> incoming, IServerStreamWriter<TResponse> outgoing,
        ServerCallContext context, Func<Metadata, DateTime?, CancellationToken, AsyncDuplexStreamingCall<TRequest, TResponse>> call)
        where TRequest : IMessage where TResponse : IMessage
    {
        Admit(context);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        if (!await incoming.MoveNext(deadline.Token)) return;
        state.CheckRepository(incoming.Current);
        using var backend = call(state.BackendIdentity(), context.Deadline, deadline.Token);
        state.ObserveForward();
        await backend.RequestStream.WriteAsync(incoming.Current, deadline.Token);
        async Task Forward()
        {
            try
            {
                while (await incoming.MoveNext(deadline.Token))
                {
                    state.CheckRepository(incoming.Current);
                    state.ObserveForward();
                    await backend.RequestStream.WriteAsync(incoming.Current, deadline.Token);
                }
                await backend.RequestStream.CompleteAsync();
            }
            catch
            {
                await deadline.CancelAsync();
                throw;
            }
        }
        var requestTask = Forward();
        try
        {
            while (await backend.ResponseStream.MoveNext(deadline.Token))
            {
                state.Advertise(backend.ResponseStream.Current);
                await outgoing.WriteAsync(backend.ResponseStream.Current, deadline.Token);
            }
        }
        catch
        {
            await deadline.CancelAsync();
            try { await requestTask; }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
            throw;
        }
        await requestTask;
    }

    public override Task StreamDownloadLocations(IAsyncStreamReader<GetDownloadLocsRequest> incoming,
        IServerStreamWriter<GetDownloadLocsResponse> outgoing, ServerCallContext context) =>
        ReadStream(incoming, outgoing, context, state.Rpc.StreamDownloadLocations);

    public override Task StreamChunkLocations(IAsyncStreamReader<StreamChunkLocationsRequest> incoming,
        IServerStreamWriter<StreamChunkLocationsResponse> outgoing, ServerCallContext context) =>
        ReadStream(incoming, outgoing, context, state.Rpc.StreamChunkLocations);
}