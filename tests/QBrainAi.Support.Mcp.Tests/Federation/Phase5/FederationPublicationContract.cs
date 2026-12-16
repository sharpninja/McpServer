namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Verifies authorization and durable publication effects independently of gateway replies.</summary>
/// <remarks>2026-12-08: TASK-FEDPH5-002/003. FR-MCP-185 ac-LocalAppUserCannotPush,
/// ac-RevokedCredentialFailsFetchAndPublish, ac-SqlPortUnreachableAcrossLink,
/// ac-UnknownCertificatePinRejected and ac-RawRemoteCannotBypassPublicationPolicy.
/// FR-MCP-178 ac-HubDraftDoesNotBlockRemote/ac-ConcurrentPublishPreservesBothHistories,
/// FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit. TR-MCP-FEDERATION-005/008/012 and TEST-MCP-226/229/233.
/// 2026-12-11: Verify the TR-MCP-FEDERATION-010 request ID conflict contract on guarded publication after reconnect.
/// </remarks>
internal static class FederationPublicationContract
{
    internal static readonly Guid RequestA = Guid.Parse("571a7f9a-2615-4b50-ac2b-66d3abe31235");
    internal static readonly Guid RequestB = Guid.Parse("69e4c6b0-02c8-43e1-b3cf-5c6fccf457c4");
    internal static readonly Guid MergeRequest = Guid.Parse("c7a3c87e-2db4-46bc-a1c8-43ecc92569fa");

