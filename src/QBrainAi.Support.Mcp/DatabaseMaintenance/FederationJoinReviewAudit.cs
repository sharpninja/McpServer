using System.Text.Json;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Stores exact approved row dispositions in the existing durable control ledger before J1.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class FederationJoinReviewAudit
{
    /// <summary>Appends and independently reads the decision envelope for this reviewed manifest.</summary>
    internal static async Task AppendAsync(FederationAuditLedger ledger, FederationProjectRoute route,
        FederationMigrationJoinPlan plan, string actor, CancellationToken cancellationToken)
    {
        var reviewed = plan.Rows.Where(row => row.ReviewId is not null).ToArray();
        if (reviewed.Length == 0)
            return;

        var id = FederationMigrationRowDigest.HashRow("join-review-receipt-v1",
            [route.ProjectId.ToString("D"), route.NodeId, plan.Source.MigrationId.ToString("D"), plan.ManifestHash]);
        var recordId = new Guid(Convert.FromHexString(id[..32]));
        var before = await ledger.ReadHistoricalAsync(route.ProjectId, route.NodeId, cancellationToken).ConfigureAwait(false);
        var existing = before.SingleOrDefault(record => record.RecordId == recordId);
        var payload = JsonSerializer.Serialize(new
        {
            plan.Source.MigrationId,
            plan.Source.SourceFingerprint,
            plan.Baseline.SeedHead,
            plan.ManifestHash,
            decisions = reviewed.Select(row => new
            {
                row.Table, row.KeyHash, row.SourceHash, row.SeedHash, row.ReviewId, row.Choice, row.SelectedHash,
            }),
        }, JsonSerializerOptions.Web);
        var audit = new FederationAuditRecord(route.NodeId, recordId, route.ProjectId, "migration",
            plan.Source.MigrationId.ToString("D"), 0, existing?.OccurredUtc ?? DateTimeOffset.UtcNow,
            existing?.Actor ?? actor, "join_review_recorded", 1, FederationAuditRecord.HashPayload(payload), payload);
        var (receipt, _) = await ledger.PrepareHistoricalAsync(audit, cancellationToken).ConfigureAwait(false);
        var after = await ledger.ReadHistoricalAsync(route.ProjectId, route.NodeId, cancellationToken).ConfigureAwait(false);
        var retained = after.SingleOrDefault(record => record.RecordId == recordId);
        if (receipt != new FederationAuditReceipt(audit.OriginNodeId, audit.RecordId, audit.PayloadHash) ||
            retained is not { OriginSequence: > 0 } || retained != audit with { OriginSequence = retained.OriginSequence })
            throw new InvalidOperationException("migration_verification_failed");
    }
}
