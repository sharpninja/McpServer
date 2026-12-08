using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Allocates durable authored identities and retains exact, origin-scoped legacy aliases.</summary>
/// <remarks>2026-12-06: FR-MCP-182 ac-TwoNodesCreateDistinctIds, ac-BranchRevertDoesNotReuseSequence,
/// ac-LegacyIdsRemainValid; TR-MCP-FEDERATION-009; TEST-MCP-230. Uses the existing append-only control
/// journal. An allocation and its retry receipt are the same durable row. No branch owns the counter.</remarks>
public sealed class FederationIdentityStore(IServiceScopeFactory scopes)
{
    private const string AllocationSource = "FederationIdAllocation";
    private const string AliasSource = "FederationIdAlias";
    private const string AllocationReceiptSource = "FederationIdAllocationReceipt";

    /// <summary>Allocates one permanent ID and returns the same ID for a duplicate request.</summary>
    /// <param name="projectId">Stable project identity, independent of paths and branches.</param>
    /// <param name="creatorTag">Enrolled two-character creator tag.</param>
    /// <param name="family">Approved entity family.</param>
    /// <param name="requestId">Stable identity of the allocation request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The exact canonical generated ID.</returns>
    public async Task<string> AllocateAsync(
        Guid projectId, string creatorTag, string family, string requestId, CancellationToken cancellationToken = default)
    {
        ValidateProject(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var first = new FederationGeneratedIdentity(family, creatorTag, 1);
        if (first.Format() is null)
            throw new ArgumentException("The entity family or creator tag is not registered.", nameof(family));

        var workspace = projectId.ToString("D");
        var requestKey = "fir:" + Fingerprint(Encode(workspace, creatorTag, family, requestId), 60);
        var prefix = "fi:" + Fingerprint(string.Concat(workspace, ":", creatorTag, ":", family), 40) + ":";
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var scope = scopes.CreateAsyncScope();
            var db = OpenControl(scope);
            var head = db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
                .Where(row => row.SourceType == AllocationSource && row.AuditId.StartsWith(prefix));
            var replay = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
                .Where(row => row.AuditId == requestKey && row.SourceType == AllocationReceiptSource)
                .Select(row => row.EntityKey).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (replay is not null)
                return replay;

            var lastKey = await head.OrderByDescending(row => row.AuditId).Select(row => row.AuditId)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var last = lastKey is null ? 0L : long.Parse(lastKey.AsSpan(prefix.Length), CultureInfo.InvariantCulture);
            if (last == long.MaxValue)
                throw new InvalidOperationException("The creator sequence is exhausted.");

            var sequence = last + 1;
            var id = (first with { Sequence = sequence }).Format()!;
            var key = prefix + sequence.ToString("D19", CultureInfo.InvariantCulture);
            var occurred = DateTimeOffset.UtcNow;
            db.DataAuditLogs.AddRange(
                AllocationRow(key, AllocationSource, occurred),
                AllocationRow(requestKey, AllocationReceiptSource, occurred));

            DataAuditLogEntity AllocationRow(string auditId, string source, DateTimeOffset time) => new()
            {
                AuditId = auditId,
                WorkspaceId = workspace,
                EntityKind = family,
                EntityKey = id,
                Action = "allocate",
                Actor = creatorTag,
                SourceType = source,
                RequestId = requestKey,
                OccurredAtUtc = time,
            };

            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return id;
            }
            catch (DbUpdateException)
            {
                // If a different caller won the candidate key, reopen and read the
                // durable high-water mark. Storage failures with no winner must surface.
                await using var observer = scopes.CreateAsyncScope();
                if (!await OpenControl(observer).DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
                    .AnyAsync(row => row.AuditId == key || row.AuditId == requestKey, cancellationToken).ConfigureAwait(false))
                    throw;
            }
        }
    }

    /// <summary>Records an exact immutable origin/family/legacy-to-canonical mapping.</summary>
    public async Task AddAliasAsync(
        Guid projectId, string originNodeId, string family, string legacyId, string canonicalId,
        CancellationToken cancellationToken = default)
    {
        ValidateProject(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(originNodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalId);

        var workspace = projectId.ToString("D");
        var key = AliasKey(workspace, family, legacyId, originNodeId);
        await using var scope = scopes.CreateAsyncScope();
        var context = OpenControl(scope);
        var existing = await ReadAliasByKeyAsync(context, key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            VerifyAlias(existing, canonicalId);
            return;
        }

        context.DataAuditLogs.Add(CreateAliasRow(workspace, key, originNodeId, family, legacyId, canonicalId));
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var observer = scopes.CreateAsyncScope();
            existing = await ReadAliasByKeyAsync(OpenControl(observer), key, cancellationToken).ConfigureAwait(false);
            if (existing is null)
                throw;
            VerifyAlias(existing, canonicalId);
        }
    }

    /// <summary>Commits the complete reviewed alias set durably to the unversioned control store.</summary>
    /// <param name="manifest">Verified migration manifest whose alias decisions are approved for cutover.</param>
    /// <param name="cancellationToken">Cancellation token for the control operation.</param>
    /// <exception cref="InvalidOperationException">An already recorded key resolves to a different canonical identity.</exception>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.
    /// An existing tuple is accepted only when its canonical identity agrees. A conflict leaves the whole batch unmodified.</remarks>
    internal async Task PersistMigrationAliasesAsync(FederationMigrationManifest manifest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ValidateProject(manifest.ProjectId);
        var workspace = manifest.ProjectId.ToString("D");
        var rows = manifest.Aliases.Select(alias => CreateAliasRow(workspace,
            AliasKey(workspace, alias.EntityKind, alias.LegacyId, alias.OriginNodeId),
            alias.OriginNodeId, alias.EntityKind, alias.LegacyId, alias.CanonicalId)).ToArray();
        if (rows.Length == 0)
            return;

        await using var scope = scopes.CreateAsyncScope();
        var context = OpenControl(scope);
        foreach (var row in rows)
        {
            var existing = await ReadAliasByKeyAsync(context, row.AuditId, cancellationToken).ConfigureAwait(false);
            if (existing is null)
                context.DataAuditLogs.Add(row);
            else
                VerifyAlias(existing, row.EntityKey);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var observer = scopes.CreateAsyncScope();
            var control = OpenControl(observer);
            foreach (var row in rows)
            {
                var existing = await ReadAliasByKeyAsync(control, row.AuditId, cancellationToken).ConfigureAwait(false);
                if (existing is null)
                    throw;

                VerifyAlias(existing, row.EntityKey);
            }
        }
    }

    /// <summary>Builds the permanent control ledger key for an exact project, origin, family and legacy value.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static string AliasKey(string workspace, string family, string legacyId, string originNodeId) =>
        "fl:" + Fingerprint(Encode(workspace, family, legacyId, originNodeId), 60);

    /// <summary>Builds one permanent alias without changing the established control ledger format.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static DataAuditLogEntity CreateAliasRow(
        string workspace, string key, string originNodeId, string family, string legacyId, string canonicalId) =>
        new()
        {
            AuditId = key,
            WorkspaceId = workspace,
            EntityKind = family,
            EntityKey = canonicalId,
            Actor = originNodeId,
            Action = "alias",
            SourceType = AliasSource,
            RequestId = Fingerprint(Encode(family, legacyId), 64),
            OccurredAtUtc = DateTimeOffset.UtcNow,
        };

    /// <summary>Resolves a legacy identity without normalizing spelling, numeric text, or origin.</summary>
    /// <exception cref="InvalidOperationException">Multiple origins resolve to different canonical identities.</exception>
    public async Task<string?> ResolveAliasAsync(
        Guid projectId, string family, string legacyId, string? originNodeId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateProject(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyId);
        await using var scope = scopes.CreateAsyncScope();
        var context = OpenControl(scope);
        var workspace = projectId.ToString("D");
        if (originNodeId is not null)
        {
            var key = AliasKey(workspace, family, legacyId, originNodeId);
            return await ReadAliasByKeyAsync(context, key, cancellationToken).ConfigureAwait(false);
        }

        var requestKey = Fingerprint(Encode(family, legacyId), 64);
        var matches = await context.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == AliasSource && row.WorkspaceId == workspace && row.RequestId == requestKey)
            .Select(row => row.EntityKey).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return matches.Distinct(StringComparer.Ordinal).Take(2).ToArray() switch
        {
            [] => null,
            [var single] => single,
            _ => throw new InvalidOperationException("ambiguous_legacy_id"),
        };
    }

    /// <summary>Reads permanent alias receipts for one project from its unversioned control store.</summary>
    /// <param name="context">Scoped control context, or the independently reopened control backup.</param>
    /// <param name="projectId">The authorized project.</param>
    /// <param name="todosOnly">Whether to restrict the aliases to the TODO family and its children.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235. The derived legacy lookup key survives even when the original ID has changed.</remarks>
    internal static async Task<DataAuditLogEntity[]> ReadRecoveryAliasesAsync(McpDbContext context, Guid projectId,
        bool todosOnly, CancellationToken cancellationToken)
    {
        ValidateProject(projectId);
        if (context.ProjectRoute is not null || !context.Database.IsRelational())
            throw new InvalidOperationException("migration_audit_store_unavailable");

        var scope = projectId.ToString("D");
        var rows = await context.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == AliasSource && row.WorkspaceId == scope)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return rows.Where(row => row.SourceType == AliasSource && row.WorkspaceId == scope &&
                (!todosOnly || row.EntityKind is "EXEC-TODO" or "ISSUE" or "TODO" or "todo" ||
                    row.EntityKind.StartsWith("TODO-", StringComparison.Ordinal)))
            .OrderBy(row => row.AuditId, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Reads an immutable origin-scoped mapping by its durable key.</summary>
    private static Task<string?> ReadAliasByKeyAsync(McpDbContext context, string key, CancellationToken cancellationToken) =>
        context.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == AliasSource && row.AuditId == key).Select(row => row.EntityKey)
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Protects the existing mapping against update or reassignment.</summary>
    private static void VerifyAlias(string existing, string proposed)
    {
        if (!string.Equals(existing, proposed, StringComparison.Ordinal))
            throw new InvalidOperationException("legacy_alias_conflict");
    }

    /// <summary>Rejects identities without a nonempty registered project scope.</summary>
    private static void ValidateProject(Guid projectId)
    {
        if (projectId == Guid.Empty)
            throw new ArgumentException("A project ID is required.", nameof(projectId));
    }

    /// <summary>Uses the durable host context without inheriting project options.</summary>
    private static McpDbContext OpenControl(AsyncServiceScope scope)
    {
        var context = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        if (context.ProjectRoute is not null || !context.Database.IsRelational())
            throw new InvalidOperationException("Generated identities require a durable unversioned control store.");
        return context;
    }

    /// <summary>Length-prefixes exact components, including case and leading zeroes.</summary>
    private static string Encode(params string[] components) =>
        string.Concat(components.Select(component => component.Length.ToString(CultureInfo.InvariantCulture) + ":" + component));

    /// <summary>Fits a binary-identity digest into the existing append-only key capacity.</summary>
    private static string Fingerprint(string content, int length) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..length];
}
