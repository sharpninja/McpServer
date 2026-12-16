namespace QBrainAi.Support.Mcp.Options;

/// <summary>
/// FR-MCP-077 / FR-MCP-103: Configuration for server federation. Bound from
/// <c>Mcp:Federation</c>. When <see cref="Enabled"/> is <c>false</c> (default),
/// no request proxying is performed.
/// </summary>
public sealed class FederationOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Mcp:Federation";

    /// <summary>Whether federation proxying is active. Defaults to <c>false</c>.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Federation role for this server. Defaults to <see cref="FederationRole.Standalone"/>.
    /// Existing deployments that set <see cref="Enabled"/> and a target but omit this value
    /// are treated as <see cref="FederationRole.DirectProxy"/> for compatibility.
    /// </summary>
    public FederationRole Role { get; set; } = FederationRole.Standalone;

    /// <summary>
    /// Hub base URL used when <see cref="Role"/> is <see cref="FederationRole.LocalProxy"/>.
    /// Empty or <c>null</c> means the local proxy cannot route to a hub yet.
    /// </summary>
    public string? HubBaseUrl { get; set; }

    /// <summary>
    /// Stable hub access token used for authenticated hub-bound traffic.
    /// Hub deployments validate this value as an inter-server credential, and
    /// LocalProxy deployments send it as the upstream <c>X-Api-Key</c>.
    /// </summary>
    public string? HubAccessToken { get; set; }

    /// <summary>
    /// Stable local proxy identifier sent to the hub. If omitted, the local machine name
    /// is used at runtime.
    /// </summary>
    public string? ProxyId { get; set; }

    /// <summary>
    /// Enrollment token shared with the hub for initial proxy enrollment.
    /// This value is never returned by status endpoints.
    /// </summary>
    public string? EnrollmentToken { get; set; }

    /// <summary>
    /// Maximum number of sequential federation hops before returning
    /// <c>508 Loop Detected</c>. Defaults to <c>3</c>.
    /// </summary>
    public int MaxHops { get; set; } = 3;

    /// <summary>
    /// Name of the default federation target used when no workspace-specific route matches.
    /// Empty or <c>null</c> disables the global default.
    /// </summary>
    public string? DefaultTarget { get; set; }

    /// <summary>Named federation targets (remote MCP server base URLs).</summary>
    public List<FederationTargetOptions> Targets { get; set; } = [];

    /// <summary>Operator-provisioned local enrollment records for Dolt-backed workspaces.</summary>
    /// <remarks>2026-12-06: FR-MCP-176 ac-DifferentHostPathsSameProject; TR-MCP-FEDERATION-003.</remarks>
    public List<LocalFederationProjectOptions> Projects { get; set; } = [];

    /// <summary>Separate public Dolt repositories registered with the hub.</summary>
    /// <remarks>2026-12-11: FR-MCP-176 and FR-MCP-178 ac-HubDraftDoesNotBlockRemote,
    /// TR-MCP-FEDERATION-003/005, TEST-MCP-224/226.</remarks>
    public List<FederationHubPublicRepositoryOptions> HubPublicRepositories { get; set; } = [];

    /// <summary>Isolated upload repositories registered for one project, node and publication request.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories,
    /// FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy, TR-MCP-FEDERATION-005/012, TEST-MCP-226/233.</remarks>
    public List<FederationHubUploadRepositoryOptions> HubUploadRepositories { get; set; } = [];

    /// <summary>Private remotesapi namespaces in which the hub allocates a separate native repository per recovery request.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. Setup is per project, without per-request provisioning.</remarks>
    public List<FederationHubRecoveryRepositoryOptions> HubRecoveryRepositories { get; set; } = [];

    /// <summary>Isolated native ingress slots for private review transfer, selected by enrolled project and node.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// A slot's request ID binds its short-lived native grant. Only a separate retained archive can back a review receipt.</remarks>
    public List<FederationHubUploadRepositoryOptions> HubReviewIngressRepositories { get; set; } = [];


    /// <summary>Canonical public HTTPS origin used by the native Dolt gateway and its object URLs.</summary>
    /// <remarks>2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied and ac-UnknownCertificatePinRejected,
    /// TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
    public string HubGatewayOrigin { get; set; } = "";

    /// <summary>SHA-256 certificate pin for a local project's versioned node connection to the hub.</summary>
    /// <remarks>2026-12-11: FR-MCP-179 and FR-MCP-185 ac-UnknownCertificatePinRejected, TR-MCP-FEDERATION-006/012, TEST-MCP-227/233.</remarks>
    public string? HubGatewayCertificateSha256 { get; set; }

    /// <summary>Operator-approved node owners and schemas to provision into the durable hub control store.</summary>
    /// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject and ac-UnauthorizedProjectDenied,
    /// TR-MCP-FEDERATION-003, TEST-MCP-224.</remarks>
    public List<FederationHubMembershipOptions> HubMemberships { get; set; } = [];

    /// <summary>Per-workspace routing overrides.</summary>
    public List<WorkspaceRouteOptions> WorkspaceRoutes { get; set; } = [];

    /// <summary>Maximum age in seconds before an observed public branch head is displayed as stale.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-183 ac-StaleBranchReportedNotDeleted and TEST-MCP-231.</remarks>
    public int BranchStaleAfterSeconds { get; set; } = 86_400;

    /// <summary>Durable local outbox settings for proxy-side queued writes.</summary>
    public FederationQueueOptions Queue { get; set; } = new();

    /// <summary>Hub/proxy synchronization settings.</summary>
    public FederationSyncOptions Sync { get; set; } = new();

    /// <summary>Signed operation envelope settings.</summary>
    public FederationSigningOptions Signing { get; set; } = new();

    /// <summary>Machine-local execution settings for signed hub envelopes.</summary>
    public FederationLocalExecutionOptions LocalExecution { get; set; } = new();
}

