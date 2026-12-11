using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Stores the operator-approved owner binding for an authenticated node and logical project.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject and ac-UnauthorizedProjectDenied,
/// TR-MCP-FEDERATION-003, TEST-MCP-224. The hub retains identity; the node retains its local path.</remarks>
internal sealed class FederationHubMembership
{
    public required string Key { get; init; }
    public required string NodeId { get; init; }
    public required string ProjectId { get; init; }
    public required string OwnerSubjectId { get; init; }
    public required string SchemaVersion { get; init; }
}

/// <summary>Records the original request for an enrolled node and branch.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject, TR-MCP-FEDERATION-003/010,
/// TEST-MCP-224. This immutable receipt is saved in the same transaction as the subscription.</remarks>
internal sealed class FederationEnrollmentReceipt
{
    public required string Key { get; init; }
    public required string SubscriptionKey { get; init; }
    public required string RequestId { get; init; }
}

/// <summary>Keeps one durable row of desired and observed state per node, project and branch.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-PollReadDoesNotAcknowledge, ac-AckOldGenerationPreservesNewRequest,
/// ac-MissedNotificationReconciles and ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006, TEST-MCP-227.
/// Revision detects concurrent writes independently of the publication generation and worker fences.</remarks>
internal sealed class FederationSyncSubscription
{
    public required string Key { get; init; }
    public required string MembershipKey { get; init; }
    public required string Branch { get; init; }
    public required string HubEpoch { get; set; }
    public required string PublishedHead { get; set; }
    public long PublishedGeneration { get; set; }
    public long DesiredGeneration { get; set; }
    public DateTimeOffset SyncRequestedUtc { get; set; }
    public string? NodeAcceptedHead { get; set; }
    public long NodeReportedGeneration { get; set; }
    public string? Outcome { get; set; }
    public DateTimeOffset? LastSeenUtc { get; set; }
    public long WorkerEpoch { get; set; }
    public string? ErrorCode { get; set; }
    public long Revision { get; set; }

