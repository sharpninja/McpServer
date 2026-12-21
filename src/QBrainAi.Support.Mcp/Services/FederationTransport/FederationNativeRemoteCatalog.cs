using System.Collections.Concurrent;
using System.Collections;
using System.Net;
using Dolt.Services.Remotesapi.V1Alpha1;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Caching.Memory;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Maps exact public and private upload wire repository selectors to their private Dolt backend.</summary>
/// <remarks>2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied and ac-RawRemoteCannotBypassPublicationPolicy,
/// TR-MCP-FEDERATION-012, TEST-MCP-233. There is no repository discovery or client-derived backend address.</remarks>
internal sealed class FederationNativeRemoteCatalog : IDisposable
{
    internal const string ObjectPathPrefix = "/single_symmetric_key_sealed_request/";
    private readonly Dictionary<string, Backend> _repositories = new(StringComparer.Ordinal);
    private readonly Dictionary<UploadKey, Backend> _uploads = [];
    private readonly ConcurrentDictionary<string, Backend> _recoveryUploads = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, (string Prefix, Uri Grpc, string Objects, string Credential)> _recoveryBackends = [];
    private readonly Dictionary<(Guid ProjectId, string NodeId), Backend> _reviewIngress = [];
    private readonly MemoryCache _issued = new(new MemoryCacheOptions { SizeLimit = 16_384 });
    private readonly HttpClient _objectClient = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly string _publicOrigin;
    private readonly object _selectorGate = new();

