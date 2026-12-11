using Dolt.Services.Remotesapi.V1Alpha1;
using Google.Protobuf;
using Grpc.Core;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Applies Federation admission to all native Dolt requests before opening the private backend.</summary>
/// <remarks>2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied, ac-RevokedCredentialFailsFetchAndPublish and
/// ac-RawRemoteCannotBypassPublicationPolicy, TR-MCP-FEDERATION-012, TEST-MCP-233.
/// Public refs can advance only through the publication controller, independent of native RPC privileges.</remarks>
internal sealed class FederationNativeRemoteGateway(
    FederationNativeRemoteCatalog catalog, FederationReferenceTokenAdmission admission,
    FederationHubEnrollmentStore enrollment, FederationBranchEditLeaseStore gates) : ChunkStoreService.ChunkStoreServiceBase
{
    /// <summary>Registers the gateway's native transports as local node-reference-token endpoints.</summary>
    /// <remarks>2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied and ac-RevokedCredentialFailsFetchAndPublish,
    /// TR-MCP-FEDERATION-012, TEST-MCP-233. Both routes use live node admission inside the handler.</remarks>
    internal static void Map(WebApplication app)
    {
        app.MapGrpcService<FederationNativeRemoteGateway>().WithMetadata(new FederationNodeEndpoint());
        app.MapMethods(FederationNativeRemoteCatalog.ObjectPathPrefix + "{**sealedTarget}", [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put],
            (HttpContext context, FederationNativeRemoteCatalog routes, FederationReferenceTokenAdmission identity,
                FederationHubEnrollmentStore store, FederationBranchEditLeaseStore leases) =>
                routes.TransferObjectAsync(context, identity, store, leases))
            .WithMetadata(new FederationNodeEndpoint());
    }

    /// <inheritdoc />
    public override Task<GetRepoMetadataResponse> GetRepoMetadata(GetRepoMetadataRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.GetRepoMetadataAsync(request, metadata, context.Deadline, context.CancellationToken));

    /// <inheritdoc />
    public override Task<HasChunksResponse> HasChunks(HasChunksRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.HasChunksAsync(request, metadata, context.Deadline, context.CancellationToken));

    /// <inheritdoc />
    public override Task<GetDownloadLocsResponse> GetDownloadLocations(GetDownloadLocsRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.GetDownloadLocationsAsync(request, metadata, context.Deadline, context.CancellationToken));

    /// <inheritdoc />
    public override Task<RootResponse> Root(RootRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.RootAsync(request, metadata, context.Deadline, context.CancellationToken));

    /// <inheritdoc />
    public override Task<RebaseResponse> Rebase(RebaseRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.RebaseAsync(request, metadata, context.Deadline, context.CancellationToken));

    /// <inheritdoc />
    public override Task<ListTableFilesResponse> ListTableFiles(ListTableFilesRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.ListTableFilesAsync(request, metadata, context.Deadline, context.CancellationToken));

    /// <inheritdoc />
    public override Task<RefreshTableFileUrlResponse> RefreshTableFileUrl(RefreshTableFileUrlRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.RefreshTableFileUrlAsync(request, metadata, context.Deadline, context.CancellationToken));

    /// <inheritdoc />
    public override Task StreamDownloadLocations(IAsyncStreamReader<GetDownloadLocsRequest> request,
        IServerStreamWriter<GetDownloadLocsResponse> response, ServerCallContext context) =>
        ReadStreamAsync(request, response, context, (rpc, metadata, token) => rpc.StreamDownloadLocations(metadata, context.Deadline, token));

    /// <inheritdoc />
    public override Task StreamChunkLocations(IAsyncStreamReader<StreamChunkLocationsRequest> request,
        IServerStreamWriter<StreamChunkLocationsResponse> response, ServerCallContext context) =>
        ReadStreamAsync(request, response, context, (rpc, metadata, token) => rpc.StreamChunkLocations(metadata, context.Deadline, token));

    /// <inheritdoc />
    public override Task<GetUploadLocsResponse> GetUploadLocations(GetUploadLocsRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.GetUploadLocationsAsync(request, metadata, context.Deadline, context.CancellationToken), publish: true);

    /// <inheritdoc />
    public override Task<CommitResponse> Commit(CommitRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.CommitAsync(request, metadata, context.Deadline, context.CancellationToken), publish: true);

    /// <inheritdoc />
    public override Task<AddTableFilesResponse> AddTableFiles(AddTableFilesRequest request, ServerCallContext context) =>
        InvokeUnaryAsync(request, context, (rpc, metadata) => rpc.AddTableFilesAsync(request, metadata, context.Deadline, context.CancellationToken), publish: true);

    /// <summary>Authorizes and forwards one request using only the gateway's private metadata.</summary>
    private async Task<TResponse> InvokeUnaryAsync<TResponse>(IMessage request, ServerCallContext context,
        Func<ChunkStoreService.ChunkStoreServiceClient, Metadata, AsyncUnaryCall<TResponse>> call, bool publish = false) where TResponse : IMessage
    {
        try
        {
            var node = await AuthenticateAsync(context).ConfigureAwait(false);
            var backend = await ResolveAsync(request, node, publish, context.CancellationToken).ConfigureAwait(false);
            if (publish && backend.Upload is null)
                throw new FederationHistoryException("publication_required");
            await using var uploadGate = publish && backend.Upload is { } upload
                ? await gates.EnterAsync(upload.Scope, context.CancellationToken).ConfigureAwait(false) : null;
            using var invocation = call(backend.Rpc, backend.CreateHeaders());
            var result = await invocation.ResponseAsync.ConfigureAwait(false);
            catalog.ObserveResponse(result, backend, publish);
            return result;
        }
        catch (FederationHistoryException exception)
        {
            throw Failure(exception.Code);
        }
        catch (Exception exception) when (IsBackendFailure(exception) && !context.CancellationToken.IsCancellationRequested)
        {
            throw Failure("remote_unavailable");
        }
    }

    /// <summary>Authorizes the first message and verifies each later selector before forwarding to the same backend.</summary>
    private async Task ReadStreamAsync<TRequest, TResponse>(IAsyncStreamReader<TRequest> incoming,
        IServerStreamWriter<TResponse> outgoing, ServerCallContext context,
        Func<ChunkStoreService.ChunkStoreServiceClient, Metadata, CancellationToken, AsyncDuplexStreamingCall<TRequest, TResponse>> call)
        where TRequest : IMessage where TResponse : IMessage
    {
        try
        {
            var node = await AuthenticateAsync(context).ConfigureAwait(false);
            using var abort = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            if (!await incoming.MoveNext(abort.Token).ConfigureAwait(false))
                return;

            var backend = await ResolveAsync(incoming.Current, node, publish: false, abort.Token).ConfigureAwait(false);
            using var invocation = call(backend.Rpc, backend.CreateHeaders(), abort.Token);

            async Task ForwardAsync()
            {
                try
                {
                    await invocation.RequestStream.WriteAsync(incoming.Current, abort.Token).ConfigureAwait(false);
                    while (await incoming.MoveNext(abort.Token).ConfigureAwait(false))
                    {
                        var selected = await ResolveAsync(incoming.Current, node, publish: false, abort.Token).ConfigureAwait(false);
                        if (selected != backend)
                            throw new FederationHistoryException("unauthorized_project");
                        await invocation.RequestStream.WriteAsync(incoming.Current, abort.Token).ConfigureAwait(false);
                    }

                    await invocation.RequestStream.CompleteAsync().ConfigureAwait(false);
                }
                catch
                {
                    await abort.CancelAsync().ConfigureAwait(false);
                    throw;
                }
            }

            var forward = ForwardAsync();
            try
            {
                while (await invocation.ResponseStream.MoveNext(abort.Token).ConfigureAwait(false))
                {
                    var response = invocation.ResponseStream.Current;
                    catalog.ObserveResponse(response, backend);
                    await outgoing.WriteAsync(response, abort.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                await abort.CancelAsync().ConfigureAwait(false);
                try { await forward.ConfigureAwait(false); }
                catch (OperationCanceledException) when (abort.IsCancellationRequested) { }
                throw;
            }

            await forward.ConfigureAwait(false);
        }
        catch (FederationHistoryException exception)
        {
            throw Failure(exception.Code);
        }
        catch (Exception exception) when (IsBackendFailure(exception) && !context.CancellationToken.IsCancellationRequested)
        {
            throw Failure("remote_unavailable");
        }
    }

    /// <summary>Routes the native transport through the same live IdentityServer grant check as control requests.</summary>
    private Task<FederationAuthenticatedNode> AuthenticateAsync(ServerCallContext context) =>
        admission.AuthenticateAsync(context.GetHttpContext(), nativeTransport: true);

    /// <summary>Checks all selectors and the authorized membership before returning any backend.</summary>
    private async Task<FederationNativeRemoteCatalog.Backend> ResolveAsync(
        IMessage request, FederationAuthenticatedNode node, bool publish, CancellationToken cancellationToken)
    {
        var backend = catalog.Resolve(request);
        await FederationNativeRemoteCatalog.EnsurePermissionAsync(backend, node, enrollment, publish, cancellationToken)
            .ConfigureAwait(false);
        return backend;
    }

    /// <summary>Identifies private backend errors whose raw messages must remain private.</summary>
    private static bool IsBackendFailure(Exception exception) =>
        exception is RpcException or System.Data.Common.DbException or HttpRequestException or TimeoutException or IOException;

    /// <summary>Produces the pinned native status and stable code without propagating private metadata.</summary>
    private static RpcException Failure(string code) => new(new Status(code switch
    {
        "invalid_token" => StatusCode.Unauthenticated,
        "unauthorized_project" => StatusCode.PermissionDenied,
        "publication_required" => StatusCode.FailedPrecondition,
        _ => StatusCode.Unavailable,
    }, code));
}
