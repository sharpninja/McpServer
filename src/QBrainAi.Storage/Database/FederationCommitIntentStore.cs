using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Retains deduplicated, unversioned publication intents for explicit local commits.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001/003, FR-MCP-175 ac-VersionCommitTriggersSync and
/// ac-OfflineCommitDiscoveredAfterRestart. TR-MCP-FEDERATION-002 and TEST-MCP-223.
/// Uses the append-only control store and keeps queue state out of project history.</remarks>
public sealed class FederationCommitIntentStore(IServiceScopeFactory scopes, TimeProvider clock)
{
    private const string IntentSource = "FederationCommitIntent";

    /// <summary>Persists one intent by exact project, node, branch and commit hash while the caller holds the branch gate.</summary>
    internal async Task RecordAsync(FederationBranchScope scope, string commitHash, Guid requestId,
        string actor, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<McpDbContext>();
        if (db.ProjectRoute is not null || !db.Database.IsRelational())
            throw new InvalidOperationException("Federation commit intents require the unversioned control store.");

        var key = Key(scope, commitHash);
        var existing = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(row => row.AuditId == key, cancellationToken).ConfigureAwait(false);
        var request = requestId.ToString("D");
        if (existing is not null)
        {
            if (existing.SourceType != IntentSource || existing.FederationOperationId != commitHash ||
                existing.RequestId != request || existing.Actor != actor)
                throw new FederationHistoryException("request_id_conflict");

            return;
        }

        db.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = key,
            WorkspaceId = scope.ProjectId.ToString("D"),
            EntityKind = "FederationCommit",
            EntityKey = scope.Branch,
            Action = "publication_pending",
            Actor = actor,
            SourceType = IntentSource,
            RequestId = request,
            FederationOperationId = commitHash,
            CorrelationId = scope.NodeId,
            OccurredAtUtc = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates an immutable key that does not depend on control-provider collation.</summary>
    private static string Key(FederationBranchScope scope, string commitHash) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { scope, commitHash })));
}