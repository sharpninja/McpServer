using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Reads hub work and fences claims and reports against durable subscription state.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-PollReadDoesNotAcknowledge,
/// ac-AckOldGenerationPreservesNewRequest, ac-MissedNotificationReconciles and ac-HubRestoreFromOlderBackup.
/// FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess. TR-MCP-FEDERATION-006/008 and TEST-MCP-227/229.</remarks>
public sealed partial class FederationHubEnrollmentStore
{
    /// <summary>Reads authorized pending subscriptions without acknowledging work or taking ownership.</summary>
    internal async Task<FederationSyncPoll> PollAsync(Guid projectId, string? branch, string node, string owner,
        CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        var membership = await RequireSyncMembershipAsync(db, projectId, node, owner, cancellationToken).ConfigureAwait(false);
        var epoch = await ReadSyncEpochAsync(db, cancellationToken).ConfigureAwait(false);
        var rows = await db.Set<FederationSyncSubscription>().AsNoTracking()
            .Where(row => row.MembershipKey == membership.Key && row.HubEpoch == epoch &&
                (row.DesiredGeneration > row.NodeReportedGeneration || row.NodeAcceptedHead == null ||
                    row.Outcome != "accepted")).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var result = rows.Where(row => branch is null || string.Equals(branch, row.Branch, StringComparison.Ordinal))
            .OrderBy(row => row.Branch, StringComparer.Ordinal)
            .Select(row => new FederationSyncWork(projectId, row.Branch, row.PublishedHead, row.PublishedGeneration,
                row.DesiredGeneration, row.NodeReportedGeneration, row.WorkerEpoch, row.NodeAcceptedHead,
                row.Outcome, row.ErrorCode, row.SyncRequestedUtc, row.LastSeenUtc)).ToArray();
        return new(Guid.Parse(epoch), result);
    }

    /// <summary>Returns the original published seed and the current main head for an authorized subscribed node.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// The generation-one receipt preserves the generation-zero head after regular publication advances main.</remarks>
    internal async Task<FederationJoinBase> ReadJoinBaseAsync(Guid projectId, string node, string owner,
        CancellationToken cancellationToken)
    {
        const string branch = "main";
        await using var db = FederationHubControlDbContext.Open(provider);
        var membership = await RequireSyncMembershipAsync(db, projectId, node, owner, cancellationToken).ConfigureAwait(false);
        var epoch = await ReadSyncEpochAsync(db, cancellationToken).ConfigureAwait(false);
        var subscriptionKey = Fingerprint(membership.Key, branch);
        var subscription = await db.Set<FederationSyncSubscription>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Key == subscriptionKey, cancellationToken).ConfigureAwait(false);
        if (subscription is null)
            throw new FederationHistoryException("unauthorized_project");
        if (subscription.HubEpoch != epoch)
            throw new FederationHistoryException("hub_epoch_changed");

