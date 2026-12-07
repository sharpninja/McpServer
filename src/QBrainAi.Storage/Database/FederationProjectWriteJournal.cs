using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Keeps an unversioned write-ahead record for each authored Dolt transaction.</summary>
/// <remarks>2026-12-06: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004,
/// TR-MCP-FEDERATION-011, TEST-MCP-232. Reconcile interrupted saves by the actual working-set root
/// before admitting another operation on the branch. The retained audit cannot replay a command.
/// </remarks>
public sealed class FederationProjectWriteJournal(FederationAuditLedger ledger, FederationBranchEditLeaseStore leases)
{

    /// <summary>Commits a guarded SQL change and then confirms its earlier durable audit reservation.</summary>
    /// <remarks>2026-12-07: F1-R and TR-MCP-AUDIT-004. Use generated keys from the uncommitted write
    /// while current change state is available and reserve audit before committing the project.</remarks>
    internal async Task<int> SaveAsync(
        McpDbContext context, FederationProjectRoute route, string actor, FederationBranchEditToken? editToken,
        Func<bool, CancellationToken, Task<int>> save, bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Federation project writes require a journal-owned SQL transaction.");

        var changes = context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToArray();
        if (changes.Length == 0)
            return await save(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);

        // 2026-12-06: FR-MCP-189 ac-LeaseLostDuringWriteRejected. Keep the gate through SQL commit.
        await using var gate = await leases.AdmitAsync(route.Scope, editToken, cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var before = await ReadWorkingRootAsync(context, cancellationToken).ConfigureAwait(false);
        var pending = await ledger.ReadPendingAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        foreach (var intent in pending)
            await ResolveAsync(intent, before, cancellationToken).ConfigureAwait(false);

        var result = await DoltSchemaWriteGuard.SaveAsync(context, save, false, cancellationToken).ConfigureAwait(false);
        var after = await ReadWorkingRootAsync(context, cancellationToken).ConfigureAwait(false);

        var intents = new List<FederationAuditIntent>();
        if (!string.Equals(before, after, StringComparison.Ordinal))
        {
            foreach (var record in DescribeMutations(changes, route, actor))
            {
                intents.Add(await ledger.PrepareAsync(
                    record, route.Branch, before, after, cancellationToken).ConfigureAwait(false));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (acceptAllChangesOnSuccess)
            context.ChangeTracker.AcceptAllChanges();

        foreach (var intent in intents)
            await ledger.ConfirmAsync(intent, CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    /// <summary>Reads the durable root and resolves outstanding audit intents without editing project data.</summary>
    public async Task RecoverAsync(McpDbContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var route = context.ProjectRoute ?? throw new InvalidOperationException("A project branch is required.");
        await using var gate = await leases.EnterAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        var pending = await ledger.ReadPendingAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        if (pending.Count == 0)
            return;

        var root = await ReadWorkingRootAsync(context, cancellationToken).ConfigureAwait(false);
        foreach (var intent in pending)
            await ResolveAsync(intent, root, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Classifies the interrupted SQL transaction from independently observed project state.</summary>
    private async Task ResolveAsync(FederationAuditIntent intent, string root, CancellationToken cancellationToken)
    {
        if (string.Equals(root, intent.After, StringComparison.Ordinal))
            await ledger.ConfirmAsync(intent, cancellationToken).ConfigureAwait(false);
        else if (string.Equals(root, intent.Before, StringComparison.Ordinal))
            await ledger.AbortAsync(intent, cancellationToken).ConfigureAwait(false);
        else
            throw new InvalidOperationException("Federation audit recovery could not reconcile the working-set root.");
    }

    /// <summary>Captures stable entity identities and the semantic action without serializing free-form authored content.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, TR-MCP-FEDERATION-011. A memory snapshot uses
    /// its parent and version number, which are known before the database assigns its surrogate key.</remarks>
    private static FederationAuditRecord[] DescribeMutations(
        EntityEntry[] entries, FederationProjectRoute route, string actor)
    {
        var todoIds = entries.Select(entry => entry.Entity).OfType<TodoItemEntity>()
            .Select(todo => todo.Id).ToHashSet(StringComparer.Ordinal);
        return entries
            .Where(entry => entry.Entity switch
            {
                TodoItemListItemEntity child => !todoIds.Contains(child.TodoId),
                TodoItemTaskEntity child => !todoIds.Contains(child.TodoId),
                TodoRequirementLinkEntity child => !todoIds.Contains(child.TodoId),
                _ => true,
            })
            .Select(entry =>
            {
                var entity = entry.Metadata.ClrType.Name;
                var key = entry.Entity switch
                {
                    TodoItemEntity todo => todo.Id,
                    MemoryVersionEntity version => FormattableString.Invariant($"{version.MemoryId}|{version.VersionNumber}"),
                    _ => string.Join("|", entry.Metadata.FindPrimaryKey()!.Properties
                        .Where(property => property.Name != "WorkspaceId")
                        .Select(property => Convert.ToString(entry.Property(property.Name).CurrentValue, System.Globalization.CultureInfo.InvariantCulture))),
                };
                var action = entry.State == EntityState.Added ? "create" :
                    entry.State == EntityState.Deleted || entry.Properties.Any(property => property.Metadata.Name == "IsDeleted" && property.CurrentValue is true)
                        ? "delete" : "update";
                var payload = entry.Entity is TodoItemEntity && action == "update" && entry.Property(nameof(TodoItemEntity.Title)).IsModified
                    ? "TODO title changed"
                    : $"{entity} {action}";
                return new FederationAuditRecord(route.NodeId, Guid.NewGuid(), route.ProjectId,
                    entity, key, 0, DateTimeOffset.UtcNow, actor, action, 1,
                    FederationAuditRecord.HashPayload(payload), payload);
            }).ToArray();
    }

    /// <summary>Reads Dolt's transactional working-set root without committing project history.</summary>
    internal static Task<string> ReadWorkingRootAsync(McpDbContext context, CancellationToken cancellationToken) =>
        context.Database.SqlQueryRaw<string>("SELECT DOLT_HASHOF_DB('WORKING') AS Value").SingleAsync(cancellationToken);
}
