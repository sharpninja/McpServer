using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Records authenticated node reports of operator-held contract fences in the hub control store.</summary>
/// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. One local hub coordinator serializes each project.</remarks>
internal sealed partial class FederationHubContractReadiness(FederationHubEnrollmentStore enrollment,
    FederationBranchEditLeaseStore gates, IServiceScopeFactory scopes, TimeProvider time)
{
    private const string Source = "FederationContractPeerEvidence";
    private const string RefreshSource = "FederationContractPeerObservation";

    /// <summary>Persists evidence for one authenticated enrolled node and refreshes identical retries.</summary>
    internal async Task<FederationContractEvidenceReceipt> RecordAsync(FederationContractEvidence evidence,
        string node, string owner, CancellationToken cancellationToken)
    {
        if (evidence is not { HubEpoch: var hub, Attestation: { Request: { } request, Inventory: { } inventory } attestation } ||
            hub == Guid.Empty || request.ProjectId == Guid.Empty || request.MaintenanceEpoch == Guid.Empty ||
            request.RequestId == Guid.Empty || request.Operation != "contract" || request.HubEpoch != hub ||
            request.ContractMigrationId is not { Length: > 0 and <= 128 } ||
            !FederationHistorySql.IsHash(request.ExpandHead) || string.IsNullOrWhiteSpace(request.TargetBinaryVersion) ||
            string.IsNullOrWhiteSpace(request.TargetSchemaVersion) || attestation.AttestedUtc == default)
            throw new FederationHistoryException("invalid_request");

        if (inventory.ProjectId != request.ProjectId || inventory.NodeId != node || attestation.Actor != owner)
            throw new FederationHistoryException("unauthorized_project");

        if (inventory.BinaryVersion != request.TargetBinaryVersion ||
            inventory.Branches is not { Count: > 0 } branches ||
            branches.Any(branch => branch is null || string.IsNullOrWhiteSpace(branch.Branch) ||
                !FederationHistorySql.IsHash(branch.Head) || !FederationHistorySql.IsHash(branch.CommittedRoot) ||
                branch.StagedRoot != branch.CommittedRoot || branch.WorkingRoot != branch.CommittedRoot ||
                branch.Parents.IsDefault || branch.Parents.Any(parent => !FederationHistorySql.IsHash(parent))) ||
            branches.Select(branch => branch.Branch).Distinct(StringComparer.Ordinal).Count() != branches.Count ||
            request.InventoryFingerprint != inventory.Fingerprint ||
            FederationMaintenanceReadiness.InventoryFingerprint(inventory.ProjectId, inventory.NodeId, inventory.BinaryVersion,
                inventory.SchemaVersion, inventory.Branches) != inventory.Fingerprint)
            throw new FederationHistoryException("maintenance_not_ready");

        await using var gate = await EnterAsync(request.ProjectId, cancellationToken).ConfigureAwait(false);
        var enrolled = await enrollment.ReadContractEnrollmentsAsync(request.ProjectId, hub, cancellationToken)
            .ConfigureAwait(false);
        if (!enrolled.TryGetValue(node, out var enrolledOwner) || enrolledOwner != owner)
            throw new FederationHistoryException("unauthorized_project");

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        var target = new FederationSchemaContractTarget(request.ProjectId, hub, request.MaintenanceEpoch,
            request.ExpandHead!, request.TargetBinaryVersion, request.TargetSchemaVersion, request.ContractMigrationId);
        var transition = await ReadTransitionAsync(db, target, cancellationToken).ConfigureAwait(false);
        if (transition is not null && DecodeTransition(transition, target).State is "completed" or "aborted")
            return new(request.ProjectId, hub, request.MaintenanceEpoch, request.RequestId, inventory.Fingerprint, transition.Action);

        var key = Key(request.ProjectId, hub, request.MaintenanceEpoch, node);
        var encoded = JsonSerializer.Serialize(evidence, FederationContractEvidenceJsonContext.Default.FederationContractEvidence);
        var row = await db.DataAuditLogs.IgnoreQueryFilters()
            .SingleOrDefaultAsync(item => item.AuditId == key && item.SourceType == Source, cancellationToken)
            .ConfigureAwait(false);
        var now = time.GetUtcNow();
        if (row is not null)
        {
            if (row.MetadataJson != encoded || row.Action != "fenced")
                throw new FederationHistoryException("request_id_conflict");
            db.DataAuditLogs.Add(new DataAuditLogEntity
            {
                AuditId = Guid.NewGuid().ToString("N"),
                WorkspaceId = request.ProjectId.ToString("D"),
                EntityKey = key,
                EntityKind = RefreshSource,
                SourceType = RefreshSource,
                Action = "observed",
                Actor = owner,
                CorrelationId = node,
                RequestId = request.RequestId.ToString("D"),
                OccurredAtUtc = now,
            });
        }
        else
        {
            db.DataAuditLogs.Add(new DataAuditLogEntity
            {
                AuditId = key,
                WorkspaceId = request.ProjectId.ToString("D"),
                EntityKey = request.MaintenanceEpoch.ToString("D"),
                EntityKind = Source,
                SourceType = Source,
                Action = "fenced",
                Actor = owner,
                CorrelationId = node,
                RequestId = request.RequestId.ToString("D"),
                OccurredAtUtc = now,
                MetadataJson = encoded,
            });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new(request.ProjectId, hub, request.MaintenanceEpoch, request.RequestId, inventory.Fingerprint);
    }

    /// <summary>Locks one hub project independently of any individual subscriber or local owner branch.</summary>
    private Task<FileStream> EnterAsync(Guid projectId, CancellationToken cancellationToken) =>
        gates.EnterHubContractCoordinatorAsync(projectId, cancellationToken);

    /// <summary>Separates project, hub epoch, maintenance epoch and authenticated node without delimiter ambiguity.</summary>
    private static string Key(Guid project, Guid hub, Guid maintenance, string node) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Source}:{project:N}:{hub:N}:{maintenance:N}:{node}")));
}
