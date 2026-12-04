namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>
/// Combines resolved provider and encryption settings for the active MCP database runtime.
/// </summary>
public sealed class McpDatabaseRuntimeOptions
{
    /// <summary>
    /// Initializes a new instance of the <see cref="McpDatabaseRuntimeOptions"/> class.
    /// </summary>
    /// <param name="providerOptions">Resolved provider settings.</param>
    /// <param name="encryptionOptions">Resolved native encryption settings.</param>
    /// <param name="autoMigrate">Whether the runtime applies provider migrations at startup.</param>
    public McpDatabaseRuntimeOptions(
        McpDatabaseProviderOptions providerOptions,
        McpDatabaseEncryptionOptions encryptionOptions,
        bool autoMigrate = true)
        : this(providerOptions, encryptionOptions, autoMigrate, McpDatabaseRole.Standalone)
    {
    }

    /// <summary>Constructs runtime settings for a storage role selected during host composition.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    /// <param name="providerOptions">Resolved provider settings.</param>
    /// <param name="encryptionOptions">Resolved native encryption settings.</param>
    /// <param name="autoMigrate">Whether the runtime can apply migrations to an owned schema at startup.</param>
    /// <param name="role">Lifecycle owner of the selected database.</param>
    public McpDatabaseRuntimeOptions(
        McpDatabaseProviderOptions providerOptions,
        McpDatabaseEncryptionOptions encryptionOptions,
        bool autoMigrate,
        McpDatabaseRole role)
    {
        ProviderOptions = providerOptions ?? throw new ArgumentNullException(nameof(providerOptions));
        EncryptionOptions = encryptionOptions ?? throw new ArgumentNullException(nameof(encryptionOptions));
        if (!Enum.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported MCP database role.");
        if (role == McpDatabaseRole.VersionedProject && providerOptions.ProviderKind != McpDatabaseProviderKind.Dolt)
            throw new ArgumentException("A versioned project requires the Dolt provider.", nameof(providerOptions));

        AutoMigrate = autoMigrate;
        Role = role;
    }

    /// <summary>Gets the storage role used to enforce the startup migration boundary.</summary>
    public McpDatabaseRole Role { get; }

    /// <summary>Whether startup may initialize the selected database's schema and control data.</summary>
    public bool StartupOwnsSchema => Role != McpDatabaseRole.VersionedProject;

    /// <summary>Whether the runtime applies provider migrations at startup.</summary>
    public bool AutoMigrate { get; }

    /// <summary>Gets the resolved provider settings.</summary>
    public McpDatabaseProviderOptions ProviderOptions { get; }

    /// <summary>Gets the resolved native encryption settings.</summary>
    public McpDatabaseEncryptionOptions EncryptionOptions { get; }
}
