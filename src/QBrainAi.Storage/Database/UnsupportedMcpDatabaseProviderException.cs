namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Refuses an unrecognized provider before applying a connection configuration.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Runtime and tooling use the same code while retaining the existing invalid-operation exception contract.</remarks>
public sealed class UnsupportedMcpDatabaseProviderException : InvalidOperationException
{
    /// <summary>The stable refusal code for an unrecognized provider key.</summary>
    public const string ErrorCode = "unsupported_provider";

    /// <summary>Initializes the refusal with the provider-factory diagnostic.</summary>
    /// <param name="message">Human-readable diagnostic describing accepted provider values.</param>
    public UnsupportedMcpDatabaseProviderException(string message)
        : base(message)
    {
    }
}
