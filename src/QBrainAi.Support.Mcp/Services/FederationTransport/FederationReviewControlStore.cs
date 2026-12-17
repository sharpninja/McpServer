using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Persists a head-bound conflict and its local operator inbox entries outside Dolt history.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.
/// The unique head-pair row is also the immediate inbox entry. Later notices are append-only and use no external sender.</remarks>
internal sealed class FederationReviewControlStore(IServiceScopeFactory scopes, TimeProvider clock)
{
    private const string Source = "FederationConflictReview";
    private const string Opened = "needs_review";
    private const string Pending = "archive_pending";
    private const string Resolved = "resolved";
    private const string WaitingSource = "FederationWaitingLocalWork";
    private const string Waiting = "waiting_local_work";
    private const string TargetVerified = "incoming_target_verified";

    /// <summary>Records the first verified archive for this exact owner and incoming head pair.</summary>
    internal async Task<FederationArchivedConflict> RecordAsync(FederationBranchScope scope, FederationArchivedConflict archived,
        CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var database = OpenControl(services);
        var key = Key(new { scope, archived.LocalHead, archived.IncomingHead });
        var original = await Rows(database, scope).SingleOrDefaultAsync(row => row.AuditId == key, cancellationToken)
            .ConfigureAwait(false);
        if (original is not null)
            return ReadArchive(original);
        _ = archived.ReadPins();

        var created = MakeRow(scope, archived.Id, key, Opened, clock.GetUtcNow());
        created.MetadataJson = JsonSerializer.Serialize(archived);
        return ReadArchive(await AppendOnceAsync(database, scope, created, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Reads the exact review for this scope and durably emits at most one repeat per hour at the same severity.</summary>
    internal Task<FederationReviewAge> ObserveAsync(FederationBranchScope scope, Guid reviewId, CancellationToken cancellationToken) =>
        ObserveNoticeAsync(scope, reviewId, Source, Opened, cancellationToken);

    /// <summary>Applies the common local notification cadence to a review or dirty-work wait.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    private async Task<FederationReviewAge> ObserveNoticeAsync(FederationBranchScope scope, Guid reviewId,
        string source, string opening, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var database = OpenControl(services);
        var id = reviewId.ToString("D");
        var rows = await Rows(database, scope, source).Where(row => row.RequestId == id)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var opened = rows.SingleOrDefault(row => row.Action == opening) ?? throw new FederationHistoryException("not_found");
        var now = clock.GetUtcNow();
        var age = CalculateAge(reviewId, opened.OccurredAtUtc, now, opening);
        if (rows.Any(row => row.Action == Resolved))
            return age with { Severity = Resolved };
        if (age.Severity != opening)
        {
            var last = rows.Where(row => row.Action == age.Severity)
                .OrderByDescending(row => row.OccurredAtUtc).FirstOrDefault();
            if (last is null || now - last.OccurredAtUtc >= TimeSpan.FromHours(1))
            {
                var key = source == Source
                    ? Key(new { scope, reviewId, age.Severity, Previous = last?.AuditId })
                    : Key(new { source, scope, reviewId, age.Severity, Previous = last?.AuditId });
                await AppendOnceAsync(database, scope, MakeRow(scope, reviewId, key, age.Severity, now, source), cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return age;
    }

    /// <summary>Refreshes warning and critical inbox entries for this node's open reviews even while the hub is offline.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal async Task ObserveProjectAsync(FederationProjectRoute project, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var database = OpenControl(services);
        var projectId = project.ProjectId.ToString("D");
        var open = await database.DataAuditLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.WorkspaceId == projectId && row.CorrelationId == project.NodeId &&
                ((row.SourceType == Source && row.Action == Opened) ||
                 (row.SourceType == WaitingSource && row.Action == Waiting)))
            .Select(row => new { Branch = row.EntityKey, ReviewId = row.RequestId, row.OccurredAtUtc, row.SourceType, row.Action })
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        foreach (var review in open.Where(review => now - review.OccurredAtUtc >= TimeSpan.FromMinutes(15)))
            await ObserveNoticeAsync(new(project.ProjectId, project.NodeId, review.Branch), Guid.Parse(review.ReviewId!),
                review.SourceType, review.Action, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Projects unresolved reviews for the authorized branch without changing the inbox or acknowledging synchronization.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal async Task<IReadOnlyList<FederationReviewAge>> ReadOpenAgesAsync(FederationBranchScope scope,
        CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var now = clock.GetUtcNow();
        var scoped = Rows(OpenControl(services), scope);
        var rows = await scoped.Where(row => row.Action == Opened &&
            !scoped.Any(closed => closed.Action == Resolved && closed.RequestId == row.RequestId))
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        return rows.OrderBy(row => row.OccurredAtUtc).ThenBy(row => row.RequestId, StringComparer.Ordinal)
            .Select(row => CalculateAge(Guid.Parse(row.RequestId!), row.OccurredAtUtc, now)).ToArray();
    }

    /// <summary>Projects a bounded age and its severity at the supplied observation time.</summary>
    private static FederationReviewAge CalculateAge(Guid id, DateTimeOffset opened, DateTimeOffset now, string opening = Opened)
    {
        var seconds = Math.Clamp((now - opened).TotalSeconds, 0, int.MaxValue);
        return new(id, Severity(seconds, opening), (int)seconds);
    }

    /// <summary>Finds the open dirty-work interval for the exact project, node and branch.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    private static IQueryable<DataAuditLogEntity> OpenWaiting(McpDbContext database, FederationBranchScope scope)
    {
        var rows = Rows(database, scope, WaitingSource);
        return rows.Where(row => row.Action == Waiting &&
            !rows.Any(closed => closed.Action == Resolved && closed.RequestId == row.RequestId));
    }

    /// <summary>Checks whether the exact target has already been fetched in the active waiting interval.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal async Task<bool> HasWaitingTargetAsync(FederationBranchScope scope, string head, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var database = OpenControl(services);
        var open = OpenWaiting(database, scope);
        return await Rows(database, scope, WaitingSource).AnyAsync(row => row.FederationOperationId == head &&
            (row.Action == Waiting || row.Action == TargetVerified) &&
            open.Any(wait => wait.RequestId == row.RequestId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records a verified remote target without resetting an existing dirty-work wait.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.
    /// Called by the node's single polling worker after an exact detached fetch.</remarks>
    internal async Task RecordWaitingAsync(FederationBranchScope scope, string verifiedHead, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var database = OpenControl(services);
        var open = await OpenWaiting(database, scope).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (open?.FederationOperationId == verifiedHead)
            return;

        var waitId = open is null ? Guid.NewGuid() : Guid.Parse(open.RequestId!);
        var action = open is null ? Waiting : TargetVerified;
        var key = Key(new { WaitingSource, scope, waitId, verifiedHead, action });
        var row = MakeRow(scope, waitId, key, action, clock.GetUtcNow(), WaitingSource);
        row.FederationOperationId = verifiedHead;
        await AppendOnceAsync(database, scope, row, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Closes the current interval after the worker independently observes that its local block cleared.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal async Task ClearWaitingAsync(FederationBranchScope scope, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var database = OpenControl(services);
        var open = await OpenWaiting(database, scope).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (open is null)
            return;

        var waitId = Guid.Parse(open.RequestId!);
        var key = Key(new { WaitingSource, scope, waitId, Resolved });
        await AppendOnceAsync(database, scope, MakeRow(scope, waitId, key, Resolved, clock.GetUtcNow(), WaitingSource),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the active dirty-work age for branch status without changing the inbox or either ref.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal async Task<FederationReviewAge?> ReadWaitingAgeAsync(FederationBranchScope scope, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var open = await OpenWaiting(OpenControl(services), scope).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return open is null ? null : CalculateAge(Guid.Parse(open.RequestId!), open.OccurredAtUtc, clock.GetUtcNow(), Waiting);
    }

    /// <summary>Durably records a refusal and its optional independently verified required schema release.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.
    /// 2026-12-15: Retains the exact worker generation for request-bound HTTP refusal.</remarks>
    internal async Task RecordIncompatibleSchemaAsync(FederationBranchScope scope, string local, string target, Guid epoch,
        FederationSchemaRelease? release, CancellationToken cancellationToken, long? desiredGeneration = null)
    {
        const string source = "FederationIncompatibleSchema";
        await using var services = scopes.CreateAsyncScope();
        var database = OpenControl(services);
        var key = Key(new { source, scope, local, target, epoch, release, desiredGeneration });
        var row = MakeRow(scope, epoch, key, "incompatible_schema", clock.GetUtcNow(), source);
        row.FederationOperationId = target;
        row.MetadataJson = JsonSerializer.Serialize(new IncompatibleSchemaSnapshot(local, release, desiredGeneration));
        await AppendOnceAsync(database, scope, row, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a retained diagnosis only for the current local head, published head and authenticated hub epoch.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TEST-MCP-229.
    /// 2026-12-15: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.
    /// A published observation from a legacy receipt without an epoch cannot authenticate a schema diagnosis.</remarks>
    internal async Task<FederationSchemaRelease?> ReadRequiredSchemaAsync(FederationBranchScope scope, string local,
        string? target, Guid? hubEpoch, CancellationToken cancellationToken)
    {
        if (target is null || hubEpoch is null || hubEpoch == Guid.Empty)
            return null;

        var epoch = hubEpoch.Value.ToString("D");
        await using var services = scopes.CreateAsyncScope();
        var rows = await Rows(OpenControl(services), scope, "FederationIncompatibleSchema")
            .Where(row => row.FederationOperationId == target && row.RequestId == epoch)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.OrderByDescending(row => row.OccurredAtUtc).ThenByDescending(row => row.AuditId, StringComparer.Ordinal)
            .Select(row => JsonSerializer.Deserialize<IncompatibleSchemaSnapshot>(row.MetadataJson ?? "{}"))
            .FirstOrDefault(item => item?.Local == local)?.Release;
    }

    /// <summary>Returns the first native schema refusal for exactly the authenticated demand's generation.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008/010, TEST-MCP-229.
    /// A legacy observation cannot supply an operation result because it carries no generation.</remarks>
    internal async Task<IncompatibleSyncRefusal?> ReadIncompatibleSyncAsync(FederationBranchScope scope, Guid hubEpoch,
        long desiredGeneration, CancellationToken cancellationToken)
    {
        var epoch = hubEpoch.ToString("D");
        await using var services = scopes.CreateAsyncScope();
        var rows = await Rows(OpenControl(services), scope, "FederationIncompatibleSchema")
            .Where(row => row.RequestId == epoch && row.FederationOperationId != null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows.OrderBy(row => row.OccurredAtUtc).ThenBy(row => row.AuditId, StringComparer.Ordinal))
        {
            var snapshot = JsonSerializer.Deserialize<IncompatibleSchemaSnapshot>(row.MetadataJson ?? "{}");
            if (snapshot is { DesiredGeneration: { } generation } && generation == desiredGeneration)
                return new(row.FederationOperationId!, snapshot.Release);
        }

        return null;
    }

    /// <summary>Exact native target and any trusted schema requirement for a retained refusal.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
    internal sealed record IncompatibleSyncRefusal(string Target, FederationSchemaRelease? Release);

    /// <summary>Binds the durable refusal to the observed owner head and worker generation.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
    private sealed record IncompatibleSchemaSnapshot(string Local, FederationSchemaRelease? Release, long? DesiredGeneration = null);

    /// <summary>Reads immutable native binding for an existing authenticated branch review.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal async Task<FederationArchivedConflict> GetArchiveAsync(FederationBranchScope scope, Guid reviewId,
        CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var id = reviewId.ToString("D");
        var row = await Rows(OpenControl(services), scope).SingleOrDefaultAsync(item => item.Action == Opened &&
            item.RequestId == id, cancellationToken).ConfigureAwait(false);
        return row is null ? throw new FederationHistoryException("not_found") : ReadArchive(row);
    }

    /// <summary>Appends the durable resolution only after the valid owning commit is independently observed.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal async Task RecordResolutionAsync(FederationBranchScope scope, Guid reviewId,
        FederationReviewResolutionReceipt receipt, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var key = Key(new { scope, reviewId, Action = Resolved });
        var row = MakeRow(scope, reviewId, key, Resolved, clock.GetUtcNow());
        row.Actor = receipt.Actor;
        row.MetadataJson = JsonSerializer.Serialize(receipt);

        var database = OpenControl(services);
        var original = await Rows(database, scope).SingleOrDefaultAsync(item => item.AuditId == key, cancellationToken)
            .ConfigureAwait(false);
        var retained = original ?? await AppendOnceAsync(database, scope, row, cancellationToken).ConfigureAwait(false);
        if (ReadResolution(retained) != receipt)
            throw new FederationHistoryException("request_id_conflict");
    }

    /// <summary>Reads the exact actor, choice and commit acknowledged by a completed review.</summary>
    private static FederationReviewResolutionReceipt ReadResolution(DataAuditLogEntity row) =>
        JsonSerializer.Deserialize<FederationReviewResolutionReceipt>(row.MetadataJson ?? "{}")
        ?? throw new FederationHistoryException("remote_unavailable");

    /// <summary>Returns review metadata and archived alternatives without publishing or advancing either ref.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007/010 and TEST-MCP-228.</remarks>
    internal async Task<IReadOnlyList<FederationReviewRecord>> ReadReviewsAsync(FederationBranchScope scope, Guid? reviewId,
        CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var records = Rows(OpenControl(services), scope).Where(row => row.Action != Pending);
        if (reviewId is { } id)
            records = records.Where(row => row.RequestId == id.ToString("D"));
        var rows = await records.OrderBy(row => row.OccurredAtUtc).ThenBy(row => row.AuditId)
            .ToArrayAsync(cancellationToken).ConfigureAwait(false);
        var latestNotice = rows.Where(row => row.Action != Resolved).ToLookup(row => row.RequestId, row => row.OccurredAtUtc);
        var resolved = rows.Where(row => row.Action == Resolved).ToDictionary(row => row.RequestId!, ReadResolution, StringComparer.Ordinal);

        return rows.Where(row => row.Action == Opened).Select(row =>
        {
            var review = ReadArchive(row);
            var age = CalculateAge(review.Id, row.OccurredAtUtc, clock.GetUtcNow());
            var resolution = resolved.GetValueOrDefault(row.RequestId!);
            return new FederationReviewRecord(review.Id, scope.ProjectId, scope.Branch, [review.BaseHead], review.LocalHead,
                review.IncomingHead, review.CandidateRef, review.ConflictRows ?? [],
                review.ConflictRows?.SelectMany(conflict => conflict.ReadCells()).ToArray() ?? [], review.SchemaConflicts ?? [],
                review.ValidationError is { } error ? [error] : [], row.OccurredAtUtc,
                latestNotice[row.RequestId].Max(), resolution?.Actor ?? row.Actor,
                resolution is null ? age.Severity : Resolved, age.AgeSeconds, resolution);
        }).ToArray();
    }

    /// <summary>Returns all persisted local inbox entries for the exact project, node and branch.</summary>
    internal async Task<IReadOnlyList<FederationReviewInboxEntry>> ReadInboxAsync(FederationBranchScope scope,
        CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var database = OpenControl(services);
        var rows = await Rows(database, scope).Where(row => row.Action != Pending)
            .Concat(Rows(database, scope, WaitingSource).Where(row => row.Action != TargetVerified))
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var opened = rows.Where(row => row.Action is Opened or Waiting)
            .ToDictionary(row => (row.SourceType, row.RequestId), row => row.OccurredAtUtc);
        return rows.OrderBy(row => row.OccurredAtUtc).ThenBy(row => row.AuditId, StringComparer.Ordinal)
            .Select(row =>
            {
                var id = Guid.Parse(row.RequestId!);
                var age = opened.TryGetValue((row.SourceType, row.RequestId), out var started)
                    ? CalculateAge(id, started, row.OccurredAtUtc).AgeSeconds : (int?)null;
                return new FederationReviewInboxEntry(id, row.Action, row.OccurredAtUtc, age);
            }).ToArray();
    }

    /// <summary>Reads a review receipt very narrowly by its captured head pair.</summary>
    internal async Task<FederationArchivedConflict?> FindAsync(FederationBranchScope scope, string localHead, string incomingHead,
        CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var key = Key(new { scope, LocalHead = localHead, IncomingHead = incomingHead });
        var row = await Rows(OpenControl(services), scope).SingleOrDefaultAsync(item => item.AuditId == key, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ReadArchive(row);
    }

    /// <summary>Reads a local archive reservation without exposing it in the operator inbox.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228. The same pins survive an interrupted hub transfer.</remarks>
    internal async Task<FederationPendingReview?> FindPendingAsync(FederationBranchScope scope, string localHead,
        string incomingHead, CancellationToken cancellationToken)
    {
        await using var services = scopes.CreateAsyncScope();
        var key = Key(new { scope, LocalHead = localHead, IncomingHead = incomingHead, Action = Pending });
        var row = await Rows(OpenControl(services), scope).SingleOrDefaultAsync(item => item.AuditId == key, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ReadPending(row);
    }

    /// <summary>Durably publishes the local private archive for sending without reporting that hub retention has succeeded.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal async Task<FederationPendingReview> RecordPendingAsync(FederationBranchScope scope, FederationArchivedConflict review,
        DirectoryInfo archive, CancellationToken cancellationToken)
    {
        _ = review.ReadPins();
        var key = Key(new { scope, review.LocalHead, review.IncomingHead, Action = Pending });
        await using var services = scopes.CreateAsyncScope();
        var row = MakeRow(scope, review.Id, key, Pending, clock.GetUtcNow());
        row.MetadataJson = JsonSerializer.Serialize(new FederationPendingReview(review, archive.FullName));
        return ReadPending(await AppendOnceAsync(OpenControl(services), scope, row, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Reads only the serialized binding and operation-owned filesystem location.</summary>
    private static FederationPendingReview ReadPending(DataAuditLogEntity row) =>
        JsonSerializer.Deserialize<FederationPendingReview>(row.MetadataJson ?? "{}")
            is { Review: not null, ArchivePath: { Length: > 0 } } pending
            ? pending : throw new FederationHistoryException("remote_unavailable");

    /// <summary>Idempotently appends a deterministic event, accepting a concurrent winner with the same event key.</summary>
    private static async Task<DataAuditLogEntity> AppendOnceAsync(McpDbContext database, FederationBranchScope scope,
        DataAuditLogEntity row, CancellationToken cancellationToken)
    {
        database.DataAuditLogs.Add(row);
        try
        {
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return row;
        }
        catch (DbUpdateException)
        {
            database.Entry(row).State = EntityState.Detached;
            var winner = await Rows(database, scope, row.SourceType).SingleOrDefaultAsync(item => item.AuditId == row.AuditId,
                cancellationToken).ConfigureAwait(false);
            if (winner is null)
                throw;

            return winner;
        }
    }

    /// <summary>Opens only the existing unversioned relational control database.</summary>
    private static McpDbContext OpenControl(AsyncServiceScope services)
    {
        var database = services.ServiceProvider.GetRequiredService<McpDbContext>();
        if (database.ProjectRoute is not null || !database.Database.IsRelational())
            throw new InvalidOperationException("Federation reviews require the unversioned control store.");

        return database;
    }

    /// <summary>Filters the ledger by the exact local review scope and source.</summary>
    private static IQueryable<DataAuditLogEntity> Rows(McpDbContext database, FederationBranchScope scope, string source = Source) =>
        database.DataAuditLogs.AsNoTracking().IgnoreQueryFilters().Where(row => row.SourceType == source &&
            row.WorkspaceId == scope.ProjectId.ToString("D") && row.CorrelationId == scope.NodeId && row.EntityKey == scope.Branch);

    /// <summary>Builds an immutable operator inbox event using the existing host control ledger.</summary>
    private static DataAuditLogEntity MakeRow(FederationBranchScope scope, Guid reviewId, string key, string severity,
        DateTimeOffset observed, string source = Source) => new()
        {
            AuditId = key,
            WorkspaceId = scope.ProjectId.ToString("D"),
            EntityKind = source,
            EntityKey = scope.Branch,
            SourceType = source,
            CorrelationId = scope.NodeId,
            RequestId = reviewId.ToString("D"),
            Action = severity,
            Actor = "federation",
            OccurredAtUtc = observed,
        };

    /// <summary>Deserializes the immutable native archive binding from the review's opening event.</summary>
    private static FederationArchivedConflict ReadArchive(DataAuditLogEntity row) =>
        JsonSerializer.Deserialize<FederationArchivedConflict>(row.MetadataJson ?? "{}") ??
        throw new FederationHistoryException("remote_unavailable");

    /// <summary>Computes the current severity from elapsed UTC time.</summary>
    private static string Severity(double seconds, string opening) => seconds switch
    {
        >= 86_400 => "critical",
        >= 900 => "warning",
        _ => opening,
    };

    /// <summary>Computes an event key independent of the control database's collation.</summary>
    private static string Key<T>(T key) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Source, key })));
}

/// <summary>Versioned review details returned to an authorized operator or local project reader.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
/// TR-MCP-FEDERATION-007/010 and TEST-MCP-228.</remarks>
internal sealed record FederationReviewRecord(Guid ReviewId, Guid ProjectId, string Branch, IReadOnlyList<string> BaseHeads,
    string LocalHead, string IncomingHead, string CandidateRef, IReadOnlyList<FederationReviewRow> ConflictingRows,
    IReadOnlyList<FederationReviewCell> ConflictingCells, IReadOnlyList<FederationReviewSchemaConflict> SchemaConflicts,
    IReadOnlyList<string> ValidationErrors,
    DateTimeOffset CreatedUtc, DateTimeOffset LastNotifiedUtc, string? Actor, string Severity, int AgeSeconds,
    FederationReviewResolutionReceipt? Resolution);

/// <summary>Retains the authorized exact-body decision and the validated commit created from both reviewed inputs.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed record FederationReviewResolutionReceipt(Guid RequestId, string LocalHead, string IncomingHead,
    string Choice, string Actor, string CommitHash);

/// <summary>Durable node-owned native pins awaiting the hub receipt.</summary>
/// <remarks>2026-12-13: TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
internal sealed record FederationPendingReview(FederationArchivedConflict Review, string ArchivePath);

/// <summary>Review age at the instant read by the local status and inbox workflows.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
internal sealed record FederationReviewAge(Guid Id, string Severity, int AgeSeconds);

/// <summary>Durable local notification for a single unresolved review and severity.</summary>
/// <remarks>2026-12-13: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
/// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228. Age is pinned at notification time.</remarks>
internal sealed record FederationReviewInboxEntry(Guid Id, string Severity, DateTimeOffset ObservedAt, int? AgeSeconds);
