using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Advances an owner branch to an already validated, detached incoming candidate.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
/// FR-MCP-180 ac-CleanMergeCanFailDomainValidation, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
/// TR-MCP-FEDERATION-005/007/016 and TEST-MCP-226/228/237. The caller prepares and validates the
/// candidate before entering the owner gate. The detached archive must belong to that invocation.</remarks>
internal sealed class FederationIncomingOwnerApply(FederationBranchEditLeaseStore leases, TimeProvider clock)
{
    /// <summary>Revalidates all native roots and any active edit lease under the same gate used by local writers.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-001, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit and TEST-MCP-237.
    /// Carries the observed refusal through the owner API after gate acquisition and fingerprint revalidation.
    /// 2026-12-17: FR-MCP-188 ac-PluginEffectBoundary and TEST-MCP-236. The incoming observation is
    /// prepared while the owner gate is held, after ancestry verification and before moving the live branch.</remarks>
    /// <returns>The independently observed committed state, or null when a concurrent clean advance won the race.</returns>
    /// <exception cref="FederationHistoryException">Local work remains active or the candidate cannot be applied safely.</exception>
    internal async Task<FederationHistoryState?> TryAdvanceAsync(FederationProjectRoute route,
        FederationHistoryState expected, DirectoryInfo candidateArchive, string candidateBranch, string candidateHead,
        CancellationToken cancellationToken, Func<CancellationToken, Task>? prepareIncomingObservation = null)
    {
        if (!FederationHistorySql.IsHash(candidateHead) ||
            !(FederationIncomingCandidateBuilder.IsCandidateRef(candidateBranch) ||
              FederationBranchLifecycleService.IsOrdinaryBranch(candidateBranch)))
            throw new FederationHistoryException("invalid_request");

        await using var gate = await leases.EnterAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        await using var database = route.CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)database.Database.GetDbConnection();
        var state = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        var lease = await leases.ReadAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        if (state.Dirty || lease?.ExpiresUtc > clock.GetUtcNow())
            throw new FederationHistoryException("waiting_local_work");
        if (state != expected)
            return null;

        return await MoveVerifiedAsync(connection, state, candidateArchive, candidateBranch, candidateHead,
            prepareIncomingObservation, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Recovers a reviewed commit that reached the owning branch before its control acknowledgement.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal async Task<FederationLocalCommitResult?> FindReviewReplayAsync(FederationProjectRoute route, FederationCommitTrailer trailer,
        CancellationToken cancellationToken)
    {
        await using var gate = await leases.EnterAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        await using var database = route.CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var prior = await FederationHistorySql.FindRequestAsync(database.Database.GetDbConnection(), trailer, cancellationToken)
            .ConfigureAwait(false);
        return prior is null ? null : new(prior.Hash, AlreadyApplied: true);
    }

    /// <summary>Captures an authorized review under the owner lease and rechecks the incoming source before moving the branch.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected and FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
    /// TR-MCP-FEDERATION-007/016 and TEST-MCP-228/237.</remarks>
    internal async Task<FederationLocalCommitResult> AdvanceReviewedAsync(FederationProjectRoute route, FederationBranchEditToken token,
        FederationHistoryState expected, FederationCommitTrailer trailer, DirectoryInfo candidateArchive, string candidateBranch,
        string candidateHead, Func<CancellationToken, Task> verifyIncoming, CancellationToken cancellationToken)
    {
        if (!FederationIncomingCandidateBuilder.IsCandidateRef(candidateBranch) || !FederationHistorySql.IsHash(candidateHead))
            throw new FederationHistoryException("invalid_request");

        await using var gate = await leases.EnterAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        await using var database = route.CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)database.Database.GetDbConnection();
        var prior = await FederationHistorySql.FindRequestAsync(connection, trailer, cancellationToken).ConfigureAwait(false);
        if (prior is not null)
            return new(prior.Hash, AlreadyApplied: true);

        await leases.ValidateAdmissionAsync(route.Scope, token, cancellationToken).ConfigureAwait(false);
        var state = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        if (state.Head != expected.Head)
            throw new FederationHistoryException("stale_review");
        if (state != expected || state.Dirty)
            throw new FederationHistoryException("waiting_local_work");

        var committed = await MoveVerifiedAsync(connection, state, candidateArchive, candidateBranch, candidateHead,
            verifyIncoming, cancellationToken).ConfigureAwait(false);
        return new(committed.Head, AlreadyApplied: false);
    }

    /// <summary>Imports exactly the verified candidate and advances the live branch only by fast-forward.</summary>
    private static async Task<FederationHistoryState> MoveVerifiedAsync(MySqlConnection connection, FederationHistoryState state,
        DirectoryInfo candidateArchive, string candidateBranch, string candidateHead, Func<CancellationToken, Task>? beforeAdvance,
        CancellationToken cancellationToken)
    {
        await using var transfer = new FederationDetachedRefTransfer(connection, candidateArchive, ownsSnapshot: false);
        await transfer.FetchAsync(candidateBranch, candidateHead, cancellationToken).ConfigureAwait(false);
        var ancestor = await ScalarAsync(connection, "SELECT DOLT_MERGE_BASE(@current, @candidate)", cancellationToken,
            ("@current", state.Head), ("@candidate", candidateHead)).ConfigureAwait(false);
        if (!string.Equals(state.Head, ancestor as string, StringComparison.Ordinal))
            throw new FederationHistoryException("head_changed");

        if (beforeAdvance is not null)
            await beforeAdvance(cancellationToken).ConfigureAwait(false);

        await ScalarAsync(connection, "CALL DOLT_MERGE('--ff-only', @candidate)", cancellationToken, ("@candidate", candidateHead))
            .ConfigureAwait(false);
        var committed = await FederationHistorySql.ReadStateAsync(connection, CancellationToken.None).ConfigureAwait(false);
        if (committed.Head != candidateHead || committed.Dirty)
            throw new FederationHistoryException("head_changed");

        return committed;
    }
}
