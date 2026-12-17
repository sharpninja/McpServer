namespace QBrainAi.Support.Mcp.Services;

/// <summary>Reports the rights of a caller already admitted to an exact local project by the transport.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233. The grant is evaluated again for every write.</remarks>
/// <param name="ContractVersion">Supported federation workflow contract version.</param>
/// <param name="Capabilities">Available rights in the admitted project.</param>
internal sealed record FederationCapabilityReport(int ContractVersion, IReadOnlyList<string> Capabilities)
{
    /// <summary>Reports project read and includes publish only when the transport admitted an identified publisher.</summary>
    internal static FederationCapabilityReport ForAuthorizedRead(bool canPublish) =>
        new(1, canPublish ? ["read", "publish"] : ["read"]);
}