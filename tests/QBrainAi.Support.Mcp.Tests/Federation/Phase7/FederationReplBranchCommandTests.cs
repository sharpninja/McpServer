using System.Net;
using System.Text.Json;
using QBrainAi.Client;
using QBrainAi.Client.Models;
using QBrainAi.Repl.Core;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Checks branch selection and explicit commit through the generic REPL client surface.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract and ac-ReconnectRevalidatesContext,
/// TR-MCP-FEDERATION-010 and TEST-MCP-231. A scripted server validates admission and exact commit inputs.</remarks>
public sealed class FederationReplBranchCommandTests
{
    private const string Branch = "feature/atlas";
    private const string SessionId = "session-A";
    private const string CommitMessage = "Commit reviewed work";
    private static readonly Guid ProjectId = Guid.Parse("b195b398-7135-4200-991f-4f9a9e7b3410");
    private static readonly Guid RequestId = Guid.Parse("37ab5864-a10b-42d7-acab-685a2dd55f29");

    /// <summary>Checks fresh lease admission and a replay-stable ID, and exercises a stale-lease refusal.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommitPreservesReviewedInputsAndStopsAtRejectedSelection(bool currentLease)
    {
        using var server = new BranchServer(currentLease);
        using var http = new HttpClient(server);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        });
        var repl = new GenericClientPassthrough(client);
        var args = new Dictionary<string, object?>
        {
            ["session"] = new Dictionary<object, object?>
            {
                ["projectId"] = ProjectId.ToString("D"),
                ["branch"] = Branch,
                ["sessionId"] = SessionId,
                ["leaseFence"] = 5L,
            },
            ["commit"] = new Dictionary<object, object?>
            {
                ["requestId"] = RequestId.ToString("D"),
                ["expectedHead"] = "C0",
                ["expectedWorkingSet"] = "W0",
                ["author"] = "agent-A",
                ["message"] = CommitMessage,
            },
        };
        var ct = TestContext.Current.CancellationToken;

        if (currentLease)
        {
            var receipt = Assert.IsType<FederationBranchCommitResult>(
                await repl.InvokeAsync("federation", nameof(FederationClient.CommitBranchAsync), args, ct));
            Assert.Equal("C1", receipt.CommitHash);
            Assert.Equal("committed_locally", receipt.PublicationState);
            Assert.Equal(Branch, receipt.Branch);
            Assert.Equal(3, server.Calls);
        }
        else
        {
            var refusal = await Assert.ThrowsAsync<McpConflictException>(
                () => repl.InvokeAsync("federation", nameof(FederationClient.CommitBranchAsync), args, ct));
            Assert.Equal("lease_lost", refusal.ErrorCode);
            Assert.Equal(2, server.Calls);
        }
    }

    /// <summary>Requests a fresh lease with YAML inputs and rejects a mismatched lease or an occupied branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership and FR-MCP-183 ac-ReconnectRevalidatesContext,
    /// TR-MCP-FEDERATION-010/016 and TEST-MCP-231/237.</remarks>
    [Theory]
    [InlineData("issued", null)]
    [InlineData("other-project", "invalid_request")]
    [InlineData("other-branch", "invalid_request")]
    [InlineData("other-request", "invalid_request")]
    [InlineData("other-session", "lease_lost")]
    [InlineData("zero-fence", "lease_lost")]
    [InlineData("occupied", "branch_busy")]
    public async Task LeaseRequestOnlyReturnsMatchingReceipt(string reply, string? refusal)
    {
        using var server = new LeaseServer(reply);
        using var http = new HttpClient(server);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        });
        var repl = new GenericClientPassthrough(client);
        var args = new Dictionary<string, object?>
        {
            ["projectId"] = ProjectId.ToString("D"),
            ["branch"] = Branch,
            ["sessionId"] = SessionId,
            ["requestId"] = RequestId.ToString("D"),
        };
        var cancellation = TestContext.Current.CancellationToken;
        Task<object?> InvokeAsync() => repl.InvokeAsync("federation", nameof(FederationClient.RequestEditLeaseAsync), args, cancellation);

        if (refusal is null)
        {
            var lease = Assert.IsType<FederationBranchLeaseReceipt>(await InvokeAsync());
            Assert.Equal(new FederationBranchSession(ProjectId, Branch, SessionId, 5), lease.ToBranchSession());
            Assert.Equal("W0", lease.WorkingSetFingerprint);
            Assert.Equal(RequestId, lease.RequestId);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<McpConflictException>(InvokeAsync);
            Assert.Equal(refusal, failure.ErrorCode);
        }

        Assert.Equal(2, server.Calls);
    }

    /// <summary>Submits the exact reviewed roots through YAML and preserves the server's stale-state refusal.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [Theory]
    [InlineData("accepted", null)]
    [InlineData("stale", "working_set_changed")]
    [InlineData("wrong-fence", "lease_lost")]
    public async Task TakeoverSendsTheReviewedState(string reply, string? refusal)
    {
        using var server = new TakeoverServer(reply);
        using var http = new HttpClient(server);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        });
        var repl = new GenericClientPassthrough(client);
        var ct = TestContext.Current.CancellationToken;
        var reviewed = Assert.IsType<FederationBranchTakeoverPreview>(await repl.InvokeAsync(
            "federation", nameof(FederationClient.PreviewEditTakeoverAsync), new()
            {
                ["projectId"] = ProjectId.ToString("D"),
                ["branch"] = Branch,
            }, ct));
        Assert.Equal(4, reviewed.ExpectedFence);
        Assert.Equal("S0", reviewed.ExpectedStagedRoot);
        var arguments = new Dictionary<string, object?>
        {
            ["review"] = new Dictionary<object, object?>
            {
                ["contractVersion"] = reviewed.ContractVersion,
                ["projectId"] = reviewed.ProjectId.ToString("D"),
                ["branch"] = reviewed.Branch,
                ["expectedFence"] = reviewed.ExpectedFence,
                ["expectedHead"] = reviewed.ExpectedHead,
                ["expectedWorkingSet"] = reviewed.ExpectedWorkingSet,
                ["expectedStagedRoot"] = reviewed.ExpectedStagedRoot,
            },
            ["sessionId"] = SessionId,
            ["requestId"] = RequestId.ToString("D"),
        };
        Task<object?> SubmitAsync() => repl.InvokeAsync("federation", nameof(FederationClient.TakeoverEditLeaseAsync), arguments, ct);

        if (refusal is null)
        {
            var lease = Assert.IsType<FederationBranchLeaseReceipt>(await SubmitAsync());
            Assert.Equal(new FederationBranchSession(ProjectId, Branch, SessionId, 5), lease.ToBranchSession());
        }
        else
        {
            var failure = await Assert.ThrowsAsync<McpConflictException>(SubmitAsync);
            Assert.Equal(refusal, failure.ErrorCode);
        }

        Assert.Equal(4, server.Calls);
    }

    /// <summary>Preserves the stable demand identity and schema refusal through the typed REPL dispatch.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// and FR-MCP-183 ac-EveryPluginUsesSameContract. TEST-MCP-227/229/231.</remarks>
    [Theory]
    [InlineData("accepted")]
    [InlineData("incompatible_schema")]
    [InlineData("wrong_request")]
    public async Task SyncDemandReturnsOnlyCorrelatedReceipt(string outcome)
    {
        using var server = new SyncDemandServer(outcome);
        using var http = new HttpClient(server);
        var repl = new GenericClientPassthrough(new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        }));
        var args = new Dictionary<string, object?>
        {
            ["projectId"] = ProjectId.ToString("D"), ["branch"] = Branch, ["requestId"] = RequestId.ToString("D"),
        };
        var token = TestContext.Current.CancellationToken;
        if (outcome == "accepted")
        {
            var reply = Assert.IsType<FederationBranchSyncReceipt>(await repl.InvokeAsync("federation",
                nameof(FederationClient.RequestBranchSyncAsync), args, token));
            Assert.Equal((RequestId, SyncDemandServer.Receipt, SyncDemandServer.Epoch, 5L),
                (reply.RequestId, reply.ReceiptId, reply.HubEpoch, reply.DesiredGeneration));
        }
        else
        {
            var error = await Assert.ThrowsAsync<McpConflictException>(() => repl.InvokeAsync("federation",
                nameof(FederationClient.RequestBranchSyncAsync), args, token));
            Assert.Equal(outcome == "wrong_request" ? "invalid_request" : outcome, error.ErrorCode);
            if (outcome == "incompatible_schema")
            {
                var details = Assert.IsType<JsonElement>(error.ErrorDetails);
                Assert.Equal(SyncDemandServer.Receipt, details.GetProperty("receiptId").GetGuid());
                Assert.Equal(SyncDemandServer.Epoch, details.GetProperty("hubEpoch").GetGuid());
                Assert.Equal(5L, details.GetProperty("desiredGeneration").GetInt64());
                Assert.Equal("schema-2", details.GetProperty("requiredSchemaVersion").GetString());
            }
        }
        Assert.Equal(2, server.Calls);
    }

    /// <summary>Serves independent versioned sync outcomes and checks the scope and mutation count at the HTTP boundary.</summary>
    private sealed class SyncDemandServer(string outcome) : HttpMessageHandler
    {
        /// <summary>Stable hub-assigned demand identity for this case.</summary>
        internal static readonly Guid Receipt = new("2341b684-8917-4429-b74d-c64f08666e6d");

        /// <summary>Epoch for the retained demand.</summary>
        internal static readonly Guid Epoch = new("a7bce1fb-ef96-4e87-81b0-7cff0c61c178");

        /// <summary>Counts calls to reject hidden retries or legacy dispatch.</summary>
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var project = $"/qbrainai/federation/projects/{ProjectId:D}";
            if (Calls == 1)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(project + "/status?branch=feature%2Fatlas", request.RequestUri!.PathAndQuery);
                return Reply(HttpStatusCode.OK, new { contractVersion = 1, projectId = ProjectId, branch = Branch, localHead = "C0" });
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(project + "/branches/feature%2Fatlas/sync", request.RequestUri!.AbsolutePath);
            Assert.NotNull(request.Content);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(RequestId, json.RootElement.GetProperty("requestId").GetGuid());
            Assert.Single(json.RootElement.EnumerateObject());
            return outcome == "incompatible_schema"
                ? Reply(HttpStatusCode.Conflict, new
                {
                    code = outcome, requestId = RequestId, retryable = false,
                    details = new { receiptId = Receipt, hubEpoch = Epoch, desiredGeneration = 5, requiredSchemaVersion = "schema-2" },
                })
                : Reply(HttpStatusCode.OK, new
                {
                    contractVersion = 1, projectId = ProjectId, branch = Branch, requestId = outcome == "wrong_request" ? Guid.Empty : RequestId,
                    receiptId = Receipt, hubEpoch = Epoch, desiredGeneration = 5,
                });
        }
    }

    /// <summary>Reads the exact authored operation and refuses mismatched or incomplete publication evidence.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-008/010 and TEST-MCP-229/231.</remarks>
    [Theory]
    [InlineData("published")]
    [InlineData("unconfirmed")]
    [InlineData("wrong_request")]
    [InlineData("missing_receipt")]
    [InlineData("resume")]
    [InlineData("cancel")]
    [InlineData("missing_cancellation")]
    public async Task PublicationStatusUsesExactAuthoredRequest(string scenario)
    {
        using var server = new PublicationStatusServer(scenario);
        using var http = new HttpClient(server);
        var repl = new GenericClientPassthrough(new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        }));
        var args = new Dictionary<string, object?>
        {
            ["projectId"] = ProjectId.ToString("D"), ["branch"] = Branch, ["requestId"] = RequestId.ToString("D"),
        };
        var token = TestContext.Current.CancellationToken;
        var method = scenario switch
        {
            "resume" => nameof(FederationClient.ResumeAuthoredPublicationAsync),
            "cancel" or "missing_cancellation" => nameof(FederationClient.CancelAuthoredPublicationAsync),
            _ => nameof(FederationClient.GetAuthoredPublicationStatusAsync),
        };
        if (scenario is "published" or "unconfirmed" or "resume" or "cancel")
        {
            var reply = Assert.IsType<FederationAuthoredPublicationStatus>(await repl.InvokeAsync("federation", method, args, token));
            Assert.Equal((ProjectId, Branch, RequestId, SyncDemandServer.Epoch, scenario == "unconfirmed" ? "unconfirmed" : "published"),
                (reply.ProjectId, reply.Branch, reply.RequestId, reply.HubEpoch, reply.Outcome));
            Assert.Equal(scenario != "unconfirmed" ? SyncDemandServer.Receipt : (Guid?)null, reply.ReceiptId);
            Assert.Equal(scenario == "cancel" ? "no_remaining_work" : null, reply.CancellationOutcome);
            Assert.Equal(scenario == "cancel" ? PublicationStatusServer.Cancellation : (Guid?)null, reply.CancellationReceiptId);
        }
        else
        {
            var error = await Assert.ThrowsAsync<McpConflictException>(() => repl.InvokeAsync("federation", method, args, token));
            Assert.Equal("invalid_request", error.ErrorCode);
        }

        Assert.Equal(1, server.Calls);
    }

    /// <summary>Emits known responses across the authenticated REST adapter seam for the authored operation.</summary>
    /// <remarks>2026-12-16: TEST-MCP-229. Status is a single read with the pinned project, branch and request.</remarks>
    private sealed class PublicationStatusServer(string scenario) : HttpMessageHandler
    {
        /// <summary>Independently pinned receipt for cancellation of the original request.</summary>
        internal static readonly Guid Cancellation = new("10eead21-cc20-4cf5-9434-c91b7967e8bc");

        /// <summary>Counts operation calls to catch accidental duplicate or fallback submissions.</summary>
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var action = scenario switch { "resume" => "/resume", "cancel" or "missing_cancellation" => "/cancel", _ => "" };
            Assert.Equal(action.Length == 0 ? HttpMethod.Get : HttpMethod.Post, request.Method);
            Assert.Equal($"/qbrainai/federation/projects/{ProjectId:D}/branches/feature%2Fatlas/publication/{RequestId:D}{action}",
                request.RequestUri!.PathAndQuery);
            Assert.Null(request.Content);
            const string candidate = "abcdabcdabcdabcdabcdabcdabcdabcd";
            var published = scenario != "unconfirmed";
            return Task.FromResult(Reply(HttpStatusCode.OK, new
            {
                contractVersion = 1,
                projectId = ProjectId,
                nodeId = "N1",
                branch = Branch,
                requestId = scenario == "wrong_request" ? Guid.Empty : RequestId,
                candidateHead = candidate,
                hubEpoch = SyncDemandServer.Epoch,
                outcome = published ? "published" : "unconfirmed",
                publishedHead = published ? candidate : null,
                publishedGeneration = published ? 5L : (long?)null,
                receiptId = published && scenario != "missing_receipt" ? SyncDemandServer.Receipt : (Guid?)null,
                cancellationOutcome = scenario is "cancel" or "missing_cancellation" ? "no_remaining_work" : null,
                cancellationReceiptId = scenario == "cancel" ? Cancellation : (Guid?)null,
            }));
        }
    }

    /// <summary>Invokes operator maintenance through generic client dispatch with a structured REPL request.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-186
    /// ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested;
    /// TR-MCP-FEDERATION-010/013, TEST-MCP-231/234.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MaintenancePreflightPreservesOperatorScope(bool useOperator)
    {
        using var server = new MaintenanceServer(useOperator);
        using var http = new HttpClient(server);
        var repl = new GenericClientPassthrough(new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = useOperator ? null : "scripted-key",
            BearerToken = useOperator ? "scripted-operator" : null,
        }));
        var ct = TestContext.Current.CancellationToken;
        var arguments = new Dictionary<string, object?>
        {
            ["request"] = new Dictionary<object, object?>
            {
                ["projectId"] = ProjectId.ToString("D"),
                ["requestId"] = RequestId.ToString("D"),
                ["maintenanceEpoch"] = SyncDemandServer.Epoch.ToString("D"),
                ["operation"] = "binary",
                ["targetBinaryVersion"] = "2",
                ["targetSchemaVersion"] = "S1",
                ["inventoryFingerprint"] = "observed",
                ["targetBinarySha256"] = new string('a', 64),
            },
        };
        Task<object?> InvokeAsync() => repl.InvokeAsync("federation", nameof(FederationClient.PreflightMaintenanceAsync), arguments, ct);

        if (useOperator)
        {
            var inventory = Assert.IsType<FederationMaintenanceInventory>(await repl.InvokeAsync("federation",
                nameof(FederationClient.GetMaintenanceStatusAsync), new() { ["projectId"] = ProjectId.ToString("D") }, ct));
            Assert.Equal(ProjectId, inventory.ProjectId);
            Assert.Equal("observed", inventory.Fingerprint);
            var receipt = Assert.IsType<FederationMaintenanceAttestation>(await InvokeAsync());
            Assert.Equal(RequestId, receipt.Request.RequestId);
            Assert.Equal(inventory.Fingerprint, receipt.Inventory.Fingerprint);
            Assert.Equal("operator", receipt.Actor);
        }
        else
        {
            var error = await Assert.ThrowsAsync<McpUnauthorizedException>(InvokeAsync);
            Assert.Equal("unauthorized_project", error.ErrorCode);
        }

        Assert.Equal(useOperator ? 2 : 1, server.Calls);
    }

    /// <summary>Applies a fixture operator credential check and verifies the selected request reaches the REST route.</summary>
    private sealed class MaintenanceServer(bool useOperator) : HttpMessageHandler
    {
        /// <summary>Counts operations to detect unexpected routing or retries.</summary>
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(useOperator, request.Headers.Authorization?.Scheme == "Bearer");
            Assert.Equal(!useOperator, request.Headers.Contains("X-Api-Key"));
            var inventory = new
            {
                projectId = ProjectId, nodeId = "A", binaryVersion = "1", schemaVersion = "S1",
                branches = Array.Empty<object>(), fingerprint = "observed",
            };

            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal($"/qbrainai/federation/maintenance/status?projectId={ProjectId:D}", request.RequestUri!.PathAndQuery);
                return Reply(HttpStatusCode.OK, inventory);
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/qbrainai/federation/maintenance/preflight", request.RequestUri!.AbsolutePath);
            if (!useOperator)
                return Reply(HttpStatusCode.Unauthorized, new { code = "unauthorized_project", message = "Operator required." });

            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var body = document.RootElement;
            Assert.Equal(ProjectId, body.GetProperty("projectId").GetGuid());
            Assert.Equal(RequestId, body.GetProperty("requestId").GetGuid());
            Assert.Equal(SyncDemandServer.Epoch, body.GetProperty("maintenanceEpoch").GetGuid());
            Assert.Equal("observed", body.GetProperty("inventoryFingerprint").GetString());
            return Reply(HttpStatusCode.OK, new
            {
                request = body, inventory, actor = "operator", attestedUtc = "2026-12-16T12:00:00Z",
            });
        }
    }

    /// <summary>Checks retained observations, explicit creation and stale merge preservation through REPL dispatch.</summary>
    /// <remarks>2026-12-16: FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and FR-MCP-183 ac-StaleBranchReportedNotDeleted,
    /// TR-MCP-FEDERATION-004/010 and TEST-MCP-225/231. Bind the branch lifecycle inputs to the typed HTTP boundary.</remarks>
    [Fact]
    public async Task LifecycleUsesReviewedHeadsAndPreservesStaleMergeRefusal()
    {
        using var server = new LifecycleServer();
        using var http = new HttpClient(server);
        var repl = new GenericClientPassthrough(new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        }));
        var ct = TestContext.Current.CancellationToken;
        var args = new Dictionary<string, object?> { ["projectId"] = ProjectId.ToString("D") };
        var list = Assert.IsType<FederationBranchList>(await repl.InvokeAsync("federation",
            nameof(FederationClient.ListProjectBranchesAsync), args, ct));
        var item = Assert.Single(list.Items);
        Assert.Equal("main", item.Name);
        Assert.True(item.Stale);
        Assert.Equal("C0", item.PublishedHead);

        args["creation"] = new Dictionary<object, object?>
        {
            ["requestId"] = RequestId.ToString("D"), ["sourceBranch"] = "main", ["expectedHead"] = "C0", ["branch"] = Branch,
        };
        var creation = Assert.IsType<FederationBranchCreationResult>(await repl.InvokeAsync("federation",
            nameof(FederationClient.CreateProjectBranchAsync), args, ct));
        Assert.Equal(Branch, creation.Branch);
        Assert.Equal("C0", creation.Head);

        var mergeArgs = new Dictionary<object, object?>
        {
            ["requestId"] = RequestId.ToString("D"), ["sourceBranch"] = Branch, ["expectedSourceHead"] = "F1",
            ["expectedTargetHead"] = "C0", ["message"] = CommitMessage,
        };
        var commandArgs = new Dictionary<string, object?>
        {
            ["session"] = new Dictionary<object, object?>
            {
                ["projectId"] = ProjectId.ToString("D"), ["branch"] = "main", ["sessionId"] = SessionId, ["leaseFence"] = 5L,
            },
            ["merge"] = mergeArgs,
        };
        var refusal = await Assert.ThrowsAsync<McpConflictException>(() =>
            repl.InvokeAsync("federation", nameof(FederationClient.MergeProjectBranchesAsync), commandArgs, ct));
        Assert.Equal("head_changed", refusal.ErrorCode);
        Assert.Equal(5, server.Calls);
        mergeArgs["expectedSourceHead"] = "F2";
        mergeArgs["requestId"] = LifecycleServer.FreshRequest.ToString("D");
        var merge = Assert.IsType<FederationBranchCommitResult>(await repl.InvokeAsync("federation",
            nameof(FederationClient.MergeProjectBranchesAsync), commandArgs, ct));
        Assert.Equal("main", merge.Branch);
        Assert.Equal("M1", merge.CommitHash);
        Assert.Equal("committed_locally", merge.PublicationState);
        Assert.Equal(7, server.Calls);
    }

    /// <summary>Independently verifies route scope, exact reviewed input and the two merge admissions.</summary>
    private sealed class LifecycleServer : HttpMessageHandler
    {
        /// <summary>Stable idempotency key for the newly reviewed pair of heads.</summary>
        public static readonly Guid FreshRequest = new("2d9c0d4d-e01c-4e91-bf10-65f0aef4d683");

        /// <summary>Counts calls to catch hidden retries and extra mutations.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var project = $"/qbrainai/federation/projects/{ProjectId:D}";
            Calls++;
            if (Calls == 1)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(project + "/branches", request.RequestUri!.PathAndQuery);
                var observed = new DateTimeOffset(2026, 12, 8, 13, 0, 0, TimeSpan.Zero);
                return Reply(HttpStatusCode.OK, new
                {
                    contractVersion = 1, projectId = ProjectId,
                    items = new[] { new { name = "main", head = "C0", dirty = false, publishedHead = "C0", observedUtc = observed, stale = true } },
                });
            }
            if (Calls is 2 or 4 or 6)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(project + "/status?branch=main", request.RequestUri!.PathAndQuery);
                return Reply(HttpStatusCode.OK, new { contractVersion = 1, projectId = ProjectId, branch = "main", localHead = "C0" });
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.NotNull(request.Content);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            var body = json.RootElement;
            if (Calls == 3)
            {
                Assert.Equal(project + "/branches", request.RequestUri!.AbsolutePath);
                Assert.Equal(RequestId, body.GetProperty("requestId").GetGuid());
                Assert.Equal("main", body.GetProperty("sourceBranch").GetString());
                Assert.Equal("C0", body.GetProperty("expectedHead").GetString());
                Assert.Equal(Branch, body.GetProperty("branch").GetString());
                return Reply(HttpStatusCode.Created, new { contractVersion = 1, projectId = ProjectId, branch = Branch, head = "C0" });
            }

            Assert.True(Calls is 5 or 7);
            Assert.Equal(project + "/branches/merge", request.RequestUri!.AbsolutePath);
            Assert.Equal(SessionId, Assert.Single(request.Headers.GetValues("X-Session-Id")));
            Assert.Equal("5", Assert.Single(request.Headers.GetValues("X-Federation-Lease-Fence")));
            Assert.Equal(5, body.GetProperty("leaseFence").GetInt64());
            Assert.Equal(Calls == 5 ? RequestId : FreshRequest, body.GetProperty("requestId").GetGuid());
            Assert.Equal(Branch, body.GetProperty("sourceBranch").GetString());
            Assert.Equal("main", body.GetProperty("targetBranch").GetString());
            Assert.Equal(Calls == 5 ? "F1" : "F2", body.GetProperty("expectedSourceHead").GetString());
            Assert.Equal("C0", body.GetProperty("expectedTargetHead").GetString());
            Assert.Equal(CommitMessage, body.GetProperty("message").GetString());
            return Calls == 5
                ? Reply(HttpStatusCode.Conflict, new { code = "head_changed", requestId = RequestId })
                : Reply(HttpStatusCode.Created, new
                {
                    contractVersion = 1, projectId = ProjectId, branch = "main", commitHash = "M1", publicationState = "committed_locally",
                });
        }
    }

    /// <summary>Checks the complete preview and takeover wire exchange against independently defined roots.</summary>
    private sealed class TakeoverServer(string reply) : HttpMessageHandler
    {
        /// <summary>Gets the number of HTTP requests observed.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var project = $"/qbrainai/federation/projects/{ProjectId:D}";
            var takeover = project + "/branches/feature%2Fatlas/edit-lease/takeover";
            Calls++;
            if (Calls is 1 or 3)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(project + "/status?branch=feature%2Fatlas", request.RequestUri!.PathAndQuery);
                return Reply(HttpStatusCode.OK, new
                {
                    contractVersion = 1, projectId = ProjectId, branch = Branch, localHead = "C0",
                    workingSet = Calls == 1 ? "W0" : "new-W",
                });
            }
            Assert.Equal(takeover, request.RequestUri!.AbsolutePath);
            if (Calls == 2)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Reply(HttpStatusCode.OK, new
                {
                    contractVersion = 1, projectId = ProjectId, branch = Branch, expectedFence = 4,
                    expectedHead = "C0", expectedWorkingSet = "W0", expectedStagedRoot = "S0",
                });
            }

            Assert.Equal(4, Calls);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.NotNull(request.Content);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(RequestId, json.RootElement.GetProperty("requestId").GetGuid());
            Assert.Equal(SessionId, json.RootElement.GetProperty("sessionId").GetString());
            Assert.Equal(4, json.RootElement.GetProperty("expectedFence").GetInt64());
            Assert.Equal("C0", json.RootElement.GetProperty("expectedHead").GetString());
            Assert.Equal("W0", json.RootElement.GetProperty("expectedWorkingSet").GetString());
            Assert.Equal("S0", json.RootElement.GetProperty("expectedStagedRoot").GetString());
            return reply == "stale"
                ? Reply(HttpStatusCode.Conflict, new { code = "working_set_changed", requestId = RequestId })
                : Reply(HttpStatusCode.OK, new
                {
                    contractVersion = 1, projectId = ProjectId, branch = Branch, requestId = RequestId, sessionId = SessionId,
                    leaseFence = reply == "wrong-fence" ? 6 : 5,
                    expiresUtc = new DateTimeOffset(2026, 12, 16, 22, 0, 0, TimeSpan.Zero),
                    workingSetFingerprint = "W0",
                });
        }
    }

    /// <summary>Checks the lease wire request and independently scripts admitted, busy and invalid receipts.</summary>
    private sealed class LeaseServer(string reply) : HttpMessageHandler
    {
        /// <summary>Gets the number of HTTP requests observed by the fixture.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var project = $"/qbrainai/federation/projects/{ProjectId:D}";
            Calls++;
            if (Calls == 1)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(project + "/status?branch=feature%2Fatlas", request.RequestUri!.PathAndQuery);
                return Reply(HttpStatusCode.OK, new { contractVersion = 1, projectId = ProjectId, branch = Branch, localHead = "C0" });
            }

            Assert.Equal(2, Calls);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(project + "/branches/feature%2Fatlas/edit-lease", request.RequestUri!.AbsolutePath);
            Assert.NotNull(request.Content);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(SessionId, json.RootElement.GetProperty("sessionId").GetString());
            Assert.Equal(RequestId, json.RootElement.GetProperty("requestId").GetGuid());
            Assert.Equal(2, json.RootElement.EnumerateObject().Count());

            return reply == "occupied"
                ? Reply(HttpStatusCode.Conflict, new { code = "branch_busy", requestId = RequestId })
                : Reply(HttpStatusCode.OK, new
                {
                    contractVersion = 1,
                    projectId = reply == "other-project" ? Guid.Empty : ProjectId,
                    branch = reply == "other-branch" ? "main" : Branch,
                    requestId = reply == "other-request" ? Guid.Empty : RequestId,
                    sessionId = reply == "other-session" ? "session-B" : SessionId,
                    leaseFence = reply == "zero-fence" ? 0 : 5,
                    expiresUtc = new DateTimeOffset(2026, 12, 16, 21, 0, 0, TimeSpan.Zero),
                    workingSetFingerprint = "W0",
                });
        }
    }

    /// <summary>Supplies a scoped status, the exact lease decision, and a receipt for one admitted commit.</summary>
    private sealed class BranchServer(bool currentLease) : HttpMessageHandler
    {
        /// <summary>Counts requests at the independent HTTP boundary.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var project = $"/qbrainai/federation/projects/{ProjectId:D}";
            var path = request.RequestUri!.AbsolutePath;
            Calls++;
            if (Calls == 1)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(project + "/status", path);
                return Reply(HttpStatusCode.OK, new { contractVersion = 1, projectId = ProjectId, branch = Branch, localHead = "C0" });
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.NotNull(request.Content);
            using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            var body = json.RootElement;
            Assert.Equal(5, body.GetProperty("leaseFence").GetInt64());
            if (Calls == 2)
            {
                Assert.Equal(project + "/branches/select", path);
                Assert.Equal(SessionId, body.GetProperty("sessionId").GetString());
                Assert.Equal(Branch, body.GetProperty("branch").GetString());
                return currentLease
                    ? Reply(HttpStatusCode.OK, new { contractVersion = 1, projectId = ProjectId, branch = Branch, sessionId = SessionId, head = "C0" })
                    : Reply(HttpStatusCode.Conflict, new { code = "lease_lost" });
            }

            Assert.Equal(3, Calls);
            Assert.True(currentLease);
            Assert.Equal(project + "/branches/feature%2Fatlas/commits", path);
            Assert.Equal(SessionId, Assert.Single(request.Headers.GetValues("X-Session-Id")));
            Assert.Equal("5", Assert.Single(request.Headers.GetValues("X-Federation-Lease-Fence")));
            Assert.Equal(RequestId, body.GetProperty("requestId").GetGuid());
            Assert.Equal("C0", body.GetProperty("expectedHead").GetString());
            Assert.Equal("W0", body.GetProperty("expectedWorkingSet").GetString());
            Assert.Equal("agent-A", body.GetProperty("author").GetString());
            Assert.Equal(CommitMessage, body.GetProperty("message").GetString());
            return Reply(HttpStatusCode.Created, new
            {
                contractVersion = 1, projectId = ProjectId, branch = Branch, commitHash = "C1", publicationState = "committed_locally",
            });
        }

    }

    /// <summary>Builds a JSON server reply from an independently supplied fixture.</summary>
    private static HttpResponseMessage Reply(HttpStatusCode status, object fixture) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(fixture), System.Text.Encoding.UTF8, "application/json"),
    };
}
