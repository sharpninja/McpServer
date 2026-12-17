using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Authenticates a branch write against one session's explicitly issued fence.</summary>
/// <remarks>2026-12-06: FR-MCP-189 ac-ExpiredLeaseFenced; TR-MCP-FEDERATION-016; TEST-MCP-237.</remarks>
public sealed record FederationBranchEditToken(string SessionId, long Fence)
{
    /// <summary>Gets the verified transport subject for leases issued to an authenticated editor.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal string? SubjectId { get; init; }

    /// <summary>The editing session header on an already authenticated local request.</summary>
    public const string SessionHeader = "X-Session-Id";

    /// <summary>The issued branch fence header for an authored mutation.</summary>
    public const string FenceHeader = "X-Federation-Lease-Fence";
}

/// <summary>The most recently issued durable branch edit lease.</summary>
public sealed record FederationBranchEditLease(
    string OwnerSessionId, long Fence, DateTimeOffset ExpiresUtc, string WorkingSetFingerprint)
{
    /// <summary>Gets the verified owner of this lease when the issuance was subject-bound.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal string? OwnerSubjectId { get; init; }

    /// <summary>Gets whether this record explicitly closed the preceding lease.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal bool Released { get; init; }

    /// <summary>Checks session identity and, for subject-bound leases, the authenticated subject.</summary>
    internal bool BelongsTo(string sessionId, string? subjectId) =>
        string.Equals(OwnerSessionId, sessionId, StringComparison.Ordinal) &&
        (OwnerSubjectId is null || string.Equals(OwnerSubjectId, subjectId, StringComparison.Ordinal));
}

/// <summary>A stable refusal from the branch write gate.</summary>
public sealed class FederationBranchEditException(string code) : InvalidOperationException(code)
{
    /// <summary>Machine-readable lease refusal code.</summary>
    public string Code { get; } = code;
}

/// <summary>Serializes branch admission and expiry takeover, using permanent control receipts for fences.</summary>
/// <remarks>2026-12-06: FR-MCP-189 ac-CommitCannotCaptureOtherAgentDraft, ac-ExpiredLeaseFenced,
/// ac-LeaseLostDuringWriteRejected; TR-MCP-FEDERATION-016; TEST-MCP-237. Each isolated host owner
/// uses the same OS-backed gate for branch writes and takeover. The Dolt branch carries no lease state.</remarks>
public sealed class FederationBranchEditLeaseStore(IServiceScopeFactory scopes, TimeProvider clock, string controlDirectory)
{
    private const string LeaseSource = "FederationBranchEditLease";
    private const string ReleaseAction = "release";
    private const string TakeoverAction = "takeover";

    /// <summary>Reads the last issued lease from the control store, including expired leases.</summary>
    public async Task<FederationBranchEditLease?> ReadAsync(
        FederationBranchScope branch, CancellationToken cancellationToken = default)
    {
        var prefix = KeyPrefix(branch);
        await using var scope = scopes.CreateAsyncScope();
        var row = await OpenControl(scope).DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == LeaseSource && row.AuditId.StartsWith(prefix))
            .OrderByDescending(row => row.AuditId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
            return null;

        return ReadReceipt(row, prefix);
    }

    /// <summary>Reads a current or historical lease record using the same durable representation.</summary>
    private static FederationBranchEditLease ReadReceipt(DataAuditLogEntity row, string prefix) =>
        new(row.Actor,
            long.Parse(row.AuditId.AsSpan(prefix.Length), CultureInfo.InvariantCulture),
            DateTimeOffset.ParseExact(row.RequestId!, "O", CultureInfo.InvariantCulture), row.CorrelationId!)
        {
            OwnerSubjectId = row.MetadataJson is { } owner ? JsonSerializer.Deserialize<string>(owner) : null,
            Released = row.Action == ReleaseAction,
        };

    /// <summary>Issues the next fence after validating the current working-set fingerprint.</summary>
    /// <param name="project">The selected local Dolt branch.</param>
    /// <param name="sessionId">Authenticated, authorized editing session.</param>
    /// <param name="duration">Positive lease duration.</param>
    /// <param name="reviewedWorkingSet">Working root explicitly reviewed by an authorized takeover caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The durable lease or the active matching session's existing lease.</returns>
    public Task<FederationBranchEditLease> RequestAsync(
        McpDbContext project, string sessionId, TimeSpan duration, string? reviewedWorkingSet = null,
        CancellationToken cancellationToken = default) =>
        RequestCoreAsync(project, sessionId, null, duration, reviewedWorkingSet, cancellationToken);

