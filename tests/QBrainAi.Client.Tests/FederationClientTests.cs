using System;
using System.Net;
using System.Net.Http;
using QBrainAi.Client.Models;
using Xunit;

namespace QBrainAi.Client.Tests;

/// <summary>
/// Unit tests for <see cref="FederationClient"/>. Validates correct HTTP method,
/// URL construction, request/response serialization for all federation endpoints.
/// FR-MCP-077, FR-MCP-085.
/// </summary>
public sealed class FederationClientTests
{
    private static readonly QBrainAiClientOptions DefaultOptions = new()
    {
        BaseUrl = new Uri("http://localhost:7147"),
        ApiKey = "test-key"
    };

    /// <summary>Proves that the request assertions detect wrong agent provenance and authority substitution.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-001/003, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-010/012, TEST-MCP-231/233.</remarks>
    [Fact]
    public void MigrationOperatorProvenanceMockGate()
    {
        using var valid = MakeRequest("Codex", "fixture-operator");
        AssertMigrationOperatorRequest(valid);
        using var wrongAgent = MakeRequest("ClaudeCode", "fixture-operator");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertMigrationOperatorRequest(wrongAgent));
        using var noAgent = MakeRequest(null, "fixture-operator");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertMigrationOperatorRequest(noAgent));
        using var wrongGrant = MakeRequest("Codex", null);
        wrongGrant.Headers.Add("X-Api-Key", "fixture-agent-key");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertMigrationOperatorRequest(wrongGrant));

        static HttpRequestMessage MakeRequest(string? agent, string? bearer)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:7147/qbrainai/federation/migration/verify");
            if (agent is not null)
                request.Headers.Add("X-Federation-Agent", agent);
            if (bearer is not null)
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("X-Workspace-Path", "C:/Fixture/Atlas");
            return request;
        }
    }

    /// <summary>Checks provenance on the typed client request from an explicit operator session.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, TEST-MCP-231/233.</remarks>
    [Fact]
    public async System.Threading.Tasks.Task MigrationVerifySendsAgentAndOperatorSeparately()
    {
        using var handler = new MockHttpHandler(HttpStatusCode.Conflict, """{"error":"invalid_migration_scope"}""");
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "fixture-agent-key",
            BearerToken = "fixture-operator",
            WorkspacePath = "C:/Fixture/Atlas",
            FederationAgent = FederationAgentSource.Codex,
        });
        var attempt = new FederationMigrationExecutionRequest(Guid.NewGuid(), Guid.NewGuid(), "fixture",
            new string('a', 64), new string('b', 64));
        var error = await Assert.ThrowsAsync<McpConflictException>(() => client.Federation.ExecuteMigrationAsync(
            FederationMigrationOperation.Verify, attempt, TestContext.Current.CancellationToken));
        Assert.Equal("invalid_migration_scope", error.ErrorCode);
        AssertMigrationOperatorRequest(Assert.IsType<HttpRequestMessage>(handler.LastRequest));
    }

    /// <summary>Legacy executable and SDK callers can omit attribution and keep the existing endpoint contract.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-231.</remarks>
    [Theory]
    [InlineData(null)]
    [InlineData((FederationAgentSource)100)]
    public async System.Threading.Tasks.Task UnknownMigrationAgentSourceIsOmitted(FederationAgentSource? source)
    {
        using var handler = new MockHttpHandler(HttpStatusCode.Conflict, """{"error":"invalid_migration_scope"}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, new QBrainAiClientOptions
        {
            BearerToken = "fixture-operator",
            WorkspacePath = "C:/Fixture/Atlas",
            FederationAgent = source,
        });
        var attempt = new FederationMigrationExecutionRequest(Guid.NewGuid(), Guid.NewGuid(), "fixture",
            new string('a', 64), new string('b', 64));
        await Assert.ThrowsAsync<McpConflictException>(() => client.ExecuteMigrationAsync(
            FederationMigrationOperation.Verify, attempt, TestContext.Current.CancellationToken));
        var request = Assert.IsType<HttpRequestMessage>(handler.LastRequest);
        Assert.False(request.Headers.Contains("X-Federation-Agent"));
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
    }

    /// <summary>Checks the exact migration request's independent source and authorization values.</summary>
    private static void AssertMigrationOperatorRequest(HttpRequestMessage request)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/qbrainai/federation/migration/verify", request.RequestUri!.AbsolutePath);
        Assert.True(request.Headers.TryGetValues("X-Federation-Agent", out var values));
        Assert.Equal("Codex", Assert.Single(values));
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal("fixture-operator", request.Headers.Authorization?.Parameter);
        Assert.False(request.Headers.Contains("X-Api-Key"));
        Assert.Equal("C:/Fixture/Atlas", Assert.Single(request.Headers.GetValues("X-Workspace-Path")));
    }

    [Fact]
    public async System.Threading.Tasks.Task GetStatusAsync_SendsCorrectRequest()
    {
        var handler = new MockHttpHandler(
            HttpStatusCode.OK,
            """
            {"enabled":true,"role":"Hub","configuredRole":"Hub","hubBaseUrl":"http://hub:7147","proxyId":"PAYTON-LEGION2","proxyCount":2,"hostedWorkspaceCount":5,"queueDepth":3,"fanoutDepth":4,"conflictCount":1,"staleReadStatus":"stale","targets":[],"workspaceRoutes":[]}
            """);
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.GetStatusAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Get, handler.LastRequest.Method);
        Assert.Contains("/qbrainai/federation/status", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.True(result.Enabled);
        Assert.Equal("Hub", result.Role);
        Assert.Equal("Hub", result.ConfiguredRole);
        Assert.Equal("http://hub:7147", result.HubBaseUrl);
        Assert.Equal("PAYTON-LEGION2", result.ProxyId);
        Assert.Equal(2, result.ProxyCount);
        Assert.Equal(5, result.HostedWorkspaceCount);
        Assert.Equal(3, result.QueueDepth);
        Assert.Equal(4, result.FanoutDepth);
        Assert.Equal(1, result.ConflictCount);
        Assert.Equal("stale", result.StaleReadStatus);
    }

    [Fact]
    public async System.Threading.Tasks.Task EnableAsync_PostsCorrectUrl()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"enabled":true,"targets":[],"workspaceRoutes":[]}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.EnableAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/enable", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.True(result.Enabled);
    }

    [Fact]
    public async System.Threading.Tasks.Task DisableAsync_PostsCorrectUrl()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"enabled":false,"targets":[],"workspaceRoutes":[]}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.DisableAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/disable", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.False(result.Enabled);
    }

    [Fact]
    public async System.Threading.Tasks.Task ListTargetsAsync_SendsGet()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """[{"name":"remote1","baseUrl":"http://r:7148","hasApiKey":false,"isDefault":true}]""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.ListTargetsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/targets", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Single(result);
        Assert.Equal("remote1", result[0].Name);
        Assert.True(result[0].IsDefault);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddTargetAsync_PostsBodyAndDeserializes()
    {
        var handler = new MockHttpHandler(HttpStatusCode.Created, """{"name":"new-target","baseUrl":"http://r:7148","hasApiKey":true,"isDefault":false}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.AddTargetAsync(new FederationTargetAddRequest
        {
            Name = "new-target",
            BaseUrl = "http://r:7148",
            ApiKey = "secret"
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/targets", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("new-target", handler.LastRequestBody);
        Assert.Equal("new-target", result.Name);
        Assert.True(result.HasApiKey);
    }

    [Fact]
    public async System.Threading.Tasks.Task RemoveTargetAsync_SendsDelete()
    {
        var handler = new MockHttpHandler(HttpStatusCode.NoContent, "");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var status = await client.RemoveTargetAsync("old-target", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Delete, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/targets/old-target", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal(HttpStatusCode.NoContent, status);
    }

    [Fact]
    public async System.Threading.Tasks.Task SetDefaultTargetAsync_PostsCorrectUrl()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"enabled":true,"targets":[],"workspaceRoutes":[]}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.SetDefaultTargetAsync("primary", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/targets/primary/set-default", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.True(result.Enabled);
    }

    [Fact]
    public async System.Threading.Tasks.Task ClearDefaultTargetAsync_SendsDelete()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"enabled":true,"targets":[],"workspaceRoutes":[]}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.ClearDefaultTargetAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Delete, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/targets/default", handler.LastRequest.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddRouteAsync_PostsBodyAndDeserializes()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """[{"workspacePath":"C:\\proj","targetName":"remote1"}]""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.AddRouteAsync(new WorkspaceRouteRequest
        {
            WorkspacePath = @"C:\proj",
            TargetName = "remote1"
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/routes", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Single(result);
        Assert.Equal("remote1", result[0].TargetName);
    }

    [Fact]
    public async System.Threading.Tasks.Task RemoveRouteAsync_SendsDeleteWithBody()
    {
        var handler = new MockHttpHandler(HttpStatusCode.NoContent, "");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var status = await client.RemoveRouteAsync(new WorkspaceRouteRequest
        {
            WorkspacePath = @"C:\proj",
            TargetName = "remote1"
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Delete, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/routes", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal(HttpStatusCode.NoContent, status);
    }

    [Fact]
    public async System.Threading.Tasks.Task GetConnectionAsync_SendsWorkspaceName()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"baseUrl":"http://host:7147","port":7147,"apiKey":"ws-token"}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.GetConnectionAsync("MyProject", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Contains("workspaceName=MyProject", handler.LastRequest.RequestUri!.Query);
        Assert.Equal(7147, result.Port);
        Assert.Equal("ws-token", result.ApiKey);
    }

    [Fact]
    public async System.Threading.Tasks.Task DiscoverFromTunnelsAsync_PostsCorrectUrl()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"discovered":1,"targets":[{"name":"ngrok","baseUrl":"https://abc.ngrok.io","hasApiKey":false,"isDefault":false}]}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.DiscoverFromTunnelsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/targets/discover-from-tunnels", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal(1, result.Discovered);
        Assert.Single(result.Targets);
    }

    [Fact]
    public async System.Threading.Tasks.Task ListProxiesAsync_GetsProxyInventory()
    {
        var handler = new MockHttpHandler(
            HttpStatusCode.OK,
            """[{"proxyId":"PAYTON-LEGION2","displayName":"PAYTON-LEGION2","role":"LocalProxy","baseUrl":"http://PAYTON-LEGION2:7147","status":"online","workspaceCount":1}]""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.ListProxiesAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/proxies", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Single(result);
        Assert.Equal("PAYTON-LEGION2", result[0].ProxyId);
        Assert.Equal(1, result[0].WorkspaceCount);
    }

    [Fact]
    public async System.Threading.Tasks.Task EnrollProxyAsync_PostsEnrollmentPayload()
    {
        var handler = new MockHttpHandler(
            HttpStatusCode.OK,
            """{"proxyId":"PAYTON-LEGION2","accepted":true,"serverTimeUtc":"2026-05-21T22:00:00Z","heartbeatSeconds":30}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.EnrollProxyAsync(new FederationEnrollmentRequest
        {
            ProxyId = "PAYTON-LEGION2",
            DisplayName = "PAYTON-LEGION2",
            BaseUrl = "http://PAYTON-LEGION2:7147",
            EnrollmentToken = "secret",
            Workspaces =
            [
                new FederationWorkspaceRegistrationRequest
                {
                    WorkspaceName = "QBrainAi",
                    WorkspacePath = @"Q:\__mcp_unit_test__\QBrainAi",
                    Version = "v1",
                },
            ],
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/proxies/enroll", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("PAYTON-LEGION2", handler.LastRequestBody);
        Assert.Contains("QBrainAi", handler.LastRequestBody);
        Assert.True(result.Accepted);
        Assert.Equal("PAYTON-LEGION2", result.ProxyId);
        Assert.Equal(30, result.HeartbeatSeconds);
    }

    [Fact]
    public async System.Threading.Tasks.Task HeartbeatAsync_PostsProxyHeartbeat()
    {
        var handler = new MockHttpHandler(
            HttpStatusCode.OK,
            """{"proxyId":"PAYTON-LEGION2","recordedAtUtc":"2026-05-21T22:00:00Z","queueDepth":2,"conflictCount":1}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.HeartbeatAsync("PAYTON-LEGION2", new FederationHeartbeatRequest
        {
            Status = "online",
            Workspaces =
            [
                new FederationWorkspaceRegistrationRequest
                {
                    WorkspaceName = "QBrainAi",
                    WorkspacePath = @"Q:\__mcp_unit_test__\QBrainAi",
                },
            ],
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/proxies/PAYTON-LEGION2/heartbeat", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("\"status\":\"online\"", handler.LastRequestBody);
        Assert.Equal(2, result.QueueDepth);
        Assert.Equal(1, result.ConflictCount);
    }

    [Fact]
    public async System.Threading.Tasks.Task RegisterWorkspaceAsync_PostsProxyWorkspace()
    {
        var handler = new MockHttpHandler(
            HttpStatusCode.OK,
            """{"globalWorkspaceId":"PAYTON-LEGION2:mcpserver","proxyId":"PAYTON-LEGION2","workspaceName":"QBrainAi","workspacePath":"Q:\\__mcp_unit_test__\\QBrainAi","isEnabled":true,"version":"v1","lastSeenUtc":"2026-05-21T22:00:00Z"}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.RegisterWorkspaceAsync("PAYTON-LEGION2", new FederationWorkspaceRegistrationRequest
        {
            GlobalWorkspaceId = "PAYTON-LEGION2:mcpserver",
            WorkspaceName = "QBrainAi",
            WorkspacePath = @"Q:\__mcp_unit_test__\QBrainAi",
            IsEnabled = true,
            Version = "v1",
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/proxies/PAYTON-LEGION2/workspaces", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("PAYTON-LEGION2:mcpserver", handler.LastRequestBody);
        Assert.Equal("PAYTON-LEGION2:mcpserver", result.GlobalWorkspaceId);
        Assert.Equal("PAYTON-LEGION2", result.ProxyId);
    }

    [Fact]
    public async System.Threading.Tasks.Task ListWorkspacesAsync_SendsProxyFilter()
    {
        var handler = new MockHttpHandler(
            HttpStatusCode.OK,
            """[{"globalWorkspaceId":"PAYTON-LEGION2:mcpserver","proxyId":"PAYTON-LEGION2","workspaceName":"QBrainAi","workspacePath":"Q:\\__mcp_unit_test__\\QBrainAi","isEnabled":true,"lastSeenUtc":"2026-05-21T22:00:00Z"}]""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.ListWorkspacesAsync("PAYTON-LEGION2", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/workspaces", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("proxyId=PAYTON-LEGION2", handler.LastRequest.RequestUri.Query);
        Assert.Single(result);
        Assert.Equal("QBrainAi", result[0].WorkspaceName);
    }

    [Fact]
    public async System.Threading.Tasks.Task GetQueueStatusAsync_SendsProxyFilter()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"proxyId":"PAYTON-LEGION2","queueDepth":2,"conflictCount":1,"fanoutDepth":3}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.GetQueueStatusAsync("PAYTON-LEGION2", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/queue", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("proxyId=PAYTON-LEGION2", handler.LastRequest.RequestUri.Query);
        Assert.Equal(2, result.QueueDepth);
        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(3, result.FanoutDepth);
    }

    [Fact]
    public async System.Threading.Tasks.Task ListConflictsAsync_SendsFilters()
    {
        var handler = new MockHttpHandler(
            HttpStatusCode.OK,
            """[{"conflictId":"fedconf-1","operationId":"op-1","proxyId":"PAYTON-LEGION2","domain":"todo","resolutionStatus":"open","createdAtUtc":"2026-05-21T22:00:00Z"}]""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.ListConflictsAsync("PAYTON-LEGION2", openOnly: true, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/conflicts", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("proxyId=PAYTON-LEGION2", handler.LastRequest.RequestUri.Query);
        Assert.Contains("openOnly=True", handler.LastRequest.RequestUri.Query);
        Assert.Single(result);
        Assert.Equal("fedconf-1", result[0].ConflictId);
    }

    [Fact]
    public async System.Threading.Tasks.Task GetAdapterCoverageAsync_GetsCoverageDiagnostics()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """[{"domain":"todo","covered":true,"localOnly":false,"applySupported":true}]""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.GetAdapterCoverageAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/adapters", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Single(result);
        Assert.Equal("todo", result[0].Domain);
        Assert.True(result[0].ApplySupported);
    }

    [Fact]
    public async System.Threading.Tasks.Task GetSyncItemsAsync_SendsProxyAndSequenceQuery()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """[{"sequence":7,"operationId":"op-1","proxyId":"PAYTON-LEGION2","domain":"todo"}]""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.GetSyncItemsAsync("PAYTON-LEGION2", 6, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/sync", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("proxyId=PAYTON-LEGION2", handler.LastRequest.RequestUri.Query);
        Assert.Contains("afterSequence=6", handler.LastRequest.RequestUri.Query);
        Assert.Single(result);
        Assert.Equal(7, result[0].Sequence);
    }

    [Fact]
    public async System.Threading.Tasks.Task AcknowledgeSyncAsync_PostsRecipientAck()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"operationId":"op-1","status":"applied","created":false}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.AcknowledgeSyncAsync(7, new FederationSyncAckRequest
        {
            ProxyId = "PAYTON-LEGION2",
            Status = "applied",
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/sync/7/ack", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("PAYTON-LEGION2", handler.LastRequestBody);
        Assert.Equal("applied", result.Status);
    }

    [Fact]
    public async System.Threading.Tasks.Task RecordOperationAsync_PostsOperationIntake()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"operationId":"op-1","status":"accepted","created":true}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.RecordOperationAsync(new FederationOperationRequest
        {
            OperationId = "op-1",
            ProxyId = "PAYTON-LEGION2",
            Domain = "todo",
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/operations", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("PAYTON-LEGION2", handler.LastRequestBody);
        Assert.True(result.Created);
    }

    [Fact]
    public async System.Threading.Tasks.Task AcknowledgeOperationAsync_PostsOperationAck()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"operationId":"op-1","status":"applied","created":false}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.AcknowledgeOperationAsync("op-1", new FederationOperationAckRequest
        {
            Status = "applied",
            HubVersion = "v2",
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/operations/op-1/ack", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("\"status\":\"applied\"", handler.LastRequestBody);
        Assert.Contains("\"hubVersion\":\"v2\"", handler.LastRequestBody);
        Assert.Equal("applied", result.Status);
    }

    [Fact]
    public async System.Threading.Tasks.Task RecordEnvelopeAsync_PostsSignedEnvelope()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"operationId":"op-1","status":"applied","created":false}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.RecordEnvelopeAsync(new FederationExecutionEnvelope
        {
            EnvelopeId = "env-1",
            SourceProxyId = "PAYTON-LEGION2",
            Operation = new FederationOperationRequest
            {
                OperationId = "op-1",
                ProxyId = "PAYTON-LEGION2",
                Domain = "todo",
            },
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/envelopes", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("env-1", handler.LastRequestBody);
        Assert.Equal("applied", result.Status);
    }

    [Fact]
    public async System.Threading.Tasks.Task ResolveConflictAsync_PostsResolution()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"conflictId":"fedconf-1","operationId":"op-1","proxyId":"PAYTON-LEGION2","domain":"todo","resolutionStatus":"hub_wins","createdAtUtc":"2026-05-21T00:00:00Z"}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.ResolveConflictAsync("fedconf-1", new FederationConflictResolutionRequest
        {
            ResolutionStatus = "hub_wins",
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/conflicts/fedconf-1/resolve", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Contains("hub_wins", handler.LastRequestBody);
        Assert.Equal("fedconf-1", result.ConflictId);
    }

    [Fact]
    public async System.Threading.Tasks.Task PushAsync_NoFilter_PostsEmptyTypes()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"succeeded":5,"failed":0,"errors":[]}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.PushAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Contains("/qbrainai/federation/push", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal(5, result.Succeeded);
        Assert.Equal(0, result.Failed);
    }

    [Fact]
    public async System.Threading.Tasks.Task PushAsync_WithTypeFilter_PostsTypes()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"succeeded":3,"failed":1,"errors":["oops"]}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var result = await client.PushAsync(["todos"], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains("todos", handler.LastRequestBody);
        Assert.Equal(3, result.Succeeded);
        Assert.Equal(1, result.Failed);
        Assert.Single(result.Errors);
    }


    /// <summary>Checks the typed alias route escapes exact identifiers and rejects a mismatched lookup response.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-PluginIdentityDiagnostics,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-229/231.</remarks>
    [Theory]
    [InlineData("LAB/01", true)]
    [InlineData("LEGION/02", false)]
    public async System.Threading.Tasks.Task ResolveProjectAliasAsync_ValidatesExactLookup(string returnedOrigin, bool valid)
    {
        const string expectedOrigin = "LAB/01";
        var projectId = Guid.Parse("6ade9061-0017-4a4b-b568-aa3a109e4d31");
        var handler = new MockHttpHandler(HttpStatusCode.OK, $$"""
            {"contractVersion":1,"projectId":"{{projectId:D}}","entityKind":"Todo","legacyId":"TODO&A=7",
             "originNodeId":"{{returnedOrigin}}","canonicalId":"LAB-7"}
            """);
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);
        var lookup = client.ResolveProjectAliasAsync(projectId, "Todo", "TODO&A=7", expectedOrigin,
            TestContext.Current.CancellationToken);

        if (valid)
        {
            var alias = await lookup;
            Assert.Equal("LAB-7", alias.CanonicalId);
        }
        else
        {
            var refusal = await Assert.ThrowsAsync<McpConflictException>(async () => await lookup);
            Assert.Equal("invalid_request", refusal.ErrorCode);
        }

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal($"/qbrainai/federation/projects/{projectId:D}/ids/aliases", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal("?entityKind=Todo&legacyId=TODO%26A%3D7&originNodeId=LAB%2F01", handler.LastRequest.RequestUri.Query);
    }

    /// <summary>Checks that the adapter retains reservation identity on exact retry and sends no caller-supplied node.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-SimultaneousHumanIdReservation,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-230/231.</remarks>
    [Theory]
    [InlineData(HttpStatusCode.Created, true)]
    [InlineData(HttpStatusCode.OK, false)]
    public async System.Threading.Tasks.Task ReserveProjectHumanIdAsync_PreservesHubReceipt(HttpStatusCode status, bool created)
    {
        var projectId = Guid.Parse("6ade9061-0017-4a4b-b568-aa3a109e4d31");
        var requestId = Guid.Parse("c85ae2a4-f75c-4be6-8e49-8410616904b0");
        var reservationId = Guid.Parse("92bcf7b1-a981-4a82-9b06-62bd40e065d2");
        var handler = new MockHttpHandler(status, $$"""
            {"contractVersion":1,"reservationId":"{{reservationId:D}}","created":{{(created ? "true" : "false")}},
             "request":{"projectId":"{{projectId:D}}","requestId":"{{requestId:D}}","entityKind":"Todo",
             "humanId":"IMPL-UNITGREEN-001","nodeId":"LAB"} }
            """);
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var receipt = await client.ReserveProjectHumanIdAsync(projectId, requestId, "Todo", "IMPL-UNITGREEN-001",
            TestContext.Current.CancellationToken);

        Assert.Equal(reservationId, receipt.ReservationId);
        Assert.Equal(created, receipt.Created);
        Assert.Equal(new FederationHumanIdReservationIdentity(requestId, projectId, "Todo", "IMPL-UNITGREEN-001", "LAB"),
            receipt.Request);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal($"/qbrainai/federation/projects/{projectId:D}/ids/reservations", handler.LastRequest.RequestUri!.AbsolutePath);
        var payload = Assert.IsType<string>(handler.LastRequestBody);
        Assert.Contains(requestId.ToString("D"), payload, StringComparison.Ordinal);
        Assert.DoesNotContain("nodeId", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("projectId", payload, StringComparison.Ordinal);
    }

    /// <summary>Preserves the hub's stable collision code without synthesizing a reservation receipt.</summary>
    /// <remarks>2026-12-17: FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
    [Fact]
    public async System.Threading.Tasks.Task ReserveProjectHumanIdAsync_PreservesCollision()
    {
        var handler = new MockHttpHandler(HttpStatusCode.Conflict,
            """{"contractVersion":1,"code":"human_id_reserved","message":"Reservation refused."}""");
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var denied = await Assert.ThrowsAsync<McpConflictException>(() => client.ReserveProjectHumanIdAsync(
            Guid.NewGuid(), Guid.NewGuid(), "Todo", "IMPL-UNITGREEN-001", TestContext.Current.CancellationToken));

        Assert.Equal("human_id_reserved", denied.ErrorCode);
    }

    /// <summary>Reads the actual contract's typed scope and pending review state.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-OldServerReportsUnsupportedCapability,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Fact]
    public async System.Threading.Tasks.Task GetProjectBranchStatusAsync_UsesVersionedBranchScope()
    {
        var projectId = Guid.Parse("b195b398-7135-4200-991f-4f9a9e7b3410");
        var reviewId = Guid.Parse("d80c6803-2641-40ad-bddb-ed08a86046ec");
        var handler = new MockHttpHandler(HttpStatusCode.OK, $$"""
            {"contractVersion":1,"projectId":"{{projectId:D}}","branch":"feature/atlas","localHead":"C0",
            "dirty":true,"publishedHead":"A1","requiredSchemaVersion":"S1","reviewCount":1,
            "reviews":[{"reviewId":"{{reviewId:D}}","severity":"warning","ageSeconds":900}]}
            """);
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var status = await client.GetProjectBranchStatusAsync(projectId, "feature/atlas",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal($"/qbrainai/federation/projects/{projectId:D}/status", handler.LastRequest.RequestUri!.AbsolutePath);
        Assert.Equal("?branch=feature%2Fatlas", handler.LastRequest.RequestUri.Query);
        Assert.Equal(projectId, status.ProjectId);
        Assert.Equal("feature/atlas", status.Branch);
        Assert.Equal("C0", status.LocalHead);
        Assert.Equal("A1", status.PublishedHead);
        Assert.Equal("S1", status.RequiredSchemaVersion);
        Assert.True(status.Dirty);
        Assert.Equal(new FederationBranchReviewStatus(reviewId, "warning", 900), Assert.Single(status.Reviews));
    }

    /// <summary>Reports an unsupported version or absent legacy route through the same read-only HTTP boundary.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-OldServerReportsUnsupportedCapability,
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Theory]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "{\"contractVersion\":2}")]
    [InlineData(HttpStatusCode.NotFound, "")]
    public async System.Threading.Tasks.Task GetProjectBranchStatusAsync_RejectsUnsupportedContract(
        HttpStatusCode status, string response)
    {
        var handler = new MockHttpHandler(status, response);
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, DefaultOptions);

        var exception = await Assert.ThrowsAsync<McpConflictException>(() =>
            client.GetProjectBranchStatusAsync(Guid.NewGuid(), "feature", TestContext.Current.CancellationToken));

        Assert.Equal("unsupported_contract", exception.ErrorCode);
        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
    }

    [Fact]
    public async System.Threading.Tasks.Task FederationClient_ExposedOnFacade()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, """{"enabled":false,"targets":[],"workspaceRoutes":[]}""");
        using var http = new HttpClient(handler);
        var facade = new QBrainAiClient(http, DefaultOptions);

        Assert.NotNull(facade.Federation);

        var result = await facade.Federation.GetStatusAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Enabled);
    }
}