/// <summary>Declares an operator-approved hub membership before a node can request enrollment.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-UnauthorizedProjectDenied, TR-MCP-FEDERATION-003, TEST-MCP-224.
/// The hub uses this configuration to persist the membership. Node requests cannot provision it.</remarks>
public sealed class FederationHubMembershipOptions
{
    /// <summary>Logical project for which this node has enrollment permission.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>Node identifier suffix of the approved IdentityServer client.</summary>
    public string NodeId { get; set; } = "";

    /// <summary>Subject identified by the operator as the node's owner.</summary>
    public string OwnerSubjectId { get; set; } = "";

    /// <summary>Approved immutable project schema.</summary>
    public string SchemaVersion { get; set; } = "";
}

/// <summary>Registers one separately provisioned public Dolt catalog by its logical project ID.</summary>
/// <remarks>2026-12-11: FR-MCP-176 and FR-MCP-178 ac-HubDraftDoesNotBlockRemote,
/// TR-MCP-FEDERATION-003/005, TEST-MCP-224/226.</remarks>
public sealed class FederationHubPublicRepositoryOptions : FederationHubNativeRepositoryOptions
{
    /// <summary>Named local connection for the hub's public repository.</summary>
    public string ConnectionName { get; set; } = "";

    /// <summary>The Hub maintenance release designated for this project's public history.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade.
    /// The immutable native ref and migration record must independently match before this value is advertised.</remarks>
    public FederationSchemaReleaseOptions? SchemaRelease { get; set; }
}

/// <summary>Pins a hub-approved version, native commit and project migration identity.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-003, TEST-MCP-229/234. Only hub-local project configuration provides this approval.</remarks>
public sealed class FederationSchemaReleaseOptions
{
    /// <summary>Version suffix of the reserved maintenance/schema branch.</summary>
    public string Version { get; set; } = "";

    /// <summary>Immutable native commit that introduced this release.</summary>
    public string Head { get; set; } = "";

    /// <summary>Project migration recorded in the exact schema commit.</summary>
    public string MigrationId { get; set; } = "";
}

/// <summary>Registers a physically isolated candidate repository for one approved publication request.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories,
/// FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy, TR-MCP-FEDERATION-005/012, TEST-MCP-226/233.</remarks>
public sealed class FederationHubUploadRepositoryOptions : FederationHubNativeRepositoryOptions
{
    /// <summary>Approved IdentityServer node identifier that owns this candidate repository.</summary>
    public string NodeId { get; set; } = "";

    /// <summary>Named loopback SQL connection to the isolated upload repository inspected by the publisher.</summary>
    public string ConnectionName { get; set; } = "";

    /// <summary>Host-local native archive written by the gateway backend when it is separate from the inspection catalog.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TR-MCP-FEDERATION-005 and TEST-MCP-226.</remarks>
    public string? UploadArchiveDirectory { get; set; }

    /// <summary>Exact publication request for which this repository stores a candidate.</summary>
    public Guid RequestId { get; set; }
}

/// <summary>Configures a trusted private remotesapi namespace and its matching local Dolt archive root.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup; TR-MCP-FEDERATION-006/008 and TEST-MCP-227.</remarks>
public sealed class FederationHubRecoveryRepositoryOptions : FederationHubNativeRepositoryOptions
{
    /// <summary>Absolute directory where the private backend stores the native archives for this namespace.</summary>
    public string ArchiveRoot { get; set; } = "";

    /// <summary>Named connection to an isolated Dolt server allowed to inspect a detached recovery archive.</summary>
    public string InspectionConnectionName { get; set; } = "";
}

