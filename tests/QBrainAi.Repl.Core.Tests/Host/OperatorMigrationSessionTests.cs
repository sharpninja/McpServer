using QBrainAi.Client;
using QBrainAi.Repl.Core;
using QBrainAi.Repl.Host;

namespace QBrainAi.Repl.Core.Tests.Host;

/// <summary>Exercises separation of operator migration from ordinary wrapper authentication.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187, TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235.</remarks>
public sealed class OperatorMigrationSessionTests
{
    /// <summary>Verifies the explicit invocation uses the intended authentication path exactly once.</summary>
    [Theory]
    [InlineData("Federation", "PlanSeedMigrationAsync", "operator")]
    [InlineData("federation", "ExportMigrationProjectAsync", "operator")]
    [InlineData("federation", "ExecuteMigrationAsync", "operator")]
    [InlineData("federation", "GetProjectBranchStatusAsync", "workspace")]
    [InlineData("federation", "SubmitSyncDemandAsync", "workspace")]
    [InlineData("todo", "ExportMigrationProjectAsync", "workspace")]
    [InlineData("federation", "ExportMigrationProjectAsyncOther", "workspace")]
    public async Task RoutesOnlyApprovedMethods(string client, string method, string expected)
    {
        var ordinary = new RecordingClient("workspace");
        var elevated = new RecordingClient("operator");
        var sut = Create(ordinary, () => elevated);
        var parameters = new Dictionary<string, object?> { ["opaque"] = "approved-arguments" };
        var ct = TestContext.Current.CancellationToken;

        var observed = await sut.InvokeAsync(client, method, parameters, ct);
        Assert.Equal(expected, observed);
        var called = expected == "operator" ? elevated : ordinary;
        var untouched = expected == "operator" ? ordinary : elevated;
        Assert.Equal((client, method, parameters, ct), Assert.Single(called.Calls));
        Assert.Empty(untouched.Calls);
    }

    /// <summary>Checks a missing operator session refuses the protected call without workspace-key fallback.</summary>
    [Fact]
    public async Task MissingOperatorSessionNeverFallsBack()
    {
        var ordinary = new RecordingClient("workspace");
        var sut = Create(ordinary, () => null);
        var failure = await Assert.ThrowsAsync<McpUnauthorizedException>(() => sut.InvokeAsync("federation",
            "ExportMigrationTodosAsync", new(), TestContext.Current.CancellationToken));
        Assert.Equal("invalid_token", failure.ErrorCode);
        Assert.Empty(ordinary.Calls);
    }

    /// <summary>Rejects stale, foreign, or insecure operator sessions using synthetic cache entries.</summary>
    [Theory]
    [InlineData("https://legion.example:7147", "https://legion.example:7147", 31, true)]
    [InlineData("http://localhost:7147", "http://localhost:7147", 31, true)]
    [InlineData("https://legion.example:7147", "https://legion.example:7147", 30, false)]
    [InlineData("https://other.example:7147", "https://legion.example:7147", 31, false)]
    [InlineData("https://legion.example:7443", "https://legion.example:7147", 31, false)]
    [InlineData("http://legion.example:7147", "http://legion.example:7147", 31, false)]
    [InlineData("", "https://legion.example:7147", 31, false)]
    public void OperatorSessionRequiresExactCurrentOrigin(string signedInOrigin, string requested, int expiresIn, bool accepted)
    {
        var now = DateTimeOffset.UnixEpoch;
        var cached = new LoginHandler.CachedToken
        {
            ApiOrigin = signedInOrigin,
            AccessToken = "synthetic-operator-token",
            ExpiresAtUtc = now.UtcDateTime.AddSeconds(expiresIn),
        };

        Assert.Equal(accepted ? cached.AccessToken : null,
            LoginHandler.GetOperatorAccessToken(cached, new Uri(requested), now));
    }

    /// <summary>Accepts an embedded legacy session only when the cached issuer and token endpoint match the origin.</summary>
    [Theory]
    [InlineData("https://legion.example:7147", "https://legion.example:7147/connect/token", true)]
    [InlineData("https://legion.example:7443", "https://legion.example:7147/connect/token", false)]
    [InlineData("https://legion.example:7147", "https://other.example:7147/connect/token", false)]
    public void LegacyEmbeddedSessionRequiresIssuerAndEndpoint(string issuer, string tokenEndpoint, bool accepted)
    {
        var now = DateTimeOffset.UnixEpoch;
        var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(issuer: issuer);
        var cached = new LoginHandler.CachedToken
        {
            TokenEndpoint = tokenEndpoint,
            AccessToken = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(jwt),
            ExpiresAtUtc = now.UtcDateTime.AddMinutes(1),
        };

        Assert.Equal(accepted ? cached.AccessToken : null,
            LoginHandler.GetOperatorAccessToken(cached, new Uri("https://legion.example:7147"), now));
    }

