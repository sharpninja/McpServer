using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>The operator's exact local maintenance target and reviewed inventory.</summary>
/// <remarks>2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested;
/// TR-MCP-FEDERATION-013, TEST-MCP-234. One request ID identifies the immutable attestation across retries.</remarks>
public sealed record FederationMaintenanceRequest(Guid ProjectId, Guid RequestId, Guid MaintenanceEpoch,
    string Operation, string TargetBinaryVersion, string TargetSchemaVersion, string? ExpandHead, string InventoryFingerprint,
    string? TargetBinarySha256 = null, Guid? HubEpoch = null, string? ContractMigrationId = null);

/// <summary>The complete local native ref and working-set observation, with enrollment and running binary identity.</summary>
/// <remarks>2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested.</remarks>
internal sealed record FederationMaintenanceInventory(Guid ProjectId, string NodeId, string BinaryVersion,
    string SchemaVersion, IReadOnlyList<FederationArchiveBranch> Branches, string Fingerprint);

/// <summary>Durable operator attestation of an exact native observation for one maintenance target.</summary>
/// <remarks>2026-12-13: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested; TEST-MCP-234.</remarks>
internal sealed record FederationMaintenanceAttestation(FederationMaintenanceRequest Request,
    FederationMaintenanceInventory Inventory, string Actor, DateTimeOffset AttestedUtc);

/// <summary>A verified local readiness check or the exact scope of a local blocker.</summary>
/// <remarks>2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested.</remarks>
internal sealed record FederationMaintenanceCheck(FederationMaintenanceAttestation? Attestation, string? BlockedBranch, string? Code);