    /// <summary>Validates the approved gateway endpoint and the configured backend origins.</summary>
    internal FederationNativeRemoteCatalog(FederationOptions options, IConfiguration configuration)
    {
        _publicOrigin = ReadOrigin(options.HubGatewayOrigin, privateBackend: false).GetLeftPart(UriPartial.Authority);
        try
        {
            foreach (var repository in options.HubPublicRepositories)
            {
                if (!string.IsNullOrEmpty(repository.WireRepositoryPath))
                    AddRepository(repository, configuration, upload: null);
            }

            if (_repositories.Count == 0)
                throw new InvalidOperationException("A Federation native gateway requires at least one public wire repository.");

            foreach (var upload in options.HubUploadRepositories)
            {
                if (upload.RequestId == Guid.Empty || !options.HubMemberships.Any(membership =>
                    membership.ProjectId == upload.ProjectId && string.Equals(membership.NodeId, upload.NodeId, StringComparison.Ordinal)) ||
                    !_repositories.Values.Any(route => route.ProjectId == upload.ProjectId && route.Upload is null))
                    throw new InvalidOperationException("A native upload repository requires an approved project, node and request.");

                var key = new UploadKey(upload.ProjectId, upload.NodeId, upload.RequestId);
                if (_uploads.ContainsKey(key))
                    throw new InvalidOperationException("A publication request can have only one native upload repository.");
                _uploads.Add(key, AddRepository(upload, configuration, key));
            }

            foreach (var review in options.HubReviewIngressRepositories)
            {
                var owner = (review.ProjectId, review.NodeId);
                var grant = new UploadKey(review.ProjectId, review.NodeId, review.RequestId);
                if (review.RequestId == Guid.Empty || _uploads.ContainsKey(grant) || _reviewIngress.ContainsKey(owner) ||
                    string.IsNullOrWhiteSpace(review.ConnectionName) ||
                    review.UploadArchiveDirectory is not { } source || !Path.IsPathFullyQualified(source) ||
                    !options.HubMemberships.Any(membership => membership.ProjectId == review.ProjectId &&
                        string.Equals(membership.NodeId, review.NodeId, StringComparison.Ordinal)) ||
                    !_repositories.Values.Any(route => route.ProjectId == review.ProjectId && route.Upload is null) ||
                    options.HubUploadRepositories.Any(upload => string.Equals(upload.ConnectionName, review.ConnectionName,
                        StringComparison.OrdinalIgnoreCase)) ||
                    options.HubPublicRepositories.Any(repository => string.Equals(repository.ConnectionName, review.ConnectionName,
                        StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("A native review slot requires a separate repository and an exact enrolled project, node and grant.");

                _reviewIngress.Add(owner, AddRepository(review, configuration, grant));
            }

            foreach (var recovery in options.HubRecoveryRepositories)
            {
                if (recovery.WireRepositoryPath.Split('/') is not [var organization, var prefix] ||
                    !IsPathSegment(organization) || !IsPathSegment(prefix) || prefix.Length > 64 ||
                    !_repositories.Values.Any(route => route.ProjectId == recovery.ProjectId && route.Upload is null) ||
                    _repositories.Keys.Any(path => path.StartsWith(recovery.WireRepositoryPath + "-", StringComparison.Ordinal)))
                    throw new InvalidOperationException("A recovery backend requires a distinct private repository namespace for its project.");

                var credential = configuration["Mcp:Federation:BackendCredentials:" + recovery.PrivateRemoteCredentialName];
                if (string.IsNullOrWhiteSpace(credential) || credential.Any(char.IsWhiteSpace) ||
                    !_recoveryBackends.TryAdd(recovery.ProjectId, (recovery.WireRepositoryPath,
                        ReadOrigin(recovery.PrivateRemoteGrpcOrigin, privateBackend: true),
                        ReadOrigin(recovery.PrivateRemoteObjectOrigin, privateBackend: true).GetLeftPart(UriPartial.Authority), credential)))
                    throw new InvalidOperationException("A recovery backend requires one gateway-owned configuration per project.");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Registers a wire selector only after validating its exact authority and backend credential.</summary>
    private Backend AddRepository(FederationHubNativeRepositoryOptions repository, IConfiguration configuration, UploadKey? upload)
    {
        var path = repository.WireRepositoryPath;
        if (path.Split('/') is not [var organization, var name] || !IsPathSegment(organization) || !IsPathSegment(name) ||
            _repositories.ContainsKey(path))
            throw new InvalidOperationException("Federation native repository paths must be unique exact wire selectors.");

        var rpcOrigin = ReadOrigin(repository.PrivateRemoteGrpcOrigin, privateBackend: true);
        var objectOrigin = ReadOrigin(repository.PrivateRemoteObjectOrigin, privateBackend: true);
        var credential = string.IsNullOrWhiteSpace(repository.PrivateRemoteCredentialName) ? null :
            configuration["Mcp:Federation:BackendCredentials:" + repository.PrivateRemoteCredentialName];
        if (string.IsNullOrWhiteSpace(credential) || credential.Any(char.IsWhiteSpace))
            throw new InvalidOperationException("A Federation native repository requires a gateway-held backend credential.");

        var backend = new Backend(repository.ProjectId, path, rpcOrigin, objectOrigin.GetLeftPart(UriPartial.Authority), credential, upload);
        _repositories.Add(path, backend);
        return backend;
    }

    /// <summary>Resolves the isolated upload repository bound to this admitted publication request.</summary>
    internal Backend ResolveUpload(Guid projectId, string nodeId, Guid requestId) =>
        _uploads.TryGetValue(new(projectId, nodeId, requestId), out var backend) ? backend : throw Denied();

    /// <summary>Looks up an explicitly provisioned legacy upload without creating a recovery slot.</summary>
    internal bool TryResolveUpload(Guid projectId, string nodeId, Guid requestId, out Backend? backend) =>
        _uploads.TryGetValue(new(projectId, nodeId, requestId), out backend);

    /// <summary>Checks whether this project has a trusted backend for exact request-bound private staging.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
    internal bool HasAutomaticUploadBackend(Guid projectId) => _recoveryBackends.ContainsKey(projectId);

    /// <summary>Registers an exact prepared upload with the trusted project backend.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
    /// 2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, TR-MCP-FEDERATION-014 and TEST-MCP-235.
    /// Ordinary and restored publications share private staging after their respective admission checks.</remarks>
    internal Backend RegisterRecoveryUpload(string nodeId, FederationPublicationRequest request)
    {
        if (!_recoveryBackends.TryGetValue(request.ProjectId, out var configured))
            throw new FederationHistoryException("remote_unavailable");

        var prefix = configured.Prefix;
        var selector = prefix + "-" + request.RequestId.ToString("N");
        var key = new UploadKey(request.ProjectId, nodeId, request.RequestId);
        if (_recoveryUploads.TryGetValue(selector, out var existing))
            return VerifyRecoveryBinding(existing, key, request);

        var backend = new Backend(request.ProjectId, selector, configured.Grpc, configured.Objects, configured.Credential, key)
        {
            Recovery = request,
        };
        if (_recoveryUploads.TryAdd(selector, backend))
            return backend;

        backend.Dispose();
        return VerifyRecoveryBinding(_recoveryUploads[selector], key, request);
    }

    /// <summary>Returns a selector only when it matches its immutable prepared binding.</summary>
    private static Backend VerifyRecoveryBinding(Backend backend, UploadKey key, FederationPublicationRequest request) =>
        backend.Upload == key && backend.Recovery == request ? backend : throw Denied();

    /// <summary>Resolves exact static and automatically allocated selectors with identical lookup semantics.</summary>
    private bool TryResolvePath(string path, out Backend? backend) =>
        _repositories.TryGetValue(path, out backend) || _recoveryUploads.TryGetValue(path, out backend);

    /// <summary>Resolves only the dedicated private review slot for the enrolled project and node.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal Backend ResolveReviewIngress(Guid projectId, string nodeId) =>
        _reviewIngress.TryGetValue((projectId, nodeId), out var backend) ? backend : throw Denied();

    /// <summary>Resolves every supplied repository selector and rejects missing, conflicting or unknown values.</summary>
    internal Backend Resolve(IMessage request)
    {
        var descriptor = request.Descriptor;
        var repo = descriptor.FindFieldByName("repo_id")?.Accessor.GetValue(request) as RepoId;
        var path = descriptor.FindFieldByName("repo_path")?.Accessor.GetValue(request) as string;
        var token = descriptor.FindFieldByName("repo_token")?.Accessor.GetValue(request) as string;
        Backend? route = null;
        if (repo is not null && (!IsPathSegment(repo.Org) || !IsPathSegment(repo.RepoName) ||
                !TryResolvePath(repo.Org + "/" + repo.RepoName, out route)))
            throw Denied();
        if (!string.IsNullOrEmpty(path))
        {
            if (!TryResolvePath(path, out var fromPath) || (route is not null && route != fromPath))
                throw Denied();
            route = fromPath;
        }

        if (!string.IsNullOrEmpty(token))
        {
            if (!_issued.TryGetValue((Selector.Token, token), out Backend? fromToken) || fromToken is null ||
                (route is not null && route != fromToken))
                throw Denied();
            route = fromToken;
        }

        return route ?? throw Denied();
    }

    /// <summary>Records the exact backend-owned token and object selectors returned by an authorized request.</summary>
    internal void ObserveResponse(IMessage response, Backend backend, bool write = false)
    {
        foreach (var field in response.Descriptor.Fields.InFieldNumberOrder())
        {
            var value = field.Accessor.GetValue(response);
            if (field.FieldType == FieldType.Message)
            {
                if (value is IMessage child)
                    ObserveResponse(child, backend, write);
                else if (value is IEnumerable children)
                    foreach (var item in children.OfType<IMessage>())
                        ObserveResponse(item, backend, write);
            }
            else if (!field.IsRepeated && value is string { Length: > 0 } text)
            {
                if (field.Name == "repo_token")
                    Remember(Selector.Token, text, backend);
                else if (field.Name == "url")
                    ObserveUrl(text, backend, write);
            }
        }
    }

    /// <summary>Authorizes the actual raw object request and forwards the approved transfer with only backend credentials.</summary>
    internal async Task TransferObjectAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore enrollment, FederationBranchEditLeaseStore gates)
    {
        var cancellationToken = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context, nativeTransport: true).ConfigureAwait(false);
            var target = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
            if (target is null || !_issued.TryGetValue((Selector.Object, target), out ObjectRoute? route) || route is null)
                throw Denied();

            var write = HttpMethods.IsPut(context.Request.Method) || HttpMethods.IsPost(context.Request.Method);
            await EnsurePermissionAsync(route.Backend, node, enrollment, publish: write, cancellationToken).ConfigureAwait(false);
            if (write && route.Backend.Upload is null)
                throw new FederationHistoryException("publication_required");
            if (write != route.Write)
                throw Denied();
            await using var uploadGate = write && route.Backend.Upload is { } upload
                ? await gates.EnterAsync(upload.Scope, cancellationToken).ConfigureAwait(false) : null;
            await RelayObjectAsync(context, route, target, cancellationToken).ConfigureAwait(false);
        }
        catch (FederationHistoryException exception) when (!context.Response.HasStarted)
        {
            await WriteObjectFailureAsync(context, exception.Code).ConfigureAwait(false);
        }
        catch (Exception exception) when (!context.Response.HasStarted &&
            exception is System.Data.Common.DbException or HttpRequestException or TimeoutException)
        {
            await WriteObjectFailureAsync(context, "remote_unavailable").ConfigureAwait(false);
        }
    }

    /// <summary>Revalidates each sealed object request and relays it with gateway-held credentials.</summary>
    private async Task RelayObjectAsync(HttpContext context, ObjectRoute route, string target, CancellationToken cancellationToken)
    {
        var uri = new Uri(route.Backend.ObjectOrigin + target, new UriCreationOptions
        {
            DangerousDisablePathAndQueryCanonicalization = true,
        });
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), uri);
        request.Headers.Authorization = new("Bearer", route.Backend.Credential);
        if (route.Write)
        {
            var bodyLimit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodyLimit is { IsReadOnly: false })
                bodyLimit.MaxRequestBodySize = null;
            request.Content = new StreamContent(context.Request.Body);
            request.Content.Headers.ContentLength = context.Request.ContentLength;
            if (context.Request.ContentType is { } contentType)
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        if (context.Request.Headers.TryGetValue("Range", out var range))
            request.Headers.TryAddWithoutValidation("Range", range.ToArray());
        using var reply = await _objectClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (reply.StatusCode is HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
        {
            var location = reply.Headers.Location?.OriginalString;
            if (location is null)
                throw new FederationHistoryException("remote_unavailable");
            // A relative redirect remains on the public authority. No private authority is returned to the client.
            ObserveUrl(location.StartsWith(ObjectPathPrefix, StringComparison.Ordinal) ? _publicOrigin + location : location,
                route.Backend, route.Write);
            context.Response.Headers.Location = location;
            context.Response.StatusCode = (int)reply.StatusCode;
            return;
        }

        if (!reply.IsSuccessStatusCode)
            throw new FederationHistoryException("remote_unavailable");

        context.Response.StatusCode = (int)reply.StatusCode;
        context.Response.ContentLength = reply.Content.Headers.ContentLength;
        if (reply.Content.Headers.ContentRange is { } contentRange)
            context.Response.Headers.ContentRange = contentRange.ToString();
        if (reply.Headers.AcceptRanges.Count != 0)
            context.Response.Headers.AcceptRanges = reply.Headers.AcceptRanges.ToArray();
        await reply.Content.CopyToAsync(context.Response.Body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Requires exact project permission and the current durable approved owner before any backend request.</summary>
    internal static async Task EnsurePermissionAsync(Backend backend, FederationAuthenticatedNode node,
        FederationHubEnrollmentStore enrollment, bool publish, CancellationToken cancellationToken)
    {
        if (backend.Upload is { } upload)
        {
            var expected = FederationUploadTokenRequestValidator.Binding(upload.ProjectId, upload.RequestId);
            var scopes = node.Principal.FindAll(FederationUploadTokenRequestValidator.Claim).Select(claim => claim.Value);
            if (!string.Equals(upload.NodeId, node.NodeId, StringComparison.Ordinal) || !scopes.SequenceEqual([expected], StringComparer.Ordinal))
                throw Denied();
            publish = true;
        }

        if (backend.Recovery is { } recovery)
        {
            if (!backend.IsRecoveryReady ||
                !await enrollment.HasActiveRecoveryUploadAsync(node.NodeId, recovery, cancellationToken).ConfigureAwait(false))
                throw Denied();

            var subscribed = await enrollment.HasBranchMembershipAsync(backend.ProjectId, recovery.Branch, node.NodeId,
                node.OwnerSubjectId, cancellationToken).ConfigureAwait(false);
            // 2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
            // An exact first-share reservation has no feature subscription until publication commits.
            if (!subscribed &&
                (!FederationProjectAuthorization.HasControlScope(backend.ProjectId, node.Principal) ||
                 !await enrollment.HasFirstShareReservationAsync(node.NodeId, recovery, cancellationToken).ConfigureAwait(false) ||
                 !await enrollment.HasBranchMembershipAsync(backend.ProjectId, "main", node.NodeId, node.OwnerSubjectId,
                     cancellationToken).ConfigureAwait(false)))
                throw Denied();
        }

        var scoped = publish ? FederationProjectAuthorization.HasPublishScope(backend.ProjectId, node.Principal) :
            FederationProjectAuthorization.HasReadScope(backend.ProjectId, node.Principal);
        if (!scoped || !await enrollment.HasMembershipAsync(backend.ProjectId, node.NodeId, node.OwnerSubjectId,
            cancellationToken).ConfigureAwait(false))
            throw Denied();
    }

    /// <summary>Releases backend channels, cached selectors and the private object client.</summary>
    public void Dispose()
    {
        _issued.Dispose();
        _objectClient.Dispose();
        foreach (var repository in _repositories.Values)
            repository.Dispose();
        foreach (var repository in _recoveryUploads.Values)
            repository.Dispose();
    }

    /// <summary>Accepts only an object URL on the configured public origin with the pinned Dolt path.</summary>
    private void ObserveUrl(string url, Backend backend, bool write)
    {
        if (!url.StartsWith(_publicOrigin + ObjectPathPrefix, StringComparison.Ordinal) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var parsed) || !string.IsNullOrEmpty(parsed.Fragment) ||
            !parsed.AbsolutePath.StartsWith(ObjectPathPrefix, StringComparison.Ordinal))
            throw new FederationHistoryException("remote_unavailable");

        Remember(Selector.Object, url[_publicOrigin.Length..], new ObjectRoute(backend, write));
    }

    /// <summary>Associates a backend-issued opaque selector with only its originating repository, for a bounded duration.</summary>
    private void Remember<T>(Selector kind, string value, T route) where T : class
    {
        var key = (kind, value);
        lock (_selectorGate)
        {
            if (_issued.TryGetValue(key, out T? previous) && !EqualityComparer<T>.Default.Equals(previous, route))
                throw new FederationHistoryException("remote_unavailable");

            _issued.Set(key, route, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
                Size = 1,
            });
        }
    }

    /// <summary>Validates an exact configured HTTP origin with HTTPS required for the public gateway.</summary>
    /// <param name="value">Configured origin with only scheme, host and optional port.</param>
    /// <param name="privateBackend">Whether this is a backend origin owned by the gateway.</param>
    /// <returns>The validated absolute origin.</returns>
    /// <exception cref="InvalidOperationException">The configured origin is malformed or uses an unsupported scheme.</exception>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-012, TEST-MCP-233 and ac-RawRemoteCannotBypassPublicationPolicy. Remove the backend loopback restriction while preserving exact configured origin and credential containment.</remarks>
    private static Uri ReadOrigin(string? value, bool privateBackend)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var origin) ||
            (privateBackend ? origin.Scheme is not ("http" or "https") : origin.Scheme != Uri.UriSchemeHttps) ||
            origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.UserInfo.Length != 0)
            throw new InvalidOperationException("Federation requires an HTTPS gateway origin and exact HTTP or HTTPS backend origins.");

