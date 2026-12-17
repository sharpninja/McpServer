using System.Net;
using System.Net.Http;
using System.Text.Json;
using QBrainAi.Client.Models;

namespace QBrainAi.Client.Tests.Federation;

/// <summary>Checks maintenance wire parity and exact receipt scope with an independent HTTP fixture.</summary>
/// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-186
/// ac-DirtyDraftBlocksBinaryUpgrade and ac-ContractBlockedUntilLocalBranchesAttested,
/// TR-MCP-FEDERATION-010/013, TEST-MCP-231/234.</remarks>
public sealed class FederationMaintenanceClientTests
{
    private static readonly Guid Project = new("b195b398-7135-4200-991f-4f9a9e7b3410");
    private static readonly Guid Request = new("36cd868a-57a2-4f22-8b83-f83787b009fc");
    private static readonly Guid Epoch = new("dfd424ea-92f3-4a90-95ba-dfdff61c0ede");
    private const string Inventory = """
        {"projectId":"b195b398-7135-4200-991f-4f9a9e7b3410","nodeId":"A","binaryVersion":"1","schemaVersion":"S1","fingerprint":"observed","branches":[{"branch":"feature","head":"local","committedRoot":"committed","stagedRoot":"staged","workingRoot":"draft","parents":["parent"]}]}
        """;

    /// <summary>Status reports the exact draft footprint for the selected project.</summary>
    [Fact]
    public async Task StatusPreservesBranchEvidence()
    {
        var handler = new MockHttpHandler(HttpStatusCode.OK, Inventory);
        using var http = NewHttp(handler);
        var result = await NewClient(http).GetMaintenanceStatusAsync(Project, TestContext.Current.CancellationToken);
        AssertStatus(handler, JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web), Project);
    }

    /// <summary>Demonstrates that the assertions reject a success response for another project.</summary>
    [Fact]
    public async Task DetectsWrongProjectReceipt()
    {
        var wrong = Inventory.Replace(Project.ToString("D"), Guid.Empty.ToString("D"), StringComparison.Ordinal);
        var handler = new MockHttpHandler(HttpStatusCode.OK, wrong);
        using var http = NewHttp(handler);
        var error = await Assert.ThrowsAsync<McpConflictException>(() =>
            NewClient(http).GetMaintenanceStatusAsync(Project, TestContext.Current.CancellationToken));
        Assert.Equal("invalid_request", error.ErrorCode);
        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
    }

    private static HttpClient NewHttp(MockHttpHandler handler) => new(handler);

    private static FederationClient NewClient(HttpClient http) => new(http, new QBrainAiClientOptions
    {
        BaseUrl = new Uri("http://localhost:7147"),
        BearerToken = "scripted-operator",
    });

    private static void AssertStatus(MockHttpHandler handler, JsonElement result, Guid project)
    {
        var request = Assert.IsType<HttpRequestMessage>(handler.LastRequest);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"/qbrainai/federation/maintenance/status?projectId={project:D}", request.RequestUri!.PathAndQuery);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.False(request.Headers.Contains("X-Api-Key"));
        Assert.Equal(project, result.GetProperty("projectId").GetGuid());
        Assert.Equal("observed", result.GetProperty("fingerprint").GetString());
        var branch = Assert.Single(result.GetProperty("branches").EnumerateArray());
        Assert.Equal("feature", branch.GetProperty("branch").GetString());
        Assert.Equal("local", branch.GetProperty("head").GetString());
        Assert.Equal("committed", branch.GetProperty("committedRoot").GetString());
        Assert.Equal("staged", branch.GetProperty("stagedRoot").GetString());
        Assert.Equal("draft", branch.GetProperty("workingRoot").GetString());
        Assert.Equal("parent", Assert.Single(branch.GetProperty("parents").EnumerateArray()).GetString());
    }

    /// <summary>Attestation and preflight use the same exact target envelope on their separate routes.</summary>
    [Theory]
    [InlineData("attest")]
    [InlineData("preflight")]
    public async Task UsesExactMaintenanceEvidence(string operation)
    {
        var input = new
        {
            projectId = Project,
            requestId = Request,
            maintenanceEpoch = Epoch,
            operation = "binary",
            targetBinaryVersion = "2",
            targetSchemaVersion = "S1",
            inventoryFingerprint = "observed",
            targetBinarySha256 = new string('a', 64)
        };
        using var inventory = JsonDocument.Parse(Inventory);
        var response = JsonSerializer.Serialize(new
        {
            request = input,
            inventory = inventory.RootElement,
            actor = "operator",
            attestedUtc = DateTimeOffset.Parse("2026-12-16T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture)
        });
        var handler = new MockHttpHandler(HttpStatusCode.OK, response);
        using var http = NewHttp(handler);
        var token = TestContext.Current.CancellationToken;
        var request = new FederationMaintenanceRequest(Project, Request, Epoch, "binary", "2", "S1", null,
            "observed", TargetBinarySha256: new string('a', 64));
        var client = NewClient(http);
        var receipt = operation == "attest"
            ? await client.AttestMaintenanceAsync(request, token)
            : await client.PreflightMaintenanceAsync(request, token);
        var result = JsonSerializer.SerializeToElement(receipt, JsonSerializerOptions.Web);

        var sent = Assert.IsType<HttpRequestMessage>(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal($"/qbrainai/federation/maintenance/{operation}", sent.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", sent.Headers.Authorization?.Scheme);
        Assert.False(sent.Headers.Contains("X-Api-Key"));
        using var body = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(JsonSerializer.Serialize(input), JsonSerializer.Serialize(body.RootElement));
        Assert.Equal(request, receipt.Request);
        Assert.Equal(Request, result.GetProperty("request").GetProperty("requestId").GetGuid());
        Assert.Equal("observed", result.GetProperty("inventory").GetProperty("fingerprint").GetString());
        Assert.Equal("operator", result.GetProperty("actor").GetString());
    }
}