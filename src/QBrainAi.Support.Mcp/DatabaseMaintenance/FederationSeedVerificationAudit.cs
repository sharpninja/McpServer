using System.Text.Json;
using Microsoft.Extensions.Primitives;
using QBrainAi.Client;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Supplies the authenticated operator and the declared first-party client source independently.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010, TEST-MCP-231.</remarks>
internal sealed record FederationSeedOperator(string Subject, string? AgentSource)
{
    /// <summary>Accepts only one known source label, so arbitrary header values cannot enter the audit.</summary>
    internal static FederationSeedOperator FromRequest(string subject, StringValues source)
    {
        var agent = source is { Count: 1 } && Enum.TryParse<FederationAgentSource>(source[0], out var parsed) &&
            string.Equals(Enum.GetName(parsed), source[0], StringComparison.Ordinal)
            ? source[0]
            : null;
        return new(subject, agent);
    }
}

/// <summary>Retains the authenticated seed verification outcome independently of project history.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-184 ac-AuditReachesHub,
/// TR-MCP-FEDERATION-010/011, TEST-MCP-231/232. Uses the existing local ledger and audit outbox.</remarks>
internal static class FederationSeedVerificationAudit
{
    /// <summary>Appends or reconciles the exact operator and agent's result under the seed target lock.</summary>
    internal static async Task RecordAsync(FederationAuditLedger ledger, FederationProjectRoute project,
        FederationSeedAttemptIdentity attempt, FederationSeedOperator verifiedOperator, string head, string digest,
        bool queueForDelivery, CancellationToken cancellationToken)
    {
        var recordHash = FederationMigrationRowDigest.HashRow("seed-verification-audit-v1",
            [project.ProjectId.ToString("D"), project.NodeId, attempt.MigrationId.ToString("D"), attempt.ManifestHash,
             verifiedOperator.Subject, verifiedOperator.AgentSource]);
        var id = new Guid(Convert.FromHexString(recordHash[..32]));
        var existing = await ledger.ReadHistoricalAsync(project.ProjectId, project.NodeId, cancellationToken).ConfigureAwait(false);
        var retained = existing.SingleOrDefault(record => record.RecordId == id);
        var payload = JsonSerializer.Serialize(new
        {
            attempt.MigrationId,
            attempt.ManifestHash,
            targetHead = head,
            verificationHash = digest,
            verifiedOperator.AgentSource,
        }, JsonSerializerOptions.Web);

        var record = new FederationAuditRecord(project.NodeId, id, project.ProjectId, "migration",
            attempt.MigrationId.ToString("D"), 0, retained?.OccurredUtc ?? DateTimeOffset.UtcNow, verifiedOperator.Subject,
            "seed_verification_recorded", 1, FederationAuditRecord.HashPayload(payload), payload);
        await ledger.PrepareHistoricalAsync(record, cancellationToken).ConfigureAwait(false);
        if (queueForDelivery)
            await ledger.QueueHistoricalDeliveryAsync(project.ProjectId, project.NodeId, attempt.MigrationId,
                [FederationAuditRecordKey.FromRecord(record)], cancellationToken).ConfigureAwait(false);
    }
}