    /// <summary>Maps provider-independent keys and concurrency for the unversioned control store.</summary>
    /// <param name="modelBuilder">Dedicated unversioned hub control model.</param>
    internal static void ConfigureModel(ModelBuilder modelBuilder)
    {

        modelBuilder.Entity<FederationHubEpoch>(epoch =>
        {
            epoch.ToTable("FederationHubEpoch");
            epoch.HasKey(row => row.Id);
            epoch.Property(row => row.Id).ValueGeneratedNever();
            epoch.Property(row => row.Value).HasMaxLength(36).IsConcurrencyToken();
        });

        modelBuilder.Entity<FederationHubPublishedBranch>(branch =>
        {
            branch.ToTable("FederationHubPublishedBranches");
            branch.HasKey(row => row.Key);
            branch.Property(row => row.Key).HasMaxLength(64);
            branch.Property(row => row.ProjectId).HasMaxLength(36);
            branch.Property(row => row.Branch).HasMaxLength(120);
            branch.Property(row => row.Head).HasMaxLength(64);
            branch.Property(row => row.Generation).IsConcurrencyToken();
            branch.Property(row => row.PendingPublicationKey).HasMaxLength(64).IsConcurrencyToken();
            branch.HasIndex(row => row.ProjectId);
        });

        modelBuilder.Entity<FederationHubPublication>(publication =>
        {
            publication.ToTable("FederationHubPublications");
            publication.HasKey(row => row.Key);
            publication.Property(row => row.Key).HasMaxLength(64);
            publication.Property(row => row.BranchKey).HasMaxLength(64);
            publication.Property(row => row.RequestId).HasMaxLength(36);
            publication.Property(row => row.HubEpoch).HasMaxLength(36);
            publication.Property(row => row.CandidateHead).HasMaxLength(32);
            publication.Property(row => row.ExpectedHead).HasMaxLength(32);
            publication.Property(row => row.ReceiptId).HasMaxLength(36);
            publication.Property(row => row.Generation).IsConcurrencyToken();
            publication.HasOne<FederationHubPublishedBranch>().WithMany()
                .HasForeignKey(row => row.BranchKey)
                .HasConstraintName("FK_FedPublication_Branch").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FederationHubMembership>(membership =>
        {
            membership.ToTable("FederationHubMemberships");
            membership.HasKey(row => row.Key);
            membership.Property(row => row.Key).HasMaxLength(64);
            membership.Property(row => row.ProjectId).HasMaxLength(36);
            membership.HasIndex(row => row.ProjectId);
        });

        modelBuilder.Entity<FederationSyncSubscription>(subscription =>
        {
            subscription.ToTable("SyncSubscriptions");
            subscription.HasKey(row => row.Key);
            subscription.Property(row => row.Key).HasMaxLength(64);
            subscription.Property(row => row.HubEpoch).HasMaxLength(36);
            subscription.Property(row => row.MembershipKey).HasMaxLength(64);
            subscription.Property(row => row.Branch).HasMaxLength(120);
            subscription.Property(row => row.Revision).IsConcurrencyToken();
            subscription.HasOne<FederationHubMembership>().WithMany()
                .HasForeignKey(row => row.MembershipKey)
                .HasConstraintName("FK_SyncSubscription_Membership").OnDelete(DeleteBehavior.Restrict);
        });


        modelBuilder.Entity<FederationSyncTarget>(target =>
        {
            target.ToTable("FederationSyncTargets");
            target.HasKey(row => row.Key);
            target.Property(row => row.Key).HasMaxLength(64);
            target.Property(row => row.SubscriptionKey).HasMaxLength(64);
            target.Property(row => row.Head).HasMaxLength(64);
            target.HasOne<FederationSyncSubscription>().WithMany()
                .HasForeignKey(row => row.SubscriptionKey)
                .HasConstraintName("FK_FedSyncTarget_Subscription").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FederationSyncOperation>(operation =>
        {
            operation.ToTable("FederationSyncOperations");
            operation.HasKey(row => row.Key);
            operation.Property(row => row.Key).HasMaxLength(64);
            operation.Property(row => row.SubscriptionKey).HasMaxLength(64);
            operation.Property(row => row.ReceiptId).HasMaxLength(36);
            operation.Property(row => row.RequestId).HasMaxLength(36);
            operation.Property(row => row.HubEpoch).HasMaxLength(36);
            operation.Property(row => row.Head).HasMaxLength(64);
            operation.Property(row => row.Outcome).HasMaxLength(32);
            operation.HasOne<FederationSyncSubscription>().WithMany()
                .HasForeignKey(row => row.SubscriptionKey)
                .HasConstraintName("FK_FedSyncOperation_Subscription").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FederationEnrollmentReceipt>(receipt =>
        {
            receipt.ToTable("FederationEnrollmentReceipts");
            receipt.HasKey(row => row.Key);
            receipt.Property(row => row.Key).HasMaxLength(64);
            receipt.Property(row => row.SubscriptionKey).HasMaxLength(64);
            receipt.Property(row => row.RequestId).HasMaxLength(36);
            receipt.HasOne<FederationSyncSubscription>().WithMany()
                .HasForeignKey(row => row.SubscriptionKey)
                .HasConstraintName("FK_FedEnrollmentReceipt_Subscription").OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>Stores the hub-wide generation namespace outside the public repositories.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006,
/// TEST-MCP-227. Ordinary restarts reuse the stored epoch. Restore explicitly rotates it.</remarks>
internal sealed class FederationHubEpoch
{
    public int Id { get; init; }
    public required string Value { get; set; }
}

/// <summary>Persists the hub's accepted head and generation for one public project branch.</summary>
/// <remarks>2026-12-11: FR-MCP-178 ac-HubDraftDoesNotBlockRemote and FR-MCP-179 ac-MissedNotificationReconciles,
/// TR-MCP-FEDERATION-005/006, TEST-MCP-226/227. All node subscriptions start from this same branch target.</remarks>
internal sealed class FederationHubPublishedBranch
{
    public required string Key { get; init; }
    public required string ProjectId { get; init; }
    public required string Branch { get; init; }
    public required string Head { get; set; }
    public long Generation { get; set; }
    public string? PendingPublicationKey { get; set; }
}

/// <summary>Retains the native head originally associated with an observed desired generation.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
internal sealed class FederationSyncTarget
{
    public required string Key { get; init; }
    public required string SubscriptionKey { get; init; }
    public required string Head { get; init; }
}

/// <summary>Records an immutable claim or report and its original request correlation.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest,
/// FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess, TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
internal sealed class FederationSyncOperation
{
    public required string Key { get; init; }
    public required string SubscriptionKey { get; init; }
    public required string ReceiptId { get; init; }
    public required string RequestId { get; init; }
    public required string HubEpoch { get; init; }
    public long WorkerEpoch { get; init; }
    public bool IsClaim { get; init; }
    public long? Generation { get; init; }
    public string? Head { get; init; }
    public string? Outcome { get; init; }
}
