using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Persists guarded public ref updates and reconciles the native ref with the control store.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories,
/// FR-MCP-179 ac-MissedNotificationReconciles, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
/// TR-MCP-FEDERATION-005/006/008/010, TEST-MCP-226/227/229.</remarks>
public sealed partial class FederationHubEnrollmentStore
{
    /// <summary>Generation reserved for a branch whose first public ref has not yet been accepted.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. No subscription is visible at this generation.</remarks>
    internal const long UnpublishedFirstShareGeneration = -1;

    /// <summary>Checks the approved owner and exact branch subscription for a publication request.</summary>
    internal async Task<bool> HasBranchMembershipAsync(Guid projectId, string branch, string nodeId,
        string ownerSubjectId, CancellationToken cancellationToken)
    {
        var key = Fingerprint(projectId.ToString("D"), nodeId);
        await using var db = FederationHubControlDbContext.Open(provider);
        var member = await ReadMembershipAsync(db, key, cancellationToken).ConfigureAwait(false);
        var subscriptionKey = Fingerprint(key, branch);
        return member is not null && member.OwnerSubjectId == ownerSubjectId &&
            await db.Set<FederationSyncSubscription>().AnyAsync(row => row.Key == subscriptionKey, cancellationToken)
                .ConfigureAwait(false);
    }

    /// <summary>Checks the original publication payload and returns its durable receipt if already finalized.</summary>
    internal async Task<FederationHubPublicationReceipt?> ReadPublicationReceiptAsync(
        string nodeId, FederationPublicationRequest request, CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        var key = PublicationKey(nodeId, request.RequestId);
        var intent = await db.Set<FederationHubPublication>().FindAsync([key], cancellationToken).ConfigureAwait(false);
        if (intent is null)
            return null;

        VerifyRequest(intent, nodeId, request);
        return intent.Generation is { } generation
            ? new(request.RequestId, request.HubEpoch, request.CandidateHead, generation, Guid.Parse(intent.ReceiptId))
            : null;
    }

    /// <summary>Recovers the immutable expected head and epoch for a request already prepared by the publisher.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal async Task<FederationPublicationRequest?> ReadPreparedPublicationAsync(string nodeId, Guid projectId, string branch,
        Guid requestId, string candidateHead, CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        var intent = await db.Set<FederationHubPublication>().FindAsync([PublicationKey(nodeId, requestId)], cancellationToken)
            .ConfigureAwait(false);
        if (intent is null)
            return null;

