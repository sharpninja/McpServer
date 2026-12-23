using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Calls the hub with a project-scoped reference token over the operator-pinned HTTPS origin.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 and FR-MCP-185 ac-UnknownCertificatePinRejected,
/// TR-MCP-FEDERATION-006/012, TEST-MCP-227/233. Credentials are never included in URIs, arguments or stored receipts.</remarks>
internal sealed class FederationNodeControlClient : IDisposable
{
    private readonly HttpClient? _client;
    private readonly IConfiguration _configuration;

    /// <summary>Constructs the control transport with a single verified origin and certificate pin.</summary>
    internal FederationNodeControlClient(FederationOptions options, IConfiguration configuration)
        : this(options, configuration, TimeSpan.FromSeconds(10))
    {
    }

    /// <summary>Constructs the verified control transport with an explicit request budget for an isolated host.</summary>
    /// <remarks>2026-12-22: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The gateway restart fixture can hold
    /// a current report through the independent outage checks.</remarks>
    /// <param name="options">The federation origin and certificate pin.</param>
    /// <param name="configuration">The configuration used to resolve control and native transport settings.</param>
    /// <param name="requestTimeout">The overall timeout for each control HTTP request.</param>
    internal FederationNodeControlClient(FederationOptions options, IConfiguration configuration, TimeSpan requestTimeout)
    {
        _configuration = configuration;
        if (!Uri.TryCreate(options.HubGatewayOrigin, UriKind.Absolute, out var origin) ||
            origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0 ||
            origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 ||
            options.HubGatewayCertificateSha256 is not { Length: 64 } expected || !expected.All(Uri.IsHexDigit))
            return;

        var pin = Convert.FromHexString(expected);
        _client = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                certificate is not null && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0 &&
                CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), pin),
        })
        {
            BaseAddress = origin,
            Timeout = requestTimeout,
        };
    }

    /// <summary>Obtains a limited-duration control grant using the host's credential provider.</summary>
    internal Task<string> IssueControlGrantAsync(FederationProjectRoute route, CancellationToken cancellationToken) =>
        IssueGrantAsync(route, "control", cancellationToken);

    /// <summary>Clones the authorized public subscription branch into a separate operation-owned directory.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
    /// TR-MCP-FEDERATION-005 and TEST-MCP-226. Uses the project-scoped native read grant and the configured pin policy.</remarks>
    internal async Task<FederationIncomingStage> OpenIncomingAsync(FederationProjectRoute route, DirectoryInfo privateParent,
        CancellationToken cancellationToken)
    {
        var remote = ReadInitialCloneRemote(route.ProjectId);
        var cloned = await FederationInitialCloneService.CloneIncomingAsync(route.Branch, privateParent, remote,
            async token => await IssueGrantAsync(route, "read", token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return await FederationIncomingStage.OpenAsync(remote, cloned, route.Branch, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the registered native target for this project without contact with the hub.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003 and TEST-MCP-224.</remarks>
    internal FederationNativeCloneRemote ReadInitialCloneRemote(Guid projectId)
    {
        var configured = GetNativeConfiguration(projectId);
        if (!Uri.TryCreate(configured["Endpoint"], UriKind.Absolute, out var endpoint))
            throw new FederationHistoryException("remote_unavailable");

        return new(endpoint, configured["ExecutablePath"] ?? "", configured["ExecutableSha256"] ?? "",
            configured["TransportPolicyPath"] ?? "");
    }

    /// <summary>Obtains the exact project's native read grant after the clone destination is admitted.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-UnauthorizedProjectDenied; TR-MCP-FEDERATION-003 and TEST-MCP-224.</remarks>
    internal Task<string> IssueInitialCloneGrantAsync(FederationProjectRoute route, CancellationToken cancellationToken) =>
        IssueGrantAsync(route, "read", cancellationToken);

    /// <summary>Creates an audit transport using the same pinned hub origin and independent audit grant.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent,
    /// TR-MCP-AUDIT-004 and TEST-MCP-232.</remarks>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. Recovery obtains the same scope.</remarks>
    internal FederationAuditHttpTransport CreateAuditTransport(FederationProjectRoute route, Guid? hubEpoch = null) =>
        new FederationAuditHttpTransport(RequireClient(), (projectId, cancellationToken) =>
        {
            if (projectId != route.ProjectId)
                throw new FederationHistoryException("unauthorized_project");
            return new(IssueGrantAsync(route, "audit", cancellationToken));
        }, () => _client is not null, hubEpoch);

    /// <summary>Issues an exact project-scoped grant over the pinned connection for the selected operation.</summary>
    private async Task<string> IssueGrantAsync(FederationProjectRoute route, string operation, CancellationToken cancellationToken,
        Guid? publicationRequest = null, bool requireControl = false)
    {
        var scope = $"fed.project.{route.ProjectId:D}.{operation}";
        if (requireControl)
            scope += $" fed.project.{route.ProjectId:D}.control";
        var secret = _configuration[$"Mcp:Federation:NodeCredentials:{route.NodeId}"];
        if (string.IsNullOrWhiteSpace(secret))
            throw new FederationHistoryException("invalid_token");

        var fields = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = FederationReferenceTokenAdmission.ClientPrefix + route.NodeId,
            ["client_secret"] = secret,
            ["scope"] = scope,
        };
        if (publicationRequest is { } requestId)
            fields[FederationUploadTokenRequestValidator.Parameter] =
                FederationUploadTokenRequestValidator.Binding(route.ProjectId, requestId);
        using var form = new FormUrlEncodedContent(fields);
        using var result = await RequireClient().PostAsync("/connect/token", form, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccessStatusCode)
            throw new FederationHistoryException(result.StatusCode >= HttpStatusCode.InternalServerError
                ? "identity_unavailable" : "invalid_token");
        var token = await result.Content.ReadFromJsonAsync(FederationNodeGrantJsonContext.Default.FederationNodeGrant,
            cancellationToken).ConfigureAwait(false);
        return token is { AccessToken.Length: > 0 and <= 4096, TokenType: "Bearer" }
            ? token.AccessToken : throw new FederationHistoryException("invalid_token");
    }

    /// <summary>Reads the authoritative epoch and currently pending authorized branch subscriptions.</summary>
    internal Task<FederationSyncPoll> PollAsync(Guid project, string token, CancellationToken cancellationToken) =>
        PostAsync("/qbrainai/federation/control/poll", token,
            JsonContent.Create(new FederationSyncPollRequest(project, null), FederationSyncJsonContext.Default.FederationSyncPollRequest),
            FederationSyncJsonContext.Default.FederationSyncPoll, cancellationToken);

    /// <summary>Reports an already prepared local operator attestation using the same scoped control transport as poll.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013
    /// and TEST-MCP-234. The grant transports evidence and cannot invoke a local operator operation.</remarks>
    internal async Task<FederationContractEvidenceReceipt> ReportContractEvidenceAsync(FederationProjectRoute route,
        FederationMaintenanceAttestation attestation, CancellationToken cancellationToken)
    {
        var token = await IssueControlGrantAsync(route, cancellationToken).ConfigureAwait(false);
        var poll = await PollAsync(route.ProjectId, token, cancellationToken).ConfigureAwait(false);
        if (poll is not { ContractVersion: 1 } || poll.HubEpoch == Guid.Empty || poll.HubEpoch != attestation.Request.HubEpoch)
            throw new FederationHistoryException("remote_unavailable");

        var evidence = new FederationContractEvidence(poll.HubEpoch, attestation);
        var receipt = await PostAsync("/qbrainai/federation/control/maintenance-report", token,
            JsonContent.Create(evidence, FederationContractEvidenceJsonContext.Default.FederationContractEvidence),
            FederationContractEvidenceJsonContext.Default.FederationContractEvidenceReceipt, cancellationToken).ConfigureAwait(false);
        var request = attestation.Request;
        if (receipt.ProjectId != route.ProjectId || receipt.HubEpoch != poll.HubEpoch ||
            receipt.MaintenanceEpoch != request.MaintenanceEpoch || receipt.RequestId != request.RequestId ||
            receipt.InventoryFingerprint != request.InventoryFingerprint ||
            receipt.State is not ("fenced" or "completed" or "aborted"))
            throw new FederationHistoryException("maintenance_not_ready");

        return receipt;
    }

    /// <summary>Fences each reconnect and acknowledges only a locally observed target.</summary>
    internal Task<FederationSyncOperationReceipt> SendCommandAsync(string operation, FederationSyncCommand command, string token,
        CancellationToken cancellationToken) =>
        PostAsync("/qbrainai/federation/control/" + operation, token,
            JsonContent.Create(command, FederationSyncJsonContext.Default.FederationSyncCommand),
            FederationSyncJsonContext.Default.FederationSyncOperationReceipt, cancellationToken);

    /// <summary>Records explicit sync on the hub and verifies the receipt before the caller wakes its local worker.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
    internal async Task<FederationSyncOperationReceipt> RequestSyncAsync(FederationProjectRoute route, Guid requestId,
        CancellationToken cancellationToken)
    {
        try
        {
            var token = await IssueControlGrantAsync(route, cancellationToken).ConfigureAwait(false);
            var poll = await PollAsync(route.ProjectId, token, cancellationToken).ConfigureAwait(false);
            if (poll is not { ContractVersion: 1 } || poll.HubEpoch == Guid.Empty)
                throw new FederationHistoryException("remote_unavailable");

            var request = new FederationSyncCommand(route.ProjectId, route.Branch, poll.HubEpoch, requestId);
            var receipt = await SendCommandAsync("request", request, token, cancellationToken).ConfigureAwait(false);
            if (receipt is not { ContractVersion: 1, Outcome: "requested", ObservedGeneration: > 0 } ||
                receipt.RequestId != requestId || receipt.ReceiptId == Guid.Empty || receipt.HubEpoch != poll.HubEpoch)
                throw new FederationHistoryException("remote_unavailable");
            return receipt;
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            throw new FederationHistoryException("tls_peer_untrusted");
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new FederationHistoryException("remote_unavailable");
        }
    }

    /// <summary>Returns the native upload transport while retaining the independently configured executable and TLS policy.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/012 and TEST-MCP-226/233.</remarks>
    internal FederationNativeCloneRemote ResolveUpload(Guid project, string path)
    {
        if (path.Split('/') is not [var organization, var repository] ||
            !FederationNativeRemoteCatalog.IsPathSegment(organization) || !FederationNativeRemoteCatalog.IsPathSegment(repository))
            throw new FederationHistoryException("remote_unavailable");
        var configured = GetNativeConfiguration(project);
        return new(new Uri(RequireClient().BaseAddress!, path), configured["ExecutablePath"] ?? "",
            configured["ExecutableSha256"] ?? "", configured["TransportPolicyPath"] ?? "");
    }

    /// <summary>Checks whether an authenticated source is configured for this subscription's incoming history.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, TEST-MCP-226. Projects without a native read source retain local operation.</remarks>
    internal bool HasIncomingTransport(Guid project) =>
        HasPublicationTransport(project) && Uri.TryCreate(GetNativeConfiguration(project)["Endpoint"], UriKind.Absolute, out _);

    /// <summary>Checks whether native publication is configured for this project on this node.</summary>
    internal bool HasPublicationTransport(Guid project) =>
        _client is not null && !string.IsNullOrWhiteSpace(GetNativeConfiguration(project)["ExecutablePath"]);

    /// <summary>Obtains a general publish grant or a native grant bound to one publication request.</summary>
    internal Task<string> IssuePublishGrantAsync(FederationProjectRoute route, CancellationToken cancellationToken,
        Guid? requestId = null, bool requireControl = false) =>
        IssueGrantAsync(route, "publish", cancellationToken, requestId, requireControl);

    /// <summary>Gets the request's guarded transport instructions and any original receipt.</summary>
    internal Task<FederationPreparedPublication> PreparePublicationAsync(FederationPublicationProposal request, string token,
        CancellationToken cancellationToken) =>
        PostAsync("/qbrainai/federation/publication/prepare", token,
            JsonContent.Create(request, FederationPublicationJsonContext.Default.FederationPublicationProposal),
            FederationPublicationJsonContext.Default.FederationPreparedPublication, cancellationToken);

    /// <summary>Reads the hub's current-epoch receipt for an exact authored candidate.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and TEST-MCP-229.
    /// 2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. Reuse the authenticated acceptance grant when its reply is lost.</remarks>
    internal async Task<FederationPublicationLookupResult> LookupPublicationAsync(
        FederationProjectRoute route, FederationPublicationIntent intent, CancellationToken cancellationToken, string? grant = null)
    {
        grant ??= await IssuePublishGrantAsync(route, cancellationToken).ConfigureAwait(false);
        var lookup = new FederationPublicationLookup(route.ProjectId, route.Branch, intent.RequestId, intent.Head);
        var result = await PostAsync("/qbrainai/federation/publication/status", grant,
            JsonContent.Create(lookup, FederationPublicationJsonContext.Default.FederationPublicationLookup),
            FederationPublicationJsonContext.Default.FederationPublicationLookupResult, cancellationToken).ConfigureAwait(false);
        if (result.ContractVersion != 1 || result.ProjectId != route.ProjectId || result.NodeId != route.NodeId ||
            result.Branch != route.Branch || result.RequestId != intent.RequestId || result.CandidateHead != intent.Head ||
            result.HubEpoch == Guid.Empty)
            throw new FederationHistoryException("remote_unavailable");
        if (result.Receipt is { } receipt && (receipt.HubEpoch != result.HubEpoch || receipt.RequestId != result.RequestId ||
            receipt.PublishedHead != intent.Head || receipt.ReceiptId == Guid.Empty || receipt.PublishedGeneration <= 0))
            throw new FederationHistoryException("remote_unavailable");
        return result;
    }

    /// <summary>Asks the hub to validate and advance the expected public ref after upload.</summary>
    internal Task<FederationHubPublicationReceipt> AcceptPublicationAsync(FederationPublicationRequest request, string token,
        CancellationToken cancellationToken) =>
        PostAsync("/qbrainai/federation/publication/accept", token,
            JsonContent.Create(request, FederationPublicationJsonContext.Default.FederationPublicationRequest),
            FederationPublicationJsonContext.Default.FederationHubPublicationReceipt, cancellationToken);

    /// <summary>Transfers exact review pins and verifies the hub receipt over the authenticated control connection.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal async Task<FederationRetainedReviewReceipt> RetainReviewAsync(FederationProjectRoute route,
        FederationArchivedConflict review, string archive, CancellationToken cancellationToken)
    {
        var command = new FederationReviewRetentionRequest(route.ProjectId, route.Branch, review.Id,
            review.BaseHead, review.LocalHead, review.IncomingHead, review.CandidateHead);
        var type = FederationReviewRetentionJsonContext.Default.FederationReviewRetentionRequest;
        var controlToken = await IssueControlGrantAsync(route, cancellationToken).ConfigureAwait(false);
        var ingress = await PostAsync(FederationReviewRetentionEndpoint.PrepareRoute, controlToken,
            JsonContent.Create(command, type), FederationReviewRetentionJsonContext.Default.FederationReviewIngress,
            cancellationToken).ConfigureAwait(false);
        if (ingress.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(ingress.WirePath))
            throw new FederationHistoryException("remote_unavailable");

        await FederationInitialCloneService.PushArchivedReviewAsync(archive, review, ResolveUpload(route.ProjectId, ingress.WirePath),
            async token => await IssuePublishGrantAsync(route, token, ingress.RequestId).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        controlToken = await IssueControlGrantAsync(route, cancellationToken).ConfigureAwait(false);
        var receipt = await PostAsync(FederationReviewRetentionEndpoint.RetainRoute, controlToken,
            JsonContent.Create(command, type), FederationReviewRetentionJsonContext.Default.FederationRetainedReviewReceipt,
            cancellationToken).ConfigureAwait(false);

        var binding = new FederationReviewReceiptBinding(route.ProjectId, route.NodeId, route.Branch, review.Id,
            review.BaseHead, review.LocalHead, review.IncomingHead, review.CandidateHead);
        if (receipt.ReceiptId == Guid.Empty || receipt.Binding != binding)
            throw new FederationHistoryException("remote_unavailable");
        return receipt;
    }

    /// <summary>Reads the exact published head from the authoritative hub subscription for an unresolved local review.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal async Task<string> ReadReviewIncomingHeadAsync(FederationProjectRoute route, CancellationToken cancellationToken)
    {
        try
        {
            var token = await IssueControlGrantAsync(route, cancellationToken).ConfigureAwait(false);
            var poll = await PostAsync("/qbrainai/federation/control/poll", token,
                JsonContent.Create(new FederationSyncPollRequest(route.ProjectId, route.Branch),
                    FederationSyncJsonContext.Default.FederationSyncPollRequest),
                FederationSyncJsonContext.Default.FederationSyncPoll, cancellationToken).ConfigureAwait(false);
            if (poll is not { ContractVersion: 1 } || poll.HubEpoch == Guid.Empty ||
                poll.Subscriptions is not [var work] || work.ProjectId != route.ProjectId ||
                work.Branch != route.Branch || !FederationHistorySql.IsHash(work.PublishedHead))
                throw new FederationHistoryException("remote_unavailable");
            return work.PublishedHead;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new FederationHistoryException("remote_unavailable");
        }
    }

    /// <summary>Gets the exact published seed and main for a join over the existing authenticated control channel.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal async Task<FederationJoinBase> ReadJoinBaseAsync(FederationProjectRoute route, CancellationToken cancellationToken)
    {
        try
        {
            var grant = await IssueControlGrantAsync(route, cancellationToken).ConfigureAwait(false);
            var poll = await PostAsync("/qbrainai/federation/control/poll", grant,
                JsonContent.Create(new FederationSyncPollRequest(route.ProjectId, "main", IncludeJoinBase: true),
                    FederationSyncJsonContext.Default.FederationSyncPollRequest),
                FederationSyncJsonContext.Default.FederationSyncPoll, cancellationToken).ConfigureAwait(false);
            if (poll is not { ContractVersion: 1, JoinBase: { } baseline } || poll.HubEpoch == Guid.Empty ||
                baseline.ProjectId != route.ProjectId || baseline.Branch != "main" || baseline.HubEpoch != poll.HubEpoch ||
                !FederationHistorySql.IsHash(baseline.SeedHead) || !FederationHistorySql.IsHash(baseline.PublishedHead))
                throw new FederationHistoryException("remote_unavailable");

            return baseline;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new FederationHistoryException("remote_unavailable");
        }
    }

    /// <summary>Reads the recorded reservation through the project's pinned hub and validates the returned identity.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    internal async Task<string> ReadHumanIdReservationAsync(FederationProjectRoute route, string entityKind, string humanId,
        CancellationToken cancellationToken)
    {
        try
        {
            var token = await IssueGrantAsync(route, "read", cancellationToken).ConfigureAwait(false);
            var query = $"/qbrainai/federation/ids/reservations?projectId={route.ProjectId:D}" +
                $"&entityKind={Uri.EscapeDataString(entityKind)}&humanId={Uri.EscapeDataString(humanId)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, query);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var status = await SendAsync(request, FederationHumanIdJsonContext.Default.FederationHumanIdReservationOutcome,
                cancellationToken).ConfigureAwait(false);
            if (status.ContractVersion != 1 || status.ProjectId != route.ProjectId || status.EntityKind != entityKind ||
                status.HumanId != humanId || status.NodeId != route.NodeId ||
                status.Outcome is not ("reserved" or "human_id_reserved" or "human_id_unreserved"))
                throw new FederationHistoryException("remote_unavailable");

            return status.Outcome;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new FederationHistoryException("remote_unavailable");
        }
    }

    /// <summary>Reserves a human ID through the enrolled node's pinned hub.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-SimultaneousHumanIdReservation,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-230/231. The admitted route supplies the node identity.</remarks>
    internal async Task<FederationProjectHumanIdReservation> ReserveHumanIdAsync(FederationProjectRoute route,
        Guid requestId, string entityKind, string humanId, CancellationToken cancellationToken)
    {
        var reservation = new FederationHumanIdReservationRequest(requestId, route.ProjectId, entityKind, humanId,
            route.NodeId);
        if (!reservation.IsValid())
            throw new FederationHistoryException("invalid_request");

        try
        {
            var token = await IssuePublishGrantAsync(route, cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/ids/reservations")
            {
                Content = JsonContent.Create(reservation, FederationHumanIdJsonContext.Default.FederationHumanIdReservationRequest),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var (receipt, status) = await SendWithStatusAsync(request,
                FederationHumanIdJsonContext.Default.FederationHumanIdReservation, cancellationToken).ConfigureAwait(false);
            if (status is not (HttpStatusCode.OK or HttpStatusCode.Created) || receipt.ContractVersion != 1 ||
                receipt.ReservationId == Guid.Empty || receipt.Request != reservation)
                throw new FederationHistoryException("remote_unavailable");

            return new(receipt.ContractVersion, receipt.ReservationId, receipt.Request, status == HttpStatusCode.Created);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new FederationHistoryException("remote_unavailable");
        }
    }

    /// <summary>Reads the same pinned native distribution setup used by the initial clone.</summary>
    private IConfigurationSection GetNativeConfiguration(Guid project) =>
        _configuration.GetSection($"{FederationOptions.SectionName}:InitialClone:{project:D}");

    /// <summary>Performs one typed control request without redirects, proxies, cookies, or token diagnostics.</summary>
    private async Task<T> PostAsync<T>(string path, string token, JsonContent content, JsonTypeInfo<T> json,
        CancellationToken cancellationToken) where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await SendAsync(request, json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a typed response or its stable refusal over the pinned node transport.</summary>
    private async Task<T> SendAsync<T>(HttpRequestMessage request, JsonTypeInfo<T> json, CancellationToken cancellationToken)
        where T : class =>
        (await SendWithStatusAsync(request, json, cancellationToken).ConfigureAwait(false)).Value;

    /// <summary>Preserves the successful HTTP status when a caller needs to distinguish creation from replay.</summary>
    /// <remarks>2026-12-17: FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
    private async Task<(T Value, HttpStatusCode Status)> SendWithStatusAsync<T>(HttpRequestMessage request, JsonTypeInfo<T> json,
        CancellationToken cancellationToken) where T : class
    {
        using var response = await RequireClient().SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadFromJsonAsync(FederationEnrollmentJsonContext.Default.FederationEnrollmentError,
                cancellationToken).ConfigureAwait(false);
            throw new FederationHistoryException(error?.Code ?? "remote_unavailable");
        }
        var value = await response.Content.ReadFromJsonAsync(json, cancellationToken).ConfigureAwait(false)
            ?? throw new FederationHistoryException("remote_unavailable");
        return (value, response.StatusCode);
    }

    /// <summary>Rejects an untrusted transport without preventing local project access.</summary>
    private HttpClient RequireClient() => _client ?? throw new FederationHistoryException("tls_peer_untrusted");

    /// <inheritdoc />
    public void Dispose() => _client?.Dispose();
}

/// <summary>Preserves the exact hub receipt and whether the current invocation created it.</summary>
/// <remarks>2026-12-17: FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
internal sealed record FederationProjectHumanIdReservation(int ContractVersion, Guid ReservationId,
    FederationHumanIdReservationRequest Request, bool Created);

/// <summary>Reads only the OAuth token fields required by the pinned Federation client.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006/012, TEST-MCP-227/233.</remarks>
internal sealed record FederationNodeGrant([property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType);

/// <summary>Serializes the Federation node's reference token response.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, TEST-MCP-227/233.</remarks>
[JsonSerializable(typeof(FederationNodeGrant))]
internal sealed partial class FederationNodeGrantJsonContext : JsonSerializerContext;