        var key = Fingerprint(projectId.ToString("D"), branch);
        var target = await db.Set<FederationHubPublishedBranch>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Key == key, cancellationToken).ConfigureAwait(false);
        if (target is null || !FederationHistorySql.IsHash(target.Head) || target.Generation < 0 ||
            target.Generation != subscription.PublishedGeneration ||
            target.Head != subscription.PublishedHead)
            throw new FederationHistoryException("remote_unavailable");

        var seedHead = target.Head;
        if (target.Generation > 0)
        {
            var origins = await db.Set<FederationHubPublication>().AsNoTracking()
                .Where(row => row.BranchKey == key && row.Generation == 1)
                .Select(row => row.ExpectedHead).Take(2).ToArrayAsync(cancellationToken).ConfigureAwait(false);
            if (origins is not [var original] || !FederationHistorySql.IsHash(original))
                throw new FederationHistoryException("remote_unavailable");

            seedHead = original;
        }

        var currentEpoch = await db.Set<FederationHubEpoch>().Where(row => row.Id == 1)
            .Select(row => row.Value).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (currentEpoch != epoch)
            throw new FederationHistoryException("hub_epoch_changed");
        return new(projectId, branch, Guid.Parse(epoch), seedHead, target.Head);
    }

    /// <summary>Claims the next durable worker epoch on reconnect and returns the same fence for an exact retry.</summary>
    internal Task<FederationSyncOperationReceipt> ClaimWorkerAsync(FederationSyncCommand request, string node, string owner,
        CancellationToken cancellationToken) =>
        ApplySyncOperationAsync(request, node, owner, SyncOperation.Claim, null, cancellationToken);

    /// <summary>Advances desired work without changing the published generation, head or report.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
    internal Task<FederationSyncOperationReceipt> RequestSyncAsync(FederationSyncCommand request, string node, string owner,
        CancellationToken cancellationToken) =>
        ApplySyncOperationAsync(request, node, owner, SyncOperation.Demand, null, cancellationToken);

    /// <summary>Records the observed generation without clearing later work and preserves a durable receipt.</summary>
    internal Task<FederationSyncOperationReceipt> ReportAsync(FederationSyncCommand request, string node, string owner,
        Func<string, string, CancellationToken, Task<bool>> containsTarget, CancellationToken cancellationToken) =>
        ApplySyncOperationAsync(request, node, owner, SyncOperation.Report, containsTarget, cancellationToken);

    /// <summary>Persists subscription state and its operation receipt in a single provider save.</summary>
    private async Task<FederationSyncOperationReceipt> ApplySyncOperationAsync(FederationSyncCommand request, string node,
        string owner, SyncOperation operation, Func<string, string, CancellationToken, Task<bool>>? containsTarget,
        CancellationToken cancellationToken)
    {
        var epoch = request.HubEpoch.ToString("D");
        var requestId = request.RequestId.ToString("D");
        var key = Fingerprint(node, requestId);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var db = FederationHubControlDbContext.Open(provider);
            var membership = await RequireSyncMembershipAsync(db, request.ProjectId, node, owner, cancellationToken)
                .ConfigureAwait(false);
            var subscriptionKey = Fingerprint(membership.Key, request.Branch);
            var subscription = await db.Set<FederationSyncSubscription>().FindAsync([subscriptionKey], cancellationToken)
                .ConfigureAwait(false) ?? throw new FederationHistoryException("unauthorized_project");
            if (await ReadSyncEpochAsync(db, cancellationToken).ConfigureAwait(false) != epoch || subscription.HubEpoch != epoch)
                throw new FederationHistoryException("hub_epoch_changed");
            if (operation == SyncOperation.Report &&
                (request.WorkerEpoch is not > 0 || request.WorkerEpoch != subscription.WorkerEpoch))
                throw new FederationHistoryException("stale_worker_epoch");

            var receipt = await db.Set<FederationSyncOperation>().FindAsync([key], cancellationToken).ConfigureAwait(false);
            if (receipt is not null)
            {
                if (receipt.SubscriptionKey != subscriptionKey || receipt.HubEpoch != epoch ||
                    !MatchesSyncOperation(receipt, operation, request))
                    throw new FederationHistoryException("request_id_conflict");
                if (operation != SyncOperation.Demand && receipt.WorkerEpoch != subscription.WorkerEpoch)
                    throw new FederationHistoryException("stale_worker_epoch");
                return ToSyncReceipt(receipt);
            }

            var generation = request.ObservedGeneration;
            var outcome = request.Outcome;
            switch (operation)
            {
                case SyncOperation.Claim:
                    subscription.WorkerEpoch = checked(subscription.WorkerEpoch + 1);
                    break;
                case SyncOperation.Demand:
                    RetainSyncTarget(db, subscription);
                    subscription.DesiredGeneration = checked(subscription.DesiredGeneration + 1);
                    subscription.SyncRequestedUtc = clock.GetUtcNow();
                    generation = subscription.DesiredGeneration;
                    outcome = "requested";
                    break;
                case SyncOperation.Report:
                    await ApplyReportAsync(db, subscription, request, containsTarget!, cancellationToken).ConfigureAwait(false);
                    break;
            }

            // Every accepted operation checks and increments the row revision, including an older generation report.
            subscription.Revision = checked(subscription.Revision + 1);
            receipt = new()
            {
                Key = key, SubscriptionKey = subscriptionKey, ReceiptId = Guid.NewGuid().ToString("D"),
                RequestId = requestId, HubEpoch = epoch, WorkerEpoch = subscription.WorkerEpoch,
                IsClaim = operation == SyncOperation.Claim, Generation = generation, Head = request.AcceptedHead, Outcome = outcome,
            };
            db.Set<FederationSyncOperation>().Add(receipt);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return ToSyncReceipt(receipt);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Retry the same command against durable state after concurrent publication, claim or report.
            }
            catch (DbUpdateException)
            {
                await using var observer = FederationHubControlDbContext.Open(provider);
                if (!await observer.Set<FederationSyncOperation>().AnyAsync(row => row.Key == key, cancellationToken)
                    .ConfigureAwait(false))
                    throw;
            }
        }
    }

    /// <summary>Distinguishes immutable demand, worker claim and report receipts on replay.</summary>
    private static bool MatchesSyncOperation(FederationSyncOperation receipt, SyncOperation operation, FederationSyncCommand request) =>
        operation switch
        {
            SyncOperation.Claim => receipt.IsClaim,
            SyncOperation.Demand => !receipt.IsClaim && receipt.Outcome == "requested",
            SyncOperation.Report => !receipt.IsClaim && receipt.Outcome != "requested" &&
                receipt.WorkerEpoch == request.WorkerEpoch && receipt.Generation == request.ObservedGeneration &&
                receipt.Head == request.AcceptedHead && receipt.Outcome == request.Outcome,
            _ => false,
        };

    /// <summary>Identifies which durable subscription mutation is being submitted.</summary>
    private enum SyncOperation { Claim, Demand, Report }

    /// <summary>Checks the observed generation's original target and advances accepted state monotonically.</summary>
    private async Task ApplyReportAsync(FederationHubControlDbContext db, FederationSyncSubscription subscription,
        FederationSyncCommand request, Func<string, string, CancellationToken, Task<bool>> containsTarget,
        CancellationToken cancellationToken)
    {
        if (request.ObservedGeneration is not { } generation || generation < 0 || generation > subscription.DesiredGeneration)
            throw new FederationHistoryException("head_changed");
        var target = subscription.DesiredGeneration == generation ? subscription.PublishedHead :
            (await db.Set<FederationSyncTarget>().FindAsync(
                [SyncTargetKey(subscription, generation)], cancellationToken).ConfigureAwait(false))?.Head;
        if (target is null)
            throw new FederationHistoryException("head_changed");

        var success = request.Outcome == "accepted";
        if (success && (request.AcceptedHead is not { } head || !await containsTarget(target, head, cancellationToken).ConfigureAwait(false)))
            throw new FederationHistoryException("head_changed");

        if (generation < subscription.NodeReportedGeneration ||
            !success && generation == subscription.NodeReportedGeneration && subscription.Outcome == "accepted")
            return;

        if (success)
        {
            subscription.NodeAcceptedHead = request.AcceptedHead;
            subscription.NodeReportedGeneration = generation;
        }
        subscription.Outcome = request.Outcome;
        subscription.ErrorCode = success ? null : request.Outcome;
        subscription.LastSeenUtc = clock.GetUtcNow();
    }

    /// <summary>Retains the exact target of work already delivered to a worker before it advances.</summary>
    private static void RetainSyncTarget(FederationHubControlDbContext db, FederationSyncSubscription subscription) =>
        db.Set<FederationSyncTarget>().Add(new()
        {
            Key = SyncTargetKey(subscription, subscription.DesiredGeneration),
            SubscriptionKey = subscription.Key,
            Head = subscription.PublishedHead,
        });

    /// <summary>Namespaces a historical desired generation by its subscription and hub epoch.</summary>
    private static string SyncTargetKey(FederationSyncSubscription subscription, long generation) =>
        Fingerprint(Fingerprint(subscription.Key, subscription.HubEpoch), generation.ToString(CultureInfo.InvariantCulture));

    /// <summary>Requires the token-derived node and current owner before disclosing subscription state.</summary>
    private static async Task<FederationHubMembership> RequireSyncMembershipAsync(FederationHubControlDbContext db,
        Guid project, string node, string owner, CancellationToken cancellationToken)
    {
        var membership = await ReadMembershipAsync(db, Fingerprint(project.ToString("D"), node), cancellationToken)
            .ConfigureAwait(false);
        return membership is not null && string.Equals(membership.OwnerSubjectId, owner, StringComparison.Ordinal)
            ? membership : throw new FederationHistoryException("unauthorized_project");
    }

    /// <summary>Reads the existing epoch without creating state on poll or report.</summary>
    private static async Task<string> ReadSyncEpochAsync(FederationHubControlDbContext db, CancellationToken cancellationToken) =>
        (await db.Set<FederationHubEpoch>().FindAsync([1], cancellationToken).ConfigureAwait(false))?.Value
            ?? throw new FederationHistoryException("remote_unavailable");


    /// <summary>Lists persisted public branch targets for independent native reconciliation.</summary>
    /// <remarks>2026-12-11: FR-MCP-179 ac-MissedNotificationReconciles and ac-HubRestoreFromOlderBackup.</remarks>
    internal async Task<IReadOnlyList<(Guid Project, string Branch)>> ListKnownPublicBranchesAsync(CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        var rows = await db.Set<FederationHubPublishedBranch>().AsNoTracking().OrderBy(row => row.Key)
            .Select(row => new { row.ProjectId, row.Branch }).ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => (Guid.Parse(row.ProjectId), row.Branch)).ToArray();
    }

    /// <summary>Reads the existing authoritative hub epoch for guarded publication.</summary>
    /// <remarks>2026-12-11: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
    internal async Task<Guid> GetCurrentHubEpochAsync(CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        return Guid.Parse(await ReadSyncEpochAsync(db, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Installs a fresh epoch in the verified restored control store while federation ingress is closed.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-HubRestoreFromOlderBackup,
    /// TR-MCP-FEDERATION-006/008 and TEST-MCP-227/229. Native refs and restored generation values are retained.</remarks>
    internal async Task<Guid> InstallRestoredEpochAsync(IReadOnlyDictionary<(Guid Project, string Branch), string> verifiedHeads,
        CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        var epoch = await db.Set<FederationHubEpoch>().FindAsync([1], cancellationToken).ConfigureAwait(false)
            ?? throw new FederationHistoryException("remote_unavailable");
        var targets = await db.Set<FederationHubPublishedBranch>().ToArrayAsync(cancellationToken).ConfigureAwait(false);
        if (targets.Length != verifiedHeads.Count || targets.Any(row =>
            !verifiedHeads.TryGetValue((Guid.Parse(row.ProjectId), row.Branch), out var observed) ||
            !string.Equals(row.Head, observed, StringComparison.Ordinal)))
            throw new FederationHistoryException("head_changed");

        var restored = Guid.NewGuid();
        var previousEpoch = epoch.Value;
        epoch.Value = restored.ToString("D");
        foreach (var target in targets)
            target.PendingPublicationKey = null;

        var rows = await db.Set<FederationSyncSubscription>().ToArrayAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            if (!string.Equals(row.HubEpoch, previousEpoch, StringComparison.Ordinal))
                throw new FederationHistoryException("hub_epoch_changed");
            row.HubEpoch = epoch.Value;
            row.NodeAcceptedHead = null;
            row.NodeReportedGeneration = 0;
            row.WorkerEpoch = 0;
            row.LastSeenUtc = null;
            row.Outcome = null;
            row.ErrorCode = null;
            row.SyncRequestedUtc = clock.GetUtcNow();
            row.Revision = checked(row.Revision + 1);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return restored;
    }

    /// <summary>Returns the receipt's original immutable result.</summary>
    private static FederationSyncOperationReceipt ToSyncReceipt(FederationSyncOperation row) =>
        new(Guid.Parse(row.RequestId), Guid.Parse(row.ReceiptId), Guid.Parse(row.HubEpoch), row.WorkerEpoch,
            row.Generation, row.Head, row.Outcome);
}

/// <summary>Reports pending work and the authoritative namespace for ordering generations.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-PollReadDoesNotAcknowledge, TEST-MCP-227.</remarks>
internal sealed record FederationSyncPoll(Guid HubEpoch, IReadOnlyList<FederationSyncWork> Subscriptions, int ContractVersion = 1)
{
    /// <summary>Exact join baseline returned only for an explicitly requested authenticated main observation.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FederationJoinBase? JoinBase { get; init; }
}

/// <summary>Binds an isolated seed and its current public descendant to one project, branch and hub epoch.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationJoinBase(Guid ProjectId, string Branch, Guid HubEpoch, string SeedHead, string PublishedHead);

/// <summary>Represents one enrolled branch's read-only work projection.</summary>
/// <remarks>2026-12-11: TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
internal sealed record FederationSyncWork(Guid ProjectId, string Branch, string PublishedHead, long PublishedGeneration,
    long DesiredGeneration, long ReportedGeneration, long WorkerEpoch, string? AcceptedHead, string? Outcome,
    string? ErrorCode, DateTimeOffset RequestedUtc, DateTimeOffset? LastSeenUtc)
{
    /// <summary>Verified hub maintenance provenance for the exact published target, when available.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FederationSchemaRelease? SchemaRelease { get; init; }
}

/// <summary>Binds a trusted schema release to one project, subscription branch, target and hub epoch.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TEST-MCP-229.</remarks>
internal sealed record FederationSchemaRelease(Guid ProjectId, string Branch, Guid HubEpoch, string Target,
    string Version, string Commit, string MigrationId)
{
    /// <summary>Exact protected native ref for the announced version.</summary>
    [JsonIgnore]
    public string Ref => FederationBranchLifecycleService.SchemaMaintenanceRefPrefix + Version;
}

/// <summary>Carries the exact request UUID, epoch, worker and observed generation at the control boundary.</summary>
/// <remarks>2026-12-11: FR-MCP-179/181, TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
internal sealed record FederationSyncCommand(Guid ProjectId, string Branch, Guid HubEpoch, Guid RequestId,
    long? WorkerEpoch = null, long? ObservedGeneration = null, string? AcceptedHead = null, string? Outcome = null);

/// <summary>Returns a durable claim or report result with its original fences.</summary>
/// <remarks>2026-12-11: FR-MCP-179/181, TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
internal sealed record FederationSyncOperationReceipt(Guid RequestId, Guid ReceiptId, Guid HubEpoch, long WorkerEpoch,
    long? ObservedGeneration, string? AcceptedHead, string? Outcome, int ContractVersion = 1);
