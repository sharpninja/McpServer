using System.Net;
using System.Text.Json;
using QBrainAi.Client;
using QBrainAi.Repl.Core;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Binds reviewed source and join evidence to the typed operator command seam.</summary>
/// <remarks>2026-12-16: FR-MCP-182 ac-DifferentIdsSameTodoDetected, FR-MCP-187
/// ac-ChangedSnapshotRejected and ac-MigrationJoinDivergentRowRequiresReview, TEST-MCP-230/235.</remarks>
public sealed class FederationMigrationPlanningAdapterTests
{
    private static readonly Guid Project = new("b195b398-7135-4200-991f-4f9a9e7b3410");
    private static readonly Guid Migration = new("dfd424ea-92f3-4a90-95ba-dfdff61c0ede");
    private const string Seed = """
        {"migrationId":"dfd424ea-92f3-4a90-95ba-dfdff61c0ede","projectId":"b195b398-7135-4200-991f-4f9a9e7b3410","mode":"seed","sourceFingerprint":"S0","manifestHash":"M0","aliases":[],"legacyCollisions":[],"duplicates":[{"firstOriginNodeId":"LAB","firstId":"TODO-7","secondOriginNodeId":"LEGION","secondId":"TODO-91","evidenceHash":"E0"}],"tables":[{"table":{"projectRows":9007199254740993}}]}
        """;

    /// <summary>Preserves both original IDs and exact table accounting through the typed SDK.</summary>
    [Fact]
    public async Task SeedPlanPreservesScopedIdentityAndAccounting()
    {
        using var handler = new PlanHandler(false);
        using var http = new HttpClient(handler);
        var client = CreateClient(http);
        var ct = TestContext.Current.CancellationToken;
        var plan = await client.Federation.PlanSeedMigrationAsync(Project, Migration, "frozen-atlas", ct);
        Assert.Equal("M0", plan.ManifestHash);
        var identity = Assert.Single(plan.Duplicates);
        Assert.Equal(("LAB", "TODO-7", "LEGION", "TODO-91", "E0"),
            (identity.FirstOriginNodeId, identity.FirstId, identity.SecondOriginNodeId, identity.SecondId, identity.EvidenceHash));
        Assert.Equal(9007199254740993L, plan.SourceAccounting!["tables"][0].GetProperty("table").GetProperty("projectRows").GetInt64());
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Preserves explicitly reviewed values in the actual REPL dry-run dispatch.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoinDryRunKeepsReviewAndRejectsForeignBaseline(bool wrongProject)
    {
        using var handler = new PlanHandler(true, wrongProject);
        using var http = new HttpClient(handler);
        var policy = new KnownUnsafeClientMutationPolicy(() => new ClientMutationPolicyState(RequiredForMutations: true));
        var repl = new GenericClientPassthrough(CreateClient(http), policy);
        var ct = TestContext.Current.CancellationToken;
        var args = new Dictionary<string, object?>
        {
            ["projectId"] = Project.ToString("D"), ["migrationId"] = Migration.ToString("D"), ["source"] = "frozen-atlas",
            ["joinReview"] = new object[]
            {
                new Dictionary<object, object?>
                {
                    ["table"] = "TodoItems", ["keyHash"] = "K0", ["sourceHash"] = "R0", ["seedHash"] = "C0",
                    ["reviewId"] = Migration.ToString("D"), ["choice"] = "manual",
                    ["manualValues"] = new Dictionary<object, object?> { ["Revision"] = 9007199254740993L },
                },
            },
        };
        Task<object?> ReadAsync() => repl.InvokeAsync("federation", nameof(FederationClient.PlanJoinMigrationAsync), args, ct);

        if (wrongProject)
        {
            var error = await Assert.ThrowsAsync<McpConflictException>(ReadAsync);
            Assert.Equal("invalid_request", error.ErrorCode);
        }
        else
        {
            var plan = JsonSerializer.SerializeToElement(await ReadAsync());
            Assert.Equal("C0", plan.GetProperty("baseline").GetProperty("seedHead").GetString());
            Assert.False(plan.GetProperty("reviewRequired").GetBoolean());
            Assert.Equal(9007199254740993L, plan.GetProperty("source").GetProperty("tables")[0]
                .GetProperty("table").GetProperty("projectRows").GetInt64());
        }

        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Proves the project identity transport assertions against an independent response and bad inputs.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics, FR-MCP-185
    /// ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-009/012, TEST-MCP-230/233.</remarks>
    [Fact]
    public async Task IdentityReviewWorkspaceReadMockControls()
    {
        var ct = TestContext.Current.CancellationToken;
        using var handler = new IdentityReviewHandler();
        using var http = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("http://localhost:7147" + IdentityReviewPath));
        request.Headers.Add("X-Api-Key", IdentityWorkspaceKey);
        using var response = await http.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var evidence = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        AssertIdentityEvidence(evidence.RootElement);

        var changedProject = JsonSerializer.SerializeToElement(new { projectId = Guid.Empty });
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertIdentityEvidence(changedProject));
        using var omittedEvidence = new HttpRequestMessage(HttpMethod.Get, request.RequestUri);
        using var denied = await http.SendAsync(omittedEvidence, ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var stale = new HttpRequestMessage(HttpMethod.Get,
            new Uri("http://localhost:7147" + IdentityReviewPath.Replace("M0", "stale", StringComparison.Ordinal)));
        stale.Headers.Add("X-Api-Key", IdentityWorkspaceKey);
        using var conflict = await http.SendAsync(stale, ct);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var refusal = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync(ct));
        Assert.Equal("migration_source_changed", refusal.RootElement.GetProperty("code").GetString());
        Assert.Equal(3, handler.Calls);
    }