    /// <summary>Observes the actual typed client's outgoing authorization for export and ordinary branch status.</summary>
    [Fact]
    public async Task OperatorCredentialRemainsOnTheExplicitExportRequest()
    {
        var project = Guid.Parse("6912a177-f931-4d9b-a543-1e43f8db8160");
        using var wire = new MigrationWire(project);
        using var http = new HttpClient(wire);
        var options = new QBrainAiClientOptions
        {
            BaseUrl = new Uri("https://legion.example:7147"),
            WorkspacePath = "F:/Fixture/Atlas",
            ApiKey = "synthetic-workspace-key",
            FederationAgent = FederationAgentSource.Codex,
        };
        var policy = new KnownUnsafeClientMutationPolicy(() => new ClientMutationPolicyState(RequiredForMutations: false));
        var ordinary = new GenericClientPassthrough(new QBrainAiClient(http, options), policy);
        var sessionsRead = 0;
        var sut = new OperatorMigrationPassthrough(ordinary, () =>
            OperatorMigrationPassthrough.CreateOperatorClient(options, server =>
            {
                Assert.Equal(options.BaseUrl, server);
                sessionsRead++;
                return "synthetic-operator-token";
            }, policy, http));
        var ct = TestContext.Current.CancellationToken;

        var receipt = Assert.IsType<Dictionary<string, object?>>(await sut.InvokeAsync(
            "federation", nameof(FederationClient.ExportMigrationTodosAsync), new()
            {
                ["request"] = new QBrainAi.Client.Models.FederationRecoveryExportRequest(project, "fixture-output"),
            }, ct));
        Assert.Equal(project.ToString("D"), Assert.IsType<string>(receipt["ProjectId"]));
        Assert.Equal("fixture-boundary", Assert.IsType<string>(receipt["Boundary"]));
        var status = Assert.IsType<QBrainAi.Client.Models.FederationProjectBranchStatus>(await sut.InvokeAsync(
            "federation", nameof(FederationClient.GetProjectBranchStatusAsync), new()
            {
                ["projectId"] = project.ToString("D"),
                ["branch"] = "main",
            }, ct));
        Assert.Equal("A1", status.LocalHead);
        Assert.Equal(1, sessionsRead);
        Assert.Equal(2, wire.Calls);
    }

    /// <summary>Returns independent export and status evidence after checking each synthetic request credential.</summary>
    private sealed class MigrationWire(Guid project) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("legion.example", request.RequestUri!.Host);
            Assert.Equal(7147, request.RequestUri.Port);
            Assert.Equal("Codex", Assert.Single(request.Headers.GetValues("X-Federation-Agent")));

            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/qbrainai/federation/migration/export-todos", request.RequestUri.AbsolutePath);
                Assert.Equal(("Bearer", "synthetic-operator-token"),
                    (request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter));
                Assert.False(request.Headers.Contains("X-Api-Key"));
                using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal(project, body.RootElement.GetProperty("projectId").GetGuid());
                Assert.Equal("fixture-output", body.RootElement.GetProperty("outputDirectory").GetString());
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = System.Net.Http.Json.JsonContent.Create(new
                    {
                        projectId = project, mode = "todos", boundary = "fixture-boundary",
                        branches = new[] { new { branch = "main", head = "A1" } },
                    }),
                };
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/qbrainai/federation/projects/{project:D}/status", request.RequestUri.AbsolutePath);
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("synthetic-workspace-key", Assert.Single(request.Headers.GetValues("X-Api-Key")));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    contractVersion = 1, projectId = project, branch = "main", localHead = "A1",
                }),
            };
        }
    }

    /// <summary>Runs the approved contract through the production route selector.</summary>
    private static IGenericClientPassthrough Create(IGenericClientPassthrough ordinary, Func<IGenericClientPassthrough?> elevated) =>
        new OperatorMigrationPassthrough(ordinary, elevated);

    /// <summary>Records exact command arguments without calling a service or reading an operator credential.</summary>
    private sealed class RecordingClient(string name) : IGenericClientPassthrough
    {
        internal List<(string Client, string Method, Dictionary<string, object?> Arguments, CancellationToken Token)> Calls { get; } = [];

        /// <inheritdoc />
        public Task<object?> InvokeAsync(string clientName, string methodName, Dictionary<string, object?> arguments,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((clientName, methodName, arguments, cancellationToken));
            return Task.FromResult<object?>(name);
        }
    }
}