/// <summary>Reads native readiness and writes immutable attestations to the host's unversioned control database.</summary>
/// <remarks>2026-12-13: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested;
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Checking this node never swaps binaries, applies schema or advances refs.</remarks>
internal sealed class FederationMaintenanceReadiness(
    FederationBranchEditLeaseStore leases, IServiceScopeFactory scopes, TimeProvider time)
{
    private const string Source = "FederationMaintenanceAttestation";
    private static readonly string s_binaryVersion = typeof(FederationMaintenanceReadiness).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("Missing federation service binary identity.");

    /// <summary>Reads every native branch under the normal owner gates and fingerprints the ordered capture.</summary>
    /// <param name="route">The authorized local project.</param>
    /// <param name="cancellationToken">Cancels the native observation.</param>
    /// <returns>The exact observation the operator attests.</returns>
    internal async Task<FederationMaintenanceInventory> ReadInventoryAsync(
        FederationProjectRoute route, CancellationToken cancellationToken)
    {
        var branches = await FederationBranchLifecycleService.InspectMaintenanceInventoryAsync(route, leases, cancellationToken)
            .ConfigureAwait(false);
        return CreateInventory(route, branches);
    }

    /// <summary>Fingerprints the exact ordered branch inventory and installed binary identity.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    private static FederationMaintenanceInventory CreateInventory(FederationProjectRoute route, IReadOnlyList<FederationArchiveBranch> branches)
    {
        var fingerprint = InventoryFingerprint(route.ProjectId, route.NodeId, s_binaryVersion, route.SchemaVersion, branches);
        return new(route.ProjectId, route.NodeId, s_binaryVersion, route.SchemaVersion, branches, fingerprint);
    }

    /// <summary>Recomputes the same exact inventory binding at the authenticated receiving boundary.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    internal static string InventoryFingerprint(Guid project, string node, string binary, string schema,
        IReadOnlyList<FederationArchiveBranch> branches) =>
        Fingerprint(new { ProjectId = project, NodeId = node, BinaryVersion = binary, SchemaVersion = schema, Branches = branches });

    /// <summary>Persists the reviewed inventory and target, or returns its exact previously persisted retry.</summary>
    /// <param name="route">The authorized local project.</param>
    /// <param name="request">The maintenance target and fingerprint observed by the operator.</param>
    /// <param name="actor">The authenticated local operator's subject.</param>
    /// <param name="cancellationToken">Cancels the check and durable append.</param>
    /// <returns>The immutable attestation or the readiness blocker.</returns>
    internal async Task<FederationMaintenanceCheck> AttestAsync(FederationProjectRoute route, FederationMaintenanceRequest request,
        string actor, CancellationToken cancellationToken)
    {
        Validate(route, request);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        await using var scope = scopes.CreateAsyncScope();
        var database = OpenControl(scope);
        var key = ReceiptKey(route, request.RequestId);
        var existing = await ReadReceiptAsync(database, key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
            return MatchRetry(existing, request, actor);

        var inventory = await ReadInventoryAsync(route, cancellationToken).ConfigureAwait(false);
        var blocker = await FindBlockerAsync(route, request, inventory, cancellationToken).ConfigureAwait(false);
        if (blocker is not null)
            return blocker;

        var receipt = new FederationMaintenanceAttestation(request, inventory, actor, time.GetUtcNow());
        var row = new DataAuditLogEntity
        {
            AuditId = key,
            WorkspaceId = route.ProjectId.ToString("D"),
            EntityKey = request.MaintenanceEpoch.ToString("D"),
            EntityKind = Source,
            SourceType = Source,
            Action = "attest",
            Actor = actor,
            CorrelationId = route.NodeId,
            RequestId = request.RequestId.ToString("D"),
            OccurredAtUtc = receipt.AttestedUtc,
            MetadataJson = JsonSerializer.Serialize(receipt),
        };
        database.DataAuditLogs.Add(row);
        try
        {
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new(receipt, null, null);
        }
        catch (DbUpdateException)
        {
            database.Entry(row).State = EntityState.Detached;
            existing = await ReadReceiptAsync(database, key, cancellationToken).ConfigureAwait(false);
            if (existing is null)
                throw;

            return MatchRetry(existing, request, actor);
        }
    }

    /// <summary>Requires a current clean observation, exact attestation and any applicable local expand ancestry.</summary>
    /// <param name="route">The authorized local project.</param>
    /// <param name="request">The same project, epoch, target and snapshot as were attested.</param>
    /// <param name="cancellationToken">Cancels the read-only local preflight.</param>
    /// <returns>The locally verified readiness evidence or the reason the operation is blocked.</returns>
    internal async Task<FederationMaintenanceCheck> PreflightAsync(FederationProjectRoute route, FederationMaintenanceRequest request,
        CancellationToken cancellationToken)
    {
        Validate(route, request);
        await using var scope = scopes.CreateAsyncScope();
        var receipt = await ReadReceiptAsync(OpenControl(scope), ReceiptKey(route, request.RequestId), cancellationToken)
            .ConfigureAwait(false);
        var current = await ReadInventoryAsync(route, cancellationToken).ConfigureAwait(false);
        var blocker = await FindBlockerAsync(route, request, current, cancellationToken).ConfigureAwait(false);
        if (blocker is not null)
            return blocker;

        return receipt?.Request == request && receipt.Inventory.Fingerprint == current.Fingerprint
            ? new(receipt, null, null)
            : Blocked();
    }

    /// <summary>Fences the exact attested inventory while the owner gates still protect its checked state.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
    /// ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
    internal async Task<FederationMaintenanceCheck> BeginAsync(FederationProjectRoute route,
        FederationMaintenanceRequest request, string actor, CancellationToken cancellationToken)
    {
        Validate(route, request);
        await using var coordinator = await leases.EnterMaintenanceCoordinatorAsync(route.Scope, cancellationToken)
            .ConfigureAwait(false);
        var binding = request.Operation == "contract" ? ContractFenceBinding(request) : Fingerprint(request);
        var active = leases.ReadMaintenanceFence(route.Scope);
        if (active is not null && active != binding)
            return Blocked();

        await using var scope = scopes.CreateAsyncScope();
        var receipt = await ReadReceiptAsync(OpenControl(scope), ReceiptKey(route, request.RequestId), cancellationToken)
            .ConfigureAwait(false);
        if (receipt is null || receipt.Request != request || !string.Equals(receipt.Actor, actor, StringComparison.Ordinal))
            return Blocked();

        return await FederationBranchLifecycleService.WithMaintenanceInventoryAsync(route, leases, async (branches, token) =>
        {
            var current = CreateInventory(route, branches);
            var blocker = await FindBlockerAsync(route, request, current, token, gatesHeld: true).ConfigureAwait(false);
            if (blocker is not null)
                return blocker;

            if (receipt.Inventory.Fingerprint != current.Fingerprint)
                return Blocked();

            if (active is null)
                leases.WriteMaintenanceFence(route.Scope, binding);

            return new FederationMaintenanceCheck(receipt, null, null);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Revalidates a previously operator-fenced inventory for the duration of its authenticated report.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013
    /// and TEST-MCP-234. A worker may report and refresh a receipt. It cannot create or release a fence.</remarks>
    internal async Task ReportActiveContractAsync(FederationProjectRoute route,
        Func<FederationMaintenanceAttestation, CancellationToken, Task> report, CancellationToken cancellationToken)
    {
        await using var coordinator = await leases.EnterMaintenanceCoordinatorAsync(route.Scope, cancellationToken)
            .ConfigureAwait(false);
        var active = leases.ReadMaintenanceFence(route.Scope);
        if (active is null || !active.StartsWith("contract.", StringComparison.Ordinal))
            return;

        var parts = active.Split('.');
        if (parts.Length != 3 || !Guid.TryParseExact(parts[1], "N", out var requestId))
            throw new FederationHistoryException("maintenance_not_ready");

        await using var scope = scopes.CreateAsyncScope();
        var receipt = await ReadReceiptAsync(OpenControl(scope), ReceiptKey(route, requestId), cancellationToken)
            .ConfigureAwait(false);
        if (receipt is null || ContractFenceBinding(receipt.Request) != active)
            throw new FederationHistoryException("maintenance_not_ready");

        var inventory = await ReadInventoryAsync(route, cancellationToken).ConfigureAwait(false);
        var blocker = await FindBlockerAsync(route, receipt.Request, inventory, cancellationToken).ConfigureAwait(false);
        if (blocker is not null)
            throw new FederationHistoryException("maintenance_not_ready");

        await report(receipt, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Releases only the exact locally held contract once the hub confirms its completed or aborted state.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013
    /// and TEST-MCP-234. Only the authenticated operator controller calls this method.</remarks>
    internal async Task<FederationMaintenanceCheck> ReleaseContractAsync(FederationProjectRoute route,
        FederationMaintenanceRequest request, string actor,
        Func<FederationMaintenanceAttestation, CancellationToken, Task<FederationContractEvidenceReceipt>> hub,
        CancellationToken cancellationToken)
    {
        Validate(route, request);
        if (request.Operation != "contract" || request.HubEpoch is not { } epoch || epoch == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.ContractMigrationId))
            return Blocked();

        await using var coordinator = await leases.EnterMaintenanceCoordinatorAsync(route.Scope, cancellationToken)
            .ConfigureAwait(false);
        await using var scope = scopes.CreateAsyncScope();
        var receipt = await ReadReceiptAsync(OpenControl(scope), ReceiptKey(route, request.RequestId), cancellationToken)
            .ConfigureAwait(false);
        if (receipt is null || receipt.Request != request || receipt.Actor != actor)
            return Blocked();

        var active = leases.ReadMaintenanceFence(route.Scope);
        var binding = ContractFenceBinding(request);
        if (active is not null && active != binding)
            return Blocked();

        var terminal = await hub(receipt, cancellationToken).ConfigureAwait(false);
        if (terminal.State is not ("completed" or "aborted"))
            return Blocked();
        if (active is not null)
            leases.ReleaseMaintenanceFence(route.Scope, binding);
        return new(receipt, null, null);
    }

    /// <summary>Identifies a persisted contract receipt without weakening the exact request binding.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    private static string ContractFenceBinding(FederationMaintenanceRequest request) =>
        $"contract.{request.RequestId:N}.{Fingerprint(request)}";

    /// <summary>Releases the exact replacement fence once the attested binary is actually running.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. An aborted or uncertain update retains its fence.</remarks>
    internal async Task<FederationMaintenanceCheck> CompleteBinaryAsync(FederationProjectRoute route,
        FederationMaintenanceRequest request, string actor, CancellationToken cancellationToken)
    {
        Validate(route, request);
        if (actor != route.OwnerSubjectId || !await MatchesRunningBinaryAsync(request, cancellationToken).ConfigureAwait(false))
            return Blocked();

        await using var coordinator = await leases.EnterMaintenanceCoordinatorAsync(route.Scope, cancellationToken)
            .ConfigureAwait(false);
        await using var scope = scopes.CreateAsyncScope();
        var database = OpenControl(scope);
        var receipt = await ReadReceiptAsync(database, ReceiptKey(route, request.RequestId), cancellationToken)
            .ConfigureAwait(false);
        if (receipt is null || receipt.Request != request || !string.Equals(receipt.Actor, actor, StringComparison.Ordinal))
            return Blocked();

        var active = leases.ReadMaintenanceFence(route.Scope);
        var binding = Fingerprint(request);
        if (active is not null && active != binding)
            return Blocked();

        // 2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
        // TR-MCP-FEDERATION-013 and TEST-MCP-234. Completion must survive a crash before fence release.
        var key = Fingerprint(new { Source = BinaryCompletionSource, route.ProjectId, route.NodeId, request.RequestId });
        var recorded = await database.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(row => row.AuditId == key && row.SourceType == BinaryCompletionSource, cancellationToken)
            .ConfigureAwait(false);
        if (recorded is null)
        {
            if (active != binding)
                return Blocked();

            database.DataAuditLogs.Add(new DataAuditLogEntity
            {
                AuditId = key,
                WorkspaceId = route.ProjectId.ToString("D"),
                EntityKey = request.MaintenanceEpoch.ToString("D"),
                EntityKind = BinaryCompletionSource,
                SourceType = BinaryCompletionSource,
                Action = "completed",
                Actor = actor,
                CorrelationId = route.NodeId,
                RequestId = request.RequestId.ToString("D"),
                OccurredAtUtc = time.GetUtcNow(),
                MetadataJson = JsonSerializer.Serialize(receipt),
            });
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (recorded.MetadataJson != JsonSerializer.Serialize(receipt))
        {
            return Blocked();
        }

        if (active is not null)
            leases.ReleaseMaintenanceFence(route.Scope, binding);

        return new(receipt, null, null);
    }

    /// <summary>Identifies append-only receipts for exact operator-confirmed binary transitions.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and TEST-MCP-234.</remarks>
    private const string BinaryCompletionSource = "FederationMaintenanceBinaryCompletion";

    /// <summary>Runs guarded catch-up under the maintenance coordinator using the current process's latest exact receipt.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. Attestations alone, stale binaries and active fences cannot authorize a merge.</remarks>
    internal async Task WithCompletedSchemaUpgradeAsync(FederationProjectRoute route,
        Func<FederationMaintenanceAttestation, CancellationToken, Task> catchUp, CancellationToken cancellationToken)
    {
        await using var coordinator = await leases.EnterMaintenanceCoordinatorAsync(route.Scope, cancellationToken)
            .ConfigureAwait(false);
        if (leases.ReadMaintenanceFence(route.Scope) is not null)
            return;

        await using var scope = scopes.CreateAsyncScope();
        var project = route.ProjectId.ToString("D");
        var completions = await OpenControl(scope).DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .Where(row => row.WorkspaceId == project && row.CorrelationId == route.NodeId && row.Actor == route.OwnerSubjectId &&
                row.SourceType == BinaryCompletionSource && row.Action == "completed")
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var rows = completions.OrderByDescending(row => row.OccurredAtUtc).Take(2).ToArray();
        if (rows.Length == 0 || rows.Length > 1 && rows[0].OccurredAtUtc == rows[1].OccurredAtUtc)
            return;

        var receipt = JsonSerializer.Deserialize<FederationMaintenanceAttestation>(rows[0].MetadataJson ?? "{}");
        if (receipt is null || receipt.Actor != route.OwnerSubjectId || receipt.Inventory.ProjectId != route.ProjectId ||
            receipt.Inventory.NodeId != route.NodeId || receipt.Request.ProjectId != route.ProjectId ||
            !FederationHistorySql.IsHash(receipt.Request.ExpandHead) ||
            !await MatchesRunningBinaryAsync(receipt.Request, cancellationToken).ConfigureAwait(false))
            return;

        await catchUp(receipt, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Verifies an exact binary replacement against the artifact currently executing this application.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and TEST-MCP-234.</remarks>
    private static async Task<bool> MatchesRunningBinaryAsync(FederationMaintenanceRequest request, CancellationToken cancellationToken)
    {
        if (request.Operation != "binary" || !string.Equals(s_binaryVersion, request.TargetBinaryVersion, StringComparison.Ordinal) ||
            request.TargetBinarySha256 is null || Environment.ProcessPath is not { } processPath)
            return false;

        await using var executable = File.OpenRead(processPath);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(executable, cancellationToken).ConfigureAwait(false));
        return string.Equals(hash, request.TargetBinarySha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Finds dirty native roots first, verifies exact reviewed inventory and checks every required native ancestor.</summary>
    private async Task<FederationMaintenanceCheck?> FindBlockerAsync(FederationProjectRoute route,
        FederationMaintenanceRequest request, FederationMaintenanceInventory inventory, CancellationToken cancellationToken,
        bool gatesHeld = false)
    {
        var dirty = inventory.Branches.FirstOrDefault(branch =>
            branch.WorkingRoot != branch.CommittedRoot || branch.StagedRoot != branch.CommittedRoot);
        if (dirty is not null)
            return Blocked(dirty.Branch);

        if (!string.Equals(inventory.Fingerprint, request.InventoryFingerprint, StringComparison.Ordinal))
            return Blocked();

        // 2026-12-13: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and TEST-MCP-234.
        // An ordinary same-schema binary replacement needs no schema commit. A schema upgrade must be pinned locally.
        if (request.ExpandHead is not { } expandHead)
            return string.Equals(request.TargetSchemaVersion, inventory.SchemaVersion, StringComparison.Ordinal) ? null : Blocked();

        await using var owner = route.CreateUntrackedContext();
        await owner.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var query = (MySqlCommand)owner.Database.GetDbConnection().CreateCommand();
        query.Parameters.AddWithValue("@expand", expandHead);
        var headPin = query.Parameters.AddWithValue("@head", "");
        query.CommandText = "SELECT commit_hash FROM dolt_commits WHERE commit_hash = @expand";
        if (await query.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not string resolved || resolved != expandHead)
            return Blocked();

        if (request.Operation == "contract")
        {
            query.CommandText = "SELECT DOLT_MERGE_BASE(@head, @expand)";
            foreach (var branch in inventory.Branches)
            {
                headPin.Value = branch.Head;
                if (await query.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not string ancestor || ancestor != expandHead)
                    return Blocked(branch.Branch);
            }
        }

        if (gatesHeld)
            return null;

        var current = await ReadInventoryAsync(route, cancellationToken).ConfigureAwait(false);
        return current.Fingerprint == inventory.Fingerprint ? null : Blocked();
    }

    /// <summary>Checks that all identities are present and that the operation has its required native expand pin.</summary>
    private static void Validate(FederationProjectRoute route, FederationMaintenanceRequest request)
    {
        if (route.ProjectId != request.ProjectId || request.RequestId == Guid.Empty || request.MaintenanceEpoch == Guid.Empty ||
            request.Operation is not ("binary" or "contract") ||
            !IsVersion(request.TargetBinaryVersion) || !IsVersion(request.TargetSchemaVersion) ||
            (request.Operation == "contract" || request.ExpandHead is not null) && !FederationHistorySql.IsHash(request.ExpandHead) ||
            request.InventoryFingerprint is not { Length: 64 } fingerprint || !fingerprint.All(Uri.IsHexDigit) ||
            request.TargetBinarySha256 is { } targetHash && (targetHash.Length != 64 || !targetHash.All(Uri.IsHexDigit)))
            throw new FederationHistoryException("invalid_request");
    }

    /// <summary>Recognizes an artifact or schema version identifier without accepting arbitrary payloads.</summary>
    private static bool IsVersion(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or '+');

    /// <summary>Returns the stable refusal with the first affected local branch when known.</summary>
    private static FederationMaintenanceCheck Blocked(string? branch = null) =>
        new(null, branch, "maintenance_not_ready");

    /// <summary>Replays an immutable attestation only for an exact retry by the same subject.</summary>
    private static FederationMaintenanceCheck MatchRetry(FederationMaintenanceAttestation receipt,
        FederationMaintenanceRequest request, string actor) =>
        receipt.Request == request && receipt.Actor == actor
            ? new(receipt, null, null)
            : throw new FederationHistoryException("request_id_conflict");

    /// <summary>Reads the host control database without a versioned branch or workspace filter.</summary>
    private static McpDbContext OpenControl(AsyncServiceScope scope)
    {
        var database = scope.ServiceProvider.GetRequiredService<McpDbContext>();
        if (database.ProjectRoute is not null || !database.Database.IsRelational())
            throw new InvalidOperationException("Federation maintenance requires the unversioned control store.");

        return database;
    }

    /// <summary>Reads by a domain-separated identity that includes project, node and request.</summary>
    private static string ReceiptKey(FederationProjectRoute route, Guid requestId) =>
        Fingerprint(new { Source, route.ProjectId, route.NodeId, RequestId = requestId });

    /// <summary>Uses ordered serialized field values to avoid ambiguous string or branch-name concatenation.</summary>
    private static string Fingerprint<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    /// <summary>Loads the immutable attestation by its exact local identity.</summary>
    private static async Task<FederationMaintenanceAttestation?> ReadReceiptAsync(
        McpDbContext database, string key, CancellationToken cancellationToken)
    {
        var row = await database.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(item => item.AuditId == key && item.SourceType == Source, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : JsonSerializer.Deserialize<FederationMaintenanceAttestation>(row.MetadataJson ?? "{}")
            ?? throw new FederationHistoryException("maintenance_not_ready");
    }
}