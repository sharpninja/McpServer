using System;
using System.Collections.Generic;
using System.Text.Json;

namespace QBrainAi.Client.Models;

/// <summary>One sanitized change to an exact native table row.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="Table">Versioned table.</param>
/// <param name="Kind">Change kind.</param>
/// <param name="Before">The row's prior column values.</param>
/// <param name="After">The row's resulting column values.</param>
public sealed record FederationBranchChange(
    string Table, string Kind, IReadOnlyDictionary<string, JsonElement> Before, IReadOnlyDictionary<string, JsonElement> After);

/// <summary>A sanitized authored commit from the selected branch.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="Hash">Exact native commit identifier.</param>
/// <param name="Parent">Native parent, when present.</param>
/// <param name="Author">Sanitized author.</param>
/// <param name="CommittedAt">Timestamp reported by native history.</param>
/// <param name="Message">Sanitized commit message.</param>
public sealed record FederationBranchHistoryEntry(string Hash, string? Parent, string Author, DateTime CommittedAt, string Message);

/// <summary>Scoped response for a read-only native revision diff.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="ContractVersion">Version of the branch contract.</param>
/// <param name="ProjectId">Immutable federation project identifier.</param>
/// <param name="Branch">Exact branch being inspected.</param>
/// <param name="Changes">Sanitized native row changes.</param>
public sealed record FederationBranchDiff(
    int ContractVersion, Guid ProjectId, string Branch, IReadOnlyList<FederationBranchChange> Changes);

/// <summary>Scoped response containing a page of sanitized native commits.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="ContractVersion">Version of the branch contract.</param>
/// <param name="ProjectId">Immutable federation project identifier.</param>
/// <param name="Branch">Exact branch being inspected.</param>
/// <param name="Commits">Ordered native commits.</param>
public sealed record FederationBranchHistory(
    int ContractVersion, Guid ProjectId, string Branch, IReadOnlyList<FederationBranchHistoryEntry> Commits);

/// <summary>Scoped safe preview of the exact native head and working set before committing.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="ContractVersion">Version of the branch contract.</param>
/// <param name="ProjectId">Immutable federation project identifier.</param>
/// <param name="Branch">Exact branch being inspected.</param>
/// <param name="Head">Current native head.</param>
/// <param name="WorkingSet">Current working-set fingerprint.</param>
/// <param name="Changes">Sanitized changes covered by the preview.</param>
public sealed record FederationBranchCommitPreview(
    int ContractVersion, Guid ProjectId, string Branch, string Head, string WorkingSet,
    IReadOnlyList<FederationBranchChange> Changes);