        var request = new FederationPublicationRequest(projectId, branch, requestId, candidateHead,
            intent.ExpectedHead, Guid.Parse(intent.HubEpoch));
        VerifyRequest(intent, nodeId, request);
        return request;
    }

    /// <summary>Verifies that a native recovery upload still matches a prepared request in the active epoch.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
    /// This check protects native RPC and sealed object transfers, including URLs issued before a restore or replay.</remarks>
    internal async Task<bool> HasActiveRecoveryUploadAsync(string nodeId, FederationPublicationRequest request,
        CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        var intent = await db.Set<FederationHubPublication>().FindAsync(
            [PublicationKey(nodeId, request.RequestId)], cancellationToken).ConfigureAwait(false);
        if (intent is null || intent.Generation is not null)
            return false;

        VerifyRequest(intent, nodeId, request);
        var epoch = await ReadSyncEpochAsync(db, cancellationToken).ConfigureAwait(false);
        if (epoch != intent.HubEpoch)
            return false;

        var branch = await db.Set<FederationHubPublishedBranch>().FindAsync([intent.BranchKey], cancellationToken)
            .ConfigureAwait(false);
        return branch?.Head == intent.ExpectedHead;
    }

    /// <summary>Reserves an unpublished branch and the exact authorized request without arming a native ref move.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
    /// The authenticated control handler holds the exact branch gate and has verified that the native ref is absent.</remarks>
    internal async Task<FederationPublicationRequest> ReserveFirstShareAsync(Guid projectId, string branchName,
        string nodeId, Guid requestId, string head, string baseline, CancellationToken cancellationToken)
    {
        if (branchName == "main" || !FederationBranchLifecycleService.IsOrdinaryBranch(branchName) ||
            !FederationHistorySql.IsHash(baseline) || baseline == head)
            throw new FederationHistoryException("head_changed");

        var epoch = await EnsureEpochAsync(cancellationToken).ConfigureAwait(false);
        await using var db = FederationHubControlDbContext.Open(provider);
        var project = projectId.ToString("D");
        var branchKey = Fingerprint(project, branchName);
        var key = PublicationKey(nodeId, requestId);
        var publications = db.Set<FederationHubPublication>();
        var existing = await publications.FindAsync([key], cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            var original = new FederationPublicationRequest(projectId, branchName, requestId, head,
                existing.ExpectedHead, epoch);
            VerifyRequest(existing, nodeId, original);
            return original;
        }

        var branch = await db.Set<FederationHubPublishedBranch>().FindAsync([branchKey], cancellationToken)
            .ConfigureAwait(false);
        if (branch is not null)
            throw new FederationHistoryException("head_changed");

        db.Add(new FederationHubPublishedBranch
        {
            Key = branchKey,
            ProjectId = project,
            Branch = branchName,
            Head = baseline,
            Generation = UnpublishedFirstShareGeneration,
        });
        publications.Add(new()
        {
            Key = key,
            BranchKey = branchKey,
            NodeId = nodeId,
            RequestId = requestId.ToString("D"),
            HubEpoch = epoch.ToString("D"),
            CandidateHead = head,
            ExpectedHead = baseline,
            ReceiptId = Guid.NewGuid().ToString("D"),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new(projectId, branchName, requestId, head, baseline, epoch);
    }

    /// <summary>Checks the request and current epoch against an unpublished branch reservation.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. Project and owner scope remain required.</remarks>
    internal async Task<bool> HasFirstShareReservationAsync(string nodeId, FederationPublicationRequest request,
        CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        var intent = await db.Set<FederationHubPublication>().FindAsync([PublicationKey(nodeId, request.RequestId)],
            cancellationToken).ConfigureAwait(false);
        if (intent is null || intent.Generation is not null)
            return false;

        var branch = await db.Set<FederationHubPublishedBranch>().FindAsync([intent.BranchKey], cancellationToken)
            .ConfigureAwait(false);
        if (branch?.Generation != UnpublishedFirstShareGeneration)
            return false;

        VerifyRequest(intent, nodeId, request);
        return await ReadSyncEpochAsync(db, cancellationToken).ConfigureAwait(false) == intent.HubEpoch;
    }

    /// <summary>Records the exact request and arms ref reconciliation only after candidate validation.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178, FR-MCP-181, TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.
    /// Both stages hold the public branch gate. Upload preparation cannot authorize a native ref move.</remarks>
    internal async Task PreparePublicationAsync(string nodeId, FederationPublicationRequest request,
        FederationHubPublishedTarget expected, CancellationToken cancellationToken, bool admitRefMove = true)
    {
        var key = PublicationKey(nodeId, request.RequestId);
        await using var db = FederationHubControlDbContext.Open(provider);
        var branchKey = Fingerprint(request.ProjectId.ToString("D"), request.Branch);
        var branch = await db.Set<FederationHubPublishedBranch>().FindAsync([branchKey], cancellationToken).ConfigureAwait(false);
        var epoch = await db.Set<FederationHubEpoch>().FindAsync([1], cancellationToken).ConfigureAwait(false);
        if (epoch?.Value != request.HubEpoch.ToString("D") || request.HubEpoch != expected.HubEpoch)
            throw new FederationHistoryException("hub_epoch_changed");
        if (branch is null || branch.Head != request.ExpectedPublishedHead || branch.Generation != expected.Generation)
            throw new FederationHistoryException("head_changed");

        var intent = await db.Set<FederationHubPublication>().FindAsync([key], cancellationToken).ConfigureAwait(false);
        if (intent is null)
        {
            db.Set<FederationHubPublication>().Add(new()
            {
                Key = key,
                BranchKey = branchKey,
                NodeId = nodeId,
                RequestId = request.RequestId.ToString("D"),
                HubEpoch = request.HubEpoch.ToString("D"),
                CandidateHead = request.CandidateHead,
                ExpectedHead = request.ExpectedPublishedHead,
                ReceiptId = Guid.NewGuid().ToString("D"),
            });
        }
        else
        {
            VerifyRequest(intent, nodeId, request);
            if (intent.Generation is not null)
                throw new FederationHistoryException("remote_unavailable");
        }

        if (admitRefMove)
            branch.PendingPublicationKey = key;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // A request can race from different branch gates. Read only the exact winning binding.
            await using var observer = FederationHubControlDbContext.Open(provider);
            var existing = await observer.Set<FederationHubPublication>().FindAsync([key], cancellationToken).ConfigureAwait(false);
            if (existing is not null)
                VerifyRequest(existing, nodeId, request);
            throw;
        }
    }

    /// <summary>Finalizes an observed native ref only when it matches the prepared intent for the prior accepted ref.</summary>
    private async Task ReconcilePublicationAsync(FederationHubControlDbContext db, FederationHubPublishedBranch branch,
        Guid hubEpoch, string observedHead, CancellationToken cancellationToken)
    {
        if (branch.PendingPublicationKey is not { } key)
            throw new FederationHistoryException("remote_unavailable");

        var intent = await db.Set<FederationHubPublication>().FindAsync([key], cancellationToken).ConfigureAwait(false);
        if (intent is null || intent.Generation is not null || intent.BranchKey != branch.Key ||
            intent.HubEpoch != hubEpoch.ToString("D") || intent.ExpectedHead != branch.Head || intent.CandidateHead != observedHead)
            throw new FederationHistoryException("remote_unavailable");

        var firstShare = branch.Generation == UnpublishedFirstShareGeneration;
        var generation = firstShare ? 1 : checked(branch.Generation + 1);
        branch.Head = observedHead;
        branch.Generation = generation;
        branch.PendingPublicationKey = null;
        intent.Generation = generation;
        var memberships = db.Set<FederationHubMembership>().Where(row => row.ProjectId == branch.ProjectId);
        var subscriptions = await (
            from subscription in db.Set<FederationSyncSubscription>()
            join membership in memberships on subscription.MembershipKey equals membership.Key
            where subscription.Branch == branch.Branch && subscription.HubEpoch == intent.HubEpoch
            select subscription).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (firstShare)
        {
            var member = await ReadMembershipAsync(db, Fingerprint(branch.ProjectId, intent.NodeId), cancellationToken)
                .ConfigureAwait(false);
            if (member is null || subscriptions.Count != 0)
                throw new FederationHistoryException("remote_unavailable");

            db.Add(new FederationSyncSubscription
            {
                Key = Fingerprint(member.Key, branch.Branch),
                MembershipKey = member.Key,
                Branch = branch.Branch,
                HubEpoch = intent.HubEpoch,
                PublishedHead = observedHead,
                PublishedGeneration = generation,
                DesiredGeneration = generation,
                SyncRequestedUtc = clock.GetUtcNow(),
            });
        }

        foreach (var subscription in subscriptions.Where(row => string.Equals(row.Branch, branch.Branch, StringComparison.Ordinal)))
        {
            RetainSyncTarget(db, subscription);
            subscription.PublishedHead = observedHead;
            subscription.PublishedGeneration = generation;
            subscription.DesiredGeneration = Math.Max(generation, checked(subscription.DesiredGeneration + 1));
            subscription.SyncRequestedUtc = clock.GetUtcNow();
            subscription.Revision = checked(subscription.Revision + 1);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Verifies the exact request binding independently of provider text collation.</summary>
    private static void VerifyRequest(FederationHubPublication intent, string nodeId, FederationPublicationRequest request)
    {
        if (intent.NodeId != nodeId || intent.RequestId != request.RequestId.ToString("D") ||
            intent.BranchKey != Fingerprint(request.ProjectId.ToString("D"), request.Branch) ||
            intent.HubEpoch != request.HubEpoch.ToString("D") || intent.CandidateHead != request.CandidateHead ||
            intent.ExpectedHead != request.ExpectedPublishedHead)
            throw new FederationHistoryException("request_id_conflict");
    }

    /// <summary>Uses the node's stable identity as the publication request ID namespace.</summary>
    private static string PublicationKey(string nodeId, Guid requestId) => Fingerprint(nodeId, requestId.ToString("D"));
}

/// <summary>Identifies one exact node publication payload at the guarded project and branch endpoint.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
internal sealed record FederationPublicationRequest(Guid ProjectId, string Branch, Guid RequestId,
    string CandidateHead, string ExpectedPublishedHead, Guid HubEpoch);

/// <summary>Returns the immutable and durable result of one accepted publication.</summary>
/// <remarks>2026-12-11: FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
internal sealed record FederationHubPublicationReceipt(
    Guid RequestId, Guid HubEpoch, string PublishedHead, long PublishedGeneration, Guid ReceiptId);

/// <summary>Pins the proposed public ref move before applying it and retains the original acknowledgement on success.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-MissedNotificationReconciles, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
/// TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
internal sealed class FederationHubPublication
{
    public required string Key { get; init; }
    public required string BranchKey { get; init; }
    public required string NodeId { get; init; }
    public required string RequestId { get; init; }
    public required string HubEpoch { get; init; }
    public required string CandidateHead { get; init; }
    public required string ExpectedHead { get; init; }
    public required string ReceiptId { get; init; }
    public long? Generation { get; set; }
}
