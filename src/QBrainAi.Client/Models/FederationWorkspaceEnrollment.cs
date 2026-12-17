using System;
using System.Text.Json.Serialization;

namespace QBrainAi.Client.Models;

/// <summary>Discoverable local enrollment already authorized for a workspace.</summary>
/// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
/// <param name="ContractVersion">Version of the enrollment wire contract.</param>
/// <param name="ProjectId">Exact authorized immutable project identifier.</param>
/// <param name="Branch">Selected local branch.</param>
/// <param name="SchemaVersion">Registered local schema version.</param>
public sealed record FederationWorkspaceEnrollment(int ContractVersion, Guid ProjectId, string Branch, string SchemaVersion);

/// <summary>Requests a clone of the selected project branch into its configured local destination.</summary>
/// <remarks>2026-12-16: FR-MCP-176 ac-CloneRefusesNonemptyTarget; TR-MCP-FEDERATION-003 and TEST-MCP-224.</remarks>
/// <param name="RequestId">Correlation ID for this invocation.</param>
/// <param name="Branch">Explicit selected branch.</param>
public sealed record FederationProjectCloneRequest(
    [property: JsonPropertyName("requestId")] Guid RequestId,
    [property: JsonPropertyName("branch")] string Branch);

/// <summary>Confirms a completed clone against the requested project, branch and invocation.</summary>
/// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
/// <param name="ContractVersion">Version of the clone wire contract.</param>
/// <param name="ProjectId">Exact cloned project.</param>
/// <param name="Branch">Exact cloned branch.</param>
/// <param name="RequestId">Correlation identifier for the attempt.</param>
/// <param name="Outcome">Successful clone outcome.</param>
public sealed record FederationProjectCloneReceipt(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId, string Outcome);