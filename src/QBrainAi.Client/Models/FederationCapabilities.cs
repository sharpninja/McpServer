using System.Collections.Generic;

namespace QBrainAi.Client.Models;

/// <summary>Advertises the versioned federation capabilities of the caller in one project.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233. Each operation still authorizes the caller independently.</remarks>
/// <param name="ContractVersion">Supported federation workflow contract version.</param>
/// <param name="Capabilities">Exact capabilities advertised by the project server.</param>
public sealed record FederationCapabilities(int ContractVersion, IReadOnlyList<string> Capabilities);