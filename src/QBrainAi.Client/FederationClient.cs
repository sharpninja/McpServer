using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using QBrainAi.Client.Models;

namespace QBrainAi.Client;

/// <summary>
/// Client for federation management endpoints (<c>/qbrainai/federation</c>).
/// Provides runtime control of federation state: enable/disable, add/remove targets,
/// configure workspace routing rules, auto-discover targets from tunnels, get connection
/// credentials, and push local data to remote federation targets.
/// FR-MCP-077, FR-MCP-085.
/// </summary>
/// <seealso cref="QBrainAiClient.Federation"/>
public sealed class FederationClient : McpClientBase
{
    private readonly FederationAgentSource? _agent;

    /// <inheritdoc />
    public FederationClient(HttpClient http, QBrainAiClientOptions options)
        : base(http, options) => _agent = options.FederationAgent;

    internal FederationClient(HttpClient http, QBrainAiClientOptions options, WorkspacePathHolder holder)
        : base(http, options, holder) => _agent = options.FederationAgent;

    /// <summary>Attaches the declared Federation source independently of HTTP authentication.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-001/003, FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-231.</remarks>
    protected override void AppendCustomHeaders(HttpRequestMessage request)
    {
        base.AppendCustomHeaders(request);
        if (_agent is { } agent && Enum.GetName(agent) is { } name)
            request.Headers.Add("X-Federation-Agent", name);
    }

