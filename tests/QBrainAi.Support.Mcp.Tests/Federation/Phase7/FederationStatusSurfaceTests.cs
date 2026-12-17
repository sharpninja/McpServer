using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using QBrainAi.Client;
using QBrainAi.Client.Models;
using QBrainAi.Repl.Core;
using QBrainAi.Support.Mcp.McpStdio;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Checks concrete status entry points for scoped rejection and REPL typed result binding.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
public sealed class FederationStatusSurfaceTests
{
    private static readonly Guid ProjectId = Guid.Parse("b195b398-7135-4200-991f-4f9a9e7b3410");
    private static readonly Guid ReviewId = Guid.Parse("dfd424ea-92f3-4a90-95ba-dfdff61c0ede");

    /// <summary>Checks dispatcher reads, explicit unsupported contracts, and scoped MCP denial.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-OldServerReportsUnsupportedCapability and
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, TEST-MCP-231/233.</remarks>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CapabilityReadDoesNotClaimPublish(int version)
    {
        using var handler = new CapabilitiesHandler(version);
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        });
        var policy = new KnownUnsafeClientMutationPolicy(() => new ClientMutationPolicyState(RequiredForMutations: true));
        var repl = new GenericClientPassthrough(client, policy);
        var ct = TestContext.Current.CancellationToken;
        Task<object?> ReadAsync() => repl.InvokeAsync("federation", nameof(FederationClient.GetProjectCapabilitiesAsync),
            new() { ["projectId"] = ProjectId.ToString("D") }, ct);

        if (version == 1)
        {
            var result = Assert.IsType<FederationCapabilities>(await ReadAsync());
            Assert.Equal(version, result.ContractVersion);
            Assert.Equal("read", Assert.Single(result.Capabilities));
        }
        else
        {
            var failure = await Assert.ThrowsAsync<McpConflictException>(ReadAsync);
            Assert.Equal("unsupported_contract", failure.ErrorCode);
        }

        Assert.Equal(1, handler.Calls);
        await using var services = new ServiceCollection().BuildServiceProvider();
        using var refusal = JsonDocument.Parse(await new FederationMcpTools(services).CapabilitiesAsync("workspace", ProjectId));
        Assert.Equal("unauthorized_project", refusal.RootElement.GetProperty("code").GetString());
        Assert.False(refusal.RootElement.TryGetProperty("capabilities", out _));
    }

    /// <summary>Supplies only a scripted capabilities read, with no fallback path.</summary>
    private sealed class CapabilitiesHandler(int version) : HttpMessageHandler
    {
        /// <summary>Counts calls to detect a fallback request.</summary>
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/qbrainai/federation/capabilities?projectId={ProjectId:D}", request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { contractVersion = version, capabilities = new[] { "read" } })),
            });
        }
    }

    /// <summary>Verifies that the status assertion distinguishes no pending audit from unavailable or incorrect evidence.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-184 ac-AuditReachesHub,
    /// TR-MCP-FEDERATION-010, TR-MCP-AUDIT-004 and TEST-MCP-231/232.</remarks>
    [Theory]
    [InlineData(2, 2, true)]
    [InlineData(0, 0, true)]
    [InlineData(null, null, true)]
    [InlineData(0, 2, false)]
    [InlineData(null, 0, false)]
    public async Task BranchStatusAuditCountMockGate(int? reported, int? expected, bool valid)
    {
        using var handler = new StatusHandler(900, "warning", reported);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7147") };
        using var reply = await http.GetAsync($"/qbrainai/federation/projects/{ProjectId:D}/status?branch=feature%2Fatlas",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var body = json.RootElement;
        Assert.Equal(ProjectId, body.GetProperty("projectId").GetGuid());
        Assert.Equal("feature/atlas", body.GetProperty("branch").GetString());
        int? actual = body.TryGetProperty("auditPendingCount", out var count) ? count.GetInt32() : null;
        if (valid)
            Assert.Equal(expected, actual);
        else
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Assert.Equal(expected, actual));
    }

    /// <summary>Distinguishes exact branch divergence from unknown or misordered counts.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Theory]
    [InlineData(2, 1, 2, 1, true)]
    [InlineData(0, 0, 0, 0, true)]
    [InlineData(null, null, null, null, true)]
    [InlineData(1, 2, 2, 1, false)]
    [InlineData(0, 0, null, null, false)]
    [InlineData(null, null, 0, 0, false)]
    public async Task BranchDivergenceMockGate(int? ahead, int? behind, int? expectedAhead, int? expectedBehind, bool valid)
    {
        using var handler = new StatusHandler(900, "warning", ahead: ahead, behind: behind);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7147") };
        using var reply = await http.GetAsync($"/qbrainai/federation/projects/{ProjectId:D}/status?branch=feature%2Fatlas",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var body = json.RootElement;
        Assert.Equal(ProjectId, body.GetProperty("projectId").GetGuid());
        Assert.Equal("feature/atlas", body.GetProperty("branch").GetString());
        var counts = (ReadDivergenceCount(body, "ahead"), ReadDivergenceCount(body, "behind"));
        if (valid)
            Assert.Equal((expectedAhead, expectedBehind), counts);
        else
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Assert.Equal((expectedAhead, expectedBehind), counts));
    }

    /// <summary>Reads a nullable wire count and preserves legacy servers that omit the field.</summary>
    private static int? ReadDivergenceCount(JsonElement body, string name) =>
        body.TryGetProperty(name, out var count) && count.ValueKind != JsonValueKind.Null ? count.GetInt32() : null;

    /// <summary>Checks that the status wire assertions require authenticated connectivity and preserve uncertain worker epochs.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess,
    /// TR-MCP-FEDERATION-008/010 and TEST-MCP-229/231.</remarks>
    [Theory]
    [InlineData("connected", 5L, "connected", 5L, true)]
    [InlineData("connected", null, "connected", null, true)]
    [InlineData("unavailable", null, "unavailable", null, true)]
    [InlineData(null, null, null, null, true)]
    [InlineData("unavailable", 5L, "unavailable", null, false)]
    [InlineData("connected", 4L, "connected", 5L, false)]
    [InlineData("connected", null, null, null, false)]
    public async Task BranchControlStatusMockGate(string? connectivity, long? workerEpoch,
        string? expectedConnectivity, long? expectedEpoch, bool valid)
    {
        using var handler = new StatusHandler(900, "warning", connectivity: connectivity, workerEpoch: workerEpoch);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7147") };
        using var reply = await http.GetAsync($"/qbrainai/federation/projects/{ProjectId:D}/status?branch=feature%2Fatlas",
            TestContext.Current.CancellationToken);
        reply.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var body = json.RootElement;
        Assert.Equal(ProjectId, body.GetProperty("projectId").GetGuid());
        Assert.Equal("feature/atlas", body.GetProperty("branch").GetString());
        var observed = (body.GetProperty("connectivity").GetString(),
            body.GetProperty("workerEpoch") is { ValueKind: JsonValueKind.Number } epoch ? epoch.GetInt64() : (long?)null);
        if (valid)
            Assert.Equal((expectedConnectivity, expectedEpoch), observed);
        else
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Assert.Equal((expectedConnectivity, expectedEpoch), observed));
    }

    /// <summary>Checks that publication status distinguishes local work, public history and unavailable evidence.</summary>
    /// <remarks>2026-12-17: FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-002/010 and TEST-MCP-223/231.</remarks>
    [Theory]
    [InlineData("committed_locally", "committed_locally", true)]
    [InlineData("published", "published", true)]
    [InlineData(null, null, true)]
    [InlineData("published", "committed_locally", false)]
    [InlineData("published", null, false)]
    [InlineData(null, "published", false)]
    public async Task BranchPublicationStatusMockGate(string? publicationState, string? expected, bool valid)
    {
        using var handler = new StatusHandler(900, "warning", publicationState: publicationState);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7147") };
        using var reply = await http.GetAsync($"/qbrainai/federation/projects/{ProjectId:D}/status?branch=feature%2Fatlas",
            TestContext.Current.CancellationToken);
        reply.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var body = json.RootElement;
        Assert.Equal(ProjectId, body.GetProperty("projectId").GetGuid());
        Assert.Equal("feature/atlas", body.GetProperty("branch").GetString());
        var actual = body.GetProperty("publicationState").GetString();
        if (valid)
            Assert.Equal(expected, actual);
        else
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Assert.Equal(expected, actual));
    }

    /// <summary>MCP discovery exposes a read-only status tool and invocation requires the transport binding.</summary>
    [Fact]
    public async Task McpStatusRequiresAuthorizedBinding()
    {
        var method = typeof(FederationMcpTools).GetMethod(nameof(FederationMcpTools.StatusAsync));
        Assert.NotNull(method);
        var tool = Assert.Single(method
            .GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false).Cast<McpServerToolAttribute>());
        Assert.Equal("federation_status", tool.Name);
        Assert.True(tool.ReadOnly);

        await using var services = new ServiceCollection().BuildServiceProvider();
        var adapter = new FederationMcpTools(services);
        var response = await adapter.StatusAsync("workspace", ProjectId, "feature/atlas",
            TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(response);
        Assert.Equal("unauthorized_project", json.RootElement.GetProperty("code").GetString());
    }

    /// <summary>The REPL preserves the exact branch status and server-owned review age with required transactions enabled.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible and FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-007/010 and TEST-MCP-228/231.</remarks>
    [Theory]
    [InlineData(900, "warning", 2, 2, 1, "connected", 5L, "committed_locally")]
    [InlineData(86400, "critical", 0, 0, 0, "unavailable", null, "published")]
    [InlineData(900, "warning", null, null, null, null, null, null)]
    public async Task ReplRoutesScopedStatusThroughTypedClient(int age, string severity, int? auditPending,
        int? ahead, int? behind, string? connectivity, long? workerEpoch, string? publicationState)
    {
        using var handler = new StatusHandler(age, severity, auditPending, ahead, behind, connectivity, workerEpoch, publicationState);
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        });
        var policy = new KnownUnsafeClientMutationPolicy(() => new ClientMutationPolicyState(RequiredForMutations: true));
        var repl = new GenericClientPassthrough(client, policy);
        var parameters = new Dictionary<string, object?>
        {
            ["projectId"] = ProjectId.ToString("D"),
            ["branch"] = "feature/atlas",
        };

        var result = Assert.IsType<FederationProjectBranchStatus>(await repl.InvokeAsync("federation",
            nameof(FederationClient.GetProjectBranchStatusAsync), parameters, TestContext.Current.CancellationToken));

        Assert.Equal(ProjectId, result.ProjectId);
        Assert.Equal("feature/atlas", result.Branch);
        Assert.Equal("C0", result.LocalHead);
        Assert.Equal("A1", result.PublishedHead);
        Assert.True(result.Dirty);
        Assert.Equal(age, result.WaitingLocalWorkAgeSeconds);
        Assert.Equal(severity, result.WaitingLocalWorkSeverity);
        Assert.Equal(age, result.OldestReviewAgeSeconds);
        Assert.Equal(1, result.ReviewCount);
        Assert.Equal(auditPending, result.AuditPendingCount);
        Assert.Equal((ahead, behind), (result.Ahead, result.Behind));
        Assert.Equal((connectivity, workerEpoch), (result.Connectivity, result.WorkerEpoch));
        Assert.Equal(publicationState, result.PublicationState);
        var review = Assert.Single(result.Reviews);
        Assert.Equal((ReviewId, age, severity), (review.ReviewId, review.AgeSeconds, review.Severity));
        Assert.True(result.EditingLeaseActive);
        Assert.Equal("editor-atlas", result.EditingOwnerSubjectId);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 21, 0, 0, TimeSpan.Zero), result.EditingLeaseExpiresUtc);
    }


    /// <summary>History, diff and preview share the same authorization and return no row data without it.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Fact]
    public async Task McpHistoryReadsRequireAuthorizedBinding()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var adapter = new FederationMcpTools(services);
        var ct = TestContext.Current.CancellationToken;
        var replies = new[]
        {
            await adapter.DiffAsync("workspace", ProjectId, "HEAD", "WORKING", "feature/atlas", ct),
            await adapter.HistoryAsync("workspace", ProjectId, "feature/atlas", 4, ct),
            await adapter.PreviewAsync("workspace", ProjectId, "feature/atlas", ct),
        };

        Assert.All(replies, reply =>
        {
            using var json = JsonDocument.Parse(reply);
            Assert.Equal("unauthorized_project", json.RootElement.GetProperty("code").GetString());
            Assert.False(json.RootElement.TryGetProperty("changes", out _));
            Assert.False(json.RootElement.TryGetProperty("commits", out _));
        });
    }

    /// <summary>Rejects both branch commands before accessing storage and returns the caller's exact request identifier.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Theory]
    [InlineData(nameof(FederationMcpTools.SelectAsync), "federation_branch_select")]
    [InlineData(nameof(FederationMcpTools.CommitAsync), "federation_commit")]
    [InlineData(nameof(FederationMcpTools.RequestEditLeaseAsync), "federation_edit_lease_request")]
    [InlineData(nameof(FederationMcpTools.ReleaseEditLeaseAsync), "federation_edit_lease_release")]
    public async Task McpBranchCommandsRetainRequestIdOnAuthorizationRefusal(string methodName, string toolName)
    {
        var method = typeof(FederationMcpTools).GetMethod(methodName);
        Assert.NotNull(method);
        var tool = Assert.Single(method
            .GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false).Cast<McpServerToolAttribute>());
        Assert.Equal(toolName, tool.Name);
        Assert.False(tool.ReadOnly);

        await using var services = new ServiceCollection().BuildServiceProvider();
        var adapter = new FederationMcpTools(services);
        var requestId = Guid.Parse("37ab5864-a10b-42d7-acab-685a2dd55f29");
        var ct = TestContext.Current.CancellationToken;
        const string branch = "feature/atlas";
        var response = methodName switch
        {
            nameof(FederationMcpTools.SelectAsync) =>
                await adapter.SelectAsync("workspace", ProjectId, new(requestId, "session-a", branch, 5), ct),
            nameof(FederationMcpTools.RequestEditLeaseAsync) =>
                await adapter.RequestEditLeaseAsync("workspace", ProjectId, new(requestId, "session-a"), branch, ct),
            nameof(FederationMcpTools.ReleaseEditLeaseAsync) =>
                await adapter.ReleaseEditLeaseAsync("workspace", ProjectId, new(requestId), branch, ct),
            _ => await adapter.CommitAsync("workspace", ProjectId, new(requestId, "C0", "W0", 5, "agent-a", "Edited work"), branch, ct),
        };

        using var json = JsonDocument.Parse(response);
        Assert.Equal("unauthorized_project", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(requestId, json.RootElement.GetProperty("requestId").GetGuid());
        Assert.False(json.RootElement.TryGetProperty("commitHash", out _));
        Assert.False(json.RootElement.TryGetProperty("head", out _));
        Assert.False(json.RootElement.TryGetProperty("leaseFence", out _));
    }

    /// <summary>The typed REPL diff keeps exact column names and decimal values in YAML-ready data.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Fact]
    public async Task ReplPreservesTypedDiffColumns()
    {
        using var handler = new DiffHandler();
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        });
        var repl = new GenericClientPassthrough(client);
        var arguments = new Dictionary<string, object?>
        {
            ["projectId"] = ProjectId.ToString("D"),
            ["branch"] = "feature/atlas",
            ["from"] = "HEAD",
            ["to"] = "WORKING",
        };

        var result = Assert.IsType<Dictionary<string, object?>>(await repl.InvokeAsync("federation",
            nameof(FederationClient.GetBranchDiffAsync), arguments, TestContext.Current.CancellationToken));

        Assert.Equal("feature/atlas", result["branch"]);
        var change = Assert.IsType<Dictionary<string, object?>>(Assert.Single(Assert.IsType<List<object?>>(result["changes"])));
        var before = Assert.IsType<Dictionary<string, object?>>(change["before"]);
        var after = Assert.IsType<Dictionary<string, object?>>(change["after"]);
        Assert.Equal(1234567890.123456789m, Assert.IsType<decimal>(before["PriceExact"]));
        Assert.Null(after["PriceExact"]);
    }


    /// <summary>Proves that a marker-only challenge must keep its correlation, stable code and HTTP status.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.</remarks>
    [Theory]
    [InlineData(401, "invalid_token")]
    [InlineData(403, "unauthorized_project")]
    public void AuthorizationChallengeMockGate(int status, string code)
    {
        AssertAuthorizationChallenge(Challenge(code, status, "ph7-preview-secret", false), status, code);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertAuthorizationChallenge(Challenge("method_invocation_error", status, "ph7-preview-secret", false), status, code));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertAuthorizationChallenge(Challenge(code, 404, "ph7-preview-secret", false), status, code));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertAuthorizationChallenge(Challenge(code, status, "other-request", false), status, code));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertAuthorizationChallenge(Challenge(code, status, "ph7-preview-secret", true), status, code));

        static ErrorPayload Challenge(string code, int status, string requestId, bool retryable) => new()
        {
            Code = code,
            RequestId = requestId,
            Message = "The server declined the workspace-key request.",
            Retryable = retryable,
            Details = new Dictionary<string, object?> { ["httpStatus"] = status },
        };
    }

    /// <summary>Checks the public REPL refusal contract for a workspace-key caller.</summary>
    private static void AssertAuthorizationChallenge(IErrorPayload error, int status, string code)
    {
        Assert.Equal("ph7-preview-secret", error.RequestId);
        Assert.Equal(code, error.Code);
        Assert.False(error.Retryable);
        Assert.NotNull(error.Details);
        Assert.Equal(status, error.Details["httpStatus"]);
    }

    /// <summary>Returns the server's stable federation refusal code through the real REPL command envelope.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ReplRetainsStableFederationRefusal(HttpStatusCode status)
    {
        using var handler = new RefusingHandler(status);
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        });
        var dispatcher = new ReplCommandDispatcher(new GenericClientPassthrough(client));
        var command = new YamlEnvelope
        {
            Type = "request",
            Payload = new RequestPayload
            {
                RequestId = "ph7-preview-secret",
                Method = "client.federation.GetBranchCommitPreviewAsync",
                Params = new Dictionary<string, object?>
                {
                    ["projectId"] = ProjectId.ToString("D"),
                    ["branch"] = "feature/atlas",
                },
            },
        };

        var result = await dispatcher.DispatchAsync(command, TestContext.Current.CancellationToken);

        Assert.Equal("error", result.Type);
        var error = Assert.IsAssignableFrom<IErrorPayload>(result.Payload);
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            AssertAuthorizationChallenge(error, (int)status, status == HttpStatusCode.Unauthorized ? "invalid_token" : "unauthorized_project");
            return;
        }

        Assert.Equal("ph7-preview-secret", error.RequestId);
        Assert.Equal("secret_detected", error.Code);
        Assert.False(error.Retryable);
        Assert.Equal(422, error.Details!["httpStatus"]);
    }

    /// <summary>Preserves all durable inbox notices and their pinned server ages across typed REPL dispatch.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    [Fact]
    public async Task ReplReturnsDurableInboxWithExactReviewIdentity()
    {
        using var handler = new ReviewInboxHandler();
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
        });
        var policy = new KnownUnsafeClientMutationPolicy(() => new ClientMutationPolicyState(RequiredForMutations: true));
        var repl = new GenericClientPassthrough(client, policy);
        var args = new Dictionary<string, object?> { ["projectId"] = ProjectId.ToString("D"), ["branch"] = "feature/atlas" };
        var boxed = await repl.InvokeAsync("federation", nameof(FederationClient.GetProjectReviewInboxAsync), args,
            TestContext.Current.CancellationToken);
        var result = Assert.IsType<FederationProjectReviewInbox>(boxed);
        Assert.Equal((ProjectId, "feature/atlas"), (result.ProjectId, result.Branch));
        Assert.Collection(result.Items,
            item => Assert.Equal((ReviewId, "warning", (int?)900), (item.Id, item.Severity, item.AgeSeconds)),
            item => Assert.Equal((ReviewId, "critical", (int?)86400), (item.Id, item.Severity, item.AgeSeconds)));
    }

    /// <summary>Checks the exact inbox read route and supplies durable entries from the pinned contract.</summary>
    private sealed class ReviewInboxHandler : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/qbrainai/federation/projects/{ProjectId:D}/conflicts/inbox?branch=feature%2Fatlas",
                request.RequestUri!.PathAndQuery);
            var payload = JsonSerializer.Serialize(new
            {
                contractVersion = 1, projectId = ProjectId, branch = "feature/atlas",
                items = new[]
                {
                    new { id = ReviewId, severity = "warning", ageSeconds = 900, observedAt = "2026-12-16T12:15:00Z" },
                    new { id = ReviewId, severity = "critical", ageSeconds = 86400, observedAt = "2026-12-17T12:00:00Z" },
                },
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Returns an explicit preview refusal without returning any row data.</summary>
    private sealed class RefusingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/qbrainai/federation/projects/{ProjectId:D}/commit-preview", request.RequestUri!.AbsolutePath);
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Task.FromResult(new HttpResponseMessage(status));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
            {
                Content = new StringContent("""{"code":"secret_detected","message":"Preview refused","retryable":false}""",
                    System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Provides one independently defined high-precision branch change over the REST route.</summary>
    private sealed class DiffHandler : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/qbrainai/federation/projects/{ProjectId:D}/diff", request.RequestUri!.AbsolutePath);
            Assert.Equal("?branch=feature%2Fatlas&from=HEAD&to=WORKING", request.RequestUri.Query);
            var payload = $$$"""
                {"contractVersion":1,"projectId":"{{{ProjectId:D}}}","branch":"feature/atlas",
                "changes":[{"table":"TodoItems","kind":"modified","before":{"PriceExact":1234567890.123456789},
                "after":{"PriceExact":null}}]}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Returns a known server branch status after verifying the exact REST request.</summary>
    private sealed class StatusHandler(int age, string severity, int? auditPending = null,
        int? ahead = null, int? behind = null, string? connectivity = null, long? workerEpoch = null,
        string? publicationState = null) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/qbrainai/federation/projects/{ProjectId:D}/status", request.RequestUri!.AbsolutePath);
            Assert.Equal("?branch=feature%2Fatlas", request.RequestUri.Query);
            var body = JsonSerializer.SerializeToNode(new
            {
                contractVersion = 1, projectId = ProjectId, branch = "feature/atlas",
                localHead = "C0", publishedHead = "A1", dirty = true, waitingLocalWorkAgeSeconds = age,
                ahead, behind, connectivity, workerEpoch, publicationState,
                waitingLocalWorkSeverity = severity, oldestReviewAgeSeconds = age, reviewCount = 1,
                reviews = new[] { new { reviewId = ReviewId, ageSeconds = age, severity } },
                editingLeaseActive = true, editingOwnerSubjectId = "editor-atlas",
                editingLeaseExpiresUtc = new DateTimeOffset(2026, 12, 16, 21, 0, 0, TimeSpan.Zero),
            })!.AsObject();
            if (auditPending is { } count)
                body["auditPendingCount"] = count;

            var payload = body.ToJsonString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}
