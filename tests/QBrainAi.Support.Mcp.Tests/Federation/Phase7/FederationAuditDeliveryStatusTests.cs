using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using QBrainAi.Client;
using QBrainAi.Repl.Core;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Verifies project-scoped reporting of local audit delivery evidence.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-184 ac-AuditReachesHub and ac-AuditRetryIdempotent,
/// FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-AUDIT-004, TR-MCP-FEDERATION-010 and TEST-MCP-231/232.</remarks>
public sealed class FederationAuditDeliveryStatusTests
{
    private static readonly Guid Project = new("25634a42-8059-4147-a06e-5fce0a4337be");
    private const string Path = "/qbrainai/federation/projects/25634a42-8059-4147-a06e-5fce0a4337be/audit/delivery-status";

    /// <summary>Requires exact project and node identity, independent pending and acknowledged counts, and a read-only call.</summary>
    [Theory]
    [InlineData("pending")]
    [InlineData("acknowledged")]
    [InlineData("empty")]
    [InlineData("wrong_project")]
    [InlineData("wrong_node")]
    [InlineData("wrong_pending_count")]
    [InlineData("wrong_receipt_count")]
    public async Task MockContractDiscriminatesScopeAndPersistedReceipts(string scenario)
    {
        using var endpoint = new AuditEndpoint(scenario);
        using var http = new HttpClient(endpoint) { BaseAddress = new("http://localhost:7147") };
        http.DefaultRequestHeaders.Add("X-Api-Key", "fixture-workspace-key");
        using var reply = await http.GetAsync(Path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        var wire = await reply.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        switch (scenario)
        {
            case "pending":
                AssertStatus(wire, 1, 0);
                break;
            case "acknowledged":
                AssertStatus(wire, 0, 1);
                break;
            case "empty":
                AssertStatus(wire, 0, 0);
                break;
            default:
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertStatus(wire, 1, 0));
                break;
        }

        Assert.Equal(1, endpoint.Calls);
    }

    /// <summary>Uses the same status assertions through the real typed client and read-only plugin passthrough.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-184 ac-AuditReachesHub,
    /// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-010 and TEST-MCP-231/232.</remarks>
    [Theory]
    [InlineData("pending", 1, 0)]
    [InlineData("acknowledged", 0, 1)]
    [InlineData("empty", 0, 0)]
    public async Task TypedClientAndReadOnlyReplPreserveDeliveryEvidence(string scenario, int pending, int acknowledged)
    {
        using var endpoint = new AuditEndpoint(scenario);
        using var http = new HttpClient(endpoint);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "fixture-workspace-key",
        });
        var policy = new KnownUnsafeClientMutationPolicy(() => new ClientMutationPolicyState(RequiredForMutations: true));
        var repl = new GenericClientPassthrough(client, policy);
        var result = await repl.InvokeAsync("federation", nameof(FederationClient.GetProjectAuditDeliveryStatusAsync),
            new Dictionary<string, object?> { ["projectId"] = Project }, TestContext.Current.CancellationToken);
        AssertStatus(JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web), pending, acknowledged);
        Assert.Equal(1, endpoint.Calls);
    }

    /// <summary>Checks local outbox state without requiring branch activity or a fresh network lookup.</summary>
    private static void AssertStatus(JsonElement status, int pending, int acknowledged)
    {
        Assert.Equal(1, status.GetProperty("contractVersion").GetInt32());
        Assert.Equal(Project, status.GetProperty("projectId").GetGuid());
        Assert.Equal("LG", status.GetProperty("nodeId").GetString());
        Assert.Equal(pending, status.GetProperty("pending").GetInt32());
        Assert.Equal(acknowledged, status.GetProperty("locallyAcknowledged").GetInt32());
        Assert.Equal(5, status.EnumerateObject().Count());
    }

    /// <summary>Returns only the scoped audit status fixture and records transport interactions.</summary>
    private sealed class AuditEndpoint(string scenario) : HttpMessageHandler
    {
        /// <summary>Number of requests issued through the exact workspace fixture.</summary>
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Path, request.RequestUri!.PathAndQuery);
            Assert.Null(request.Content);
            Assert.Equal("fixture-workspace-key", Assert.Single(request.Headers.GetValues("X-Api-Key")));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    contractVersion = 1,
                    projectId = scenario == "wrong_project" ? Guid.Empty : Project,
                    nodeId = scenario == "wrong_node" ? "LA" : "LG",
                    pending = scenario is "acknowledged" or "empty" or "wrong_pending_count" ? 0 : 1,
                    locallyAcknowledged = scenario is "acknowledged" or "wrong_receipt_count" ? 1 : 0
                }),
            });
        }
    }
}