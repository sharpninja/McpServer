using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationPublicationContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Proves authorization, ref isolation, concurrent publication and acknowledgement assertions using scripted evidence.</summary>
/// <remarks>2026-12-08: TASK-FEDPH5-002/003, TR-MCP-FEDERATION-005/008/012 and TEST-MCP-226/229/233.
/// 2026-12-11: Reject changed-payload reuse under TR-MCP-FEDERATION-010 and preserve the original acceptance receipt.
/// </remarks>
public sealed class FederationPublicationTests
{
    /// <summary>Checks both remote transports, local permission boundaries and certificate rejection.</summary>
    [Theory]
    [InlineData(nameof(PublicationAccess.LocalEditingCredentials))]
    [InlineData(nameof(PublicationAccess.RevokedReferenceToken))]
    [InlineData(nameof(PublicationAccess.PrivateSqlListener))]
    [InlineData(nameof(PublicationAccess.UnapprovedSpki))]
    [InlineData(nameof(PublicationAccess.WrongSan))]
    [InlineData(nameof(PublicationAccess.PublicationPolicy))]
    public Task ScriptedAccessSatisfiesContract(string scenario) =>
        AssertAccessAsync(Enum.Parse<PublicationAccess>(scenario), new ScriptedAccess());

    /// <summary>Rejects expanded permissions, unhealthy listeners, credential transmission and mutation.</summary>
    [Theory]
    [InlineData(nameof(PublicationAccess.LocalEditingCredentials), "editor-can-publish")]
    [InlineData(nameof(PublicationAccess.LocalEditingCredentials), "object-published")]
    [InlineData(nameof(PublicationAccess.RevokedReferenceToken), "fetch-transferred-object")]
    [InlineData(nameof(PublicationAccess.RevokedReferenceToken), "publish-accepted")]
    [InlineData(nameof(PublicationAccess.RevokedReferenceToken), "native-not-authenticated")]
    [InlineData(nameof(PublicationAccess.PrivateSqlListener), "lab-exposed")]
    [InlineData(nameof(PublicationAccess.PrivateSqlListener), "legion-exposed")]
    [InlineData(nameof(PublicationAccess.PrivateSqlListener), "loopback-unhealthy")]
    [InlineData(nameof(PublicationAccess.UnapprovedSpki), "premature-bearer")]
    [InlineData(nameof(PublicationAccess.WrongSan), "issued-http-response")]
    [InlineData(nameof(PublicationAccess.PublicationPolicy), "backend-reachable")]
    [InlineData(nameof(PublicationAccess.PublicationPolicy), "read-only-update-accepted")]
    [InlineData(nameof(PublicationAccess.PublicationPolicy), "guarded-policy-missing")]
    [InlineData(nameof(PublicationAccess.PublicationPolicy), "native-guarded-policy-missing")]
    [InlineData(nameof(PublicationAccess.PublicationPolicy), "public-ref-moved")]
    public Task IncorrectAccessIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            AssertAccessAsync(Enum.Parse<PublicationAccess>(scenario), new ScriptedAccess(fault)));

    /// <summary>Checks guarded publication and its independent, durable observations.</summary>
    [Theory]
    [InlineData(nameof(PublicationCase.HubDraft))]
    [InlineData(nameof(PublicationCase.ConcurrentCandidates))]
    [InlineData(nameof(PublicationCase.LostAcknowledgment))]
    public Task ScriptedAcceptanceSatisfiesContract(string scenario) =>
        AssertAcceptanceAsync(Enum.Parse<PublicationCase>(scenario), new ScriptedPublication());

    /// <summary>Rejects corrupt state or acknowledgement evidence for each guarded publication case.</summary>
    [Theory]
    [InlineData(nameof(PublicationCase.HubDraft), "hub-head-moved")]
    [InlineData(nameof(PublicationCase.HubDraft), "hub-draft-lost")]
    [InlineData(nameof(PublicationCase.HubDraft), "peer-still-at-base")]
    [InlineData(nameof(PublicationCase.ConcurrentCandidates), "both-accepted")]
    [InlineData(nameof(PublicationCase.ConcurrentCandidates), "wrong-conflict")]
    [InlineData(nameof(PublicationCase.ConcurrentCandidates), "losing-candidate-lost")]
    [InlineData(nameof(PublicationCase.ConcurrentCandidates), "lost-ancestor")]
    [InlineData(nameof(PublicationCase.LostAcknowledgment), "new-receipt")]
    [InlineData(nameof(PublicationCase.LostAcknowledgment), "new-epoch")]
    [InlineData(nameof(PublicationCase.LostAcknowledgment), "duplicate-commit")]
    [InlineData(nameof(PublicationCase.LostAcknowledgment), "wrong-reuse-diagnostic")]
    [InlineData(nameof(PublicationCase.LostAcknowledgment), "rejected-reuse-moved-ref")]
    [InlineData(nameof(PublicationCase.LostAcknowledgment), "rejected-reuse-replaced-receipt")]
    public Task IncorrectAcceptanceIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            AssertAcceptanceAsync(Enum.Parse<PublicationCase>(scenario), new ScriptedPublication(fault)));

    /// <summary>Validates the native candidate assertions against independent staged and public roots.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/012 and TEST-MCP-226/233.</remarks>
    [Fact]
    public Task ScriptedCandidateUploadSatisfiesContract() => AssertCandidateUploadAsync(new ScriptedUpload());

    /// <summary>Rejects an unscoped upload, no staging, leaked public changes and changed retry effects.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/012 and TEST-MCP-226/233.</remarks>
    [Theory]
    [InlineData("wrong-request-allowed")]
    [InlineData("ref-moved-on-denial")]
    [InlineData("commit-not-staged")]
    [InlineData("public-ref-changed")]
    [InlineData("foreign-ref-changed")]
    [InlineData("repeat-changed-head")]
    public Task IncorrectCandidateUploadIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => AssertCandidateUploadAsync(new ScriptedUpload(fault)));

    /// <summary>Supplies known independent effects for the permitted native upload and refusal paths.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/012 and TEST-MCP-226/233.</remarks>
    private sealed class ScriptedUpload(string? fault = null) : ICandidateUploadProbe
    {
        private UploadState _state = new("C0", "C0", "C0");

        public Task<bool> PushAsync(Guid authorizedRequest)
        {
            if (authorizedRequest == RequestB)
            {
                if (fault == "ref-moved-on-denial")
                    _state = _state with { Candidate = "B1" };
                return Task.FromResult(fault == "wrong-request-allowed");
            }

            Assert.Equal(RequestA, authorizedRequest);
            _state = new(
                fault switch
                {
                    "commit-not-staged" => "C0",
                    "repeat-changed-head" when _state.Candidate == "A1" => "A2",
                    _ => "A1",
                },
                fault == "public-ref-changed" ? "A1" : "C0",
                fault == "foreign-ref-changed" ? "A1" : "C0");
            return Task.FromResult(true);
        }

        public Task<UploadState> ReadUploadAsync() => Task.FromResult(_state);
    }

    /// <summary>Verifies that a prepared request stays bound while a competing writer advances the published head.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
    [Fact]
    public Task ScriptedPreparationSatisfiesContract() => AssertPreparationAsync(new ScriptedPreparation());

    /// <summary>Rejects selectors, payload changes, public writes during preparation, and losing-request rebasing.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
    [Theory]
    [InlineData("wrong-selector")]
    [InlineData("changed-payload-allowed")]
    [InlineData("prepare-moves-head")]
    [InlineData("loser-rebased")]
    public Task IncorrectPreparationIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => AssertPreparationAsync(new ScriptedPreparation(fault)));

    /// <summary>Returns contract-derived preparation and competition outcomes independently of hub implementation.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
    private sealed class ScriptedPreparation(string? fault = null) : IPublicationPreparationProbe
    {
        private (string Head, long Generation) _published = ("C0", 0L);

        public Task<PreparationReply> PrepareAsync(Guid request, string head)
        {
            Assert.Equal(RequestA, request);
            if (head != "A1" && fault != "changed-payload-allowed")
                return Task.FromResult(new PreparationReply(409, "request_id_conflict", null, null));
            if (_published.Generation > 0 && fault != "loser-rebased")
                return Task.FromResult(new PreparationReply(409, "head_changed", null, null));

            var prepared = new PreparationReply(200, null, _published.Head,
                fault == "wrong-selector" ? "other/repository" : "atlas/candidate");
            if (fault == "prepare-moves-head")
                _published = ("A1", 0L);
            return Task.FromResult(prepared);
        }

        public Task<(string Head, long Generation)> ReadPublishedAsync() => Task.FromResult(_published);

        public Task PublishCompetingCandidateAsync()
        {
            _published = ("B1", 1L);
            return Task.CompletedTask;
        }
    }

    /// <summary>Validates fresh request allocation and independent native reads through guarded public advancement.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-001/002/003, TR-MCP-FEDERATION-003/005/012 and TEST-MCP-224/226/233.</remarks>
    [Fact]
    public Task ScriptedNativeRepositoriesSatisfyContract() => AssertNativeRepositoriesAsync(new ScriptedNativeRepositories());

    /// <summary>Rejects reused repositories, leaked writes and stale post-acceptance reads.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-001/002/003, TR-MCP-FEDERATION-003/005/012 and TEST-MCP-224/226/233.</remarks>
    [Theory]
    [InlineData("same-selector")]
    [InlineData("shared-private-store")]
    [InlineData("shared-public-store")]
    [InlineData("changed-replay-binding")]
    [InlineData("prepare-moves-public")]
    [InlineData("wrong-request-push")]
    [InlineData("push-moves-public")]
    [InlineData("gateway-remains-at-base")]
    [InlineData("accept-loses-draft")]
    public Task IncorrectNativeRepositoriesAreRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => AssertNativeRepositoriesAsync(new ScriptedNativeRepositories(fault)));

    /// <summary>Provides controlled independent observations for each publication boundary.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-001/002/003, TR-MCP-FEDERATION-003/005/012 and TEST-MCP-224/226/233.</remarks>
    private sealed class ScriptedNativeRepositories(string? fault = null) : INativeRepositoryProbe
    {
        private readonly NativeUploadRepository _first = new("atlas/upload-a", "private-a");
        private readonly NativeUploadRepository _second = new("atlas/upload-b", "private-b");
        private NativeRepositoryState _state = new("public", "C0", "C0", "C0", "C0", "hub draft");
        private bool _firstPrepared;

        public Task<NativeUploadRepository> PrepareNewRequestAsync(Guid request, string candidateHead)
        {
            if (fault == "prepare-moves-public")
                _state = _state with { SqlPublicHead = candidateHead, GatewayPublicHead = candidateHead };

            if (request == RequestA)
            {
                var replayed = _firstPrepared;
                _firstPrepared = true;
                return Task.FromResult(fault == "changed-replay-binding" && replayed
                    ? _first with { Selector = "atlas/upload-retry" }
                    : _first);
            }

            return Task.FromResult(fault switch
            {
                "same-selector" => _second with { Selector = _first.Selector },
                "shared-private-store" => _second with { StoreId = _first.StoreId },
                "shared-public-store" => _second with { StoreId = _state.PublicStoreId },
                _ => _second,
            });
        }

        public Task<NativeRepositoryState> ReadAsync(NativeUploadRepository first, NativeUploadRepository second) =>
            Task.FromResult(_state);

        public Task<bool> TryPushAsync(Guid request, NativeUploadRepository target, string candidateHead)
        {
            if (request != RequestA || target != _first)
                return Task.FromResult(fault == "wrong-request-push");

            _state = _state with { FirstUploadHead = candidateHead };
            if (fault == "push-moves-public")
                _state = _state with { GatewayPublicHead = candidateHead };
            return Task.FromResult(true);
        }

        public Task AcceptAsync(Guid request, string candidateHead, string expectedPublishedHead)
        {
            if (request == RequestA && _state.FirstUploadHead == candidateHead && _state.SqlPublicHead == expectedPublishedHead)
            {
                _state = _state with
                {
                    SqlPublicHead = candidateHead,
                    GatewayPublicHead = fault == "gateway-remains-at-base" ? expectedPublishedHead : candidateHead,
                    HubWorkingValue = fault == "accept-loses-draft" ? "seed" : _state.HubWorkingValue,
                };
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Provides contract-derived access observations, independent of the production gateway.</summary>
    private sealed class ScriptedAccess(string? fault = null) : IPublicationAccessProbe
    {
        private bool _revoked;

        public Task<bool> LocalEditorCanPublishAsync() => Task.FromResult(fault == "editor-can-publish");

        public Task RevokeNodeAsync()
        {
            _revoked = true;
            return Task.CompletedTask;
        }

        public Task<AccessReply> InvokeAsync(RemoteOperation operation, bool native)
        {
            var reply = operation switch
            {
                RemoteOperation.Fetch => TokenDenied(native) with { TransferredObjects = fault == "fetch-transferred-object" ? 1 : 0 },
                RemoteOperation.Publish => fault == "publish-accepted" ? new(200, null, "ok", 0, true) : TokenDenied(native),
                RemoteOperation.ReadOnlyPublicRefUpdate => fault == "read-only-update-accepted"
                    ? new(200, null, "ok", 0, true) : Reply(native, 403, "PermissionDenied", "unauthorized_project"),
                RemoteOperation.UnguardedPublicRefUpdate => Reply(native, 409,
                    fault == "native-guarded-policy-missing" ? "Ok" : "FailedPrecondition",
                    fault == "guarded-policy-missing" ? "head_changed" : "publication_required"),
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };
            return Task.FromResult(reply);
        }

        public Task<SqlConnectivity> ObserveSqlConnectivityAsync() =>
            Task.FromResult(new SqlConnectivity(fault == "lab-exposed", fault == "legion-exposed", true, fault != "loopback-unhealthy"));

        public Task<AccessReply> ConnectWithUntrustedCertificateAsync(PublicationAccess fixture, FederationEndpoint endpoint) =>
            Task.FromResult(new AccessReply(fault == "issued-http-response" ? 403 : null, null, "tls_peer_untrusted",
                0, fault == "premature-bearer" && endpoint == FederationEndpoint.Remote));

        public Task<bool> PrivateRemoteReachableAsync() => Task.FromResult(fault == "backend-reachable");

        public Task<AccessState> ReadAccessStateAsync() =>
            Task.FromResult(new AccessState(fault == "public-ref-moved" ? "A1" : "C0", fault == "object-published" ? 1 : 0));

        private AccessReply TokenDenied(bool native)
        {
            Assert.True(_revoked);
            return Reply(native, 401, fault == "native-not-authenticated" ? "PermissionDenied" : "Unauthenticated",
                "invalid_token");
        }

        private static AccessReply Reply(bool native, int status, string nativeStatus, string failure) =>
            new(native ? 200 : status, native ? nativeStatus : null, failure, 0, true);
    }

    /// <summary>Scripts original requests, a losing candidate and independent durable receipt and history observations.</summary>
    private sealed class ScriptedPublication(string? fault = null) : IPublicationProbe
    {
        private static readonly Guid FirstReceipt = Guid.Parse("27093d58-85cf-49ed-8502-f31a902905c7");
        private static readonly Guid SecondReceipt = Guid.Parse("972b759b-ee68-4a1d-ada9-2c9ab7f843bb");
        private static readonly Guid OriginalEpoch = Guid.Parse("62d8eeb5-46af-48c0-96e7-d2e1fafbe980");
        private string _head = "C0";
        private string _peerHead = "C0";
        private bool _lostReply;
        private bool _reconnected;
        private bool _loserRetained;
        private bool _mergeBuilt;
        private bool _duplicatedCommit;
        private AcceptReply? _first;
        private AcceptReply? _merge;

        public Task<AcceptReply> AcceptAsync(AcceptRequest request)
        {
            if (_lostReply)
            {
                Assert.True(_reconnected);
                var original = Assert.IsType<AcceptReply>(_first);
                if (request.Candidate == "B1")
                {
                    Assert.Equal(("C0", original.RequestId), (request.ExpectedHead, request.RequestId));
                    if (fault == "rejected-reuse-moved-ref")
                        _head = "B1";
                    if (fault == "rejected-reuse-replaced-receipt")
                        _first = original with { ReceiptId = SecondReceipt };

                    var diagnostic = fault == "wrong-reuse-diagnostic" ? "head_changed" : "request_id_conflict";
                    return Task.FromResult(new AcceptReply(request.RequestId, 409, diagnostic, null, null, null, OriginalEpoch));
                }

                Assert.Equal(("C0", "A1", original.RequestId), (request.ExpectedHead, request.Candidate, request.RequestId));
                _duplicatedCommit = fault == "duplicate-commit";
                return Task.FromResult(fault switch
                {
                    "new-receipt" => original with { ReceiptId = SecondReceipt },
                    "new-epoch" => original with { HubEpoch = SecondReceipt },
                    _ => original,
                });
            }

            if (request.Candidate == "M1")
            {
                Assert.True(_mergeBuilt);
                Assert.Equal("A1", request.ExpectedHead);
                _head = "M1";
                _merge = new(request.RequestId, 200, null, "M1", 2, SecondReceipt, OriginalEpoch);
                return Task.FromResult(_merge);
            }

            return Task.FromResult(PublishA(request));
        }

        public Task AcceptOnPeerAsync(string candidate)
        {
            Assert.Equal("A1", candidate);
            Assert.Equal(_head, candidate);
            _peerHead = fault == "peer-still-at-base" ? "C0" : candidate;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AcceptReply>> AcceptConcurrentlyAsync(AcceptRequest first, AcceptRequest second)
        {
            Assert.Equal(("C0", "B1"), (second.ExpectedHead, second.Candidate));
            Assert.NotEqual(first.RequestId, second.RequestId);
            _loserRetained = fault != "losing-candidate-lost";
            var winner = PublishA(first);
            AcceptReply loser = fault == "both-accepted"
                ? new(second.RequestId, 200, null, "B1", 2, SecondReceipt, OriginalEpoch)
                : new(second.RequestId, 409, fault == "wrong-conflict" ? "branch_busy" : "head_changed", null, null, null, OriginalEpoch);
            return Task.FromResult<IReadOnlyList<AcceptReply>>([winner, loser]);
        }

        public Task MergeOnLosingNodeAsync(string current, string retainedCandidate, string mergeCandidate)
        {
            Assert.Equal(("A1", "B1", "M1"), (current, retainedCandidate, mergeCandidate));
            _mergeBuilt = true;
            return Task.CompletedTask;
        }

        public Task AcceptAndDropReplyAsync(AcceptRequest request)
        {
            PublishA(request);
            _lostReply = true;
            return Task.CompletedTask;
        }

        public Task ReconnectAsync()
        {
            Assert.True(_lostReply);
            _reconnected = true;
            return Task.CompletedTask;
        }

        public Task<AcceptReply?> ReadReceiptAsync(Guid requestId)
        {
            Assert.Equal(requestId, _first?.RequestId);
            return Task.FromResult(_first);
        }

        public Task<PublicationState> ReadAsync()
        {
            Guid[] receipts = _merge is not null ? [FirstReceipt, SecondReceipt] : _first is not null ? [FirstReceipt] : [];
            string[] ancestors = _head switch
            {
                "M1" when fault == "lost-ancestor" => ["C0", "A1"],
                "M1" => ["C0", "A1", "B1"],
                "A1" => ["C0"],
                _ => [],
            };
            return Task.FromResult(new PublicationState(_head, fault == "hub-head-moved" ? _head : "C0",
                fault == "hub-draft-lost" && _first is not null ? "title:original" : "title:hub-draft",
                _peerHead, receipts, ancestors, _loserRetained ? ["A1", "B1"] : ["A1"],
                1 + receipts.Length + (_duplicatedCommit ? 1 : 0)));
        }

        private AcceptReply PublishA(AcceptRequest request)
        {
            Assert.Equal("C0", _head);
            Assert.Equal(("C0", "A1"), (request.ExpectedHead, request.Candidate));
            _head = "A1";
            _first = new(request.RequestId, 200, null, _head, 1, FirstReceipt, OriginalEpoch);
            return _first;
        }
    }
}
