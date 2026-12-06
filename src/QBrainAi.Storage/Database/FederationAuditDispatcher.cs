using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Transport boundary for independent, durable delivery to the hub audit ledger.</summary>
/// <remarks>2026-12-06: FR-MCP-184 ac-AuditReachesHub; TR-MCP-AUDIT-004; TEST-MCP-232.
/// Phase 2 binds a controlled link to real ledger writes. Phase 5 supplies the authenticated endpoint.</remarks>
public interface IFederationAuditTransport
{
    /// <summary>Whether delivery is currently possible on the configured link.</summary>
    bool IsAvailable { get; }

    /// <summary>Delivers an immutable event and returns the receiving ledger's durable acknowledgement.</summary>
    Task<FederationAuditReceipt> DeliverAsync(FederationAuditRecord record, CancellationToken cancellationToken);
}

/// <summary>Dispatches permanent origin events independently of Dolt commits.</summary>
/// <remarks>2026-12-06: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004,
/// TR-MCP-FEDERATION-011, TEST-MCP-232. A missing receipt leaves the same record available for retry.</remarks>
public sealed class FederationAuditDispatcher(
    FederationAuditLedger ledger, IServiceScopeFactory scopes, FederationProjectWriteJournal journal)
{
    /// <summary>Delivers pending events in origin sequence and records each exact hub receipt.</summary>
    public async Task<int> DispatchAsync(
        FederationProjectRoute route, IFederationAuditTransport transport, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(transport);
        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<WorkspaceContext>().BindProject(route);
            var project = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await journal.RecoverAsync(project, cancellationToken).ConfigureAwait(false);
        }
        if (!transport.IsAvailable)
            return 0;

        var records = await ledger.ReadOutboxAsync(route.ProjectId, route.NodeId, cancellationToken).ConfigureAwait(false);
        var delivered = 0;
        foreach (var record in records)
        {
            if (!transport.IsAvailable)
                break;

            var receipt = await transport.DeliverAsync(record, cancellationToken).ConfigureAwait(false);
            await ledger.AcknowledgeAsync(record, receipt, cancellationToken).ConfigureAwait(false);
            delivered++;
        }

        return delivered;
    }
}