        return origin;
    }

    /// <summary>Recognizes an exact path segment without permitting filesystem or URI interpretation.</summary>
    internal static bool IsPathSegment(string segment) =>
        segment.Length is > 0 and <= 120 && segment is not ("." or "..") &&
        segment.All(value => char.IsAsciiLetterOrDigit(value) || value is '-' or '_' or '.');

    private static FederationHistoryException Denied() => new("unauthorized_project");

    /// <summary>Returns only the stable public error for an object request that was refused.</summary>
    private static Task WriteObjectFailureAsync(HttpContext context, string code)
    {
        context.Response.StatusCode = code switch
        {
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "publication_required" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status503ServiceUnavailable,
        };
        return context.Response.WriteAsJsonAsync(new { code }, context.RequestAborted);
    }

    private enum Selector { Object, Token }

    /// <summary>Identifies a private upload namespace without deriving any physical path from a request.</summary>
    internal sealed record UploadKey(Guid ProjectId, string NodeId, Guid RequestId)
    {
        /// <summary>Serializes private native writes and the guarded import of this staged request.</summary>
        internal FederationBranchScope Scope => new(ProjectId, "hub/upload/" + NodeId, RequestId.ToString("D"));
    }

    /// <summary>Limits a backend-issued object selector to its repository and transfer direction.</summary>
    private sealed record ObjectRoute(Backend Backend, bool Write);

    /// <summary>Owns one channel, private object origin and credential for an exact registered repository.</summary>
    internal sealed class Backend(Guid projectId, string path, Uri grpcOrigin, string objectOrigin,
        string credential, UploadKey? upload) : IDisposable
    {
        private bool _recoveryReady;
        private readonly GrpcChannel _channel = GrpcChannel.ForAddress(grpcOrigin,
            new GrpcChannelOptions { HttpHandler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }, DisposeHttpClient = true });

        internal Guid ProjectId { get; } = projectId;
        internal string Path { get; } = path;
        internal UploadKey? Upload { get; } = upload;
        /// <summary>Holds the immutable publication request for an automatically allocated recovery archive.</summary>
        /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
        internal FederationPublicationRequest? Recovery { get; init; }

        /// <summary>Exposes the temporary selector only after its private archive and inspection catalog are ready.</summary>
        /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
        internal bool IsRecoveryReady => Volatile.Read(ref _recoveryReady);
        /// <summary>Admits native recovery transport after the private repository is ready for inspection.</summary>
        /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
        internal void MarkRecoveryReady() => Volatile.Write(ref _recoveryReady, true);

        internal string ObjectOrigin { get; } = objectOrigin;
        internal string Credential { get; } = credential;
        internal ChunkStoreService.ChunkStoreServiceClient Rpc => new(_channel);
        internal Metadata CreateHeaders() => new() { { "authorization", "Bearer " + Credential } };
        public void Dispose() => _channel.Dispose();
    }
}
