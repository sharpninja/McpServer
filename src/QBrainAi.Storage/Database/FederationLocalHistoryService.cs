using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Combines branch-owned Dolt history with recoverable host-local publication intent.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, FR-MCP-175 ac-SaveDoesNotPublish/ac-VersionCommitTriggersSync/
/// ac-HubRequestDoesNotCommitDraft, FR-MCP-184 ac-CommitPreviewBlocksSecret and FR-MCP-189
/// ac-CommitRetryReturnsSameHash/ac-PreviewChangeRequiresReview. TR-MCP-FEDERATION-002/011/016.</remarks>
public sealed class FederationLocalHistoryService(
    FederationBranchEditLeaseStore leases,
    FederationCommitIntentStore intents,
    FederationPublishedObservationStore observations,
    Func<string?, string?> sanitize,
    Func<bool> detectorEnabled,
    TimeProvider clock)
{
    /// <summary>Recreates missing intents and returns unresolved commits from this branch's authored history.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-003, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart,
    /// TR-MCP-FEDERATION-002 and TEST-MCP-223. Scope and the native first parent bind each retained request.</remarks>
    public Task<IReadOnlyList<FederationPublicationIntent>> RecoverPublicationIntentsAsync(
        FederationProjectRoute route, CancellationToken cancellationToken) =>
        InspectAsync<IReadOnlyList<FederationPublicationIntent>>(route, async (_, connection, token) =>
        {
            var authored = await FederationHistorySql.ReadAuthoredIntentsAsync(connection, route.Scope, token).ConfigureAwait(false);
            var pending = new List<FederationPublicationIntent>();
            foreach (var intent in authored)
            {
                await intents.RecordAsync(intent.Scope, intent.Head, intent.RequestId, intent.Actor, token).ConfigureAwait(false);
                if (!await intents.IsAcknowledgedAsync(intent, token).ConfigureAwait(false))
                {
                    var fence = route.Branch == "main" ? null :
                        await intents.ReadFirstShareFenceAsync(intent, token).ConfigureAwait(false);
                    pending.Add(intent with { FirstShareFence = fence });
                }
            }

            // 2026-12-13: TASK-FEDPH6-001, TEST-MCP-226. A guarded publication of the
            // integration commit carries both histories. Keep older intents and receipts for audit/recovery,
            // but do not let a diverged predecessor block publishing its validated descendant.
            var integrated = authored.LastOrDefault(intent => intent.IncomingIntegration);
            if (integrated is not null && pending.Count > 0)
            {
                var covered = await FederationHistorySql.ReadReachableCommitsAsync(connection, integrated.Head, token).ConfigureAwait(false);
                pending.RemoveAll(intent => intent.Head != integrated.Head && covered.Contains(intent.Head));
            }
            return pending;
        }, cancellationToken);

    /// <summary>Admits an authored first share under the current lease without altering the local ref.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177, TR-MCP-FEDERATION-004 and TEST-MCP-225
    /// ac-Phase8FirstFeatureShareThroughWorker. The caller checks the live signed-in project publish role.</remarks>
    internal Task<bool> AuthorizeFirstShareAsync(FederationProjectRoute route, FederationBranchEditToken token,
        string actor, Guid requestId, string expectedHead, CancellationToken cancellationToken)
    {
        if (route.Branch == "main" || requestId == Guid.Empty || !FederationHistorySql.IsHash(expectedHead))
            throw new FederationHistoryException("invalid_request");
        if (!string.Equals(actor, route.OwnerSubjectId, StringComparison.Ordinal) ||
            !string.Equals(actor, token.SubjectId, StringComparison.Ordinal))
            throw new FederationHistoryException("unauthorized_project");

        return InspectAsync(route, async (_, connection, ct) =>
        {
            await leases.ValidateAdmissionAsync(route.Scope, token, ct).ConfigureAwait(false);
            var current = await FederationHistorySql.ReadStateAsync(connection, ct).ConfigureAwait(false);
            if (!string.Equals(current.Head, expectedHead, StringComparison.Ordinal))
                throw new FederationHistoryException("head_changed");

            var authored = await FederationHistorySql.ReadAuthoredIntentsAsync(connection, route.Scope, ct)
                .ConfigureAwait(false);
            var intent = authored.SingleOrDefault(candidate => candidate.RequestId == requestId &&
                candidate.Head == expectedHead && candidate.Actor == actor);
            if (intent is null)
                throw new FederationHistoryException("not_found");

            await intents.RecordFirstShareAsync(intent, token.Fence, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>Reads the authored publication at the exact request on the current branch without repairing its journal.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal Task<FederationPublicationIntent> ReadPublicationIntentAsync(
        FederationProjectRoute route, Guid requestId, CancellationToken cancellationToken) =>
        InspectAsync(route, async (_, connection, token) =>
        {
            var authored = await FederationHistorySql.ReadAuthoredIntentsAsync(connection, route.Scope, token).ConfigureAwait(false);
            var matches = authored.Where(intent => intent.RequestId == requestId).Take(2).ToArray();
            return matches.Length switch
            {
                1 => matches[0],
                0 => throw new FederationHistoryException("not_found"),
                _ => throw new FederationHistoryException("request_id_conflict"),
            };
        }, cancellationToken);

    /// <summary>Selects the exact previously published head when verified native ancestry permits recovery.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008 and TEST-MCP-227.
    /// A newer unpublished local head remains local. Use a stable request for the same epoch, branch and expected target.</remarks>
    internal Task<FederationPublicationIntent?> FindRestoredPublicationAsync(FederationProjectRoute route, string restoredHead,
        Guid hubEpoch, CancellationToken cancellationToken) =>
        InspectAsync<FederationPublicationIntent?>(route, async (_, connection, token) =>
        {
            var prior = await observations.ReadPreviousEpochHeadAsync(route.Scope, hubEpoch, token).ConfigureAwait(false);
            if (prior is null || !FederationHistorySql.IsHash(prior) || prior == restoredHead)
                return null;

            var state = await FederationHistorySql.ReadStateAsync(connection, token).ConfigureAwait(false);
            var localHistory = await FederationHistorySql.ReadReachableCommitsAsync(connection, state.Head, token).ConfigureAwait(false);
            if (!localHistory.Contains(prior))
                return null;

            var priorHistory = await FederationHistorySql.ReadReachableCommitsAsync(connection, prior, token).ConfigureAwait(false);
            if (!priorHistory.Contains(restoredHead))
                return null;

            var request = FederationPublicationIntent.CreateRecoveryRequestId(route.Scope, hubEpoch, restoredHead, prior);
            return new(route.Scope, prior, request, route.OwnerSubjectId)
            {
                RecoveryEpoch = hubEpoch,
                RecoveryExpectedHead = restoredHead,
            };
        }, cancellationToken);

    /// <summary>Reads the native head and working state for one verified branch.</summary>
    public Task<FederationBranchHistoryStatus> StatusAsync(FederationProjectRoute route, CancellationToken cancellationToken) =>
        ReadStatusAsync(route, includePublication: false, cancellationToken);

    /// <summary>Reads native branch status with publication evidence from the exact local and observed heads.</summary>
    /// <remarks>2026-12-17: FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-002/010 and TEST-MCP-223/231.</remarks>
    internal Task<FederationBranchHistoryStatus> StatusWithPublicationAsync(
        FederationProjectRoute route, CancellationToken cancellationToken) =>
        ReadStatusAsync(route, includePublication: true, cancellationToken);

    /// <summary>Reads local state and the retained public observation under the branch gate without repairing intents.</summary>
    private Task<FederationBranchHistoryStatus> ReadStatusAsync(
        FederationProjectRoute route, bool includePublication, CancellationToken cancellationToken) =>
        InspectAsync(route, async (_, connection, token) =>
        {
            var local = await FederationHistorySql.ReadStateAsync(connection, token).ConfigureAwait(false);
            var published = await observations.ReadAsync(route.Scope, token).ConfigureAwait(false);
            var divergence = includePublication && published is not null
                ? await FederationHistorySql.ReadDivergenceAsync(connection, local.Head, published.Head, token).ConfigureAwait(false)
                : null;
            string? publicationState = null;
            if (includePublication)
            {
                if (published?.HubEpoch is not null && divergence is { Ahead: 0 })
                    publicationState = "published";
                else if ((await FederationHistorySql.ReadAuthoredIntentsAsync(
                    connection, route.Scope, token, local.Head).ConfigureAwait(false)).Count == 1)
                    publicationState = "committed_locally";
            }
            return new FederationBranchHistoryStatus(local, published)
            {
                Divergence = divergence,
                PublicationState = publicationState,
                ReceivedData = includePublication && !local.Dirty && published?.HubEpoch is { } epoch &&
                    local.Head == published.Head &&
                    await observations.HasIncomingAdvanceAsync(route.Scope, epoch, local.Head, token).ConfigureAwait(false),
            };
        }, cancellationToken);

    /// <summary>Records the exact public head from a trusted control observation on the selected branch.</summary>
    /// <remarks>2026-12-08: TR-MCP-FEDERATION-010, TEST-MCP-231. A local commit never calls this operation.</remarks>
    public Task ObservePublishedHeadAsync(
        FederationProjectRoute route, string head, CancellationToken cancellationToken) =>
        ObservePublishedHeadAsync(route, head, null, cancellationToken);

    /// <summary>Records the verified public branch head and its current authenticated hub epoch.</summary>
    /// <remarks>2026-12-15: FR-MCP-179 ac-HubRestoreFromOlderBackup and FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.</remarks>
    internal async Task ObservePublishedHeadAsync(
        FederationProjectRoute route, string head, Guid? hubEpoch, CancellationToken cancellationToken)
    {
        if (!FederationHistorySql.IsHash(head) || hubEpoch == Guid.Empty)
            throw new FederationHistoryException("invalid_request");

        await using var gate = await leases.EnterAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        await observations.RecordAsync(route.Scope, head, cancellationToken, hubEpoch).ConfigureAwait(false);
    }

    /// <summary>Reads safe row changes between two allowed revisions in the selected project.</summary>
    public Task<IReadOnlyList<FederationHistoryChange>> DiffAsync(
        FederationProjectRoute route, string from, string to, CancellationToken cancellationToken)
    {
        EnsureDetector();
        if (!IsRevision(from) || !IsRevision(to))
            throw new FederationHistoryException("invalid_request");

        return InspectAsync(route, async (context, connection, token) =>
        {
            var state = await FederationHistorySql.ReadStateAsync(connection, token).ConfigureAwait(false);
            return await FederationHistorySql.ReadChangesAsync(connection,
                MatchRoot(from, state), MatchRoot(to, state), ProjectTables(context), sanitize, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>Reads a limited, sanitized view of the branch's ordered native history.</summary>
    public Task<IReadOnlyList<FederationHistoryEntry>> HistoryAsync(
        FederationProjectRoute route, int count, CancellationToken cancellationToken)
    {
        EnsureDetector();
        if (count is < 1 or > 1000)
            throw new FederationHistoryException("invalid_request");

        return InspectAsync(route, (_, connection, token) => FederationHistorySql.ReadHistoryAsync(
            connection, count, sanitize, token), cancellationToken);
    }

    /// <summary>Reads exact native roots and safe diff under the same branch inspection.</summary>
    public Task<FederationCommitPreview> PreviewAsync(FederationProjectRoute route, CancellationToken cancellationToken)
    {
        EnsureDetector();
        return InspectAsync(route, async (context, connection, token) =>
        {
            var state = await FederationHistorySql.ReadStateAsync(connection, token).ConfigureAwait(false);
            var changes = await ReadReviewedChangesAsync(context, connection, state, token).ConfigureAwait(false);
            return new FederationCommitPreview(state.Head, state.WorkingSet, changes);
        }, cancellationToken);
    }

    /// <summary>Observes a dirty or leased branch without implicitly committing, staging or transferring it.</summary>
    /// <remarks>2026-12-08: FR-MCP-175 ac-HubRequestDoesNotCommitDraft and TEST-MCP-223.
    /// A desired commit can be observed before its objects are fetched.</remarks>
    public async Task<string> AssessIncomingAsync(
        FederationProjectRoute route, string desiredHead, CancellationToken cancellationToken)
    {
        if (!FederationHistorySql.IsHash(desiredHead))
            throw new FederationHistoryException("invalid_request");

        var (_, blocked) = await CaptureIncomingAsync(route, cancellationToken).ConfigureAwait(false);
        return blocked ? "waiting_local_work" : "ready";
    }

    /// <summary>Captures the exact owner roots and current edit admission under one gate observation.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal Task<(FederationHistoryState State, bool Blocked)> CaptureIncomingAsync(
        FederationProjectRoute route, CancellationToken cancellationToken) =>
        InspectAsync(route, async (_, connection, token) =>
        {
            var state = await FederationHistorySql.ReadStateAsync(connection, token).ConfigureAwait(false);
            var lease = await leases.ReadAsync(route.Scope, token).ConfigureAwait(false);
            return (state, state.Dirty || lease?.ExpiresUtc > clock.GetUtcNow());
        }, cancellationToken);

    /// <summary>Creates one commit after token and preview validation or returns the exact retained attempt.</summary>
    public Task<FederationLocalCommitResult> CommitAsync(
        FederationProjectRoute route, FederationBranchEditToken token, string actor,
        FederationLocalCommitRequest request, CancellationToken cancellationToken)
    {
        EnsureDetector();
        if (request.RequestId == Guid.Empty || !FederationHistorySql.IsHash(request.ExpectedHead) || !FederationHistorySql.IsHash(request.ExpectedWorkingSet) ||
            request.LeaseFence <= 0 || string.IsNullOrWhiteSpace(request.Message) ||
            string.IsNullOrWhiteSpace(actor) || actor.Length > 256 ||
            actor.Any(character => char.IsControl(character) || character is '<' or '>') ||
            !string.Equals(actor, request.Author, StringComparison.Ordinal))
            throw new FederationHistoryException("invalid_request");

        ValidateSafeText(request.Message);
        ValidateSafeText(actor);
        var expected = FederationCommitTrailer.Create(route.Scope, token, request);
        var message = expected.AppendTo(request.Message);
        if (token.Fence != request.LeaseFence)
            throw new FederationHistoryException("lease_lost");

        return InspectAsync(route, async (context, connection, ct) =>
        {
            var previous = await FederationHistorySql.FindRequestAsync(connection, expected, ct).ConfigureAwait(false);
            if (previous is not null)
            {
                await intents.RecordAsync(route.Scope, previous.Hash, request.RequestId, actor, ct).ConfigureAwait(false);
                return new FederationLocalCommitResult(previous.Hash, AlreadyApplied: true);
            }

            await leases.ValidateAdmissionAsync(route.Scope, token, ct).ConfigureAwait(false);
            var before = await FederationHistorySql.ReadStateAsync(connection, ct).ConfigureAwait(false);
            if (!string.Equals(request.ExpectedHead, before.Head, StringComparison.Ordinal))
                throw new FederationHistoryException("head_changed");
            if (!string.Equals(request.ExpectedWorkingSet, before.WorkingSet, StringComparison.Ordinal))
                throw new FederationHistoryException("working_set_changed");

            var changes = await ReadReviewedChangesAsync(context, connection, before, ct).ConfigureAwait(false);
            if (changes.Count == 0)
                throw new FederationHistoryException("invalid_request");

            var hash = await FederationHistorySql.CommitAsync(
                connection, message, string.Concat(actor, " <federation@project.invalid>"), ct).ConfigureAwait(false);
            var committed = await FederationHistorySql.ReadStateAsync(connection, CancellationToken.None).ConfigureAwait(false);
            if (!string.Equals(committed.Head, hash, StringComparison.Ordinal) ||
                !string.Equals(committed.CommittedRoot, before.WorkingSet, StringComparison.Ordinal))
                throw new FederationHistoryException("commit_failed");

            await intents.RecordAsync(route.Scope, hash, request.RequestId, actor, CancellationToken.None).ConfigureAwait(false);
            return new FederationLocalCommitResult(hash, AlreadyApplied: false);
        }, cancellationToken);
    }

    /// <summary>Checks exact merge inputs with the same detector and project table classification as explicit commits.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-BranchMergeRequiresExpectedHeads,
    /// FR-MCP-184 ac-CommitPreviewBlocksSecret and TR-MCP-FEDERATION-004/011.</remarks>
    internal async Task ValidateMergeAsync(McpDbContext context, DbConnection connection, string target,
        string source, string actor, string message, CancellationToken cancellationToken)
    {
        EnsureDetector();
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 256 ||
            actor.Any(character => char.IsControl(character) || character is '<' or '>') ||
            string.IsNullOrWhiteSpace(message))
            throw new FederationHistoryException("invalid_request");

        ValidateSafeText(actor);
        ValidateSafeText(message);
        await FederationHistorySql.ReadChangesAsync(connection, target, source, ProjectTables(context),
            sanitize, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records one local publication intent before acknowledging a versioned branch merge.</summary>
    /// <remarks>2026-12-08: FR-MCP-175 ac-VersionCommitTriggersSync and FR-MCP-177 ac-BranchMergeRequiresExpectedHeads.</remarks>
    internal Task RecordMergeAsync(FederationBranchScope branch, string head, Guid requestId, string actor) =>
        intents.RecordAsync(branch, head, requestId, actor, CancellationToken.None);

    /// <summary>Checks visible work plus any separately staged changes before preview or commit.</summary>
    private async Task<IReadOnlyList<FederationHistoryChange>> ReadReviewedChangesAsync(
        McpDbContext context, DbConnection connection, FederationHistoryState state, CancellationToken cancellationToken)
    {
        var projectTables = ProjectTables(context);
        if (!string.Equals(state.StagedRoot, state.CommittedRoot, StringComparison.Ordinal) &&
            !string.Equals(state.StagedRoot, state.WorkingSet, StringComparison.Ordinal))
            await FederationHistorySql.ReadChangesAsync(connection, "HEAD", "STAGED", projectTables,
                sanitize, cancellationToken).ConfigureAwait(false);

        return await FederationHistorySql.ReadChangesAsync(connection, "HEAD", "WORKING", projectTables,
            sanitize, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Serializes the operation with other branch edits and keeps the connection branch-pinned.</summary>
    private async Task<T> InspectAsync<T>(FederationProjectRoute route,
        Func<McpDbContext, DbConnection, CancellationToken, Task<T>> inspect, CancellationToken cancellationToken)
    {
        await using var gate = await leases.EnterAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        await using var context = route.CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await inspect(context, context.Database.GetDbConnection(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the installed project model, which excludes host-local tables.</summary>
    private static HashSet<string> ProjectTables(McpDbContext context) =>
        context.Model.GetRelationalModel().Tables.Select(table => table.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>Rejects display, preview and writes when the approved detector is disabled.</summary>
    private void EnsureDetector()
    {
        if (!detectorEnabled())
            throw new FederationHistoryException("unsupported_capability");
    }

    /// <summary>Rejects any text that would be altered by the selected detector.</summary>
    private void ValidateSafeText(string value)
    {
        if (!string.Equals(value, sanitize(value), StringComparison.Ordinal))
            throw new FederationHistoryException("secret_detected");
    }

    /// <summary>Limits native revision arguments to exact contents or explicitly supported symbolic refs.</summary>
    private static bool IsRevision(string value) => value is "HEAD" or "STAGED" or "WORKING" || FederationHistorySql.IsHash(value);

    /// <summary>Resolves a currently observed row root to Dolt's corresponding symbolic revision.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-001, TEST-MCP-223. Native commit hashes remain exact revisions.</remarks>
    private static string MatchRoot(string revision, FederationHistoryState state)
    {
        if (string.Equals(revision, state.WorkingSet, StringComparison.Ordinal))
            return "WORKING";
        if (string.Equals(revision, state.StagedRoot, StringComparison.Ordinal))
            return "STAGED";

        return revision;
    }

}

/// <summary>Combines separately observed local Dolt state and the latest retained public head.</summary>
/// <remarks>2026-12-08: FR-MCP-175 ac-VersionCommitTriggersSync, TR-MCP-FEDERATION-010, TEST-MCP-223.</remarks>
public sealed record FederationBranchHistoryStatus(FederationHistoryState Local, FederationPublishedObservation? Published)
{
    /// <summary>Gets the exact counts when this read could compare both histories.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    internal (int Ahead, int Behind)? Divergence { get; init; }

    /// <summary>Gets what the retained authenticated history or exact local commit proves about publication.</summary>
    /// <remarks>2026-12-17: FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-223/231.</remarks>
    internal string? PublicationState { get; init; }

    /// <summary>Gets whether durable incoming evidence corroborates the exact clean native head.</summary>
    /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.</remarks>
    internal bool ReceivedData { get; init; }
}

/// <summary>Identifies the exact branch revisions covered by the sanitized changes.</summary>
/// <remarks>2026-12-08: FR-MCP-184 ac-CommitPreviewBlocksSecret and FR-MCP-189 ac-PreviewChangeRequiresReview.</remarks>
public sealed record FederationCommitPreview(
    string Head, string WorkingSet, IReadOnlyList<FederationHistoryChange> Changes);