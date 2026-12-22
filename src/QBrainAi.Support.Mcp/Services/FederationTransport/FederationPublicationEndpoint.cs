using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Advances the public ref through the sole authenticated, expected-head publication path.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote/ac-ConcurrentPublishPreservesBothHistories,
/// FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, FR-MCP-185 ac-RevokedCredentialFailsFetchAndPublish,
/// TR-MCP-FEDERATION-005/008/012, TEST-MCP-226/229/233.
/// 2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, TR-MCP-FEDERATION-014 and TEST-MCP-235.
/// Allocate or reopen a private native slot for an exact ordinary merge without per-request setup.</remarks>
internal static class FederationPublicationEndpoint
{
    /// <summary>Registers the canonical public ref acceptance operation.</summary>
    internal static void Map(WebApplication app)
    {
        app.MapPost("qbrainai/federation/publication/prepare", PrepareAsync).WithMetadata(new FederationNodeEndpoint());
        app.MapPost("qbrainai/federation/publication/accept", AcceptAsync).WithMetadata(new FederationNodeEndpoint());
        app.MapPost("qbrainai/federation/publication/status", StatusAsync).WithMetadata(new FederationNodeEndpoint());
    }

    /// <summary>Reads proof for one exact publication without allocating upload work or moving any refs.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit and ac-PluginRecoveryControls,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229. An absent receipt leaves the outcome unconfirmed.</remarks>
    private static async Task<IResult> StatusAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore store, FederationBranchEditLeaseStore gates)
    {
        FederationPublicationRequest? request = null;
        var token = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            var query = context.Request.HasJsonContentType() ? await context.Request.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationPublicationLookup, token).ConfigureAwait(false) : null;
            if (query is null || query.ProjectId == Guid.Empty || query.RequestId == Guid.Empty ||
                !FederationBranchLifecycleService.IsOrdinaryBranch(query.Branch) || !FederationHistorySql.IsHash(query.CandidateHead))
                return Failure("invalid_request", null);

            request = new(query.ProjectId, query.Branch, query.RequestId, query.CandidateHead, "", Guid.Empty);
            await EnsureAuthorizedAsync(store, request, node, token).ConfigureAwait(false);
            await using var gate = await gates.EnterAsync(FederationHubPublicRepositories.Scope(query.ProjectId, query.Branch), token)
                .ConfigureAwait(false);
            var epoch = await store.GetCurrentHubEpochAsync(token).ConfigureAwait(false);
            var prepared = await store.ReadPreparedPublicationAsync(node.NodeId, query.ProjectId, query.Branch,
                query.RequestId, query.CandidateHead, token).ConfigureAwait(false);
            var receipt = prepared is not null && prepared.HubEpoch == epoch
                ? await store.ReadPublicationReceiptAsync(node.NodeId, prepared, token).ConfigureAwait(false)
                : null;
            var status = new FederationPublicationLookupResult(1, query.ProjectId, node.NodeId, query.Branch, query.RequestId,
                query.CandidateHead, epoch, receipt);
            return Results.Json(status, FederationPublicationJsonContext.Default.FederationPublicationLookupResult);
        }
        catch (FederationHistoryException exception)
        {
            return Failure(exception.Code, request);
        }
        catch (Exception exception) when (exception is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", null);
        }
        catch (Exception exception) when (exception is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", request);
        }
    }

    /// <summary>Returns the authorized request's isolated wire selector or exact durable acknowledgement.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008 and TEST-MCP-226/229.</remarks>
    private static async Task<IResult> PrepareAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore store, FederationHubPublicRepositories repositories,
        FederationNativeRemoteCatalog nativeRoutes, FederationBranchEditLeaseStore gates)
    {
        FederationPublicationRequest? request = null;
        var cancellationToken = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            var proposed = context.Request.HasJsonContentType() ? await context.Request.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationPublicationProposal, cancellationToken).ConfigureAwait(false) : null;
            if (proposed is null || proposed.ProjectId == Guid.Empty || proposed.RequestId == Guid.Empty ||
                !FederationBranchLifecycleService.IsOrdinaryBranch(proposed.Branch) || !FederationHistorySql.IsHash(proposed.CandidateHead))
                return Failure("invalid_request", null);

            request = new(proposed.ProjectId, proposed.Branch, proposed.RequestId, proposed.CandidateHead, "", Guid.Empty);
            if (proposed.FirstShare is { } firstShare)
            {
                if (proposed.Recovery is not null || proposed.Branch == "main" || firstShare.Fence <= 0 ||
                    !string.Equals(firstShare.Actor, node.OwnerSubjectId, StringComparison.Ordinal))
                    return Failure("unauthorized_project", request);

                return await PrepareFirstShareAsync(request, node, store, repositories, nativeRoutes, gates, cancellationToken)
                    .ConfigureAwait(false);
            }

            await EnsureAuthorizedAsync(store, request, node, cancellationToken).ConfigureAwait(false);
            await using var gate = await gates.EnterAsync(FederationHubPublicRepositories.Scope(proposed.ProjectId, proposed.Branch),
                cancellationToken).ConfigureAwait(false);
            var head = await repositories.ReadHeadAsync(proposed.ProjectId, proposed.Branch, cancellationToken).ConfigureAwait(false);
            var target = await store.ReadOrInitializeTargetAsync(proposed.ProjectId, proposed.Branch, head, cancellationToken)
                .ConfigureAwait(false);
            request = await store.ReadPreparedPublicationAsync(node.NodeId, proposed.ProjectId, proposed.Branch, proposed.RequestId,
                proposed.CandidateHead, cancellationToken).ConfigureAwait(false) ??
                request with { ExpectedPublishedHead = target.Head, HubEpoch = target.HubEpoch };
            if (proposed.Recovery is { } recovery)
            {
                if (recovery.HubEpoch == Guid.Empty || !FederationHistorySql.IsHash(recovery.ExpectedHead) ||
                    FederationPublicationIntent.CreateRecoveryRequestId(
                        new(proposed.ProjectId, node.NodeId, proposed.Branch), recovery.HubEpoch,
                        recovery.ExpectedHead, proposed.CandidateHead) != proposed.RequestId)
                    return Failure("invalid_request", request);
                if (recovery.HubEpoch != request.HubEpoch)
                    return Failure("hub_epoch_changed", request);
                if (recovery.ExpectedHead != request.ExpectedPublishedHead)
                    return Failure("head_changed", request);
            }

            if (request.HubEpoch != target.HubEpoch)
                return Failure("hub_epoch_changed", request);

            var receipt = await store.ReadPublicationReceiptAsync(node.NodeId, request, cancellationToken).ConfigureAwait(false);
            if (receipt is not null)
                return Results.Json(new FederationPreparedPublication(request, null, receipt),
                    FederationPublicationJsonContext.Default.FederationPreparedPublication);
            if (request.CandidateHead == target.Head || request.ExpectedPublishedHead != target.Head)
                return Failure("head_changed", request);

            if (nativeRoutes.TryResolveUpload(request.ProjectId, node.NodeId, request.RequestId, out var configured))
            {
                await store.PreparePublicationAsync(node.NodeId, request, target, cancellationToken, admitRefMove: false)
                    .ConfigureAwait(false);
                return Results.Json(new FederationPreparedPublication(request, configured!.Path, null),
                    FederationPublicationJsonContext.Default.FederationPreparedPublication);
            }

            if (!nativeRoutes.HasAutomaticUploadBackend(request.ProjectId))
                return Failure(proposed.Recovery is null ? "unauthorized_project" : "remote_unavailable", request);

            var key = new FederationNativeRemoteCatalog.UploadKey(request.ProjectId, node.NodeId, request.RequestId);
            await using var uploadGate = await gates.EnterAsync(key.Scope, cancellationToken).ConfigureAwait(false);
            await store.PreparePublicationAsync(node.NodeId, request, target, cancellationToken, admitRefMove: false)
                .ConfigureAwait(false);
            var upload = nativeRoutes.RegisterRecoveryUpload(node.NodeId, request);
            await repositories.PrepareRecoveryCandidateAsync(upload, request, cancellationToken).ConfigureAwait(false);
            upload.MarkRecoveryReady();
            return Results.Json(new FederationPreparedPublication(request, upload.Path, null),
                FederationPublicationJsonContext.Default.FederationPreparedPublication);
        }
        catch (FederationHistoryException exception)
        {
            return Failure(exception.Code, request);
        }
        catch (Exception exception) when (exception is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", request);
        }
        catch (Exception exception) when (exception is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", request);
        }
    }

    /// <summary>Prepares private upload for an explicitly admitted branch without creating its public ref.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
    /// The existing node control scope carries the signed-in owner decision and publish scope gates its use.</remarks>
    private static async Task<IResult> PrepareFirstShareAsync(FederationPublicationRequest proposal, FederationAuthenticatedNode node,
        FederationHubEnrollmentStore store, FederationHubPublicRepositories repositories,
        FederationNativeRemoteCatalog nativeRoutes, FederationBranchEditLeaseStore gates, CancellationToken token)
    {
        await EnsureFirstSharePeerAsync(store, proposal, node, token).ConfigureAwait(false);
        if (!nativeRoutes.HasAutomaticUploadBackend(proposal.ProjectId))
            return Failure("remote_unavailable", proposal);

        await using var branchGate = await gates.EnterAsync(FederationHubPublicRepositories.Scope(proposal.ProjectId, proposal.Branch),
            token).ConfigureAwait(false);
        var observed = await repositories.TryReadHeadAsync(proposal.ProjectId, proposal.Branch, token).ConfigureAwait(false);
        var prepared = await store.ReadPreparedPublicationAsync(node.NodeId, proposal.ProjectId, proposal.Branch,
            proposal.RequestId, proposal.CandidateHead, token).ConfigureAwait(false);
        if (prepared is not null)
        {
            if (prepared.HubEpoch != await store.GetCurrentHubEpochAsync(token).ConfigureAwait(false))
                return Failure("hub_epoch_changed", prepared);

            var receipt = await store.ReadPublicationReceiptAsync(node.NodeId, prepared, token).ConfigureAwait(false);
            if (receipt is null && observed == prepared.CandidateHead &&
                await store.HasFirstShareReservationAsync(node.NodeId, prepared, token).ConfigureAwait(false))
            {
                await store.ReadOrInitializeTargetAsync(prepared.ProjectId, prepared.Branch, observed, token).ConfigureAwait(false);
                receipt = await store.ReadPublicationReceiptAsync(node.NodeId, prepared, token).ConfigureAwait(false);
            }

            if (receipt is not null)
                return Results.Json(new FederationPreparedPublication(prepared, null, receipt),
                    FederationPublicationJsonContext.Default.FederationPreparedPublication);
            if (!await store.HasFirstShareReservationAsync(node.NodeId, prepared, token).ConfigureAwait(false))
                return Failure("unauthorized_project", prepared);
        }

        if (observed is not null)
            return Failure("head_changed", proposal);

        await using var mainGate = await gates.EnterAsync(FederationHubPublicRepositories.Scope(proposal.ProjectId, "main"), token)
            .ConfigureAwait(false);
        var main = await repositories.ReadHeadAsync(proposal.ProjectId, "main", token).ConfigureAwait(false);
        var request = prepared ?? await store.ReserveFirstShareAsync(proposal.ProjectId, proposal.Branch, node.NodeId,
            proposal.RequestId, proposal.CandidateHead, main, token).ConfigureAwait(false);
        var key = new FederationNativeRemoteCatalog.UploadKey(request.ProjectId, node.NodeId, request.RequestId);
        await using var uploadGate = await gates.EnterAsync(key.Scope, token).ConfigureAwait(false);
        var upload = nativeRoutes.RegisterRecoveryUpload(node.NodeId, request);
        await repositories.PrepareRecoveryCandidateAsync(upload, request, token, seedBranch: "main").ConfigureAwait(false);

        // 2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
        // A retry can reach acceptance directly only after the hub verifies the committed request-bound upload.
        string? uploadedHead = null;
        if (prepared is not null)
        {
            var source = repositories.ResolveRecoveryCandidate(upload);
            var stagedHead = await FederationHubCandidateValidator.ReadStagedUploadHeadAsync(source, token).ConfigureAwait(false);
            if (stagedHead == request.CandidateHead)
                uploadedHead = stagedHead;
            else if (stagedHead != request.ExpectedPublishedHead)
                return Failure("head_changed", request);
        }

        upload.MarkRecoveryReady();
        return Results.Json(new FederationPreparedPublication(request, upload.Path, null) { UploadedCandidateHead = uploadedHead },
            FederationPublicationJsonContext.Default.FederationPreparedPublication);
    }

    /// <summary>Requires both publish authority and the registered owner of the existing project subscription.</summary>
    private static async Task EnsureFirstSharePeerAsync(FederationHubEnrollmentStore store, FederationPublicationRequest request,
        FederationAuthenticatedNode node, CancellationToken token)
    {
        if (!FederationProjectAuthorization.HasPublishScope(request.ProjectId, node.Principal) ||
            !FederationProjectAuthorization.HasControlScope(request.ProjectId, node.Principal) ||
            !await store.HasBranchMembershipAsync(request.ProjectId, "main", node.NodeId, node.OwnerSubjectId, token)
                .ConfigureAwait(false))
            throw new FederationHistoryException("unauthorized_project");
    }

    /// <summary>Checks identity and the immutable request while holding the same public gate as enrollment.</summary>
    private static async Task<IResult> AcceptAsync(HttpContext context, FederationReferenceTokenAdmission admission,
        FederationHubEnrollmentStore store, FederationHubPublicRepositories repositories,
        FederationNativeRemoteCatalog nativeRoutes, FederationBranchEditLeaseStore gates,
        FederationHubCandidateValidator validator)
    {
        FederationPublicationRequest? request = null;
        var cancellationToken = context.RequestAborted;
        try
        {
            var node = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            if (!context.Request.HasJsonContentType())
                return Failure("invalid_request", null);

            request = await context.Request.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationPublicationRequest, cancellationToken).ConfigureAwait(false);
            if (request is null || !IsValid(request))
                return Failure("invalid_request", request);
            await EnsureAuthorizedAsync(store, request, node, cancellationToken, allowFirstShare: true).ConfigureAwait(false);

            var publicScope = FederationHubPublicRepositories.Scope(request.ProjectId, request.Branch);
            await using var publicGate = await gates.EnterAsync(publicScope, cancellationToken).ConfigureAwait(false);
            var firstShare = await store.HasFirstShareReservationAsync(node.NodeId, request, cancellationToken).ConfigureAwait(false);
            if (await store.GetCurrentHubEpochAsync(cancellationToken).ConfigureAwait(false) != request.HubEpoch)
                return Failure("hub_epoch_changed", request);
            var receipt = await store.ReadPublicationReceiptAsync(node.NodeId, request, cancellationToken).ConfigureAwait(false);
            if (receipt is not null)
                return Success(receipt);

            var head = await repositories.TryReadHeadAsync(request.ProjectId, request.Branch, cancellationToken).ConfigureAwait(false);
            if (head is null && !firstShare)
                return Failure("not_found", request);

            var target = await store.ReadOrInitializeTargetAsync(request.ProjectId, request.Branch,
                head ?? request.ExpectedPublishedHead, cancellationToken).ConfigureAwait(false);
            // Reconciliation may have finalized this request after a ref move and before its acknowledgement.
            receipt = await store.ReadPublicationReceiptAsync(node.NodeId, request, cancellationToken).ConfigureAwait(false);
            if (receipt is not null)
                return Success(receipt);
            if (target.HubEpoch != request.HubEpoch)
                return Failure("hub_epoch_changed", request);
            if (target.Head != request.ExpectedPublishedHead)
                return Failure("head_changed", request);

            var key = new FederationNativeRemoteCatalog.UploadKey(request.ProjectId, node.NodeId, request.RequestId);
            await using var uploadGate = await gates.EnterAsync(key.Scope, cancellationToken).ConfigureAwait(false);
            // First share prepares a request-bound dynamic selector even when this request has a legacy static slot.
            FederationNativeRemoteCatalog.Backend? upload = null;
            if (firstShare || !nativeRoutes.TryResolveUpload(request.ProjectId, node.NodeId, request.RequestId, out upload))
            {
                // Reopen the exact private slot previously prepared under this epoch and public head.
                if (!nativeRoutes.HasAutomaticUploadBackend(request.ProjectId) ||
                    !await store.HasActiveRecoveryUploadAsync(node.NodeId, request, cancellationToken).ConfigureAwait(false))
                    return Failure("unauthorized_project", request);

                upload = nativeRoutes.RegisterRecoveryUpload(node.NodeId, request);
            }

            var source = upload!.Recovery is null ? repositories.ResolveCandidate(key) : repositories.ResolveRecoveryCandidate(upload);
            await validator.VerifyAsync(source, request, node, cancellationToken).ConfigureAwait(false);
            await using var publicBranch = repositories.CreatePublicConnection(request.ProjectId, firstShare ? "main" : request.Branch);
            await publicBranch.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var importedCandidate = await validator.ImportAsync(publicBranch, source, request, cancellationToken).ConfigureAwait(false);
            await store.PreparePublicationAsync(node.NodeId, request, target, cancellationToken).ConfigureAwait(false);

            var currentNode = await admission.AuthenticateAsync(context).ConfigureAwait(false);
            await EnsureAuthorizedAsync(store, request, currentNode, cancellationToken, allowFirstShare: true).ConfigureAwait(false);
            if (node.NodeId != currentNode.NodeId || node.OwnerSubjectId != currentNode.OwnerSubjectId)
                return Failure("unauthorized_project", request);

            // Once the ref move is admitted, finish its durable acknowledgement even if the peer drops the response.
            if (firstShare)
            {
                await FederationDetachedRefTransfer.ScalarAsync(publicBranch, "CALL DOLT_BRANCH(@branch, @candidate)",
                    CancellationToken.None, ("@branch", request.Branch), ("@candidate", request.CandidateHead)).ConfigureAwait(false);
            }
            else
            {
                await validator.AdvanceAsync(publicBranch, request, CancellationToken.None).ConfigureAwait(false);
            }
            var observed = await repositories.ReadHeadAsync(request.ProjectId, request.Branch, CancellationToken.None)
                .ConfigureAwait(false);
            if (observed != request.CandidateHead)
                return Failure("remote_unavailable", request);
            await store.ReadOrInitializeTargetAsync(request.ProjectId, request.Branch, observed, CancellationToken.None)
                .ConfigureAwait(false);
            receipt = await store.ReadPublicationReceiptAsync(node.NodeId, request, CancellationToken.None).ConfigureAwait(false);
            return receipt is null ? Failure("remote_unavailable", request) : Success(receipt);
        }
        catch (FederationHistoryException exception)
        {
            return Failure(exception.Code, request);
        }
        catch (Exception exception) when (exception is JsonException or BadHttpRequestException)
        {
            return Failure("invalid_request", null);
        }
        catch (Exception exception) when (exception is DbException or DbUpdateException or TimeoutException or IOException)
        {
            return Failure("remote_unavailable", request);
        }
    }

    /// <summary>Requires the exact authorized owner and subscription for the requested project and branch.</summary>
    private static async Task EnsureAuthorizedAsync(FederationHubEnrollmentStore store, FederationPublicationRequest request,
        FederationAuthenticatedNode node, CancellationToken cancellationToken, bool allowFirstShare = false)
    {
        if (!FederationProjectAuthorization.HasPublishScope(request.ProjectId, node.Principal))
            throw new FederationHistoryException("unauthorized_project");
        if (await store.HasBranchMembershipAsync(request.ProjectId, request.Branch, node.NodeId, node.OwnerSubjectId,
                cancellationToken).ConfigureAwait(false))
            return;

        if (!allowFirstShare || request.Branch == "main" ||
            !await store.HasFirstShareReservationAsync(node.NodeId, request, cancellationToken).ConfigureAwait(false))
            throw new FederationHistoryException("unauthorized_project");

        await EnsureFirstSharePeerAsync(store, request, node, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the canonical UUIDs, exact branch name and native hashes.</summary>
    private static bool IsValid(FederationPublicationRequest request) =>
        request.ProjectId != Guid.Empty && request.RequestId != Guid.Empty && request.HubEpoch != Guid.Empty &&
        FederationBranchLifecycleService.IsOrdinaryBranch(request.Branch) &&
        FederationHistorySql.IsHash(request.ExpectedPublishedHead) && FederationHistorySql.IsHash(request.CandidateHead) &&
        request.CandidateHead != request.ExpectedPublishedHead;

    /// <summary>Returns the durable ref acknowledgement.</summary>
    private static IResult Success(FederationHubPublicationReceipt receipt) =>
        Results.Json(receipt, FederationPublicationJsonContext.Default.FederationHubPublicationReceipt);

    /// <summary>Returns only stable public error codes and request correlation fields.</summary>
    private static IResult Failure(string code, FederationPublicationRequest? request)
    {
        var status = code switch
        {
            "invalid_request" => StatusCodes.Status400BadRequest,
            "invalid_token" => StatusCodes.Status401Unauthorized,
            "unauthorized_project" => StatusCodes.Status403Forbidden,
            "not_found" => StatusCodes.Status404NotFound,
            "secret_detected" or "dependency_cycle" => StatusCodes.Status422UnprocessableEntity,
            "unsupported_capability" => StatusCodes.Status501NotImplemented,
            "identity_unavailable" or "remote_unavailable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Json(new FederationEnrollmentError(1, code, "Federation publication could not complete.",
            request?.RequestId, request?.ProjectId, request?.Branch, status == StatusCodes.Status503ServiceUnavailable, null),
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, statusCode: status);
    }
}

