using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Authenticates a branch write against one session's explicitly issued fence.</summary>
/// <remarks>2026-12-06: FR-MCP-189 ac-ExpiredLeaseFenced; TR-MCP-FEDERATION-016; TEST-MCP-237.</remarks>
public sealed record FederationBranchEditToken(string SessionId, long Fence)
{
    /// <summary>The editing session header on an already authenticated local request.</summary>
    public const string SessionHeader = "X-Session-Id";

    /// <summary>The issued branch fence header for an authored mutation.</summary>
    public const string FenceHeader = "X-Federation-Lease-Fence";
}

/// <summary>The most recently issued durable branch edit lease.</summary>
public sealed record FederationBranchEditLease(
    string OwnerSessionId, long Fence, DateTimeOffset ExpiresUtc, string WorkingSetFingerprint);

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

        return new FederationBranchEditLease(row.Actor,
            long.Parse(row.AuditId.AsSpan(prefix.Length), CultureInfo.InvariantCulture),
            DateTimeOffset.ParseExact(row.RequestId!, "O", CultureInfo.InvariantCulture), row.CorrelationId!);
    }

    /// <summary>Issues the next fence after validating the current working-set fingerprint.</summary>
    /// <param name="project">The selected local Dolt branch.</param>
    /// <param name="sessionId">Authenticated, authorized editing session.</param>
    /// <param name="duration">Positive lease duration.</param>
    /// <param name="reviewedWorkingSet">Working root explicitly reviewed by an authorized takeover caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The durable lease or the active matching session's existing lease.</returns>
    public async Task<FederationBranchEditLease> RequestAsync(
        McpDbContext project, string sessionId, TimeSpan duration, string? reviewedWorkingSet = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        var route = project.ProjectRoute ?? throw new ArgumentException("A bound Dolt project is required.", nameof(project));
        await using var gate = await EnterAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        var current = await ReadAsync(route.Scope, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (current is not null && current.ExpiresUtc > now)
        {
            if (!string.Equals(current.OwnerSessionId, sessionId, StringComparison.Ordinal))
                throw new FederationBranchEditException("branch_busy");

            return current;
        }

        var root = await FederationProjectWriteJournal.ReadWorkingRootAsync(project, cancellationToken).ConfigureAwait(false);
        if (current is not null && !string.Equals(current.OwnerSessionId, sessionId, StringComparison.Ordinal))
        {
            if (reviewedWorkingSet is null)
                throw new FederationBranchEditException("branch_busy");
            if (!string.Equals(reviewedWorkingSet, root, StringComparison.Ordinal))
                throw new FederationBranchEditException("working_set_changed");
        }

        var lease = new FederationBranchEditLease(sessionId, checked((current?.Fence ?? 0) + 1), now + duration, root);
        var key = KeyPrefix(route.Scope) + lease.Fence.ToString("D19", CultureInfo.InvariantCulture);
        await using var scope = scopes.CreateAsyncScope();
        var control = OpenControl(scope);
        control.DataAuditLogs.Add(new DataAuditLogEntity
        {
            AuditId = key,
            WorkspaceId = route.ProjectId.ToString("D"),
            EntityKind = nameof(FederationBranchEditLease),
            EntityKey = route.Branch,
            Action = "issue",
            Actor = lease.OwnerSessionId,
            SourceType = LeaseSource,
            OccurredAtUtc = now,
            RequestId = lease.ExpiresUtc.ToString("O", CultureInfo.InvariantCulture),
            CorrelationId = lease.WorkingSetFingerprint,
        });
        await control.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return lease;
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
        if (!string.Equals(lease.OwnerSessionId, token.SessionId, StringComparison.Ordinal))
            throw new FederationBranchEditException("branch_busy");
    }

    /// <summary>Acquires the owning host's exclusive file handle for an exact project branch.</summary>
    internal async Task<FileStream> EnterAsync(FederationBranchScope branch, CancellationToken cancellationToken)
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
