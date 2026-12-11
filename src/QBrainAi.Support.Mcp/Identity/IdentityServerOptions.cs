namespace QBrainAi.Support.Mcp.Identity;

/// <summary>
/// Configuration options for the embedded IdentityServer instance.
/// Bound from <c>Mcp:IdentityServer</c> configuration section.
/// </summary>
public sealed class IdentityServerOptions
{
    /// <summary>Configuration section path.</summary>
    public const string SectionName = "Mcp:IdentityServer";

    /// <summary>Whether the embedded IdentityServer is enabled. Default: false.</summary>
    public bool Enabled { get; set; }

    /// <summary>The issuer URI for tokens. Defaults to the server's base URL.</summary>
    public string IssuerUri { get; set; } = "";

    /// <summary>SQL Server connection string for identity data. When empty, defaults to LocalDB.</summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>Database name for the identity store (used in default LocalDB connection string).</summary>
    public string DatabaseName { get; set; } = "McpIdentity";

    /// <summary>Whether to seed default clients and resources on startup.</summary>
    public bool SeedDefaults { get; set; } = true;

    /// <summary>Default admin username seeded on first run.</summary>
    public string DefaultAdminUser { get; set; } = "admin";

    /// <summary>Default admin password seeded on first run. Change after initial setup.</summary>
    public string DefaultAdminPassword { get; set; } = "McpAdmin1!";

    /// <summary>API scope name for the QBrain.AI API.</summary>
    public string ApiScopeName { get; set; } = "mcp-api";

    /// <summary>API resource name.</summary>
    public string ApiResourceName { get; set; } = "mcp-server-api";

    /// <summary>Named SQL Server connection for the Federation IdentityServer configuration store.</summary>
    /// <remarks>2026-12-11: FR-MCP-185 ac-RevokedCredentialFailsFetchAndPublish,
    /// TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
    public string FederationConfigurationConnectionName { get; set; } = "";

    /// <summary>Named SQL Server connection for the Federation IdentityServer persisted-grant store.</summary>
    /// <remarks>2026-12-11: FR-MCP-185 ac-RevokedCredentialFailsFetchAndPublish,
    /// TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
    public string FederationOperationalConnectionName { get; set; } = "";

    /// <summary>Operator-provisioned clients with exact permitted scopes and precomputed secret hashes.</summary>
    /// <remarks>2026-12-11: FR-MCP-185 ac-RevokedNodeCannotPublish, TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
    public List<FederationIdentityClientOptions> FederationClients { get; set; } = [];
}

/// <summary>Describes the initial provisioning of a Federation reference-token client.</summary>
/// <remarks>2026-12-11: FR-MCP-185 ac-RevokedNodeCannotPublish and ac-RevokedCredentialFailsFetchAndPublish,
/// TR-MCP-FEDERATION-012, TEST-MCP-233. Durable updates and revocation remain owned by IdentityServer.</remarks>
public sealed class FederationIdentityClientOptions
{
    /// <summary>Suffix of the node's unique <c>fed.node.</c> client identifier.</summary>
    public string NodeId { get; set; } = "";

    /// <summary>Operator-approved subject that owns the node.</summary>
    public string OwnerSubjectId { get; set; } = "";

    /// <summary>Base64-encoded SHA-256 of the node client secret supplied out of band.</summary>
    public string SecretHash { get; set; } = "";

    /// <summary>Exact project scope strings authorized for this node.</summary>
    public List<string> AllowedScopes { get; set; } = [];
}
