using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using QBrainAi.Client;
using QBrainAi.Client.Models;
using QBrainAi.Repl.Core;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Pins discoverable project selection and nonempty clone refusal to the plugin wire contract.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-002/003, FR-MCP-176 ac-PluginEnrollmentDiagnostics and ac-CloneRefusesNonemptyTarget;
/// TR-MCP-FEDERATION-003/010, TEST-MCP-224/231.</remarks>
public sealed class FederationEnrollmentSurfaceTests
{
    private static readonly Guid Project = new("25634a42-8059-4147-a06e-5fce0a4337be");
    private static readonly Guid Request = new("39009b14-14f8-40ae-b607-f31644ad3458");
    private const string Branch = "feature/search";
    private const string WorkspaceKey = "fixture-exact-project-key";
    private const string Message = "Select an empty clone destination for this project and retry.";
    private const string DiscoveryPath = "/qbrainai/federation/projects/enrollment";

    /// <summary>Exercises discovery, scoped clone refusal and negative controls before binding production transport.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("foreign-project")]
    [InlineData("absent-remediation")]
    [InlineData("wrong-branch")]
    public async Task CloneDiagnosticMockGate(string? fault)
    {
        using var handler = new EnrollmentHandler(fault);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7147") };
        client.DefaultRequestHeaders.Add("X-Api-Key", WorkspaceKey);
        var ct = TestContext.Current.CancellationToken;
        using var discovery = await client.GetAsync(DiscoveryPath, ct);
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        using var project = JsonDocument.Parse(await discovery.Content.ReadAsStringAsync(ct));
        AssertEnrollment(project.RootElement);
        using var reply = await client.PostAsJsonAsync($"/qbrainai/federation/projects/{Project:D}/clone",
            new { requestId = Request, branch = Branch }, ct);
        Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
        using var refused = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(ct));
        var refusal = refused.RootElement;
        Assert.Equal("target_not_empty", refusal.GetProperty("code").GetString());
        if (fault is null)
            AssertRefusedTarget(refusal.GetProperty("details"));
        else
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertRefusedTarget(refusal.GetProperty("details")));

        Assert.Equal(2, handler.Calls);
        Assert.Equal("TODO-X", handler.TargetContents);
    }

    /// <summary>Binds discovery and target refusal through the real SDK and generic plugin dispatcher.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
    [Fact]
    public async Task TypedWorkspaceDiscoveryAndClonePreserveScopedDiagnostic()
    {
        using var handler = new EnrollmentHandler();
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = WorkspaceKey,
        });
        var readPolicy = new KnownUnsafeClientMutationPolicy(() => new ClientMutationPolicyState(RequiredForMutations: true));
        var readOnly = new GenericClientPassthrough(client, readPolicy);
        var ct = TestContext.Current.CancellationToken;
        var selection = await readOnly.InvokeAsync("federation", nameof(FederationClient.GetWorkspaceEnrollmentAsync), [], ct);
        AssertEnrollment(JsonSerializer.SerializeToElement(selection, JsonSerializerOptions.Web));
        Assert.False(readPolicy.Evaluate("federation", nameof(FederationClient.CloneProjectAsync), new Dictionary<string, object?>()).Allowed);

        var repl = new GenericClientPassthrough(client);
        var refused = await Assert.ThrowsAsync<McpConflictException>(() => repl.InvokeAsync(
            "federation", nameof(FederationClient.CloneProjectAsync), new Dictionary<string, object?>
            {
                ["projectId"] = Project,
                ["request"] = new FederationProjectCloneRequest(Request, Branch),
            }, ct));
        Assert.Equal(409, refused.StatusCode);
        Assert.Equal("target_not_empty", refused.ErrorCode);
        Assert.True(refused.ErrorDetails.HasValue);
        AssertRefusedTarget(refused.ErrorDetails.Value);
        Assert.Equal(2, handler.Calls);
    }

    /// <summary>Checks that discovery resolves exactly the authorized project and selected branch.</summary>
    private static void AssertEnrollment(JsonElement project)
    {
        Assert.Equal(1, project.GetProperty("contractVersion").GetInt32());
        Assert.Equal(Project, project.GetProperty("projectId").GetGuid());
        Assert.Equal(Branch, project.GetProperty("branch").GetString());
        Assert.Equal("S1", project.GetProperty("schemaVersion").GetString());
    }

    /// <summary>Checks the stable diagnostic target and operator remediation in the same response.</summary>
    private static void AssertRefusedTarget(JsonElement details)
    {
        Assert.Equal(Project, details.GetProperty("projectId").GetGuid());
        Assert.Equal(Branch, details.GetProperty("branch").GetString());
        Assert.Equal(Message, details.GetProperty("remediation").GetString());
    }

    /// <summary>Returns pinned refused-target evidence without accepting any fallback project or path.</summary>
    private sealed class EnrollmentHandler(string? fault = null) : HttpMessageHandler
    {
        /// <summary>Records whether the adapter did anything beyond one discovery and one clone request.</summary>
        internal int Calls { get; private set; }
        /// <summary>Independently pinned destination data.</summary>
        internal string TargetContents => "TODO-X";

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(WorkspaceKey, Assert.Single(request.Headers.GetValues("X-Api-Key")));
            Assert.Null(request.Headers.Authorization);
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal(DiscoveryPath, request.RequestUri!.PathAndQuery);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { contractVersion = 1, projectId = Project, branch = Branch, schemaVersion = "S1" }),
                };
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/qbrainai/federation/projects/{Project:D}/clone", request.RequestUri!.PathAndQuery);
            using var requestBody = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(Request, requestBody.RootElement.GetProperty("requestId").GetGuid());
            Assert.Equal(Branch, requestBody.RootElement.GetProperty("branch").GetString());
            Assert.Equal(2, requestBody.RootElement.EnumerateObject().Count());
            return new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new
                {
                    contractVersion = 1, code = "target_not_empty", projectId = Project, branch = Branch, requestId = Request,
                    retryable = false,
                    details = new
                    {
                        projectId = fault == "foreign-project" ? Guid.Empty : Project,
                        branch = fault == "wrong-branch" ? "main" : Branch,
                        remediation = fault == "absent-remediation" ? null : Message,
                    },
                }),
            };
        }
    }
}