/// <summary>Defines the common exact wire selector and private backend for registered native repositories.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy,
/// TR-MCP-FEDERATION-012 and TEST-MCP-233.</remarks>
public abstract class FederationHubNativeRepositoryOptions
{
    /// <summary>Logical project accepted by the hub.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>Exact native <c>organization/repository</c> identity of the public catalog.</summary>
    /// <remarks>2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied, TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
    public string WireRepositoryPath { get; set; } = "";

    /// <summary>Configured gRPC origin for the private native repository backend.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-012, TEST-MCP-233 and ac-RawRemoteCannotBypassPublicationPolicy. The operator configures the backend origin independently of its bind address.</remarks>
    public string PrivateRemoteGrpcOrigin { get; set; } = "";

    /// <summary>Configured HTTP or HTTPS origin for the private backend's sealed object URLs.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-012, TEST-MCP-233 and ac-RawRemoteCannotBypassPublicationPolicy. The gateway forwards to this configured origin.</remarks>
    public string PrivateRemoteObjectOrigin { get; set; } = "";

    /// <summary>Name of the gateway-only credential setting for the private backend.</summary>
    public string PrivateRemoteCredentialName { get; set; } = "";
}

/// <summary>FR-MCP-103: Supported federation topology roles.</summary>
public enum FederationRole
{
    /// <summary>Serve local workspaces only; do not route or accept proxy replication.</summary>
    Standalone = 0,

    /// <summary>Existing point-to-point federation mode using configured targets and workspace routes.</summary>
    DirectProxy = 1,

    /// <summary>Authoritative hub that tracks local proxies, global workspaces, operations, and conflicts.</summary>
    Hub = 2,

    /// <summary>Local server that proxies MCP traffic to a hub and queues writes during hub outages.</summary>
    LocalProxy = 3,
}

/// <summary>
/// FR-MCP-077: Configuration for a single named federation target.
/// </summary>
public sealed class FederationTargetOptions
{
    /// <summary>Unique name used to reference this target in routes and management API calls.</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Base URL of the remote MCP server (e.g. <c>http://localhost:7148</c> or
    /// <c>https://xxx.ngrok.io</c>). Must not have a trailing slash.
    /// </summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>
    /// Optional API key to use when forwarding requests to this target.
    /// When set, overrides the inbound <c>X-Api-Key</c> header value.
    /// </summary>
    public string? ApiKey { get; set; }
}

/// <summary>
/// FR-MCP-077: Maps a specific workspace path to a named federation target.
/// </summary>
public sealed class WorkspaceRouteOptions
{
    /// <summary>Absolute path of the workspace to route (case-insensitive comparison).</summary>
    public string WorkspacePath { get; set; } = "";

    /// <summary>Name of the <see cref="FederationTargetOptions"/> to route this workspace to.</summary>
    public string TargetName { get; set; } = "";
}

/// <summary>FR-MCP-103: Configuration for local durable queued writes.</summary>
public sealed class FederationQueueOptions
{
    /// <summary>Whether mutating proxy requests may be queued locally when the hub is unavailable.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Maximum number of replay attempts before an operation is left pending for operator review.</summary>
    public int MaxReplayAttempts { get; set; } = 10;

    /// <summary>Maximum queued request body size, in bytes, retained in the local outbox.</summary>
    public int MaxBodyBytes { get; set; } = 1_048_576;
}

/// <summary>FR-MCP-103: Configuration for hub/proxy synchronization.</summary>
public sealed class FederationSyncOptions
{
    /// <summary>Expected heartbeat interval in seconds.</summary>
    public int HeartbeatSeconds { get; set; } = 30;

    /// <summary>Proxy-side replay polling interval in seconds.</summary>
    public int ReplayIntervalSeconds { get; set; } = 15;

    /// <summary>Hub-side fanout polling interval in seconds.</summary>
    public int FanoutIntervalSeconds { get; set; } = 15;
}

/// <summary>FR-MCP-103: HMAC signing settings for federation operation envelopes.</summary>
public sealed class FederationSigningOptions
{
    /// <summary>Whether signed operation envelopes are required on envelope endpoints.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Shared HMAC secret for operation envelopes. When omitted, the enrollment
    /// token is used as the signing key.
    /// </summary>
    public string? SharedSecret { get; set; }

    /// <summary>Envelope lifetime in seconds before verification rejects it.</summary>
    public int EnvelopeTtlSeconds { get; set; } = 300;
}

/// <summary>FR-MCP-103: Policy for signed hub-requested machine-local operations.</summary>
public sealed class FederationLocalExecutionOptions
{
    /// <summary>Whether signed local execution envelopes are allowed on LocalProxy instances.</summary>
    public bool Enabled { get; set; }

    /// <summary>Allowed local execution methods. Desktop launch is further constrained by desktop launch policy.</summary>
    public List<string> AllowedMethods { get; set; } = ["desktop_launch"];
}