/// <summary>Identifies the exact unpublished native commit before allocating remote transport work.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008 and TEST-MCP-226/229.
/// 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006 and TEST-MCP-227.
/// Bind a recovery proposal to the exact restored epoch and head.</remarks>
internal sealed record FederationPublicationProposal(Guid ProjectId, string Branch, Guid RequestId, string CandidateHead,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FederationRestoredPublicationTarget? Recovery = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FederationFirstShareAuthorization? FirstShare = null);

/// <summary>Identifies the admitted signed-in owner and branch fence retained by the publishing node.</summary>
/// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
internal sealed record FederationFirstShareAuthorization(string Actor, long Fence);

/// <summary>Carries the exact restored public target proved by the node before attempting recovery.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
internal sealed record FederationRestoredPublicationTarget(Guid HubEpoch, string ExpectedHead);

/// <summary>Returns the immutable wire command, an authorized selector or the original published receipt.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008 and TEST-MCP-226/229.</remarks>
internal sealed record FederationPreparedPublication(FederationPublicationRequest Command, string? WirePath,
    FederationHubPublicationReceipt? Receipt, int ContractVersion = 1)
{
    /// <summary>Names the commit verified by the hub in the authenticated first share's private slot.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. Older clients still receive the selector.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UploadedCandidateHead { get; init; }
}

/// <summary>Identifies the exact authored candidate to inspect without preparing or submitting it.</summary>
/// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and TEST-MCP-229.</remarks>
internal sealed record FederationPublicationLookup(Guid ProjectId, string Branch, Guid RequestId, string CandidateHead);

/// <summary>Reports an exact current-epoch publication receipt when one is present.</summary>
/// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and TEST-MCP-229.</remarks>
internal sealed record FederationPublicationLookupResult(int ContractVersion, Guid ProjectId, string NodeId, string Branch,
    Guid RequestId, string CandidateHead, Guid HubEpoch, FederationHubPublicationReceipt? Receipt);

/// <summary>Serializes guarded publication requests and durable receipts.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FederationPublicationLookup))]
[JsonSerializable(typeof(FederationPublicationLookupResult))]
[JsonSerializable(typeof(FederationPublicationRequest))]
[JsonSerializable(typeof(FederationPublicationProposal))]
[JsonSerializable(typeof(FederationPreparedPublication))]
[JsonSerializable(typeof(FederationHubPublicationReceipt))]
internal sealed partial class FederationPublicationJsonContext : JsonSerializerContext;
