namespace QBrainAi.Support.Mcp.Options;

/// <summary>Host-local provisioning for a project enrolled before the host starts.</summary>
/// <remarks>2026-12-06: FR-MCP-176 ac-DifferentHostPathsSameProject; TR-MCP-FEDERATION-003.
/// Keep the directory and the named local connection reference in host configuration.
/// </remarks>
public sealed class LocalFederationProjectOptions
{
    /// <summary>Shared immutable project identity.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>Identity of this machine in the federation.</summary>
    public string NodeId { get; set; } = "";

    /// <summary>Permanent creator tag when the node identity is longer than two ASCII characters.</summary>
    /// <remarks>2026-12-06: FR-MCP-182 ac-TwoNodesCreateDistinctIds; TR-MCP-FEDERATION-009.</remarks>
    public string? CreatorTag { get; set; }

    /// <summary>Local IdentityServer owner subject ID.</summary>
    public string OwnerSubjectId { get; set; } = "";

    /// <summary>Workspace directory on this machine.</summary>
    public string LocalPath { get; set; } = "";

    /// <summary>Schema version supplied with the working copy.</summary>
    public string SchemaVersion { get; set; } = "";

    /// <summary>Branch selected for ordinary local work.</summary>
    public string Branch { get; set; } = "main";

    /// <summary>Project storage provider, which must be Dolt.</summary>
    public string Provider { get; set; } = "dolt";

    /// <summary>Name under ConnectionStrings for the host-local Dolt connection.</summary>
    public string ConnectionName { get; set; } = "";
}