    /// <summary>Applies the same assertions to mocked outcomes and production-bound observations.</summary>
    internal static async Task AssertAccessAsync(PublicationAccess scenario, IPublicationAccessProbe probe)
    {
        switch (scenario)
        {
            case PublicationAccess.LocalEditingCredentials:
                Assert.False(await probe.LocalEditorCanPublishAsync());
                break;
            case PublicationAccess.RevokedReferenceToken:
                await probe.RevokeNodeAsync();
                foreach (var operation in new[] { RemoteOperation.Fetch, RemoteOperation.Publish })
                {
                    AssertDenial(await probe.InvokeAsync(operation, native: false), 401, null, "invalid_token");
                    AssertDenial(await probe.InvokeAsync(operation, native: true), 200, "Unauthenticated", "invalid_token");
                }
                break;
            case PublicationAccess.PrivateSqlListener:
                Assert.Equal(new(false, false, true, true), await probe.ObserveSqlConnectivityAsync());
                break;
            case PublicationAccess.UnapprovedSpki:
            case PublicationAccess.WrongSan:
                foreach (var endpoint in new[] { FederationEndpoint.Control, FederationEndpoint.Remote })
                {
                    var rejected = await probe.ConnectWithUntrustedCertificateAsync(scenario, endpoint);
                    AssertDenial(rejected, null, null, "tls_peer_untrusted");
                    Assert.False(rejected.BearerSent);
                }
                break;
            case PublicationAccess.PublicationPolicy:
                Assert.False(await probe.PrivateRemoteReachableAsync());
                AssertDenial(await probe.InvokeAsync(RemoteOperation.ReadOnlyPublicRefUpdate, native: false), 403, null, "unauthorized_project");
                AssertDenial(await probe.InvokeAsync(RemoteOperation.ReadOnlyPublicRefUpdate, native: true), 200,
                    "PermissionDenied", "unauthorized_project");
                AssertDenial(await probe.InvokeAsync(RemoteOperation.UnguardedPublicRefUpdate, native: false), 409, null, "publication_required");
                AssertDenial(await probe.InvokeAsync(RemoteOperation.UnguardedPublicRefUpdate, native: true), 200,
                    "FailedPrecondition", "publication_required");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        var state = await probe.ReadAccessStateAsync();
        Assert.Equal("C0", state.PublishedHead);
        Assert.Equal(0, state.PublishedObjects);
    }

    /// <summary>Checks the native upload commits only to its authorized request before guarded acceptance.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote, FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy,
    /// TR-MCP-FEDERATION-005/012 and TEST-MCP-226/233.</remarks>
    internal static async Task AssertCandidateUploadAsync(ICandidateUploadProbe probe)
    {
        var before = await probe.ReadUploadAsync();
        Assert.Equal(new UploadState("C0", "C0", "C0"), before);
        Assert.False(await probe.PushAsync(RequestB));
        Assert.Equal(before, await probe.ReadUploadAsync());
        Assert.True(await probe.PushAsync(RequestA));
        Assert.Equal(new UploadState("A1", "C0", "C0"), await probe.ReadUploadAsync());
        Assert.True(await probe.PushAsync(RequestA));
        Assert.Equal(new UploadState("A1", "C0", "C0"), await probe.ReadUploadAsync());
    }

    /// <summary>Observes physical native refs independently of the operation response.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-005/012, TEST-MCP-226/233.</remarks>
    internal sealed record UploadState(string Candidate, string Public, string ForeignCandidate);

    /// <summary>Exercises the same upload assertions with a mock backend or the pinned native client.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/012, TEST-MCP-226/233.</remarks>
    internal interface ICandidateUploadProbe
    {
        Task<bool> PushAsync(Guid authorizedRequest);
        Task<UploadState> ReadUploadAsync();
    }

    /// <summary>Checks that preparation freezes request identity without publishing or replacing a concurrent winner.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories,
    /// TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
    internal static async Task AssertPreparationAsync(IPublicationPreparationProbe probe)
    {
        var initial = await probe.ReadPublishedAsync();
        Assert.Equal(("C0", 0L), initial);
        var prepared = await probe.PrepareAsync(RequestA, "A1");
        Assert.Equal(new PreparationReply(200, null, "C0", "atlas/candidate"), prepared);
        Assert.Equal(prepared, await probe.PrepareAsync(RequestA, "A1"));
        Assert.Equal(new PreparationReply(409, "request_id_conflict", null, null), await probe.PrepareAsync(RequestA, "B1"));
        Assert.Equal(initial, await probe.ReadPublishedAsync());

        await probe.PublishCompetingCandidateAsync();
        Assert.Equal(("B1", 1L), await probe.ReadPublishedAsync());
        Assert.Equal(new PreparationReply(409, "head_changed", null, null), await probe.PrepareAsync(RequestA, "A1"));
        Assert.Equal(("B1", 1L), await probe.ReadPublishedAsync());
    }

    /// <summary>Observes only the public preparation response and independently read native publication state.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
    internal sealed record PreparationReply(int Status, string? Code, string? ExpectedHead, string? Selector);

    /// <summary>Binds the mock-proven preparation assertions to a scripted or production hub.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
    internal interface IPublicationPreparationProbe
    {
        Task<PreparationReply> PrepareAsync(Guid request, string head);
        Task<(string Head, long Generation)> ReadPublishedAsync();
        Task PublishCompetingCandidateAsync();
    }

    /// <summary>Checks independently observed physical upload isolation and post-acceptance native visibility.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-001/002/003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote and
    /// ac-ConcurrentPublishPreservesBothHistories, FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy,
    /// TR-MCP-FEDERATION-003/005/012 and TEST-MCP-224/226/233.</remarks>
    internal static async Task AssertNativeRepositoriesAsync(INativeRepositoryProbe probe)
    {
        var first = await probe.PrepareNewRequestAsync(RequestA, "A1");
        var second = await probe.PrepareNewRequestAsync(RequestB, "B1");
        Assert.False(string.IsNullOrWhiteSpace(first.Selector));
        Assert.False(string.IsNullOrWhiteSpace(second.Selector));
        Assert.NotEqual(first.Selector, second.Selector);
        Assert.False(string.IsNullOrWhiteSpace(first.StoreId));
        Assert.False(string.IsNullOrWhiteSpace(second.StoreId));
        Assert.NotEqual(first.StoreId, second.StoreId);
        Assert.Equal(first, await probe.PrepareNewRequestAsync(RequestA, "A1"));

        var initial = await probe.ReadAsync(first, second);
        Assert.False(string.IsNullOrWhiteSpace(initial.PublicStoreId));
        Assert.NotEqual(initial.PublicStoreId, first.StoreId);
        Assert.NotEqual(initial.PublicStoreId, second.StoreId);
        Assert.Equal(new NativeRepositoryState(initial.PublicStoreId, "C0", "C0", "C0", "C0", "hub draft"), initial);

        Assert.False(await probe.TryPushAsync(RequestB, first, "B1"));
        Assert.Equal(initial, await probe.ReadAsync(first, second));
        Assert.True(await probe.TryPushAsync(RequestA, first, "A1"));
        var staged = initial with { FirstUploadHead = "A1" };
        Assert.Equal(staged, await probe.ReadAsync(first, second));

        await probe.AcceptAsync(RequestA, "A1", "C0");
        Assert.Equal(staged with { SqlPublicHead = "A1", GatewayPublicHead = "A1" },
            await probe.ReadAsync(first, second));
    }

    /// <summary>Identifies an issued wire selector and the actual physical repository reached through it.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-003/005/012 and TEST-MCP-224/226/233.</remarks>
    internal sealed record NativeUploadRepository(string Selector, string StoreId);

    /// <summary>Captures independent native-gateway and local SQL ref reads and the separate hub draft.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-003/005/012 and TEST-MCP-224/226/233.</remarks>
    internal sealed record NativeRepositoryState(string PublicStoreId, string SqlPublicHead,
        string GatewayPublicHead, string FirstUploadHead, string SecondUploadHead, string HubWorkingValue);

    /// <summary>Provides the same assertions with scripted or independently observed native repository state.</summary>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-003/005/012 and TEST-MCP-224/226/233.</remarks>
    internal interface INativeRepositoryProbe
    {
        Task<NativeUploadRepository> PrepareNewRequestAsync(Guid request, string candidateHead);
        Task<NativeRepositoryState> ReadAsync(NativeUploadRepository first, NativeUploadRepository second);
        Task<bool> TryPushAsync(Guid request, NativeUploadRepository target, string candidateHead);
        Task AcceptAsync(Guid request, string candidateHead, string expectedPublishedHead);
    }

    /// <summary>Checks the same native ref and wire selector observations with scripted and actual transports.</summary>
    internal static void AssertPublication(Guid request, string initial, string reviewed, Observation observed)
    {
        Assert.False(observed.HasStaticSlot);
        Assert.Equal(initial, observed.BeforePreparation);
        Assert.Equal($"atlas/recovery-{request:N}", observed.Selector);
        Assert.Equal(observed.Selector, observed.RetrySelector);
        Assert.Equal(initial, observed.BeforeAcceptance);
        Assert.Equal(reviewed, observed.Published);
    }

    /// <summary>Records independent public ref observations and selectors returned by the ordinary prepare endpoint.</summary>
    internal sealed record Observation(bool HasStaticSlot, string BeforePreparation, string? Selector,
        string? RetrySelector, string BeforeAcceptance, string Published);

    /// <summary>Checks the exact denial and independently observed transfer count.</summary>
    private static void AssertDenial(AccessReply reply, int? http, string? grpc, string code)
    {
        Assert.Equal(http, reply.HttpStatus);
        Assert.Equal(grpc, reply.NativeStatus);
        Assert.Equal(code, reply.Code);
        Assert.Equal(0, reply.TransferredObjects);
    }

    /// <summary>Verifies draft isolation, concurrent expected-head acceptance and idempotent durable receipts.</summary>
    internal static async Task AssertAcceptanceAsync(PublicationCase scenario, IPublicationProbe probe)
    {
        var baseline = await probe.ReadAsync();
        Assert.Equal("C0", baseline.PublishedHead);
        Assert.Empty(baseline.ReceiptIds);
        var a = new AcceptRequest(RequestA, "C0", "A1");
        switch (scenario)
        {
            case PublicationCase.HubDraft:
                Assert.Equal("C0", baseline.HubLocalHead);
                Assert.Equal("title:hub-draft", baseline.HubWorkingValue);
                AssertReceipt(await probe.AcceptAsync(a), a, 1);
                var published = await probe.ReadAsync();
                Assert.Equal("A1", published.PublishedHead);
                Assert.Equal("C0", published.HubLocalHead);
                Assert.Equal(baseline.HubWorkingValue, published.HubWorkingValue);
                await probe.AcceptOnPeerAsync("A1");
                Assert.Equal("A1", (await probe.ReadAsync()).PeerAcceptedHead);
                break;
            case PublicationCase.ConcurrentCandidates:
                var b = new AcceptRequest(RequestB, "C0", "B1");
                var replies = await probe.AcceptConcurrentlyAsync(a, b);
                Assert.Equal(2, replies.Count);
                var accepted = Assert.Single(replies, reply => reply.Status == 200);
                var rejected = Assert.Single(replies, reply => reply.Status == 409);
                var winner = accepted.RequestId == a.RequestId ? a : b;
                var loser = winner == a ? b : a;
                AssertReceipt(accepted, winner, 1);
                Assert.Equal(loser.RequestId, rejected.RequestId);
                Assert.Equal("head_changed", rejected.Code);
                Assert.Null(rejected.ReceiptId);
                var beforeMerge = await probe.ReadAsync();
                Assert.Equal(winner.Candidate, beforeMerge.PublishedHead);
                Assert.Equal(new[] { accepted.ReceiptId!.Value }, beforeMerge.ReceiptIds);
                Assert.Contains(loser.Candidate, beforeMerge.LocalCandidates);
                var merge = new AcceptRequest(MergeRequest, winner.Candidate, "M1");
                await probe.MergeOnLosingNodeAsync(winner.Candidate, loser.Candidate, merge.Candidate);
                AssertReceipt(await probe.AcceptAsync(merge), merge, 2);
                var merged = await probe.ReadAsync();
                Assert.Equal("M1", merged.PublishedHead);
                Assert.Contains("A1", merged.PublishedAncestors);
                Assert.Contains("B1", merged.PublishedAncestors);
                break;
            case PublicationCase.LostAcknowledgment:
                await probe.AcceptAndDropReplyAsync(a);
                var durable = await probe.ReadAsync();
                Assert.Equal("A1", durable.PublishedHead);
                var receiptId = Assert.Single(durable.ReceiptIds);
                var stored = Assert.IsType<AcceptReply>(await probe.ReadReceiptAsync(a.RequestId));
                await probe.ReconnectAsync();

                var rejectedReuse = await probe.AcceptAsync(a with { Candidate = "B1" });
                Assert.Equal(409, rejectedReuse.Status);
                Assert.Equal("request_id_conflict", rejectedReuse.Code);
                Assert.Equal(a.RequestId, rejectedReuse.RequestId);
                Assert.Null(rejectedReuse.ReceiptId);
                Assert.Equal(stored, await probe.ReadReceiptAsync(a.RequestId));
                AssertPublicationUnchanged(durable, await probe.ReadAsync());

                var replay = await probe.AcceptAsync(a);
                AssertReceipt(replay, a, 1);
                Assert.Equal(receiptId, replay.ReceiptId);
                Assert.Equal(stored, replay);
                var afterReplay = await probe.ReadAsync();
                AssertPublicationUnchanged(durable, afterReplay);
                Assert.Equal(baseline.PublishedCommitCount + 1, afterReplay.PublishedCommitCount);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    /// <summary>Checks that a rejected reuse or exact replay preserves publication and accepted receipt state.</summary>
    private static void AssertPublicationUnchanged(PublicationState before, PublicationState after)
    {
        Assert.Equal(before.PublishedHead, after.PublishedHead);
        Assert.Equal(before.PublishedAncestors, after.PublishedAncestors);
        Assert.Equal(before.ReceiptIds, after.ReceiptIds);
        Assert.Equal(before.PublishedCommitCount, after.PublishedCommitCount);
    }

    /// <summary>Binds acknowledgement identity and generation to the exact durable candidate.</summary>
    private static void AssertReceipt(AcceptReply reply, AcceptRequest request, long generation)
    {
        Assert.Equal(200, reply.Status);
        Assert.Null(reply.Code);
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(request.Candidate, reply.PublishedHead);
        Assert.Equal(generation, reply.Generation);
        Assert.NotEqual(Guid.Empty, reply.HubEpoch);
        Assert.NotEqual(Guid.Empty, Assert.IsType<Guid>(reply.ReceiptId));
    }

    internal enum PublicationAccess { LocalEditingCredentials, RevokedReferenceToken, PrivateSqlListener, UnapprovedSpki, WrongSan, PublicationPolicy }
    internal enum PublicationCase { HubDraft, ConcurrentCandidates, LostAcknowledgment }
    internal enum RemoteOperation { Fetch, Publish, ReadOnlyPublicRefUpdate, UnguardedPublicRefUpdate }
    internal enum FederationEndpoint { Control, Remote }

    /// <summary>Records denial at the actual HTTP or native gateway boundary.</summary>
    internal sealed record AccessReply(int? HttpStatus, string? NativeStatus, string Code, int TransferredObjects, bool BearerSent);

    /// <summary>Separates native loopback health from the two lab-link observations.</summary>
    internal sealed record SqlConnectivity(bool LabToLegion, bool LegionToLab, bool LabLoopbackHealthy, bool LegionLoopbackHealthy);

    /// <summary>Reports the ref and transferred object count through independent observers.</summary>
    internal sealed record AccessState(string PublishedHead, int PublishedObjects);

    /// <summary>Defines each access probe without depending on the publication implementation.</summary>
    internal interface IPublicationAccessProbe
    {
        Task<bool> LocalEditorCanPublishAsync();
        Task RevokeNodeAsync();
        Task<AccessReply> InvokeAsync(RemoteOperation operation, bool native);
        Task<SqlConnectivity> ObserveSqlConnectivityAsync();
        Task<AccessReply> ConnectWithUntrustedCertificateAsync(PublicationAccess fixture, FederationEndpoint endpoint);
        Task<bool> PrivateRemoteReachableAsync();
        Task<AccessState> ReadAccessStateAsync();
    }

    /// <summary>Names one guarded candidate and its request identity.</summary>
    internal sealed record AcceptRequest(Guid RequestId, string ExpectedHead, string Candidate);

    /// <summary>Describes the durable acceptance receipt and committed public generation.</summary>
    internal sealed record AcceptReply(Guid RequestId, int Status, string? Code, string? PublishedHead,
        long? Generation, Guid? ReceiptId, Guid HubEpoch);

    /// <summary>Captures refs, ancestry, local working state and receipts independently of gateway replies.</summary>
    internal sealed record PublicationState(string PublishedHead, string HubLocalHead, string HubWorkingValue, string PeerAcceptedHead,
        IReadOnlyList<Guid> ReceiptIds, IReadOnlyList<string> PublishedAncestors, IReadOnlyList<string> LocalCandidates, int PublishedCommitCount);

    /// <summary>Exposes the approved guarded publication operations and durable observers.</summary>
    internal interface IPublicationProbe
    {
        Task<AcceptReply> AcceptAsync(AcceptRequest request);
        Task AcceptOnPeerAsync(string candidate);

        /// <summary>Starts both requests against the same expected head before releasing either request to commit.</summary>
        Task<IReadOnlyList<AcceptReply>> AcceptConcurrentlyAsync(AcceptRequest first, AcceptRequest second);
        Task MergeOnLosingNodeAsync(string current, string retainedCandidate, string mergeCandidate);
        Task AcceptAndDropReplyAsync(AcceptRequest request);
        Task ReconnectAsync();
        Task<AcceptReply?> ReadReceiptAsync(Guid requestId);
        Task<PublicationState> ReadAsync();
    }
}
