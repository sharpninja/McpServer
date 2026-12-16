using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Seals a review's verified native objects in a separate server-owned retention archive.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.
/// Only an isolated inspection catalog can be used. The caller owns the source upload fence and destination directory.</remarks>
internal static class FederationReviewArchiveRetention
{
    /// <summary>Validates every retained hash and the two-parent history before writing a new private archive.</summary>
    /// <param name="inspection">An operation-owned native SQL catalog with no live or public refs.</param>
    /// <param name="uploaded">The privately admitted detached source repository.</param>
    /// <param name="retained">A new empty server-only archive. An existing archive is never modified.</param>
    /// <param name="review">Exact review ID, candidate ref and immutable heads.</param>
    /// <param name="cancellationToken">Cancellation for the operation.</param>
    internal static async Task CopyVerifiedAsync(MySqlConnection inspection, DirectoryInfo uploaded, DirectoryInfo retained,
        FederationArchivedConflict review, CancellationToken cancellationToken)
    {
        var pins = review.ReadPins();
        RequirePhysicalDirectory(uploaded);
        RequirePhysicalDirectory(retained);
        if (retained.EnumerateFileSystemInfos().Any())
            throw new FederationHistoryException("target_not_empty");

        await using var ingress = new FederationDetachedRefTransfer(inspection, uploaded, ownsSnapshot: false);
        foreach (var (branch, head) in pins)
            await ingress.FetchAsync(branch, head, cancellationToken).ConfigureAwait(false);

        var common = await ScalarAsync(inspection, "SELECT DOLT_MERGE_BASE(@local, @incoming)", cancellationToken,
            ("@local", review.LocalHead), ("@incoming", review.IncomingHead)).ConfigureAwait(false);
        const string exactlyTwoParents = """
            SELECT COUNT(*)=2 AND COALESCE(SUM(parent_hash IN (@local, @incoming)),0)=2
            FROM dolt_commit_ancestors WHERE commit_hash=@candidate
            """;
        var parentsMatch = await ScalarAsync(inspection, exactlyTwoParents, cancellationToken,
            ("@local", review.LocalHead), ("@incoming", review.IncomingHead), ("@candidate", review.CandidateHead))
            .ConfigureAwait(false);
        if (common as string != review.BaseHead || parentsMatch is null ||
            !Convert.ToBoolean(parentsMatch, System.Globalization.CultureInfo.InvariantCulture))
            throw new FederationHistoryException("head_changed");

        await using var copy = new FederationDetachedRefTransfer(inspection, retained, ownsSnapshot: false);
        foreach (var (branch, head) in pins)
        {
            var existing = await ScalarAsync(inspection, "SELECT hash FROM dolt_branches WHERE name=@ref", cancellationToken,
                ("@ref", branch)).ConfigureAwait(false);
            if (existing is null)
                await ScalarAsync(inspection, "CALL DOLT_BRANCH(@ref, @head)", cancellationToken,
                    ("@ref", branch), ("@head", head)).ConfigureAwait(false);
            else if (existing as string != head)
                throw new FederationHistoryException("head_changed");
            await copy.PushAsync(inspection, branch, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Independently reads every exact private ref before an existing receipt is replayed.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal static async Task VerifyRetainedAsync(MySqlConnection inspection, DirectoryInfo retained,
        FederationArchivedConflict review, CancellationToken cancellationToken)
    {
        RequirePhysicalDirectory(retained);
        await using var remote = new FederationDetachedRefTransfer(inspection, retained, ownsSnapshot: false);
        foreach (var (branch, head) in review.ReadPins())
            await remote.FetchAsync(branch, head, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rejects a missing directory or a link anywhere in the archive path.</summary>
    private static void RequirePhysicalDirectory(DirectoryInfo directory)
    {
        for (DirectoryInfo? path = directory; path is not null; path = path.Parent)
        {
            if (!path.Exists || (path.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new FederationHistoryException("remote_unavailable");
        }
    }
}