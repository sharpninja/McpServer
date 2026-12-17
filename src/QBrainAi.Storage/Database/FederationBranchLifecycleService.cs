using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Creates and inspects native branch refs and binds one authorized editing session to a branch.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged,
/// ac-BranchMergeRequiresExpectedHeads and FR-MCP-183 ac-StaleBranchReportedNotDeleted.
/// TR-MCP-FEDERATION-004/010 and TEST-MCP-225/231.</remarks>
public sealed partial class FederationBranchLifecycleService(
    FederationBranchEditLeaseStore leases, FederationBranchSelection selections, FederationLocalHistoryService history)
{
    /// <summary>Identifies the native schema ref namespace reserved for hub maintenance.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and
    /// ac-FeatureBranchSchemaCatchUp, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    internal const string SchemaMaintenanceRefPrefix = "maintenance/schema-";

    /// <summary>Identifies an ordinary branch and keeps protected protocol refs out of the user surface.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-FeatureBranchSchemaCatchUp, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// Ordinary branch and publication actions cannot select the hub-authored schema refs.</remarks>
    public static bool IsOrdinaryBranch(string? branch) =>
        branch is { Length: > 0 and <= 120 } && !branch.EndsWith('/') &&
        !branch.Contains("..", StringComparison.Ordinal) && !branch.Contains("//", StringComparison.Ordinal) &&
        !branch.StartsWith("integration/", StringComparison.OrdinalIgnoreCase) &&
        !branch.StartsWith("review/", StringComparison.OrdinalIgnoreCase) &&
        !branch.StartsWith("upload/", StringComparison.OrdinalIgnoreCase) &&
        !branch.StartsWith(SchemaMaintenanceRefPrefix, StringComparison.OrdinalIgnoreCase) &&
        branch.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '/') &&
        char.IsAsciiLetterOrDigit(branch[0]);

    /// <summary>Lists each ordinary branch with the separately retained public observation.</summary>
    public async Task<IReadOnlyList<FederationListedBranch>> ListAsync(
        FederationProjectRoute enrolled, CancellationToken cancellationToken)
    {
        var branchNames = await ListBranchNamesAsync(enrolled, cancellationToken).ConfigureAwait(false);
        var result = new List<FederationListedBranch>(branchNames.Count);
        foreach (var branch in branchNames)
        {
            var status = await history.StatusAsync(enrolled.ForBranch(branch), cancellationToken).ConfigureAwait(false);
            result.Add(new(branch, status.Local.Head, status.Local.Dirty, status.Published?.Head, status.Published?.ObservedUtc));
        }

        return result;
    }

    /// <summary>Enumerates ordinary refs for branch status and host-local publication recovery.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-003, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart and TEST-MCP-223.</remarks>
    public static async Task<IReadOnlyList<string>> ListBranchNamesAsync(
        FederationProjectRoute enrolled, CancellationToken cancellationToken)
    {
        await using var context = enrolled.CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT name FROM dolt_branches ORDER BY name";
        await using var rows = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var names = new List<string>();
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var name = rows.GetString(0);
            if (IsOrdinaryBranch(name))
                names.Add(name);
        }

        return names;
    }

    /// <summary>Reads all local native branch roots under the same ordered gates used for ordinary edits and merges.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// Unpublished branches are inventoried from the owning store. Compare the branch set after acquiring all gates.</remarks>
    internal static Task<IReadOnlyList<FederationArchiveBranch>> InspectMaintenanceInventoryAsync(
        FederationProjectRoute project, FederationBranchEditLeaseStore leases, CancellationToken cancellationToken) =>
        WithMaintenanceInventoryAsync(project, leases, static (branches, _) => Task.FromResult(branches), cancellationToken);

    /// <summary>Runs a readiness decision while the exact observed branches are held under their owner gates.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    internal static async Task<TResult> WithMaintenanceInventoryAsync<TResult>(
        FederationProjectRoute project, FederationBranchEditLeaseStore leases,
        Func<IReadOnlyList<FederationArchiveBranch>, CancellationToken, Task<TResult>> observe,
        CancellationToken cancellationToken)
    {
        var gates = new Stack<FileStream>();
        try
        {
            var discovered = await FederationRecoveryDoltArchive.InspectAsync(project, cancellationToken).ConfigureAwait(false);
            foreach (var branch in discovered)
                gates.Push(await leases.EnterInventoryAsync(project.ForBranch(branch.Branch).Scope, cancellationToken).ConfigureAwait(false));

            var captured = await FederationRecoveryDoltArchive.InspectAsync(project, cancellationToken).ConfigureAwait(false);
            if (!discovered.Select(branch => branch.Branch).SequenceEqual(captured.Select(branch => branch.Branch), StringComparer.Ordinal))
                throw new FederationHistoryException("maintenance_not_ready");
            return await observe(captured, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException error) when (error.Message is "migration_source_changed" or "migration_verification_failed")
        {
            throw new FederationHistoryException("maintenance_not_ready");
        }
        finally
        {
            while (gates.TryPop(out var gate))
                await gate.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Creates a branch from an exact reviewed source head without copying its working draft.</summary>
    public async Task<string> CreateAsync(FederationProjectRoute enrolled, FederationBranchCreateRequest request,
        CancellationToken cancellationToken)
    {
        ValidateBranch(request.SourceBranch);
        ValidateBranch(request.Branch);
        if (request.RequestId == Guid.Empty || request.Branch == request.SourceBranch ||
            !FederationHistorySql.IsHash(request.ExpectedHead))
            throw new FederationHistoryException("invalid_request");

        var source = enrolled.ForBranch(request.SourceBranch);
        var destination = enrolled.ForBranch(request.Branch);
        var order = string.CompareOrdinal(source.Branch, destination.Branch);
        await using var first = await leases.EnterAsync(order < 0 ? source.Scope : destination.Scope, cancellationToken).ConfigureAwait(false);
        await using var second = await leases.EnterAsync(order < 0 ? destination.Scope : source.Scope, cancellationToken).ConfigureAwait(false);
        await using var database = enrolled.CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = database.Database.GetDbConnection();
        var current = await ReadRefAsync(connection, request.SourceBranch, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(request.ExpectedHead, current, StringComparison.Ordinal))
            throw new FederationHistoryException("head_changed");

        var created = await ReadRefAsync(connection, request.Branch, cancellationToken).ConfigureAwait(false);
        if (created is not null)
            throw new FederationHistoryException("branch_busy");

        await ExecuteAsync(connection, "CALL DOLT_BRANCH(@p0, @p1)", cancellationToken,
            request.Branch, request.ExpectedHead).ConfigureAwait(false);
        return await ReadRefAsync(connection, request.Branch, CancellationToken.None).ConfigureAwait(false)
            ?? throw new FederationHistoryException("remote_unavailable");
    }

    /// <summary>Validates the requested branch fence before changing only the calling session's route.</summary>
    public async Task<string> SelectAsync(FederationProjectRoute enrolled, string subject,
        FederationBranchSelectRequest request, CancellationToken cancellationToken)
    {
        ValidateBranch(request.Branch);
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.SessionId) ||
            request.SessionId.Length > 256 || request.LeaseFence <= 0)
            throw new FederationHistoryException("invalid_request");

        var target = enrolled.ForBranch(request.Branch);
        await using var gate = await leases.EnterAsync(target.Scope, cancellationToken).ConfigureAwait(false);
        var token = new FederationBranchEditToken(request.SessionId, request.LeaseFence) { SubjectId = subject };
        await leases.ValidateAdmissionAsync(target.Scope, token, cancellationToken).ConfigureAwait(false);
        await using var database = enrolled.CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var head = await ReadRefAsync(database.Database.GetDbConnection(), target.Branch, cancellationToken).ConfigureAwait(false)
            ?? throw new FederationHistoryException("not_found");
        selections.Record(target, subject, token.SessionId);
        return head;
    }

    /// <summary>Issues an editing lease for one authenticated subject on the selected local branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.
    /// An ordinary request uses a short server-issued lease and never takes over earlier drafts.</remarks>
    internal async Task<FederationBranchLeaseReceipt> RequestLeaseAsync(
        FederationProjectRoute route, string subject, FederationBranchLeaseRequest request, CancellationToken cancellationToken)
    {
        ValidateBranch(route.Branch);
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.SessionId) || request.SessionId.Length > 256)
            throw new FederationHistoryException("invalid_request");

        await using var project = route.CreateUntrackedContext();
        var lease = await leases.RequestOwnedAsync(project, request.SessionId, subject, TimeSpan.FromMinutes(15),
            cancellationToken).ConfigureAwait(false);
        return new(1, route.ProjectId, route.Branch, request.RequestId, lease.OwnerSessionId, lease.Fence,
            lease.ExpiresUtc, lease.WorkingSetFingerprint);
    }

    /// <summary>Releases the exact authenticated lease without committing or discarding branch changes.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal async Task<FederationBranchLeaseReleaseReceipt> ReleaseLeaseAsync(
        FederationProjectRoute route, FederationBranchEditToken token, Guid requestId, CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty)
            throw new FederationHistoryException("invalid_request");
        var releasedUtc = await leases.ReleaseOwnedAsync(route.Scope, token, requestId, cancellationToken).ConfigureAwait(false);
        return new(1, route.ProjectId, route.Branch, requestId, token.SessionId, token.Fence, releasedUtc);
    }

    /// <summary>Returns the fence, head, working root and staged root for an authorized explicit takeover review.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal async Task<FederationBranchTakeoverPreview> PreviewTakeoverAsync(FederationProjectRoute route, CancellationToken cancellationToken)
    {
        await using var project = route.CreateUntrackedContext();
        var (fence, state) = await leases.PreviewTakeoverAsync(project, cancellationToken).ConfigureAwait(false);
        return new(1, route.ProjectId, route.Branch, fence, state.Head, state.WorkingSet, state.StagedRoot);
    }

    /// <summary>Transfers an inactive fence after the owning branch matches the explicitly reviewed state.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal async Task<FederationBranchLeaseReceipt> TakeoverLeaseAsync(FederationProjectRoute route, string subject,
        FederationBranchTakeoverRequest request, CancellationToken cancellationToken)
    {
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.SessionId) || request.SessionId.Length > 256 ||
            request.ExpectedFence is <= 0 or long.MaxValue || !FederationHistorySql.IsHash(request.ExpectedHead) ||
            !FederationHistorySql.IsHash(request.ExpectedWorkingSet) || !FederationHistorySql.IsHash(request.ExpectedStagedRoot))
            throw new FederationHistoryException("invalid_request");
        await using var project = route.CreateUntrackedContext();
        var lease = await leases.TakeoverOwnedAsync(project, subject, request, TimeSpan.FromMinutes(15), cancellationToken)
            .ConfigureAwait(false);
        return new(1, route.ProjectId, route.Branch, request.RequestId, lease.OwnerSessionId, lease.Fence,
            lease.ExpiresUtc, lease.WorkingSetFingerprint);
    }

    /// <summary>Reads the requested ref without using provider collation to resolve branch identity.</summary>
    private static async Task<string?> ReadRefAsync(DbConnection connection, string branch, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, "SELECT name, hash FROM dolt_branches WHERE name=@p0", branch);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(rows.GetString(0), branch, StringComparison.Ordinal))
                return rows.GetString(1);
        }

        return null;
    }

    /// <summary>Executes a native branch procedure with values bound as parameters.</summary>
    private static async Task ExecuteAsync(DbConnection connection, string sql, CancellationToken cancellationToken,
        params string[] values)
    {
        await using var command = CreateCommand(connection, sql, values);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Binds native command parameters in the caller's explicit order.</summary>
    private static DbCommand CreateCommand(DbConnection connection, string sql, params string[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        for (var index = 0; index < values.Length; index++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = FormattableString.Invariant($"@p{index}");
            parameter.Value = values[index];
            command.Parameters.Add(parameter);
        }

        return command;
    }

    /// <summary>Refuses malformed or reserved branch names at the storage service boundary.</summary>
    private static void ValidateBranch(string? branch)
    {
        if (!IsOrdinaryBranch(branch))
            throw new FederationHistoryException("invalid_request");
    }
}

/// <summary>Names the source, expected head and new local branch for an explicit create request.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
public sealed record FederationBranchCreateRequest(Guid RequestId, string SourceBranch, string ExpectedHead, string Branch);

/// <summary>Names the branch and issued fence for a session-scoped selection.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
public sealed record FederationBranchSelectRequest(Guid RequestId, string SessionId, string Branch, long LeaseFence);

/// <summary>Requests ordinary editing for the given session without granting takeover authority.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
/// <param name="RequestId">The caller's request correlation identifier.</param>
/// <param name="SessionId">The editing session for the authenticated subject.</param>
public sealed record FederationBranchLeaseRequest(Guid RequestId, string SessionId);

/// <summary>Correlates the release of the edit lease carried in the authenticated request.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
/// <param name="RequestId">Stable release request identifier.</param>
public sealed record FederationBranchLeaseReleaseRequest(Guid RequestId);

/// <summary>Identifies the exact incumbent fence and native branch state the caller reviewed before takeover.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
public sealed record FederationBranchTakeoverRequest(Guid RequestId, string SessionId, long ExpectedFence,
    string ExpectedHead, string ExpectedWorkingSet, string ExpectedStagedRoot);

/// <summary>Reports the current fence and native roots to an authorized takeover reviewer.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
internal sealed record FederationBranchTakeoverPreview(int ContractVersion, Guid ProjectId, string Branch, long ExpectedFence,
    string ExpectedHead, string ExpectedWorkingSet, string ExpectedStagedRoot);

/// <summary>Returns the current editing lease only to the authenticated owner making the request.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
internal sealed record FederationBranchLeaseReceipt(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId,
    string SessionId, long LeaseFence, DateTimeOffset ExpiresUtc, string WorkingSetFingerprint);

/// <summary>Identifies the exact owner lease that was closed and when its release was recorded.</summary>
/// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
internal sealed record FederationBranchLeaseReleaseReceipt(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId,
    string SessionId, long ReleasedFence, DateTimeOffset ReleasedUtc);

/// <summary>Shows a local ref, its draft state, and the last observed published head for the same branch.</summary>
/// <remarks>2026-12-08: FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged,
/// FR-MCP-183 ac-StaleBranchReportedNotDeleted, TR-MCP-FEDERATION-004/010 and TEST-MCP-225/231.</remarks>
public sealed record FederationListedBranch(
    string Name, string Head, bool Dirty, string? PublishedHead, DateTimeOffset? ObservedUtc);