    /// <summary>Get the current federation status including all targets and workspace routes.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Full federation status snapshot.</returns>
    public async Task<FederationStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default)
        => await GetAsync<FederationStatusResponse>("qbrainai/federation/status", cancellationToken);

    /// <summary>List local proxies enrolled with the hub.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Proxy inventory.</returns>
    public async Task<List<FederationProxyInfo>> ListProxiesAsync(CancellationToken cancellationToken = default)
        => await GetAsync<List<FederationProxyInfo>>("qbrainai/federation/proxies", cancellationToken);

    /// <summary>Enroll a local proxy with the hub.</summary>
    /// <param name="request">Enrollment payload.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Accepted enrollment response.</returns>
    public async Task<FederationEnrollmentResponse> EnrollProxyAsync(
        FederationEnrollmentRequest request,
        CancellationToken cancellationToken = default)
        => await PostAsync<FederationEnrollmentResponse>("qbrainai/federation/proxies/enroll", request, cancellationToken);

    /// <summary>Record a heartbeat from an enrolled local proxy.</summary>
    /// <param name="proxyId">Proxy identifier.</param>
    /// <param name="request">Heartbeat payload.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Heartbeat response.</returns>
    public async Task<FederationHeartbeatResponse> HeartbeatAsync(
        string proxyId,
        FederationHeartbeatRequest request,
        CancellationToken cancellationToken = default)
        => await PostAsync<FederationHeartbeatResponse>(
            $"qbrainai/federation/proxies/{Encode(proxyId)}/heartbeat",
            request,
            cancellationToken);

    /// <summary>Register or update one workspace hosted by a proxy.</summary>
    /// <param name="proxyId">Proxy identifier.</param>
    /// <param name="request">Workspace registration payload.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Registered workspace info.</returns>
    public async Task<FederationWorkspaceInfo> RegisterWorkspaceAsync(
        string proxyId,
        FederationWorkspaceRegistrationRequest request,
        CancellationToken cancellationToken = default)
        => await PostAsync<FederationWorkspaceInfo>(
            $"qbrainai/federation/proxies/{Encode(proxyId)}/workspaces",
            request,
            cancellationToken);

    /// <summary>List proxy-hosted workspaces known by the hub.</summary>
    /// <param name="proxyId">Optional proxy filter.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Workspace inventory.</returns>
    public async Task<List<FederationWorkspaceInfo>> ListWorkspacesAsync(string? proxyId = null, CancellationToken cancellationToken = default)
    {
        var path = string.IsNullOrWhiteSpace(proxyId)
            ? "qbrainai/federation/workspaces"
            : $"qbrainai/federation/workspaces?proxyId={Encode(proxyId)}";
        return await GetAsync<List<FederationWorkspaceInfo>>(path, cancellationToken);
    }

    /// <summary>Return queued operation and conflict counts.</summary>
    /// <param name="proxyId">Optional proxy filter.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Queue status.</returns>
    public async Task<FederationQueueStatusResponse> GetQueueStatusAsync(string? proxyId = null, CancellationToken cancellationToken = default)
    {
        var path = string.IsNullOrWhiteSpace(proxyId)
            ? "qbrainai/federation/queue"
            : $"qbrainai/federation/queue?proxyId={Encode(proxyId)}";
        return await GetAsync<FederationQueueStatusResponse>(path, cancellationToken);
    }

    /// <summary>List federation conflicts.</summary>
    /// <param name="proxyId">Optional proxy filter.</param>
    /// <param name="openOnly">Whether to return only open conflicts.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Conflict inventory.</returns>
    public async Task<List<FederationConflictInfo>> ListConflictsAsync(
        string? proxyId = null,
        bool openOnly = true,
        CancellationToken cancellationToken = default)
    {
        var query = string.IsNullOrWhiteSpace(proxyId)
            ? $"?openOnly={openOnly}"
            : $"?proxyId={Encode(proxyId)}&openOnly={openOnly}";
        return await GetAsync<List<FederationConflictInfo>>($"qbrainai/federation/conflicts{query}", cancellationToken);
    }

    /// <summary>Return mutable state adapter coverage diagnostics.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Adapter coverage rows.</returns>
    public async Task<List<FederationStateAdapterCoverage>> GetAdapterCoverageAsync(CancellationToken cancellationToken = default)
        => await GetAsync<List<FederationStateAdapterCoverage>>("qbrainai/federation/adapters", cancellationToken);

    /// <summary>Return hub fanout rows for a proxy after a sequence.</summary>
    /// <param name="proxyId">Proxy identifier.</param>
    /// <param name="afterSequence">Exclusive sequence cursor.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Sync rows waiting for proxy acknowledgement.</returns>
    public async Task<List<FederationSyncItem>> GetSyncItemsAsync(
        string proxyId,
        long afterSequence = 0,
        CancellationToken cancellationToken = default)
        => await GetAsync<List<FederationSyncItem>>(
            $"qbrainai/federation/sync?proxyId={Encode(proxyId)}&afterSequence={afterSequence}",
            cancellationToken);

    /// <summary>Acknowledge one recipient-specific sync row.</summary>
    /// <param name="sequence">Sync sequence number.</param>
    /// <param name="request">Acknowledgement payload.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Updated operation status.</returns>
    public async Task<FederationOperationResponse> AcknowledgeSyncAsync(
        long sequence,
        FederationSyncAckRequest request,
        CancellationToken cancellationToken = default)
        => await PostAsync<FederationOperationResponse>($"qbrainai/federation/sync/{sequence}/ack", request, cancellationToken);

    /// <summary>Accept or idempotently replay one federation operation.</summary>
    /// <param name="request">Operation payload.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Operation status.</returns>
    public async Task<FederationOperationResponse> RecordOperationAsync(
        FederationOperationRequest request,
        CancellationToken cancellationToken = default)
        => await PostAsync<FederationOperationResponse>("qbrainai/federation/operations", request, cancellationToken);

    /// <summary>Acknowledge one replayed or fanned-out operation.</summary>
    /// <param name="operationId">Operation identifier.</param>
    /// <param name="request">Acknowledgement payload.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Updated operation status.</returns>
    public async Task<FederationOperationResponse> AcknowledgeOperationAsync(
        string operationId,
        FederationOperationAckRequest request,
        CancellationToken cancellationToken = default)
        => await PostAsync<FederationOperationResponse>(
            $"qbrainai/federation/operations/{Encode(operationId)}/ack",
            request,
            cancellationToken);

    /// <summary>Accept or idempotently replay one signed federation operation envelope.</summary>
    /// <param name="envelope">Signed operation envelope.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Operation status.</returns>
    public async Task<FederationOperationResponse> RecordEnvelopeAsync(
        FederationExecutionEnvelope envelope,
        CancellationToken cancellationToken = default)
        => await PostAsync<FederationOperationResponse>("qbrainai/federation/envelopes", envelope, cancellationToken);

    /// <summary>Resolve a federation conflict.</summary>
    /// <param name="conflictId">Conflict identifier.</param>
    /// <param name="request">Resolution request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Resolved conflict info.</returns>
    public async Task<FederationConflictInfo> ResolveConflictAsync(
        string conflictId,
        FederationConflictResolutionRequest request,
        CancellationToken cancellationToken = default)
        => await PostAsync<FederationConflictInfo>(
            $"qbrainai/federation/conflicts/{Encode(conflictId)}/resolve",
            request,
            cancellationToken);

    /// <summary>Enable federation proxying globally.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Updated federation status.</returns>
    public async Task<FederationStatusResponse> EnableAsync(CancellationToken cancellationToken = default)
        => await PostAsync<FederationStatusResponse>("qbrainai/federation/enable", null, cancellationToken);

    /// <summary>Disable federation proxying globally.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Updated federation status.</returns>
    public async Task<FederationStatusResponse> DisableAsync(CancellationToken cancellationToken = default)
        => await PostAsync<FederationStatusResponse>("qbrainai/federation/disable", null, cancellationToken);

    /// <summary>List all registered federation targets.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Array of federation target info objects.</returns>
    public async Task<List<FederationTargetInfo>> ListTargetsAsync(CancellationToken cancellationToken = default)
        => await GetAsync<List<FederationTargetInfo>>("qbrainai/federation/targets", cancellationToken);

    /// <summary>Add a new named federation target.</summary>
    /// <param name="request">Target configuration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The newly created target info.</returns>
    /// <exception cref="McpConflictException">A target with the same name already exists.</exception>
    public async Task<FederationTargetInfo> AddTargetAsync(FederationTargetAddRequest request, CancellationToken cancellationToken = default)
        => await PostAsync<FederationTargetInfo>("qbrainai/federation/targets", request, cancellationToken);

    /// <summary>Remove a federation target by name.</summary>
    /// <param name="name">Target name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The HTTP status code (204 on success).</returns>
    /// <exception cref="McpNotFoundException">No target with the given name exists.</exception>
    public async Task<HttpStatusCode> RemoveTargetAsync(string name, CancellationToken cancellationToken = default)
        => await SendForStatusAsync(HttpMethod.Delete, $"qbrainai/federation/targets/{Encode(name)}", null, cancellationToken);

    /// <summary>Set a target as the global default for requests with no workspace-specific route.</summary>
    /// <param name="name">Target name to set as default.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Updated federation status.</returns>
    /// <exception cref="McpNotFoundException">No target with the given name exists.</exception>
    public async Task<FederationStatusResponse> SetDefaultTargetAsync(string name, CancellationToken cancellationToken = default)
        => await PostAsync<FederationStatusResponse>($"qbrainai/federation/targets/{Encode(name)}/set-default", null, cancellationToken);

    /// <summary>Clear the global default target.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Updated federation status.</returns>
    public async Task<FederationStatusResponse> ClearDefaultTargetAsync(CancellationToken cancellationToken = default)
        => await DeleteAsync<FederationStatusResponse>("qbrainai/federation/targets/default", cancellationToken);

    /// <summary>Add or update a workspace-specific routing rule.</summary>
    /// <param name="request">Workspace path and target name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Updated route list.</returns>
    /// <exception cref="McpNotFoundException">The specified target does not exist.</exception>
    public async Task<List<WorkspaceRouteInfo>> AddRouteAsync(WorkspaceRouteRequest request, CancellationToken cancellationToken = default)
        => await PostAsync<List<WorkspaceRouteInfo>>("qbrainai/federation/routes", request, cancellationToken);

    /// <summary>Remove a workspace-specific routing rule.</summary>
    /// <param name="request">Route specifying the workspace path to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The HTTP status code (204 on success).</returns>
    /// <exception cref="McpNotFoundException">No route for the specified workspace path exists.</exception>
    public async Task<HttpStatusCode> RemoveRouteAsync(WorkspaceRouteRequest request, CancellationToken cancellationToken = default)
        => await SendForStatusAsync(HttpMethod.Delete, "qbrainai/federation/routes", request, cancellationToken);

    /// <summary>Get connection credentials so a federated peer can connect to this server.</summary>
    /// <param name="workspaceName">Display name of the workspace to look up.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Connection info including base URL, port, and API key.</returns>
    /// <exception cref="McpNotFoundException">No enabled workspace with the given name exists.</exception>
    public async Task<FederationConnectionInfo> GetConnectionAsync(string workspaceName, CancellationToken cancellationToken = default)
        => await GetAsync<FederationConnectionInfo>($"qbrainai/federation/connection?workspaceName={Encode(workspaceName)}", cancellationToken);

    /// <summary>Auto-discover federation targets from running tunnel providers.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Discovery result with count and details of newly registered targets.</returns>
    public async Task<TunnelDiscoveryResult> DiscoverFromTunnelsAsync(CancellationToken cancellationToken = default)
        => await PostAsync<TunnelDiscoveryResult>("qbrainai/federation/targets/discover-from-tunnels", null, cancellationToken);

    /// <summary>Push local data (TODOs, session logs) to the resolved federation target.</summary>
    /// <param name="types">
    /// Optional filter for which data types to push. Valid values: <c>"todos"</c>, <c>"sessionlogs"</c>.
    /// Pass <see langword="null"/> or an empty list to push all types.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Push result with success/failure counts.</returns>
    /// <exception cref="McpConflictException">Federation is disabled.</exception>
    /// <exception cref="McpNotFoundException">No federation target resolved.</exception>
    public async Task<FederationPushResult> PushAsync(IReadOnlyList<string>? types = null, CancellationToken cancellationToken = default)
        => await PostAsync<FederationPushResult>("qbrainai/federation/push", new FederationPushRequest { Types = types }, cancellationToken);


    /// <summary>Reads the version and available rights for the authorized project.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.</remarks>
    /// <param name="projectId">Exact project whose capabilities are requested.</param>
    /// <param name="cancellationToken">Cancels the capabilities read.</param>
    /// <returns>Supported version and advertised rights for the caller.</returns>
    public async Task<FederationCapabilities> GetProjectCapabilitiesAsync(Guid projectId,
        CancellationToken cancellationToken = default)
    {
        FederationCapabilities report;
        try
        {
            report = await GetAsync<FederationCapabilities>(
                $"qbrainai/federation/capabilities?projectId={projectId:D}", cancellationToken).ConfigureAwait(false);
        }
        catch (McpNotFoundException exception) when (exception.ErrorCode is null)
        {
            throw new McpConflictException("The server does not expose the versioned federation contract.",
                "unsupported_contract", false);
        }

        ValidateContractVersion(report.ContractVersion);
        return report;
    }

    /// <summary>Reads and negotiates the versioned federation contract for one project branch.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-OldServerReportsUnsupportedCapability,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231. The legacy management status never authorizes a branch write.</remarks>
    /// <param name="projectId">The immutable project identifier.</param>
    /// <param name="branch">The exact selected branch.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The typed status from the requested project and branch.</returns>
    /// <exception cref="McpConflictException">The server does not support contract version 1 or returned a different branch context.</exception>
    public async Task<FederationProjectBranchStatus> GetProjectBranchStatusAsync(
        Guid projectId, string branch, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);

        FederationProjectBranchStatus status;
        try
        {
            status = await GetAsync<FederationProjectBranchStatus>(
                $"qbrainai/federation/projects/{projectId:D}/status?branch={Encode(branch)}", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (McpNotFoundException exception) when (exception.ErrorCode is null)
        {
            throw new McpConflictException("The server does not expose the versioned federation contract.",
                "unsupported_contract", false);
        }

        ValidateBranchResponse(status.ContractVersion, status.ProjectId, status.Branch, projectId, branch);

        return status;
    }


    /// <summary>Requests an ordinary edit lease for a project, branch and authenticated session.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership and FR-MCP-183 ac-ReconnectRevalidatesContext,
    /// TR-MCP-FEDERATION-010/016 and TEST-MCP-231/237.</remarks>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="branch">Exact ordinary branch to edit.</param>
    /// <param name="sessionId">The editor's session identifier.</param>
    /// <param name="requestId">Correlation identifier retained across a request retry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching server-issued lease receipt.</returns>
    /// <exception cref="McpConflictException">The server response does not validate or the branch has a different owner.</exception>
    public async Task<FederationBranchLeaseReceipt> RequestEditLeaseAsync(
        Guid projectId, string branch, string sessionId, Guid requestId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (requestId == Guid.Empty)
            throw new ArgumentException("An edit-lease request identifier is required.", nameof(requestId));

        await GetProjectBranchStatusAsync(projectId, branch, cancellationToken).ConfigureAwait(false);
        var body = new FederationBranchLeaseBody(requestId, sessionId);
        var receipt = await PostAsync<FederationBranchLeaseReceipt>(
            $"qbrainai/federation/projects/{projectId:D}/branches/{Encode(branch)}/edit-lease", body, cancellationToken)
            .ConfigureAwait(false);

        ValidateLeaseReceipt(receipt, projectId, branch, requestId, sessionId);
        return receipt;
    }

    /// <summary>Releases the exact hosted edit lease and preserves the caller's working set.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.
    /// The release endpoint validates the original fence and can replay a lost release response.</remarks>
    /// <param name="session">The existing project, branch, editing session and lease fence.</param>
    /// <param name="requestId">Stable identifier for this release.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The exact durable release receipt from the server.</returns>
    public async Task<FederationBranchLeaseReleaseReceipt> ReleaseEditLeaseAsync(
        FederationBranchSession session, Guid requestId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.SessionId);
        if (session.LeaseFence <= 0)
            throw new McpConflictException("A current editing lease is required for this branch.", "lease_lost", false);
        if (requestId == Guid.Empty)
            throw new ArgumentException("An edit-lease release identifier is required.", nameof(requestId));

        await GetProjectBranchStatusAsync(session.ProjectId, session.Branch, cancellationToken).ConfigureAwait(false);
        var receipt = await PostAsync<FederationBranchLeaseReleaseReceipt>(
            $"qbrainai/federation/projects/{session.ProjectId:D}/branches/{Encode(session.Branch)}/edit-lease/release",
            new FederationBranchLeaseReleaseBody(requestId), headers => AddBranchLeaseHeaders(headers, session), cancellationToken)
            .ConfigureAwait(false);
        ValidateBranchResponse(receipt.ContractVersion, receipt.ProjectId, receipt.Branch, session.ProjectId, session.Branch);
        if (receipt.RequestId != requestId || receipt.ReleasedFence != session.LeaseFence ||
            receipt.ReleasedUtc == default || !string.Equals(receipt.SessionId, session.SessionId, StringComparison.Ordinal))
            throw new McpConflictException("The lease release receipt does not match the requested edit lease.", "invalid_request", false);
        return receipt;
    }

    /// <summary>Reads the exact native branch state for a separately authorized edit-lease takeover.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="branch">Exact branch to review.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching fence, head, working root and staged root for review.</returns>
    public async Task<FederationBranchTakeoverPreview> PreviewEditTakeoverAsync(
        Guid projectId, string branch, CancellationToken cancellationToken = default)
    {
        await GetProjectBranchStatusAsync(projectId, branch, cancellationToken).ConfigureAwait(false);
        var preview = await GetAsync<FederationBranchTakeoverPreview>(
            $"qbrainai/federation/projects/{projectId:D}/branches/{Encode(branch)}/edit-lease/takeover", cancellationToken)
            .ConfigureAwait(false);
        ValidateBranchResponse(preview.ContractVersion, preview.ProjectId, preview.Branch, projectId, branch);
        ValidateTakeoverPreview(preview);
        return preview;
    }

    /// <summary>Submits an explicit lease takeover for the reviewed branch state without refreshing the reviewed values.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    /// <param name="review">The exact server preview the operator reviewed.</param>
    /// <param name="sessionId">The authorized successor editing session.</param>
    /// <param name="requestId">Stable identifier for retries of this takeover.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The validated server receipt for the new editing lease.</returns>
    public async Task<FederationBranchLeaseReceipt> TakeoverEditLeaseAsync(
        FederationBranchTakeoverPreview review, string sessionId, Guid requestId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (requestId == Guid.Empty)
            throw new ArgumentException("An edit takeover request identifier is required.", nameof(requestId));
        ValidateTakeoverPreview(review);
        await GetProjectBranchStatusAsync(review.ProjectId, review.Branch, cancellationToken).ConfigureAwait(false);
        var body = new FederationBranchTakeoverBody(requestId, sessionId, review.ExpectedFence, review.ExpectedHead,
            review.ExpectedWorkingSet, review.ExpectedStagedRoot);
        var receipt = await PostAsync<FederationBranchLeaseReceipt>(
            $"qbrainai/federation/projects/{review.ProjectId:D}/branches/{Encode(review.Branch)}/edit-lease/takeover", body,
            cancellationToken).ConfigureAwait(false);
        ValidateLeaseReceipt(receipt, review.ProjectId, review.Branch, requestId, sessionId);
        if (receipt.LeaseFence != review.ExpectedFence + 1 ||
            !string.Equals(receipt.WorkingSetFingerprint, review.ExpectedWorkingSet, StringComparison.Ordinal))
            throw new McpConflictException("The takeover receipt does not match the reviewed branch state.", "lease_lost", false);
        return receipt;
    }

    /// <summary>Revalidates a reconnecting session's exact branch and fence with the server.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-ReconnectRevalidatesContext,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231. A refusal leaves the supplied visible session intact.</remarks>
    /// <param name="session">Selected project, branch and previously issued fence.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The server's verified selection and head.</returns>
    /// <exception cref="McpConflictException">The contract, scope or issued lease does not validate.</exception>
    public async Task<FederationBranchSelectionResult> RevalidateBranchSessionAsync(
        FederationBranchSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.SessionId);

        if (session.LeaseFence <= 0)
            throw new McpConflictException("A current editing lease is required for this branch.", "lease_lost", false);

        await GetProjectBranchStatusAsync(session.ProjectId, session.Branch, cancellationToken).ConfigureAwait(false);
        var request = new FederationBranchSelectBody(Guid.NewGuid(), session.SessionId, session.Branch, session.LeaseFence);
        var selection = await PostAsync<FederationBranchSelectionResult>(
            $"qbrainai/federation/projects/{session.ProjectId:D}/branches/select", request, cancellationToken)
            .ConfigureAwait(false);

        ValidateBranchResponse(selection.ContractVersion, selection.ProjectId, selection.Branch, session.ProjectId, session.Branch);
        if (!string.Equals(selection.SessionId, session.SessionId, StringComparison.Ordinal))
            throw new McpConflictException("The federation selection does not match the requested editing session.", "lease_lost", false);

        return selection;
    }

    /// <summary>Commits reviewed local branch work after checking the server contract and current session lease.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-OldServerReportsUnsupportedCapability
    /// and ac-ReconnectRevalidatesContext, TR-MCP-FEDERATION-010 and TEST-MCP-231.
    /// The server checks the fence again at commit admission, including after another session takes the lease.</remarks>
    /// <param name="session">Selected branch and its server-issued edit lease.</param>
    /// <param name="commit">Reviewed commit inputs and stable request identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Typed result from the exact branch commit route.</returns>
    /// <exception cref="McpConflictException">The contract, scope, lease or reviewed revision does not validate.</exception>
    public async Task<FederationBranchCommitResult> CommitBranchAsync(
        FederationBranchSession session, FederationBranchCommit commit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        await RevalidateBranchSessionAsync(session, cancellationToken).ConfigureAwait(false);

        var body = new FederationBranchCommitBody(commit.RequestId, commit.ExpectedHead, commit.ExpectedWorkingSet,
            session.LeaseFence, commit.Author, commit.Message);
        var result = await PostAsync<FederationBranchCommitResult>(
            $"qbrainai/federation/projects/{session.ProjectId:D}/branches/{Encode(session.Branch)}/commits", body,
            headers => AddBranchLeaseHeaders(headers, session), cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, session.ProjectId, session.Branch);
        return result;
    }

    /// <summary>Requests first publication of an exact authored feature under the current editing lease.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
    /// Admission is local. The ordinary worker publishes the authored request and obtains the hub receipt.</remarks>
    /// <param name="session">The selected project and branch with the server-issued editing lease.</param>
    /// <param name="requestId">The original authored publication identifier.</param>
    /// <param name="expectedHead">The committed head the caller explicitly intends to share.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Admission of the exact request for worker delivery.</returns>
    public async Task<FederationFirstShareAdmission> ShareAuthoredPublicationAsync(
        FederationBranchSession session, Guid requestId, string expectedHead, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedHead);
        if (requestId == Guid.Empty)
            throw new ArgumentException("An authored publication request identifier is required.", nameof(requestId));

        await RevalidateBranchSessionAsync(session, cancellationToken).ConfigureAwait(false);
        var path = $"qbrainai/federation/projects/{session.ProjectId:D}/branches/{Encode(session.Branch)}/publication/{requestId:D}/share";
        var admission = await PostAsync<FederationFirstShareAdmission>(path, new FederationFirstShareBody(expectedHead),
            headers => AddBranchLeaseHeaders(headers, session), cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(admission.ContractVersion, admission.ProjectId, admission.Branch, session.ProjectId, session.Branch);
        if (admission.RequestId != requestId || !string.Equals(admission.ExpectedHead, expectedHead, StringComparison.Ordinal))
            throw new McpConflictException("The first-share admission did not match the authored request.", "invalid_request", false);

        return admission;
    }

    /// <summary>Queues synchronization for an exact branch using a stable demand identifier.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// and FR-MCP-183 ac-EveryPluginUsesSameContract. TR-MCP-FEDERATION-006/008/010 and TEST-MCP-227/229/231.</remarks>
    /// <param name="projectId">The authorized project identifier.</param>
    /// <param name="branch">The exact branch to synchronize.</param>
    /// <param name="requestId">The same demand identifier to submit on retry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The correlated hub demand receipt.</returns>
    public async Task<FederationBranchSyncReceipt> RequestBranchSyncAsync(Guid projectId, string branch, Guid requestId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        if (requestId == Guid.Empty)
            throw new ArgumentException("A synchronization request identifier is required.", nameof(requestId));

        await GetProjectBranchStatusAsync(projectId, branch, cancellationToken).ConfigureAwait(false);
        var receipt = await PostAsync<FederationBranchSyncReceipt>(
            $"qbrainai/federation/projects/{projectId:D}/branches/{Encode(branch)}/sync",
            new FederationBranchSyncBody(requestId), cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(receipt.ContractVersion, receipt.ProjectId, receipt.Branch, projectId, branch);
        if (receipt.RequestId != requestId || receipt.ReceiptId == Guid.Empty ||
            receipt.HubEpoch == Guid.Empty || receipt.DesiredGeneration is not > 0)
            throw new McpConflictException("The hub did not return the exact synchronization demand receipt.", "invalid_request", false);
        return receipt;
    }

    /// <summary>Reads evidence for the exact authored publication request on a branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and FR-MCP-183 ac-EveryPluginUsesSameContract.
    /// TR-MCP-FEDERATION-008/010 and TEST-MCP-229/231.</remarks>
    /// <param name="projectId">The authorized project identifier.</param>
    /// <param name="branch">The exact branch of the authored request.</param>
    /// <param name="requestId">The original authored publication identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The publication status and any verified receipt from the current hub epoch.</returns>
    public Task<FederationAuthoredPublicationStatus> GetAuthoredPublicationStatusAsync(Guid projectId, string branch,
        Guid requestId, CancellationToken cancellationToken = default) =>
        ReadPublicationOperationAsync(projectId, branch, requestId, null, cancellationToken);

    /// <summary>Resumes the existing authored operation, retaining its original request identifier.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    /// <param name="projectId">The authorized project identifier.</param>
    /// <param name="branch">The exact branch of the authored request.</param>
    /// <param name="requestId">The original authored publication identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The status observed for this request.</returns>
    public Task<FederationAuthoredPublicationStatus> ResumeAuthoredPublicationAsync(Guid projectId, string branch,
        Guid requestId, CancellationToken cancellationToken = default) =>
        ReadPublicationOperationAsync(projectId, branch, requestId, "resume", cancellationToken);

    /// <summary>Cancels remaining local delivery of a confirmed authored publication.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    /// <param name="projectId">The authorized project identifier.</param>
    /// <param name="branch">The exact branch of the authored request.</param>
    /// <param name="requestId">The original authored publication identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Publication evidence with the durable cancellation outcome.</returns>
    public Task<FederationAuthoredPublicationStatus> CancelAuthoredPublicationAsync(Guid projectId, string branch,
        Guid requestId, CancellationToken cancellationToken = default) =>
        ReadPublicationOperationAsync(projectId, branch, requestId, "cancel", cancellationToken);

    /// <summary>Dispatches an authored operation command and verifies its versioned scope and receipts.</summary>
    private async Task<FederationAuthoredPublicationStatus> ReadPublicationOperationAsync(Guid projectId, string branch,
        Guid requestId, string? action, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        if (requestId == Guid.Empty)
            throw new ArgumentException("An authored publication request identifier is required.", nameof(requestId));

        var path = $"qbrainai/federation/projects/{projectId:D}/branches/{Encode(branch)}/publication/{requestId:D}";
        var result = action is null
            ? await GetAsync<FederationAuthoredPublicationStatus>(path, cancellationToken).ConfigureAwait(false)
            : await PostAsync<FederationAuthoredPublicationStatus>($"{path}/{action}", null, cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, projectId, branch);
        var validOutcome = result.Outcome switch
        {
            "published" => result.ReceiptId is { } receiptId && receiptId != Guid.Empty &&
                result.PublishedHead == result.CandidateHead && result.PublishedGeneration is > 0,
            "unconfirmed" => result.ReceiptId is null && result.PublishedHead is null && result.PublishedGeneration is null,
            _ => false,
        };
        var validCancellation = result.CancellationOutcome switch
        {
            "cancelled_remaining_work" or "no_remaining_work" => result.Outcome == "published" &&
                result.CancellationReceiptId is { } cancellationId && cancellationId != Guid.Empty,
            null => action != "cancel" && result.CancellationReceiptId is null,
            _ => false,
        };
        if (result.RequestId != requestId || result.HubEpoch == Guid.Empty || string.IsNullOrWhiteSpace(result.NodeId) ||
            string.IsNullOrWhiteSpace(result.CandidateHead) || !validOutcome || !validCancellation)
            throw new McpConflictException("The hub did not return a valid status for the exact publication request.", "invalid_request", false);
        return result;
    }

    /// <summary>Lists local branches, including branches with stale publication observations.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-StaleBranchReportedNotDeleted, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    /// <param name="projectId">The enrolled project identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The scoped branch list and publication observations.</returns>
    public async Task<FederationBranchList> ListProjectBranchesAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var list = await GetAsync<FederationBranchList>($"qbrainai/federation/projects/{projectId:D}/branches", cancellationToken)
            .ConfigureAwait(false);
        ValidateBranchResponse(list.ContractVersion, list.ProjectId, string.Empty, projectId, string.Empty);
        return list;
    }

    /// <summary>Creates a branch at the exact source head the caller supplied for review.</summary>
    /// <remarks>2026-12-16: FR-MCP-177 and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-225 and TEST-MCP-231.</remarks>
    /// <param name="projectId">The enrolled project identifier.</param>
    /// <param name="creation">The named source, its reviewed head, and the new branch.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The scoped local branch creation result.</returns>
    public async Task<FederationBranchCreationResult> CreateProjectBranchAsync(Guid projectId, FederationBranchCreate creation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(creation);
        await GetProjectBranchStatusAsync(projectId, creation.SourceBranch, cancellationToken).ConfigureAwait(false);
        var result = await PostAsync<FederationBranchCreationResult>(
            $"qbrainai/federation/projects/{projectId:D}/branches", creation, cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, projectId, creation.Branch);
        if (!string.Equals(result.Head, creation.ExpectedHead, StringComparison.Ordinal))
            throw new McpConflictException("The created branch does not match the reviewed source head.", "invalid_request", false);
        return result;
    }

    /// <summary>Merges the reviewed source into the target branch using its current editing lease.</summary>
    /// <remarks>2026-12-16: FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-004/010 and TEST-MCP-225/231.</remarks>
    /// <param name="session">The selected target branch and its current editing lease.</param>
    /// <param name="merge">The exact reviewed heads, source branch and stable request identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The scoped merge commit and publication state.</returns>
    public async Task<FederationBranchCommitResult> MergeProjectBranchesAsync(FederationBranchSession session,
        FederationBranchMerge merge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(merge);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.SessionId);
        if (session.LeaseFence <= 0)
            throw new McpConflictException("A current editing lease is required for the target branch.", "lease_lost", false);

        await GetProjectBranchStatusAsync(session.ProjectId, session.Branch, cancellationToken).ConfigureAwait(false);
        var body = new FederationBranchMergeBody(merge.RequestId, merge.SourceBranch, session.Branch,
            merge.ExpectedSourceHead, merge.ExpectedTargetHead, session.LeaseFence, merge.Message);
        var result = await PostAsync<FederationBranchCommitResult>(
            $"qbrainai/federation/projects/{session.ProjectId:D}/branches/merge", body,
            headers => AddBranchLeaseHeaders(headers, session), cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, session.ProjectId, session.Branch);
        return result;
    }

    /// <summary>Reads sanitized changes between two revisions.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="branch">Exact branch to inspect.</param>
    /// <param name="from">Starting revision.</param>
    /// <param name="to">Ending revision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The scoped branch read result.</returns>
    public async Task<FederationBranchDiff> GetBranchDiffAsync(
        Guid projectId, string branch, string from, string to, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        ArgumentException.ThrowIfNullOrWhiteSpace(to);
        var result = await GetAsync<FederationBranchDiff>(
            $"qbrainai/federation/projects/{projectId:D}/diff?branch={Encode(branch)}&from={Encode(from)}&to={Encode(to)}", cancellationToken)
            .ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, projectId, branch);
        return result;
    }

    /// <summary>Reads a sanitized page of native branch history.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="branch">Exact branch to inspect.</param>
    /// <param name="count">Maximum number of commits.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The scoped branch read result.</returns>
    public async Task<FederationBranchHistory> GetBranchHistoryAsync(
        Guid projectId, string branch, int count = 100, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        var result = await GetAsync<FederationBranchHistory>(
            $"qbrainai/federation/projects/{projectId:D}/history?branch={Encode(branch)}&count={count.ToString(CultureInfo.InvariantCulture)}", cancellationToken)
            .ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, projectId, branch);
        return result;
    }

    /// <summary>Reads the reviewed head and working set before committing.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="branch">Exact branch to inspect.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The scoped branch read result.</returns>
    public async Task<FederationBranchCommitPreview> GetBranchCommitPreviewAsync(
        Guid projectId, string branch, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        var result = await GetAsync<FederationBranchCommitPreview>(
            $"qbrainai/federation/projects/{projectId:D}/commit-preview?branch={Encode(branch)}", cancellationToken)
            .ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, projectId, branch);
        return result;
    }

    /// <summary>Lists conflict reviews on the exact project branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-SameCellConflictNeedsReview and TEST-MCP-228.</remarks>
    /// <param name="projectId">The authorized project.</param>
    /// <param name="branch">The exact branch.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Archived reviews for that branch.</returns>
    public async Task<FederationProjectReviewList> ListProjectReviewsAsync(Guid projectId, string branch,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        var result = await GetAsync<FederationProjectReviewList>(
            $"qbrainai/federation/projects/{projectId:D}/conflicts?branch={Encode(branch)}", cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, projectId, branch);
        if (result.Items is null || result.Items.Any(item => item.ProjectId != projectId || item.Branch != branch || item.ReviewId == Guid.Empty))
            throw new McpConflictException("The server returned an out-of-scope review.", "invalid_request", false);
        return result;
    }

    /// <summary>Reads the archived alternatives for the exact review.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-SameCellConflictNeedsReview/ac-DeleteUpdateNeedsReview and TEST-MCP-228.</remarks>
    /// <param name="projectId">The authorized project.</param>
    /// <param name="branch">The exact branch.</param>
    /// <param name="reviewId">The durable review identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The archived alternatives.</returns>
    public Task<FederationProjectReviewInspection> GetProjectReviewAsync(Guid projectId, string branch, Guid reviewId,
        CancellationToken cancellationToken = default) => ReadProjectReviewAsync(projectId, branch, reviewId, false, cancellationToken);

    /// <summary>Previews the review against the current local and incoming heads.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected and TEST-MCP-228.</remarks>
    /// <param name="projectId">The authorized project.</param>
    /// <param name="branch">The exact branch.</param>
    /// <param name="reviewId">The durable review identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The exact alternatives and verified working set.</returns>
    public Task<FederationProjectReviewInspection> PreviewProjectReviewAsync(Guid projectId, string branch, Guid reviewId,
        CancellationToken cancellationToken = default) => ReadProjectReviewAsync(projectId, branch, reviewId, true, cancellationToken);

    /// <summary>Validates the scoped response for an archived review or current-head preview.</summary>
    private async Task<FederationProjectReviewInspection> ReadProjectReviewAsync(Guid projectId, string branch, Guid reviewId,
        bool preview, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        if (reviewId == Guid.Empty)
            throw new ArgumentException("A review identifier is required.", nameof(reviewId));
        var path = $"qbrainai/federation/projects/{projectId:D}/conflicts/{reviewId:D}{(preview ? "/preview" : "")}?branch={Encode(branch)}";
        var result = await GetAsync<FederationProjectReviewInspection>(path, cancellationToken).ConfigureAwait(false);
        if (result.Review is not { } review || review.ReviewId != reviewId ||
            (preview && string.IsNullOrWhiteSpace(result.WorkingSet)))
            throw new McpConflictException("The server did not return the exact requested review.", "invalid_request", false);
        ValidateBranchResponse(result.ContractVersion, review.ProjectId, review.Branch, projectId, branch);
        return result;
    }

    /// <summary>Reads durable operator notices and their server-owned ages.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
    /// <param name="projectId">The authorized project.</param>
    /// <param name="branch">The exact branch.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The branch's existing operator notices.</returns>
    public async Task<FederationProjectReviewInbox> GetProjectReviewInboxAsync(Guid projectId, string branch,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        var result = await GetAsync<FederationProjectReviewInbox>(
            $"qbrainai/federation/projects/{projectId:D}/conflicts/inbox?branch={Encode(branch)}", cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, projectId, branch);
        return result;
    }

    /// <summary>Submits the explicit resolution for the exact reviewed heads and current editing lease.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-228/231.</remarks>
    /// <param name="session">The selected project, exact branch and editing lease.</param>
    /// <param name="reviewId">The durable review identifier.</param>
    /// <param name="resolution">The reviewed heads, stable request identifier and explicit choice.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result of the scoped resolution operation.</returns>
    public async Task<FederationProjectReviewResult> ResolveProjectReviewAsync(FederationBranchSession session, Guid reviewId,
        FederationProjectReviewResolution resolution, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Branch);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.SessionId);
        if (session.LeaseFence <= 0)
            throw new McpConflictException("A current editing lease is required to resolve the review.", "lease_lost", false);
        if (reviewId == Guid.Empty)
            throw new ArgumentException("A review identifier is required.", nameof(reviewId));

        await GetProjectBranchStatusAsync(session.ProjectId, session.Branch, cancellationToken).ConfigureAwait(false);
        var result = await PostAsync<FederationProjectReviewResult>(
            $"qbrainai/federation/projects/{session.ProjectId:D}/conflicts/{reviewId:D}/resolve?branch={Encode(session.Branch)}", resolution,
            headers => AddBranchLeaseHeaders(headers, session), cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, session.ProjectId, session.Branch);
        if (result.ReviewId != reviewId)
            throw new McpConflictException("The resolution does not match the requested review.", "invalid_request", false);
        return result;
    }

    /// <summary>Adds the editing session and lease fence to this request only.</summary>
    private static void AddBranchLeaseHeaders(HttpRequestHeaders headers, FederationBranchSession session)
    {
        headers.Add("X-Session-Id", session.SessionId);
        headers.Add("X-Federation-Lease-Fence", session.LeaseFence.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Checks the reviewed response before exposing it or submitting a takeover.</summary>
    private static void ValidateTakeoverPreview(FederationBranchTakeoverPreview preview)
    {
        ValidateBranchResponse(preview.ContractVersion, preview.ProjectId, preview.Branch, preview.ProjectId, preview.Branch);
        if (preview.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(preview.Branch) ||
            preview.ExpectedFence is <= 0 or long.MaxValue || string.IsNullOrWhiteSpace(preview.ExpectedHead) ||
            string.IsNullOrWhiteSpace(preview.ExpectedWorkingSet) || string.IsNullOrWhiteSpace(preview.ExpectedStagedRoot))
            throw new McpConflictException("The exact branch fence and reviewed roots are required for a takeover.", "invalid_request", false);
    }

    /// <summary>Checks that an editing lease receipt belongs to the exact caller's request and session.</summary>
    private static void ValidateLeaseReceipt(FederationBranchLeaseReceipt receipt, Guid projectId, string branch,
        Guid requestId, string sessionId)
    {
        ValidateBranchResponse(receipt.ContractVersion, receipt.ProjectId, receipt.Branch, projectId, branch);
        if (receipt.RequestId != requestId)
            throw new McpConflictException("The edit-lease response does not match the request.", "invalid_request", false);
        if (receipt.LeaseFence <= 0 || receipt.ExpiresUtc == default || string.IsNullOrWhiteSpace(receipt.WorkingSetFingerprint) ||
            !string.Equals(receipt.SessionId, sessionId, StringComparison.Ordinal))
            throw new McpConflictException("The response does not contain a valid lease for the requested session.", "lease_lost", false);
    }

    /// <summary>Plans the seed of an exact operator-authorized, registered frozen source.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-ChangedSnapshotRejected, FR-MCP-182 ac-DifferentIdsSameTodoDetected
    /// and ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009/014, TEST-MCP-230/235.</remarks>
    /// <param name="projectId">Exact enrolled project.</param>
    /// <param name="migrationId">Stable ID to carry into the later attempt.</param>
    /// <param name="source">Server-side registration name for the frozen source.</param>
    /// <param name="cancellationToken">Cancels source inspection.</param>
    /// <returns>Frozen source and identity evidence for operator review.</returns>
    public async Task<FederationMigrationSeedPlan> PlanSeedMigrationAsync(Guid projectId, Guid migrationId, string source,
        CancellationToken cancellationToken = default)
    {
        var plan = await PostAsync<FederationMigrationSeedPlan>("qbrainai/federation/migration/plan",
            new FederationMigrationPlanningBody(migrationId, projectId, source, "seed"), cancellationToken).ConfigureAwait(false);
        ValidateSeedPlan(plan, projectId, migrationId);
        return plan;
    }

    /// <summary>Plans reconciliation with the exact published seed and any submitted review choices.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and
    /// ac-MigrationJoinDivergentRowRequiresReview, TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
    /// <param name="projectId">Exact enrolled project.</param>
    /// <param name="migrationId">Stable ID to carry into the later attempt.</param>
    /// <param name="source">Server-side registration name for the frozen source.</param>
    /// <param name="joinReview">Exact approved row choices to include in the plan.</param>
    /// <param name="cancellationToken">Cancels source and seed inspection.</param>
    /// <returns>Frozen source, baseline, and scoped row evidence for operator review.</returns>
    public async Task<FederationMigrationJoinPlan> PlanJoinMigrationAsync(Guid projectId, Guid migrationId, string source,
        IReadOnlyList<FederationMigrationJoinDecision>? joinReview = null, CancellationToken cancellationToken = default)
    {
        var plan = await PostAsync<FederationMigrationJoinPlan>("qbrainai/federation/migration/plan",
            new FederationMigrationPlanningBody(migrationId, projectId, source, "join", joinReview), cancellationToken).ConfigureAwait(false);
        ValidateSeedPlan(plan.Source, projectId, migrationId);
        if (plan.Mode != "join" || plan.Baseline?.ProjectId != projectId || plan.Baseline.Branch != "main" ||
            plan.Baseline.HubEpoch == Guid.Empty || string.IsNullOrWhiteSpace(plan.Baseline.SeedHead) ||
            string.IsNullOrWhiteSpace(plan.Baseline.PublishedHead) || string.IsNullOrWhiteSpace(plan.ManifestHash))
            throw new McpConflictException("The migration join plan does not match the expected project and baseline.",
                "invalid_request", false);

        return plan;
    }

    /// <summary>Reads an authorized project's local audit delivery evidence.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-184 ac-AuditReachesHub and ac-AuditRetryIdempotent,
    /// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-010 and TEST-MCP-231/232.</remarks>
    /// <param name="projectId">The exact project whose delivery evidence is requested.</param>
    /// <param name="cancellationToken">Cancels the status read.</param>
    /// <returns>Counts of pending deliveries and acknowledged deliveries retained by the local node.</returns>
    /// <exception cref="McpConflictException">The server response fails contract or project validation.</exception>
    public async Task<FederationAuditDeliveryStatus> GetProjectAuditDeliveryStatusAsync(Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var status = await GetAsync<FederationAuditDeliveryStatus>(
            $"qbrainai/federation/projects/{projectId:D}/audit/delivery-status", cancellationToken).ConfigureAwait(false);
        ValidateContractVersion(status.ContractVersion);
        if (status.ProjectId != projectId || projectId == Guid.Empty || string.IsNullOrWhiteSpace(status.NodeId) ||
            status.Pending < 0 || status.LocallyAcknowledged < 0)
            throw new McpConflictException("The audit delivery response does not match the requested project.",
                "invalid_request", false);

        return status;
    }

    /// <summary>Discovers the local project for the exact workspace already authorized by the client.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
    /// <param name="cancellationToken">Cancels the project discovery.</param>
    /// <returns>The authorized project and selected branch.</returns>
    public async Task<FederationWorkspaceEnrollment> GetWorkspaceEnrollmentAsync(CancellationToken cancellationToken = default)
    {
        var selection = await GetAsync<FederationWorkspaceEnrollment>("qbrainai/federation/projects/enrollment", cancellationToken)
            .ConfigureAwait(false);
        ValidateContractVersion(selection.ContractVersion);
        if (selection.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(selection.Branch) ||
            string.IsNullOrWhiteSpace(selection.SchemaVersion))
            throw new McpConflictException("The selected project enrollment is incomplete.", "invalid_request", false);

        return selection;
    }

    /// <summary>Clones the selected project branch and preserves any scoped destination refusal from the server.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics and ac-CloneRefusesNonemptyTarget;
    /// TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
    /// <param name="projectId">The exact project selected through discovery.</param>
    /// <param name="request">The selected branch and operation correlation ID.</param>
    /// <param name="cancellationToken">Cancels the clone.</param>
    /// <returns>Receipt for the exact clone attempt.</returns>
    public async Task<FederationProjectCloneReceipt> CloneProjectAsync(Guid projectId, FederationProjectCloneRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await PostAsync<FederationProjectCloneReceipt>($"qbrainai/federation/projects/{projectId:D}/clone",
            request, cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(result.ContractVersion, result.ProjectId, result.Branch, projectId, request.Branch);
        if (result.RequestId != request.RequestId || result.Outcome != "cloned")
            throw new McpConflictException("The clone receipt does not match the selected attempt.", "invalid_request", false);

        return result;
    }

    /// <summary>Reads recorded aliases and provisional reservation evidence for the exact migration plan.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    /// <param name="projectId">Exact authorized project.</param>
    /// <param name="migrationId">Exact migration attempt.</param>
    /// <param name="source">Server-registered source.</param>
    /// <param name="manifestHash">Expected digest returned by the seed dry run.</param>
    /// <param name="cancellationToken">Cancels the read-only review.</param>
    /// <returns>The frozen origin and live reservation evidence for review.</returns>
    public async Task<FederationMigrationIdentityReview> ReadMigrationIdentityReviewAsync(Guid projectId, Guid migrationId,
        string source, string manifestHash, CancellationToken cancellationToken = default)
    {
        var path = $"qbrainai/federation/projects/{projectId:D}/identity-review" +
            $"?migrationId={migrationId:D}&source={Encode(source)}&manifestHash={Encode(manifestHash)}";
        var review = await GetAsync<FederationMigrationIdentityReview>(path, cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(review.ContractVersion, review.ProjectId, string.Empty, projectId, string.Empty);
        if (review.MigrationId != migrationId || !string.Equals(review.ManifestHash, manifestHash, StringComparison.Ordinal))
            throw new McpConflictException("The identity review does not match the expected frozen migration plan.",
                "migration_source_changed", false);

        return review;
    }

    /// <summary>Resolves a legacy ID in the selected project's permanent alias map.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-PluginIdentityDiagnostics,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-229/231.</remarks>
    /// <param name="projectId">Exact project containing the alias.</param>
    /// <param name="entityKind">Identity family such as Todo.</param>
    /// <param name="legacyId">Exact legacy ID, including its original spelling.</param>
    /// <param name="originNodeId">Optional origin required to resolve ambiguous IDs.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The canonical ID and the verified lookup scope.</returns>
    public async Task<FederationAliasLookup> ResolveProjectAliasAsync(Guid projectId, string entityKind, string legacyId,
        string? originNodeId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyId);
        if (originNodeId is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(originNodeId);

        var path = $"qbrainai/federation/projects/{projectId:D}/ids/aliases?entityKind={Encode(entityKind)}&legacyId={Encode(legacyId)}";
        if (originNodeId is not null)
            path += $"&originNodeId={Encode(originNodeId)}";

        var alias = await GetAsync<FederationAliasLookup>(path, cancellationToken).ConfigureAwait(false);
        ValidateBranchResponse(alias.ContractVersion, alias.ProjectId, string.Empty, projectId, string.Empty);
        if (!string.Equals(alias.EntityKind, entityKind, StringComparison.Ordinal) ||
            !string.Equals(alias.LegacyId, legacyId, StringComparison.Ordinal) ||
            !string.Equals(alias.OriginNodeId, originNodeId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(alias.CanonicalId))
            throw new McpConflictException("The Federation alias response does not match the requested identity.",
                "invalid_request", false);

        return alias;
    }

    /// <summary>Reserves a human ID for the authorized project or reads the original receipt on exact retry.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-SimultaneousHumanIdReservation,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-230/231.</remarks>
    /// <param name="projectId">Exact authorized project.</param>
    /// <param name="requestId">Stable request ID reused during a retry.</param>
    /// <param name="entityKind">Identity family in the project.</param>
    /// <param name="humanId">Requested human ID.</param>
    /// <param name="cancellationToken">Cancels waiting for the reservation.</param>
    /// <returns>The verified reservation and its create or replay disposition.</returns>
    public async Task<FederationProjectHumanIdReservation> ReserveProjectHumanIdAsync(Guid projectId, Guid requestId,
        string entityKind, string humanId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(humanId);
        if (requestId == Guid.Empty)
            throw new ArgumentException("A reservation request ID is required.", nameof(requestId));

        var receipt = await PostAsync<FederationProjectHumanIdReservation>(
            $"qbrainai/federation/projects/{projectId:D}/ids/reservations",
            new FederationProjectHumanIdRequestBody(requestId, entityKind, humanId), cancellationToken).ConfigureAwait(false);
        ValidateContractVersion(receipt.ContractVersion);
        if (receipt.ReservationId == Guid.Empty || receipt.Request is not { } request ||
            request.ProjectId != projectId || request.RequestId != requestId ||
            !string.Equals(request.EntityKind, entityKind, StringComparison.Ordinal) ||
            !string.Equals(request.HumanId, humanId, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(request.NodeId))
            throw new McpConflictException("The Federation reservation receipt does not match the requested identity.",
                "invalid_request", false);

        return receipt;
    }

    /// <summary>Executes a configured Federation owner operation through the authenticated operator endpoint.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.</remarks>
    /// <param name="operation">Provision an owner, enroll a node, or rotate the configured client secret.</param>
    /// <param name="request">Exact preapproved project, node and owner identities.</param>
    /// <param name="cancellationToken">Cancels waiting for the operator operation.</param>
    /// <returns>The operation applied or observed for the same binding.</returns>
    public async Task<FederationOwnerManagementResult> ManageProjectOwnerAsync(string operation,
        FederationOwnerManagementRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (operation is not ("provision-owner" or "enroll-node" or "rotate-client-secret"))
            throw new ArgumentOutOfRangeException(nameof(operation));

        var receipt = await PostAsync<FederationOwnerManagementResult>($"qbrainai/federation/identity-management/{operation}",
            request, cancellationToken).ConfigureAwait(false);
        ValidateContractVersion(receipt.ContractVersion);
        if (receipt.ProjectId != request.ProjectId || receipt.NodeId != request.NodeId ||
            receipt.OwnerSubjectId != request.OwnerSubjectId || receipt.Operation != operation)
            throw new McpConflictException("The Federation owner response does not match the approved identity operation.",
                "invalid_request", false);

        return receipt;
    }

    /// <summary>Runs, resumes, verifies, or aborts an approved isolated migration through the operator API.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-001/002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235.</remarks>
    /// <param name="operation">The supported lifecycle operation to invoke on the server.</param>
    /// <param name="request">Exact source and approved manifest for the selected attempt.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The exact attempt's scoped migration evidence.</returns>
    public Task<FederationMigrationExecutionReceipt> ExecuteMigrationAsync(FederationMigrationOperation operation,
        FederationMigrationExecutionRequest request, CancellationToken cancellationToken = default) =>
        PostMigrationAsync(operation switch
        {
            FederationMigrationOperation.Run => "run",
            FederationMigrationOperation.Resume => "resume",
            FederationMigrationOperation.Verify => "verify",
            FederationMigrationOperation.Abort => "abort",
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        }, request, cancellationToken);

    /// <summary>Reads the durable state of one isolated seed attempt from the operator API.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
    /// <param name="request">Exact source and approved manifest for the seed attempt.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The exact attempt's retained seed state.</returns>
    public async Task<FederationMigrationExecutionReceipt> GetSeedMigrationStatusAsync(FederationMigrationExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Mode != "seed" || request.JoinReview is not null)
            throw new ArgumentException("Seed status requires an approved seed attempt.", nameof(request));

        var path = $"qbrainai/federation/migration/status?migrationId={request.MigrationId:D}&projectId={request.ProjectId:D}" +
            $"&source={Encode(request.Source)}&manifestHash={Encode(request.ManifestHash)}" +
            $"&sourceFingerprint={Encode(request.SourceFingerprint)}&mode=seed";
        var result = await GetAsync<FederationMigrationExecutionReceipt>(path, cancellationToken).ConfigureAwait(false);
        return ValidateMigrationExecution(result, request);
    }

    /// <summary>Checks reviewed main and the exact audit roster through the operator readiness route.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, FR-MCP-184 ac-AuditBackfillVerified;
    /// TR-MCP-FEDERATION-011/014 and TEST-MCP-232/235. The route checks readiness without changing provider routing.</remarks>
    /// <param name="request">Exact frozen join source, manifest, and reviewed row decisions.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>Verified main and hub-epoch audit evidence for the approved join.</returns>
    public async Task<FederationMigrationExecutionReceipt> CheckJoinCutoverReadinessAsync(FederationMigrationExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Mode != "join")
            throw new ArgumentException("Cutover readiness requires an approved join.", nameof(request));

        var result = await PostMigrationAsync("cutover", request, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(result.ReviewedMain) ||
            result.CutoverReadiness is not { HubEpoch: var epoch, ReceiptHash.Length: > 0 } || epoch == Guid.Empty)
            throw new McpConflictException("The join reply lacks verified main or audit readiness evidence.",
                "migration_verification_failed", false);

        return result;
    }

    /// <summary>Exports a verified recovery package for all locally owned branches and operational stores.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
    /// <param name="request">The exact project and fresh server destination.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    /// <returns>Scope and evidence of the captured project recovery package.</returns>
    public Task<FederationRecoveryExportReceipt> ExportMigrationProjectAsync(FederationRecoveryExportRequest request,
        CancellationToken cancellationToken = default) => ExportMigrationAsync("project", request, cancellationToken);

    /// <summary>Exports the selected project branch's verified TODO graph to fresh SQLite recovery storage.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites; TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
    /// <param name="request">The exact project and fresh server destination.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    /// <returns>Scope and evidence of the captured TODO graph.</returns>
    public Task<FederationRecoveryExportReceipt> ExportMigrationTodosAsync(FederationRecoveryExportRequest request,
        CancellationToken cancellationToken = default) => ExportMigrationAsync("todos", request, cancellationToken);

    /// <summary>Sends a known operator migration route and validates its frozen attempt identity.</summary>
    private async Task<FederationMigrationExecutionReceipt> PostMigrationAsync(string operation,
        FederationMigrationExecutionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await PostAsync<FederationMigrationExecutionReceipt>($"qbrainai/federation/migration/{operation}",
            request, cancellationToken).ConfigureAwait(false);
        return ValidateMigrationExecution(result, request);
    }

    /// <summary>Rejects a receipt from a different project, attempt, source, or approved manifest.</summary>
    private static FederationMigrationExecutionReceipt ValidateMigrationExecution(
        FederationMigrationExecutionReceipt receipt, FederationMigrationExecutionRequest request)
    {
        if (receipt.ProjectId != request.ProjectId || receipt.MigrationId != request.MigrationId ||
            !string.Equals(receipt.ManifestHash, request.ManifestHash, StringComparison.OrdinalIgnoreCase))
            throw new McpConflictException("The migration receipt does not match the approved attempt.",
                "migration_source_changed", false);

        if (request.Mode == "join" &&
            (!string.Equals(receipt.SourceFingerprint, request.SourceFingerprint, StringComparison.OrdinalIgnoreCase) ||
             string.IsNullOrWhiteSpace(receipt.Branch) || string.IsNullOrWhiteSpace(receipt.SeedHead) ||
             string.IsNullOrWhiteSpace(receipt.ImportedHead)))
            throw new McpConflictException("The join receipt lacks the expected source or branch evidence.",
                "migration_verification_failed", false);

        if (request.Mode == "seed" && string.IsNullOrWhiteSpace(receipt.State))
            throw new McpConflictException("The seed receipt lacks attempt state.", "migration_verification_failed", false);

        return receipt;
    }

    /// <summary>Exports the selected verified recovery format for the exact authorized project.</summary>
    private async Task<FederationRecoveryExportReceipt> ExportMigrationAsync(string mode,
        FederationRecoveryExportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await PostAsync<FederationRecoveryExportReceipt>($"qbrainai/federation/migration/export-{mode}",
            request, cancellationToken).ConfigureAwait(false);
        if (result.ProjectId != request.ProjectId || result.Mode != mode || string.IsNullOrWhiteSpace(result.Boundary) ||
            result.Branches is not { Count: > 0 })
            throw new McpConflictException("The export receipt does not match the requested project and mode.",
                "migration_verification_failed", false);

        return result;
    }

    /// <summary>Checks the frozen source identity before a plan can be used to prepare its execution request.</summary>
    private static void ValidateSeedPlan(FederationMigrationSeedPlan? plan, Guid projectId, Guid migrationId)
    {
        if (plan is null || plan.Mode != "seed" || plan.ProjectId != projectId || plan.MigrationId != migrationId ||
            string.IsNullOrWhiteSpace(plan.ManifestHash) || string.IsNullOrWhiteSpace(plan.SourceFingerprint))
            throw new McpConflictException("The migration plan does not match the requested project and migration.",
                "invalid_request", false);
    }

    /// <summary>Reads the exact branch inventory available to the authenticated project operator.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-186
    /// ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested; TEST-MCP-231/234.</remarks>
    /// <param name="projectId">Project whose maintenance inventory is requested.</param>
    /// <param name="cancellationToken">Cancels the remote inventory read.</param>
    /// <returns>The operator's local branch and root observation for this project.</returns>
    public async Task<FederationMaintenanceInventory> GetMaintenanceStatusAsync(Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var inventory = await GetAsync<FederationMaintenanceInventory>(
            $"qbrainai/federation/maintenance/status?projectId={projectId:D}", cancellationToken).ConfigureAwait(false);
        if (inventory.ProjectId != projectId)
            throw new McpConflictException("The maintenance inventory does not match the requested project.",
                "invalid_request", false);

        return inventory;
    }

    /// <summary>Rechecks the authenticated operator's exact maintenance target without changing a fence.</summary>
    /// <param name="request">Attested project, operation, target versions and exact inventory fingerprint.</param>
    /// <param name="cancellationToken">Cancels the remote readiness check.</param>
    /// <returns>The retained operator attestation if its scope still matches.</returns>
    public Task<FederationMaintenanceAttestation> PreflightMaintenanceAsync(FederationMaintenanceRequest request,
        CancellationToken cancellationToken = default) =>
        PostMaintenanceAsync("preflight", request, cancellationToken);

    /// <summary>Records the authenticated operator's attestation for an exact maintenance observation.</summary>
    /// <param name="request">Reviewed project, operation, target versions and exact inventory fingerprint.</param>
    /// <param name="cancellationToken">Cancels the remote attestation request.</param>
    /// <returns>The durable scoped attestation from the maintenance service.</returns>
    public Task<FederationMaintenanceAttestation> AttestMaintenanceAsync(FederationMaintenanceRequest request,
        CancellationToken cancellationToken = default) =>
        PostMaintenanceAsync("attest", request, cancellationToken);

    /// <summary>Sends a known maintenance operation and validates the identity of its returned receipt.</summary>
    private async Task<FederationMaintenanceAttestation> PostMaintenanceAsync(string operation,
        FederationMaintenanceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var receipt = await PostAsync<FederationMaintenanceAttestation>(
            $"qbrainai/federation/maintenance/{operation}", request, cancellationToken).ConfigureAwait(false);
        if (receipt.Request != request || receipt.Inventory?.ProjectId != request.ProjectId ||
            !string.Equals(receipt.Inventory.Fingerprint, request.InventoryFingerprint, StringComparison.Ordinal))
            throw new McpConflictException("The maintenance receipt does not match the requested target and inventory.",
                "invalid_request", false);

        return receipt;
    }

    /// <summary>Rejects unsupported versions and replies that do not match their request scope.</summary>
    private static void ValidateBranchResponse(
        int contractVersion, Guid responseProject, string responseBranch, Guid projectId, string branch)
    {
        ValidateContractVersion(contractVersion);

        if (responseProject != projectId || !string.Equals(responseBranch, branch, StringComparison.Ordinal))
            throw new McpConflictException("The federation response does not match the requested project and branch.",
                "invalid_request", false);
    }

    /// <summary>Rejects responses using an unrecognized federation workflow format.</summary>
    private static void ValidateContractVersion(int contractVersion)
    {
        if (contractVersion != 1)
            throw new McpConflictException("The server does not support federation contract version 1.",
                "unsupported_contract", false);
    }

    private static string Encode(string value) => Uri.EscapeDataString(value);
}
