using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Persists approved hub membership, exact enrollment receipts and branch subscriptions.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject and ac-UnauthorizedProjectDenied,
/// FR-MCP-179 ac-PollReadDoesNotAcknowledge, TR-MCP-FEDERATION-003/006/010, TEST-MCP-224/227.
/// This store uses the host control database and accepts node identity only from the authenticated caller boundary.</remarks>
public sealed partial class FederationHubEnrollmentStore(McpDatabaseProviderOptions provider, TimeProvider clock,
    FederationBranchEditLeaseStore? maintenanceGates = null)
{
    /// <summary>Persists the owner and schema binding approved during operator provisioning.</summary>
    /// <param name="projectId">Approved logical project.</param>
    /// <param name="nodeId">Pre-provisioned IdentityServer node identity.</param>
    /// <param name="ownerSubjectId">Owner subject approved for this node and project.</param>
    /// <param name="schemaVersion">Approved project schema identifier.</param>
    /// <param name="cancellationToken">Cancels control storage operations.</param>
    /// <exception cref="FederationHistoryException">A different owner or schema is already bound.</exception>
    public async Task ProvisionAsync(Guid projectId, string nodeId, string ownerSubjectId, string schemaVersion,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty || string.IsNullOrWhiteSpace(nodeId) ||
            string.IsNullOrWhiteSpace(ownerSubjectId) || string.IsNullOrWhiteSpace(schemaVersion))
            throw new FederationHistoryException("invalid_request");

        var project = projectId.ToString("D");
        var membershipKey = Fingerprint(project, nodeId);
        await using var db = FederationHubControlDbContext.Open(provider);
        var existing = await ReadMembershipAsync(db, membershipKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            VerifyMembership(existing, ownerSubjectId, schemaVersion);
            return;
        }

        db.Set<FederationHubMembership>().Add(new()
        {
            Key = membershipKey,
            ProjectId = project,
            NodeId = nodeId,
            OwnerSubjectId = ownerSubjectId,
            SchemaVersion = schemaVersion,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var observer = FederationHubControlDbContext.Open(provider);
            existing = await ReadMembershipAsync(observer, membershipKey, cancellationToken).ConfigureAwait(false);
            if (existing is null)
                throw;

            VerifyMembership(existing, ownerSubjectId, schemaVersion);
        }
    }

    /// <summary>Checks the durable project binding independently of token scopes and remote object selectors.</summary>
    /// <remarks>2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied, TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
    public async Task<bool> HasMembershipAsync(Guid projectId, string nodeId, string ownerSubjectId,
        CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || string.IsNullOrWhiteSpace(nodeId) || string.IsNullOrWhiteSpace(ownerSubjectId))
            return false;

        await using var db = FederationHubControlDbContext.Open(provider);
        var membership = await ReadMembershipAsync(db, Fingerprint(projectId.ToString("D"), nodeId), cancellationToken)
            .ConfigureAwait(false);
        return membership is not null && string.Equals(membership.OwnerSubjectId, ownerSubjectId, StringComparison.Ordinal);
    }

    /// <summary>Lists every enrolled node and its bound owner for the contract's exact current hub epoch.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. Multiple subscribed branches count as one enrollment.</remarks>
    internal async Task<Dictionary<string, string>> ReadContractEnrollmentsAsync(Guid projectId, Guid hubEpoch,
        CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        var epoch = hubEpoch.ToString("D");
        if (await ReadSyncEpochAsync(db, cancellationToken).ConfigureAwait(false) != epoch)
            throw new FederationHistoryException("hub_epoch_changed");

        var project = projectId.ToString("D");
        return await db.Set<FederationHubMembership>().AsNoTracking()
            .Where(member => member.ProjectId == project &&
                db.Set<FederationSyncSubscription>().Any(subscription => subscription.MembershipKey == member.Key))
            .ToDictionaryAsync(member => member.NodeId, member => member.OwnerSubjectId, StringComparer.Ordinal, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Creates the enrollment receipt and initial subscription after verifying membership and public state.</summary>
    /// <param name="authenticatedNodeId">Node derived from the validated enrollment token.</param>
    /// <param name="request">Requested immutable enrollment identity.</param>
    /// <param name="readBranch">Reads the authorized public branch and current hub epoch under the hub branch gate.</param>
    /// <param name="cancellationToken">Cancels control storage and the public ref read.</param>
    /// <param name="enterBranchGate">Acquires the public branch gate after membership is verified.</param>
    /// <returns>The original enrollment and whether the request was already recorded.</returns>
    /// <exception cref="FederationHistoryException">The request fails validation, authorization, or replay checks.</exception>
    public async Task<FederationHubEnrollmentResult> EnrollAsync(
        string authenticatedNodeId,
        FederationHubEnrollmentRequest request,
        Func<Guid, string, CancellationToken, Task<FederationHubPublishedTarget>> readBranch,
        CancellationToken cancellationToken = default,
        Func<Guid, string, CancellationToken, Task<FileStream>>? enterBranchGate = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(readBranch);
        if (request.RequestId == Guid.Empty || request.ProjectId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.OwnerSubjectId) || string.IsNullOrWhiteSpace(request.SchemaVersion) ||
            !FederationBranchLifecycleService.IsOrdinaryBranch(request.Branch))
            throw new FederationHistoryException("invalid_request");
        if (string.IsNullOrWhiteSpace(authenticatedNodeId) ||
            !string.Equals(authenticatedNodeId, request.NodeId, StringComparison.Ordinal))
            throw new FederationHistoryException("unauthorized_project");

        // 2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.
        await using var maintenance = maintenanceGates is null ? null :
            await maintenanceGates.EnterHubContractCoordinatorAsync(request.ProjectId, cancellationToken).ConfigureAwait(false);
        var membershipKey = Fingerprint(request.ProjectId.ToString("D"), authenticatedNodeId);
        var subscriptionKey = Fingerprint(membershipKey, request.Branch);
        var receiptKey = Fingerprint(authenticatedNodeId, request.RequestId.ToString("D"));
        await using var db = FederationHubControlDbContext.Open(provider);
        var membership = await ReadMembershipAsync(db, membershipKey, cancellationToken).ConfigureAwait(false);
        if (membership is null)
            throw new FederationHistoryException("unauthorized_project");

        if (!string.Equals(membership.OwnerSubjectId, request.OwnerSubjectId, StringComparison.Ordinal))
            throw new FederationHistoryException("unauthorized_project");

        var receipt = await ReadReceiptAsync(db, receiptKey, cancellationToken).ConfigureAwait(false);
        if (receipt is not null)
        {
            if (!string.Equals(membership.SchemaVersion, request.SchemaVersion, StringComparison.Ordinal))
                throw new FederationHistoryException("request_id_conflict");

            return Replay(request, receipt, subscriptionKey);
        }

        VerifyMembership(membership, request.OwnerSubjectId, request.SchemaVersion);

        await using var branchGate = enterBranchGate is null ? null :
            await enterBranchGate(request.ProjectId, request.Branch, cancellationToken).ConfigureAwait(false);
        if (!await db.Set<FederationSyncSubscription>().AnyAsync(row => row.Key == subscriptionKey, cancellationToken)
            .ConfigureAwait(false))
        {
            var target = await readBranch(request.ProjectId, request.Branch, cancellationToken).ConfigureAwait(false);
            if (target.HubEpoch == Guid.Empty || string.IsNullOrWhiteSpace(target.Head) || target.Generation < 0)
                throw new FederationHistoryException("remote_unavailable");

            db.Set<FederationSyncSubscription>().Add(new()
            {
                Key = subscriptionKey,
                MembershipKey = membershipKey,
                Branch = request.Branch,
                HubEpoch = target.HubEpoch.ToString("D"),
                PublishedHead = target.Head,
                PublishedGeneration = target.Generation,
                DesiredGeneration = target.Generation,
                SyncRequestedUtc = clock.GetUtcNow(),
            });
        }

        return await SaveEnrollmentAsync(db, request, subscriptionKey, receiptKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the durable epoch and verifies or initializes the target of a public branch.</summary>
    /// <remarks>2026-12-11: FR-MCP-178 and FR-MCP-179 ac-PollReadDoesNotAcknowledge,
    /// TR-MCP-FEDERATION-005/006, TEST-MCP-226/227. The caller holds the shared public branch gate.</remarks>
    public async Task<FederationHubPublishedTarget> ReadOrInitializeTargetAsync(
        Guid projectId, string branch, string observedHead, CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || !FederationBranchLifecycleService.IsOrdinaryBranch(branch) ||
            string.IsNullOrWhiteSpace(observedHead))
            throw new FederationHistoryException("invalid_request");

        var epoch = await EnsureEpochAsync(cancellationToken).ConfigureAwait(false);
        var project = projectId.ToString("D");
        var key = Fingerprint(project, branch);
        await using var db = FederationHubControlDbContext.Open(provider);
        var branches = db.Set<FederationHubPublishedBranch>();
        var target = await branches.FindAsync([key], cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            target = new() { Key = key, ProjectId = project, Branch = branch, Head = observedHead, Generation = 0 };
            branches.Add(target);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                await using var observer = FederationHubControlDbContext.Open(provider);
                target = await observer.Set<FederationHubPublishedBranch>().FindAsync([key], cancellationToken)
                    .ConfigureAwait(false);
                if (target is null)
                    throw;
            }
        }

        if (!string.Equals(target.Head, observedHead, StringComparison.Ordinal))
            await ReconcilePublicationAsync(db, target, epoch, observedHead, cancellationToken).ConfigureAwait(false);

        return new(epoch, target.Head, target.Generation);
    }

    /// <summary>Creates the singleton epoch exactly once across concurrent branch initializations.</summary>
    private async Task<Guid> EnsureEpochAsync(CancellationToken cancellationToken)
    {
        const int singleton = 1;
        await using var db = FederationHubControlDbContext.Open(provider);
        var epochs = db.Set<FederationHubEpoch>();
        var epoch = await epochs.FindAsync([singleton], cancellationToken).ConfigureAwait(false);
        if (epoch is not null)
            return Guid.Parse(epoch.Value);

        var created = Guid.NewGuid();
        epochs.Add(new() { Id = singleton, Value = created.ToString("D") });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return created;
        }
        catch (DbUpdateException)
        {
            await using var observer = FederationHubControlDbContext.Open(provider);
            epoch = await observer.Set<FederationHubEpoch>().FindAsync([singleton], cancellationToken).ConfigureAwait(false);
            if (epoch is null)
                throw;

            return Guid.Parse(epoch.Value);
        }
    }

    /// <summary>Saves the receipt and an optional new subscription atomically, with a retry after a proven concurrent insert.</summary>
    private async Task<FederationHubEnrollmentResult> SaveEnrollmentAsync(
        FederationHubControlDbContext db, FederationHubEnrollmentRequest request, string subscriptionKey, string receiptKey,
        CancellationToken cancellationToken)
    {
        var newReceipt = new FederationEnrollmentReceipt
        {
            Key = receiptKey,
            SubscriptionKey = subscriptionKey,
            RequestId = request.RequestId.ToString("D"),
        };
        db.Set<FederationEnrollmentReceipt>().Add(newReceipt);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var winner = FederationHubControlDbContext.Open(provider);
            var receipt = await ReadReceiptAsync(winner, receiptKey, cancellationToken).ConfigureAwait(false);
            if (receipt is not null)
                return Replay(request, receipt, subscriptionKey);

            if (!await winner.Set<FederationSyncSubscription>().AnyAsync(row => row.Key == subscriptionKey, cancellationToken)
                .ConfigureAwait(false))
                throw;

            winner.Set<FederationEnrollmentReceipt>().Add(newReceipt);
            try
            {
                await winner.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                receipt = await ReadReceiptAsync(winner, receiptKey, cancellationToken).ConfigureAwait(false);
                if (receipt is null)
                    throw;

                return Replay(request, receipt, subscriptionKey);
            }
        }

        return new(request, AlreadyEnrolled: false);
    }

    /// <summary>Finds only an exact previously provisioned node and project binding.</summary>
    private static Task<FederationHubMembership?> ReadMembershipAsync(
        FederationHubControlDbContext db, string key, CancellationToken cancellationToken) =>
        db.Set<FederationHubMembership>().AsNoTracking().SingleOrDefaultAsync(row => row.Key == key, cancellationToken);

    /// <summary>Finds the immutable result of an authenticated node's previous enrollment request.</summary>
    private static Task<FederationEnrollmentReceipt?> ReadReceiptAsync(
        FederationHubControlDbContext db, string key, CancellationToken cancellationToken) =>
        db.Set<FederationEnrollmentReceipt>().AsNoTracking().SingleOrDefaultAsync(row => row.Key == key, cancellationToken);

    /// <summary>Refuses changes to the owner or schema approved for this membership.</summary>
    private static void VerifyMembership(FederationHubMembership membership, string ownerSubjectId, string schemaVersion)
    {
        if (!string.Equals(membership.OwnerSubjectId, ownerSubjectId, StringComparison.Ordinal))
            throw new FederationHistoryException("unauthorized_project");
        if (!string.Equals(membership.SchemaVersion, schemaVersion, StringComparison.Ordinal))
            throw new FederationHistoryException("incompatible_schema");
    }

    /// <summary>Checks that an existing receipt describes the exact scope before returning the original result.</summary>
    private static FederationHubEnrollmentResult Replay(
        FederationHubEnrollmentRequest request, FederationEnrollmentReceipt receipt, string subscriptionKey)
    {
        if (!string.Equals(receipt.SubscriptionKey, subscriptionKey, StringComparison.Ordinal) ||
            !string.Equals(receipt.RequestId, request.RequestId.ToString("D"), StringComparison.Ordinal))
            throw new FederationHistoryException("request_id_conflict");

        return new(request, AlreadyEnrolled: true);
    }

    /// <summary>Encodes exact length-delimited identifiers before hashing, independent of database text collation.</summary>
    private static string Fingerprint(string first, string second)
    {
        var value = string.Concat(first.Length.ToString(CultureInfo.InvariantCulture), ":", first, second);
        return Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    }
}

/// <summary>Identifies a node's requested project and branch and asserts the operator-approved owner binding.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject and ac-UnauthorizedProjectDenied,
/// TR-MCP-FEDERATION-003/010, TEST-MCP-224. The host-local path never crosses the wire.</remarks>
public sealed record FederationHubEnrollmentRequest(
    Guid RequestId, Guid ProjectId, string NodeId, string OwnerSubjectId, string Branch, string SchemaVersion);

/// <summary>Distinguishes a new durable enrollment from an exact replay of its receipt.</summary>
/// <remarks>2026-12-11: TR-MCP-FEDERATION-003/010 and TEST-MCP-224.</remarks>
public sealed record FederationHubEnrollmentResult(FederationHubEnrollmentRequest Enrollment, bool AlreadyEnrolled);

/// <summary>Supplies the initial subscription target from the public remote and its hub epoch.</summary>
/// <remarks>2026-12-11: FR-MCP-179 ac-PollReadDoesNotAcknowledge, TR-MCP-FEDERATION-006, TEST-MCP-227.</remarks>
public sealed record FederationHubPublishedTarget(Guid HubEpoch, string Head, long Generation);
