using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Applies an explicit merge under the ordered gates for both expected branch heads.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-BranchMergeRequiresExpectedHeads,
/// TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
public sealed partial class FederationBranchLifecycleService
{
    /// <summary>Creates an authored native merge only when both reviewed refs still match.</summary>
    public async Task<FederationLocalCommitResult> MergeAsync(FederationProjectRoute enrolled,
        FederationBranchEditToken token, string actor, FederationBranchMergeRequest request, CancellationToken cancellationToken)
    {
        ValidateBranch(request.SourceBranch);
        ValidateBranch(request.TargetBranch);
        if (request.RequestId == Guid.Empty || request.SourceBranch == request.TargetBranch ||
            !FederationHistorySql.IsHash(request.ExpectedSourceHead) || !FederationHistorySql.IsHash(request.ExpectedTargetHead))
            throw new FederationHistoryException("invalid_request");
        if (request.LeaseFence != token.Fence)
            throw new FederationHistoryException("lease_lost");

        var source = enrolled.ForBranch(request.SourceBranch);
        var target = enrolled.ForBranch(request.TargetBranch);
        var order = string.CompareOrdinal(source.Branch, target.Branch);
        await using var first = await leases.EnterAsync(order < 0 ? source.Scope : target.Scope, cancellationToken).ConfigureAwait(false);
        await using var second = await leases.EnterAsync(order < 0 ? target.Scope : source.Scope, cancellationToken).ConfigureAwait(false);
        await using var database = target.CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = database.Database.GetDbConnection();
        var trailer = FederationCommitTrailer.CreateMerge(target.Scope, token, actor, request);
        var previous = await FederationHistorySql.FindRequestAsync(connection, trailer, cancellationToken).ConfigureAwait(false);
        if (previous is not null)
        {
            await history.RecordMergeAsync(target.Scope, previous.Hash, request.RequestId, actor).ConfigureAwait(false);
            return new(previous.Hash, AlreadyApplied: true);
        }

        await leases.ValidateAdmissionAsync(target.Scope, token, cancellationToken).ConfigureAwait(false);
        var targetState = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        var sourceHead = await ReadRefAsync(connection, source.Branch, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(request.ExpectedSourceHead, sourceHead, StringComparison.Ordinal) ||
            !string.Equals(request.ExpectedTargetHead, targetState.Head, StringComparison.Ordinal))
            throw new FederationHistoryException("head_changed");
        if (targetState.Dirty)
            throw new FederationHistoryException("waiting_local_work");

        await history.ValidateMergeAsync(database, connection, request.ExpectedTargetHead, request.ExpectedSourceHead,
            actor, request.Message, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, "CALL DOLT_MERGE('--no-ff', '-m', @p0, '--author', @p1, @p2)",
            cancellationToken, trailer.AppendTo(request.Message), actor + " <federation@project.invalid>", source.Branch)
            .ConfigureAwait(false);
        var merged = await FederationHistorySql.ReadStateAsync(connection, CancellationToken.None).ConfigureAwait(false);
        if (merged.Head == targetState.Head)
            throw new FederationHistoryException("invalid_request");
        if (merged.Dirty)
            throw new FederationHistoryException("remote_unavailable");

        await history.RecordMergeAsync(target.Scope, merged.Head, request.RequestId, actor).ConfigureAwait(false);
        return new(merged.Head, AlreadyApplied: false);
    }
}

/// <summary>Identifies the two exact source and target snapshots and the target owner's issued fence.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and TEST-MCP-225.</remarks>
public sealed record FederationBranchMergeRequest(
    Guid RequestId, string SourceBranch, string TargetBranch, string ExpectedSourceHead, string ExpectedTargetHead,
    long LeaseFence, string Message);