    /// <summary>Requests an ordinary edit lease for a transport-authenticated subject and session.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.
    /// This path never authorizes takeover of a different editor's branch.</remarks>
    internal Task<FederationBranchEditLease> RequestOwnedAsync(
        McpDbContext project, string sessionId, string subjectId, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectId);
        return RequestCoreAsync(project, sessionId, subjectId, duration, null, cancellationToken);
    }

    /// <summary>Issues or returns an owned lease while keeping fence and owner checks in one branch gate.</summary>
    private async Task<FederationBranchEditLease> RequestCoreAsync(
        McpDbContext project, string sessionId, string? subjectId, TimeSpan duration, string? reviewedWorkingSet,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        var route = project.ProjectRoute ?? throw new ArgumentException("A bound Dolt project is required.", nameof(project));
        await using var gate = await EnterAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        var current = await ReadAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var sameOwner = current is not null && current.BelongsTo(sessionId, subjectId) &&
            (subjectId is null || current.OwnerSubjectId is not null);
        if (current is not null && current.ExpiresUtc > now)
        {
            if (!sameOwner)
                throw new FederationBranchEditException("branch_busy");

            return current;
        }

        var state = await ReadBranchStateAsync(project, cancellationToken).ConfigureAwait(false);
        if (current is not null && !sameOwner)
        {
            if (reviewedWorkingSet is null && (!current.Released || state.Dirty))
                throw new FederationBranchEditException("branch_busy");
            if (reviewedWorkingSet is not null && !string.Equals(reviewedWorkingSet, state.WorkingSet, StringComparison.Ordinal))
                throw new FederationBranchEditException("working_set_changed");
        }

        var lease = new FederationBranchEditLease(sessionId, checked((current?.Fence ?? 0) + 1), now + duration, state.WorkingSet)
        {
            OwnerSubjectId = subjectId,
        };
        await using var scope = scopes.CreateAsyncScope();
        await AppendAsync(OpenControl(scope), route.Scope, lease, now, "issue", null, null, cancellationToken).ConfigureAwait(false);
        return lease;
    }

    /// <summary>Observes the exact incumbent fence and native roots that an authorized reviewer can approve.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal async Task<(long Fence, FederationHistoryState State)> PreviewTakeoverAsync(
        McpDbContext project, CancellationToken cancellationToken)
    {
        var branch = project.ProjectRoute!.Scope;
        await using var gate = await EnterInventoryAsync(branch, cancellationToken).ConfigureAwait(false);
        var current = await ReadAsync(branch, cancellationToken).ConfigureAwait(false)
            ?? throw new FederationHistoryException("not_found");
        return (current.Fence, await ReadBranchStateAsync(project, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Transfers an expired or released fence only when the authorized review matches the live branch state.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.
    /// An admitted write drains before the review is compared. An exact replay returns the recorded lease.</remarks>
    internal async Task<FederationBranchEditLease> TakeoverOwnedAsync(McpDbContext project, string subjectId,
        FederationBranchTakeoverRequest request, TimeSpan duration, CancellationToken cancellationToken)
    {
        var branch = project.ProjectRoute!.Scope;
        await using var gate = await EnterAsync(branch, cancellationToken).ConfigureAwait(false);
        await using var scope = scopes.CreateAsyncScope();
        var control = OpenControl(scope);
        var prefix = KeyPrefix(branch);
        var operationId = request.RequestId.ToString("D");
        var review = JsonSerializer.Serialize(new[] { request.ExpectedHead, request.ExpectedWorkingSet, request.ExpectedStagedRoot });
        var existing = await control.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(row => row.SourceType == LeaseSource && row.AuditId.StartsWith(prefix) &&
                row.FederationOperationId == operationId, cancellationToken).ConfigureAwait(false);
        var newFence = request.ExpectedFence + 1;
        if (existing is not null)
        {
            var recorded = ReadReceipt(existing, prefix);
            if (existing.Action != TakeoverAction || recorded.Fence != newFence ||
                !recorded.BelongsTo(request.SessionId, subjectId) || !string.Equals(existing.CurrentSnapshotJson, review, StringComparison.Ordinal))
                throw new FederationBranchEditException("request_id_conflict");
            return recorded;
        }

        var current = await ReadAsync(branch, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (current is null || current.Fence != request.ExpectedFence)
            throw new FederationBranchEditException("lease_lost");
        if (current.ExpiresUtc > now)
            throw new FederationBranchEditException("branch_busy");

        var state = await ReadBranchStateAsync(project, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(request.ExpectedHead, state.Head, StringComparison.Ordinal))
            throw new FederationHistoryException("head_changed");
        if (!string.Equals(request.ExpectedWorkingSet, state.WorkingSet, StringComparison.Ordinal) ||
            !string.Equals(request.ExpectedStagedRoot, state.StagedRoot, StringComparison.Ordinal))
            throw new FederationHistoryException("working_set_changed");

        var lease = new FederationBranchEditLease(request.SessionId, newFence, now + duration, state.WorkingSet)
        {
            OwnerSubjectId = subjectId,
        };
        await AppendAsync(control, branch, lease, now, TakeoverAction, operationId, review, cancellationToken).ConfigureAwait(false);
        return lease;
    }

    /// <summary>Closes an exact subject-owned lease in the control ledger while leaving the branch untouched.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.
    /// An exact replay returns the original close time, including after a newer lease is issued.</remarks>
    internal async Task<DateTimeOffset> ReleaseOwnedAsync(FederationBranchScope branch, FederationBranchEditToken token,
        Guid requestId, CancellationToken cancellationToken)
    {
        if (token.Fence == long.MaxValue)
            throw new FederationBranchEditException("lease_lost");
        await using var gate = await EnterAsync(branch, cancellationToken).ConfigureAwait(false);
        await using var scope = scopes.CreateAsyncScope();
        var control = OpenControl(scope);
        var prefix = KeyPrefix(branch);
        var operationId = requestId.ToString("D");
        var existing = await control.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.SourceType == LeaseSource &&
                row.AuditId.StartsWith(prefix) && row.FederationOperationId == operationId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var releaseFence = checked(token.Fence + 1);
        if (existing is not null)
        {
            if (existing.Action != ReleaseAction || existing.AuditId != LeaseKey(branch, releaseFence) ||
                !string.Equals(existing.Actor, token.SessionId, StringComparison.Ordinal) ||
                existing.MetadataJson is not { } owner ||
                !string.Equals(JsonSerializer.Deserialize<string>(owner), token.SubjectId, StringComparison.Ordinal))
                throw new FederationBranchEditException("request_id_conflict");
            return existing.OccurredAtUtc;
        }

        var current = await ReadAsync(branch, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (current is null || current.Fence != token.Fence || current.ExpiresUtc <= now)
            throw new FederationBranchEditException("lease_lost");
        if (current.OwnerSubjectId is null || !current.BelongsTo(token.SessionId, token.SubjectId))
            throw new FederationBranchEditException("branch_busy");

        var released = current with { Fence = releaseFence, ExpiresUtc = DateTimeOffset.MinValue, Released = true };
        await AppendAsync(control, branch, released, now, ReleaseAction, operationId, null, cancellationToken).ConfigureAwait(false);
        return now;
    }

    /// <summary>Appends an issuance or release as the next permanent fence record.</summary>
    private static async Task AppendAsync(McpDbContext control, FederationBranchScope branch, FederationBranchEditLease lease,
        DateTimeOffset observed, string action, string? operationId, string? reviewedState, CancellationToken cancellationToken)
    {
        control.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = LeaseKey(branch, lease.Fence),
            WorkspaceId = branch.ProjectId.ToString("D"),
            EntityKind = nameof(FederationBranchEditLease),
            EntityKey = branch.Branch,
            Action = action,
            Actor = lease.OwnerSessionId,
            SourceType = LeaseSource,
            OccurredAtUtc = observed,
            RequestId = lease.ExpiresUtc.ToString("O", CultureInfo.InvariantCulture),
            CorrelationId = lease.WorkingSetFingerprint,
            MetadataJson = lease.OwnerSubjectId is { } subjectId ? JsonSerializer.Serialize(subjectId) : null,
            FederationOperationId = operationId,
            CurrentSnapshotJson = reviewedState,
        });
        await control.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates the sortable key for an exact branch fence.</summary>
    private static string LeaseKey(FederationBranchScope branch, long fence) =>
        KeyPrefix(branch) + fence.ToString("D19", CultureInfo.InvariantCulture);

    /// <summary>Reads both the working and staged roots while preserving the caller's connection ownership.</summary>
    private static async Task<FederationHistoryState> ReadBranchStateAsync(McpDbContext project, CancellationToken cancellationToken)
    {
        await project.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await FederationHistorySql.ReadStateAsync(project.Database.GetDbConnection(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await project.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Holds the shared gate after validating an edit token. The caller releases after transaction completion.</summary>
    public async Task<FileStream> AdmitAsync(
        FederationBranchScope branch, FederationBranchEditToken? token, CancellationToken cancellationToken = default)
    {
        var gate = await EnterAsync(branch, cancellationToken).ConfigureAwait(false);
        try
        {
            await ValidateAdmissionAsync(branch, token, cancellationToken).ConfigureAwait(false);
            return gate;
        }
        catch
        {
            await gate.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Checks the current durable token while the caller holds the exclusive branch gate.</summary>
    /// <remarks>2026-12-08: FR-MCP-189 ac-CommitRetryReturnsSameHash and ac-PreviewChangeRequiresReview.
    /// An exact historical replay can be resolved before admitting a new live mutation.</remarks>
    internal async Task ValidateAdmissionAsync(
        FederationBranchScope branch, FederationBranchEditToken? token, CancellationToken cancellationToken)
    {
        var lease = await ReadAsync(branch, cancellationToken).ConfigureAwait(false);
        if (lease is null || token is null || token.Fence != lease.Fence || lease.ExpiresUtc <= clock.GetUtcNow())
            throw new FederationBranchEditException("lease_lost");
        if (!lease.BelongsTo(token.SessionId, token.SubjectId))
            throw new FederationBranchEditException("branch_busy");
    }

/// <summary>Enters an ordinary branch gate and refuses writes while project maintenance is active.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// Check the persistent fence after obtaining the branch gate so maintenance can drain prior admissions.</remarks>
    internal async Task<FileStream> EnterAsync(FederationBranchScope branch, CancellationToken cancellationToken)
    {
        var gate = await EnterInventoryAsync(branch, cancellationToken).ConfigureAwait(false);
        try
        {
            if (ReadMaintenanceFence(branch) is not null)
                throw new FederationBranchEditException("maintenance_not_ready");

            return gate;
        }
        catch
        {
            await gate.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Serializes maintenance fence creation and release for a project on this owning host.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested. The reservation scope is outside normal branch grammar.</remarks>
    internal Task<FileStream> EnterMaintenanceCoordinatorAsync(FederationBranchScope project, CancellationToken cancellationToken) =>
        EnterInventoryAsync(project with { Branch = "maintenance/" }, cancellationToken);

    /// <summary>Serializes a hub's schema change and membership admission for one logical project.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    internal Task<FileStream> EnterHubContractCoordinatorAsync(Guid project, CancellationToken cancellationToken) =>
        EnterMaintenanceCoordinatorAsync(new(project, "/hub", "maintenance/"), cancellationToken);

    /// <summary>Reads the durable maintenance binding, or returns null when the host has no active fence.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested.
    /// An unreadable active fence is a failed admission. An empty or partially written fence also remains active.</remarks>
    internal string? ReadMaintenanceFence(FederationBranchScope project)
    {
        try
        {
            using var file = new FileStream(MaintenancePath(project), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Persists the exact maintenance binding while the caller owns the coordinator and inventory gates.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested. The fence survives shutdown and cannot replace an active attempt.</remarks>
    internal void WriteMaintenanceFence(FederationBranchScope project, string binding)
    {
        using var file = new FileStream(MaintenancePath(project), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        file.Write(Encoding.UTF8.GetBytes(binding));
        file.Flush(flushToDisk: true);
    }

    /// <summary>Releases the exact maintenance binding after the authorized operation reports a verified outcome.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested. The caller holds the project maintenance coordinator.</remarks>
    internal void ReleaseMaintenanceFence(FederationBranchScope project, string binding)
    {
        if (ReadMaintenanceFence(project) != binding)
            throw new FederationBranchEditException("maintenance_not_ready");

        File.Delete(MaintenancePath(project));
    }

    /// <summary>Identifies the durable fence in the owning project's existing branch control directory.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested.</remarks>
    private string MaintenancePath(FederationBranchScope project) =>
        Path.Combine(controlDirectory, KeyPrefix(project with { Branch = "maintenance/" })[3..^1] + ".fence");

    /// <summary>Acquires the owning host's exclusive handle for exact inventory observation or branch admission.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested. Inventory observation may occur during a maintenance fence.</remarks>
    internal async Task<FileStream> EnterInventoryAsync(FederationBranchScope branch, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(controlDirectory);
        var path = Path.Combine(controlDirectory, KeyPrefix(branch)[3..^1] + ".lock");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Builds a fixed ASCII key prefix for the exact branch scope.</summary>
    private static string KeyPrefix(FederationBranchScope branch)
    {
        var value = string.Join('\0', branch.ProjectId.ToString("D"), branch.NodeId, branch.Branch);
        return "bl:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..40] + ":";
    }

    /// <summary>Resolves the unversioned control store only.</summary>
    private static McpDbContext OpenControl(AsyncServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        if (db.ProjectRoute is not null || !db.Database.IsRelational())
            throw new InvalidOperationException("Branch leases require the durable unversioned control store.");

        return db;
    }
}
