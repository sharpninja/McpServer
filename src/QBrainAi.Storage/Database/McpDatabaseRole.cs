namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Identifies which storage lifecycle owns the database selected by a host.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public enum McpDatabaseRole
{
    /// <summary>The application owns schema changes for the standalone store.</summary>
    Standalone,

    /// <summary>The application owns schema changes for a control store.</summary>
    Control,

    /// <summary>Published schema transitions own changes to the enrolled Dolt project store.</summary>
    VersionedProject,
}