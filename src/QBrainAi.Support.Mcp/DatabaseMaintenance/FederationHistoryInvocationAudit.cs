using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Retains the attribution of each authenticated Federation history request that declares a first-party source.</summary>
/// <remarks>2026-12-19: FR-MCP-183, TR-MCP-FEDERATION-010 and TEST-MCP-231 ac-EveryPluginUsesSameContract.
/// The audit is an invocation record. The native history and review stores own the outcomes.</remarks>
internal static class FederationHistoryInvocationAudit
{
    /// <summary>Stores the verified actor and declared client source before dispatching the history operation.</summary>
    /// <remarks>2026-12-19: TEST-MCP-231. Separate invocations of an idempotent request each have their own attribution.</remarks>
    internal static async Task RecordAsync(IServiceProvider services, FederationProjectRoute route,
        string actor, StringValues declaredSource, Guid requestId, Guid? reviewId, CancellationToken cancellationToken)
    {
        var identity = FederationSeedOperator.FromRequest(actor, declaredSource);
        if (requestId == Guid.Empty || reviewId == Guid.Empty || identity.AgentSource is null)
            return;

        var payload = JsonSerializer.Serialize(new
        {
            route.Branch,
            requestId,
            reviewId,
            identity.AgentSource,
        }, JsonSerializerOptions.Web);
        var record = new FederationAuditRecord(route.NodeId, Guid.NewGuid(), route.ProjectId,
            reviewId is null ? "commit" : "review", (reviewId ?? requestId).ToString("D"), 0,
            services.GetRequiredService<TimeProvider>().GetUtcNow(), identity.Subject,
            "history_invoked", 1, FederationAuditRecord.HashPayload(payload), payload);
        var ledger = services.GetRequiredService<FederationAuditLedger>();
        try
        {
            await ledger.PrepareHistoricalAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            throw new FederationHistoryException("remote_unavailable");
        }
    }
}
