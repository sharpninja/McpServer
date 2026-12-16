using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Identifies the operator-approved contract transition and exact schema artifact.</summary>
/// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. MigrationId names an installed migration, never SQL input.</remarks>
public sealed record FederationSchemaContractTarget(Guid ProjectId, Guid HubEpoch, Guid MaintenanceEpoch,
    string ExpandHead, string TargetBinaryVersion, string TargetSchemaVersion, string MigrationId);

/// <summary>Represents the durable state of an exact contract transition.</summary>
/// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
internal sealed record FederationSchemaContractOutcome(FederationSchemaContractTarget Target, string State, string? Commit);

internal sealed partial class FederationHubContractReadiness
{
    private const string TransitionSource = "FederationContractTransition";
    private static readonly TimeSpan s_reportLifetime = TimeSpan.FromMinutes(2);

    /// <summary>Invokes the private native contraction only while every current enrollee has matching recent fence evidence.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.
    /// The durable applying state is written before the effect, then sealed only after verification returns a native hash.</remarks>
    internal async Task<FederationSchemaContractOutcome> ApplyAsync(FederationSchemaContractTarget target, string actor,
        Func<FederationSchemaContractTarget, CancellationToken, Task<string>> apply, CancellationToken cancellationToken)
    {
        ValidateTarget(target);
        await using var gate = await EnterAsync(target.ProjectId, cancellationToken).ConfigureAwait(false);
        var enrolled = await enrollment.ReadContractEnrollmentsAsync(target.ProjectId, target.HubEpoch, cancellationToken)
            .ConfigureAwait(false);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        var row = await ReadTransitionAsync(db, target, cancellationToken).ConfigureAwait(false);
        if (row is not null)
        {
            var existing = DecodeTransition(row, target);
            if (existing.State == "completed")
                return existing;
            if (existing.State != "applying")
                throw new FederationHistoryException("maintenance_not_ready");
        }

        await RequirePeerFencesAsync(db, target, enrolled, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            var project = target.ProjectId.ToString("D");
            var transitions = db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
                .Where(item => item.WorkspaceId == project && item.SourceType == TransitionSource);
            if (await transitions.AnyAsync(begin => begin.Action == "applying" &&
                !transitions.Any(done => done.Action == "completed" && done.EntityKey == begin.EntityKey),
                cancellationToken).ConfigureAwait(false))
                throw new FederationHistoryException("maintenance_not_ready");

            row = CreateTransition(target, actor, "applying");
            db.DataAuditLogs.Add(row);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        var commit = await apply(target, cancellationToken).ConfigureAwait(false);
        if (!FederationHistorySql.IsHash(commit) || commit == target.ExpandHead)
            throw new FederationHistoryException("maintenance_not_ready");

        var completed = new FederationSchemaContractOutcome(target, "completed", commit);
        db.DataAuditLogs.Add(CreateTransition(target, actor, completed.State, commit));
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return completed;
    }

    /// <summary>Irrevocably aborts an exact contract target before any schema mutation can have started.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.
    /// An in-flight or uncertain write retains its protection and can only be recovered by replaying apply.</remarks>
    internal async Task<FederationSchemaContractOutcome> AbortAsync(FederationSchemaContractTarget target, string actor,
        CancellationToken cancellationToken)
    {
        ValidateTarget(target);
        await using var gate = await EnterAsync(target.ProjectId, cancellationToken).ConfigureAwait(false);
        await enrollment.ReadContractEnrollmentsAsync(target.ProjectId, target.HubEpoch, cancellationToken).ConfigureAwait(false);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        var row = await ReadTransitionAsync(db, target, cancellationToken).ConfigureAwait(false);
        if (row is not null)
        {
            var outcome = DecodeTransition(row, target);
            return outcome.State == "aborted" ? outcome : throw new FederationHistoryException("maintenance_not_ready");
        }

        db.DataAuditLogs.Add(CreateTransition(target, actor, "aborted"));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new(target, "aborted", null);
    }

    /// <summary>Checks the complete enrollment denominator against exact, recently observed authenticated reports.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    private async Task RequirePeerFencesAsync(McpDbContext db, FederationSchemaContractTarget target,
        Dictionary<string, string> enrolled, CancellationToken cancellationToken)
    {
        if (enrolled.Count == 0)
            throw new FederationHistoryException("maintenance_not_ready");

        var keys = enrolled.Keys.Select(node => Key(target.ProjectId, target.HubEpoch, target.MaintenanceEpoch, node)).ToArray();
        var rows = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters().Where(row =>
            row.SourceType == Source && keys.Contains(row.AuditId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count != enrolled.Count)
            throw new FederationHistoryException("maintenance_not_ready");

        var observations = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == RefreshSource && keys.Contains(row.EntityKey))
            .Select(row => new { row.EntityKey, row.OccurredAtUtc }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var latest = observations.GroupBy(row => row.EntityKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Max(row => row.OccurredAtUtc), StringComparer.Ordinal);
        var now = time.GetUtcNow();
        foreach (var row in rows)
        {
            var evidence = JsonSerializer.Deserialize(row.MetadataJson ?? "{}",
                FederationContractEvidenceJsonContext.Default.FederationContractEvidence);
            var observed = latest.GetValueOrDefault(row.AuditId, row.OccurredAtUtc);
            if (row.Action != "fenced" || observed > now || now - observed > s_reportLifetime ||
                row.CorrelationId is not { } node || !enrolled.TryGetValue(node, out var owner) || owner != row.Actor ||
                evidence?.Attestation is not { } attestation || evidence.HubEpoch != target.HubEpoch ||
                attestation.Inventory.NodeId != node || !Matches(target, attestation.Request))
                throw new FederationHistoryException("maintenance_not_ready");
        }
    }

    /// <summary>Matches the immutable project, epochs, schema artifact, expand commit and binary target.</summary>
    internal static bool Matches(FederationSchemaContractTarget target, FederationMaintenanceRequest request) =>
        target.ProjectId == request.ProjectId && target.HubEpoch == request.HubEpoch &&
        target.MaintenanceEpoch == request.MaintenanceEpoch && target.ExpandHead == request.ExpandHead &&
        target.TargetBinaryVersion == request.TargetBinaryVersion && target.TargetSchemaVersion == request.TargetSchemaVersion &&
        target.MigrationId == request.ContractMigrationId;

    /// <summary>Finds one transition row regardless of how many nodes reported on that maintenance epoch.</summary>
    private static async Task<DataAuditLogEntity?> ReadTransitionAsync(McpDbContext db, FederationSchemaContractTarget target,
        CancellationToken cancellationToken)
    {
        var start = Key(target.ProjectId, target.HubEpoch, target.MaintenanceEpoch, "/transition");
        var finish = Key(target.ProjectId, target.HubEpoch, target.MaintenanceEpoch, "/completed");
        var rows = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters().Where(row =>
            row.SourceType == TransitionSource && (row.AuditId == start || row.AuditId == finish))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault(row => row.AuditId == finish) ?? rows.SingleOrDefault(row => row.AuditId == start);
    }

    /// <summary>Rejects a changed target on replay and verifies the persisted terminal state before use.</summary>
    private static FederationSchemaContractOutcome DecodeTransition(DataAuditLogEntity row, FederationSchemaContractTarget target)
    {
        var outcome = JsonSerializer.Deserialize<FederationSchemaContractOutcome>(row.MetadataJson ?? "{}");
        if (outcome?.Target != target || outcome.State != row.Action)
            throw new FederationHistoryException("request_id_conflict");

        return outcome;
    }

    /// <summary>Writes an exact durable transition state and its authenticated hub operator.</summary>
    private DataAuditLogEntity CreateTransition(FederationSchemaContractTarget target, string actor, string state,
        string? commit = null) =>
        new()
        {
            AuditId = Key(target.ProjectId, target.HubEpoch, target.MaintenanceEpoch,
                state == "completed" ? "/completed" : "/transition"),
            WorkspaceId = target.ProjectId.ToString("D"),
            EntityKey = $"{target.HubEpoch:N}.{target.MaintenanceEpoch:N}",
            EntityKind = TransitionSource,
            SourceType = TransitionSource,
            Action = state,
            Actor = actor,
            OccurredAtUtc = time.GetUtcNow(),
            MetadataJson = JsonSerializer.Serialize(new FederationSchemaContractOutcome(target, state, commit)),
        };

    /// <summary>Rejects malformed transition identity and allows only a native schema artifact identifier.</summary>
    private static void ValidateTarget(FederationSchemaContractTarget target)
    {
        if (target.ProjectId == Guid.Empty || target.HubEpoch == Guid.Empty || target.MaintenanceEpoch == Guid.Empty ||
            !FederationHistorySql.IsHash(target.ExpandHead) ||
            !IsVersion(target.TargetBinaryVersion) || !IsVersion(target.TargetSchemaVersion) || !IsVersion(target.MigrationId))
            throw new FederationHistoryException("invalid_request");
    }

    /// <summary>Accepts version and migration identifiers that can be matched to exact installed artifacts.</summary>
    private static bool IsVersion(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or '+');
}