    /// <summary>Binds the same recorded transport and evidence assertions to the actual typed SDK.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics, FR-MCP-185
    /// ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-009/012, TEST-MCP-230/233.</remarks>
    [Fact]
    public async Task IdentityReviewSdkUsesWorkspaceReadAndPreservesRefusal()
    {
        var ct = TestContext.Current.CancellationToken;
        using var handler = new IdentityReviewHandler();
        using var http = new HttpClient(handler);
        var sdk = new FederationClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = IdentityWorkspaceKey,
        });
        var evidence = await sdk.ReadMigrationIdentityReviewAsync(Project, Migration, "frozen & verified", "M0", ct);
        AssertIdentityEvidence(JsonSerializer.SerializeToElement(evidence, JsonSerializerOptions.Web));
        var stale = await Assert.ThrowsAsync<McpConflictException>(() =>
            sdk.ReadMigrationIdentityReviewAsync(Project, Migration, "frozen & verified", "stale", ct));
        Assert.Equal("migration_source_changed", stale.ErrorCode);
        Assert.Equal(2, handler.Calls);
    }

    /// <summary>Identifies the synthetic workspace key used to admit only the exact GET.</summary>
    private const string IdentityWorkspaceKey = "scripted-exact-workspace";
    /// <summary>Addresses one exact project and an independently encoded registered source reference.</summary>
    private static readonly string IdentityReviewPath =
        $"/qbrainai/federation/projects/{Project:D}/identity-review?migrationId={Migration:D}&source=frozen%20%26%20verified&manifestHash=M0";

    /// <summary>Checks the frozen-plan scope, origin-qualified IDs and reservation evidence.</summary>
    private static void AssertIdentityEvidence(JsonElement evidence)
    {
        Assert.True(evidence.TryGetProperty("projectId", out var project));
        Assert.Equal(Project, project.GetGuid());
        Assert.Equal(Migration, evidence.GetProperty("migrationId").GetGuid());
        Assert.Equal(1, evidence.GetProperty("contractVersion").GetInt32());
        Assert.Equal("M0", evidence.GetProperty("manifestHash").GetString());
        var candidate = Assert.Single(evidence.GetProperty("candidates").EnumerateArray());
        var first = candidate.GetProperty("first");
        var second = candidate.GetProperty("second");
        Assert.Equal(("LAB", "TODO-7", "TODO-ALIAS"),
            (first.GetProperty("originNodeId").GetString(), first.GetProperty("legacyId").GetString(),
             first.GetProperty("canonicalId").GetString()));
        Assert.Equal(("LEGION", "TODO-91", "reserved"),
            (second.GetProperty("originNodeId").GetString(), second.GetProperty("legacyId").GetString(),
             second.GetProperty("reservationOutcome").GetString()));
        Assert.Equal(("E0", 100, "normalized_title_description_linked_dependencies"),
            (candidate.GetProperty("evidenceHash").GetString(), candidate.GetProperty("similarityScore").GetInt32(),
             candidate.GetProperty("similarityBasis").GetString()));
    }

    /// <summary>Returns pinned read evidence and rejects absent scope and stale plan identity.</summary>
    private sealed class IdentityReviewHandler : HttpMessageHandler
    {
        /// <summary>Counts exact sends, including denials, to detect hidden fallback.</summary>
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            if (!request.Headers.TryGetValues("X-Api-Key", out var keys) || keys.Single() != IdentityWorkspaceKey)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));

            if (request.RequestUri!.Query.EndsWith("manifestHash=stale", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"code":"migration_source_changed","retryable":false}"""),
                });

            Assert.Equal(IdentityReviewPath, request.RequestUri.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"contractVersion":1,"projectId":"b195b398-7135-4200-991f-4f9a9e7b3410","migrationId":"dfd424ea-92f3-4a90-95ba-dfdff61c0ede","manifestHash":"M0","candidates":[{"first":{"originNodeId":"LAB","legacyId":"TODO-7","canonicalId":"TODO-ALIAS","reservationOutcome":"not_requested"},"second":{"originNodeId":"LEGION","legacyId":"TODO-91","reservationOutcome":"reserved"},"evidenceHash":"E0","similarityScore":100,"similarityBasis":"normalized_title_description_linked_dependencies"}]}
                    """),
            });
        }
    }

    private static QBrainAiClient CreateClient(HttpClient http) => new(http, new QBrainAiClientOptions
    {
        BaseUrl = new Uri("http://localhost:7147"),
        BearerToken = "scripted-operator",
    });

    /// <summary>Supplies a scoped, read-only planning contract without any execution route.</summary>
    private sealed class PlanHandler(bool join, bool wrongProject = false) : HttpMessageHandler
    {
        /// <summary>Counts sends to detect any fallback or retry.</summary>
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/qbrainai/federation/migration/plan", request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.False(request.Headers.Contains("X-Api-Key"));
            using var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var body = sent.RootElement;
            Assert.Equal(Project, body.GetProperty("projectId").GetGuid());
            Assert.Equal(Migration, body.GetProperty("migrationId").GetGuid());
            Assert.Equal("frozen-atlas", body.GetProperty("source").GetString());
            Assert.Equal(join ? "join" : "seed", body.GetProperty("mode").GetString());
            if (!join)
            {
                Assert.False(body.TryGetProperty("joinReview", out _));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Seed) };
            }

            var reviewed = Assert.Single(body.GetProperty("joinReview").EnumerateArray());
            Assert.Equal(Migration, reviewed.GetProperty("reviewId").GetGuid());
            Assert.Equal(9007199254740993L, reviewed.GetProperty("manualValues").GetProperty("Revision").GetInt64());
            using var seed = JsonDocument.Parse(Seed);
            var reply = JsonSerializer.Serialize(new
            {
                source = seed.RootElement,
                baseline = new
                {
                    projectId = wrongProject ? Guid.Empty : Project, branch = "main", hubEpoch = Migration,
                    seedHead = "C0", publishedHead = "A1",
                },
                rows = new[] { new { table = "TodoItems", keyHash = "K0", sourceHash = "R0", seedHash = "C0",
                    reviewId = Migration, choice = "manual", selectedHash = "approved" } },
                manifestHash = "J0", mode = "join", reviewRequired = false,
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply) };
        }
    }
}