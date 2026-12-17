using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Returns branch-scoped conflict diagnostics and current-head previews for REST and MCP.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-SameCellConflictNeedsReview/ac-StaleReviewRejected and FR-MCP-183
/// ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-007/010 and TEST-MCP-228/231.</remarks>
internal sealed class FederationBranchReviewReader(FederationReviewControlStore store, FederationLocalHistoryService history,
    FederationNodeControlClient? control = null)
{
    /// <summary>Lists archived reviews and durable decisions for the authenticated branch.</summary>
    internal async Task<FederationBranchReviewList> ListAsync(FederationProjectRoute route, CancellationToken cancellationToken)
    {
        var items = await store.ReadReviewsAsync(route.Scope, null, cancellationToken).ConfigureAwait(false);
        return new(1, route.ProjectId, route.Branch, items);
    }

    /// <summary>Lists the durable review and wait notices with the age at which each notice was recorded.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
    internal async Task<FederationBranchReviewInbox> ReadInboxAsync(FederationProjectRoute route, CancellationToken cancellationToken)
    {
        var notices = await store.ReadInboxAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        return new(1, route.ProjectId, route.Branch, notices);
    }

    /// <summary>Reads the exact review and, when requested, verifies the current local and incoming heads.</summary>
    internal async Task<FederationBranchReviewInspection> ReadAsync(FederationProjectRoute route, Guid reviewId,
        bool preview, CancellationToken cancellationToken)
    {
        var review = (await store.ReadReviewsAsync(route.Scope, reviewId, cancellationToken).ConfigureAwait(false))
            .SingleOrDefault() ?? throw new FederationHistoryException("not_found");
        if (!preview)
            return new(1, review, null);

        var nodeControl = control ?? throw new FederationHistoryException("remote_unavailable");
        var local = await history.StatusAsync(route, cancellationToken).ConfigureAwait(false);
        var incoming = await nodeControl.ReadReviewIncomingHeadAsync(route, cancellationToken).ConfigureAwait(false);
        if (review.LocalHead != local.Local.Head || review.IncomingHead != incoming)
            throw new FederationHistoryException("stale_review");
        if (local.Local.Dirty)
            throw new FederationHistoryException("waiting_local_work");
        return new(1, review, local.Local.WorkingSet);
    }
}

/// <summary>Returns the review collection for the exact authorized project and branch.</summary>
/// <remarks>2026-12-16: TEST-MCP-228/231. The same envelope is used by REST and MCP.</remarks>
internal sealed record FederationBranchReviewList(int ContractVersion, Guid ProjectId, string Branch, IReadOnlyList<FederationReviewRecord> Items);

/// <summary>Returns durable notices for the exact authorized branch.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
internal sealed record FederationBranchReviewInbox(int ContractVersion, Guid ProjectId, string Branch,
    IReadOnlyList<FederationReviewInboxEntry> Items);

/// <summary>Returns a review and the verified working set when the request was a preview.</summary>
/// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected, TEST-MCP-228. A detail read does not validate a working set.</remarks>
internal sealed record FederationBranchReviewInspection(int ContractVersion, FederationReviewRecord Review,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? WorkingSet);