using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using QBrainAi.Client;
using QBrainAi.Client.Models;
using QBrainAi.Repl.Core;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Defines independent operator migration lifecycle and recovery export wire fixtures.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001/002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// FR-MCP-187 ac-ResumeAfterBatchCommit, ac-ChangedSnapshotRejected, ac-JoinCutoverRequiresReviewedMain,
/// ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235.</remarks>
public sealed class FederationMigrationLifecycleAdapterTests
{
    private const string Prefix = "/qbrainai/federation/migration/";
    private const string RegisteredSource = "frozen & checked";
    private const string OutputDirectory = "C:/fixtures/fresh output";
    private static readonly Guid Project = new("25634a42-8059-4147-a06e-5fce0a4337be");
    private static readonly Guid Migration = new("39009b14-14f8-40ae-b607-f31644ad3458");
    private static readonly string Manifest = new('A', 64);
    private static readonly string SourceFingerprint = new('B', 64);
    private static readonly string StatusQuery =
        $"?migrationId={Migration:D}&projectId={Project:D}&source=frozen%20%26%20checked&manifestHash={Manifest}&sourceFingerprint={SourceFingerprint}&mode=seed";

    /// <summary>Runs the same operator evidence and refusal assertions against scripted protocol results.</summary>
    [Theory]
    [InlineData("run", "seed", "copied", 200)]
    [InlineData("resume", "seed", "migration_source_changed", 409)]
    [InlineData("verify", "seed", "verified", 200)]
    [InlineData("status", "seed", "copied", 200)]
    [InlineData("abort", "seed", "aborted", 200)]
    [InlineData("run", "join", "reviewed-main", 200)]
    [InlineData("cutover", "join", "migration_verification_failed", 409)]
    [InlineData("export-project", "project", "archive-boundary", 200)]
    [InlineData("export-todos", "todos", "export_destination_exists", 409)]
    public async Task OperatorWireMockControls(string operation, string mode, string value, int status)
    {
        using var handler = new LifecycleHandler(operation, mode, value, status);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:7147") };
        using var request = new HttpRequestMessage(operation == "status" ? HttpMethod.Get : HttpMethod.Post,
            Prefix + operation + (operation == "status" ? StatusQuery : string.Empty));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "fixture-operator");
        if (operation != "status")
            request.Content = JsonContent.Create(CreateBody(operation, mode));

        var ct = TestContext.Current.CancellationToken;
        using var response = await http.SendAsync(request, ct);
        Assert.Equal(status, (int)response.StatusCode);
        using var actual = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        AssertEvidence(actual.RootElement, mode, value, status);

        request.Headers.Authorization = null;
        using var unauthorized = new HttpRequestMessage(request.Method, request.RequestUri);
        unauthorized.Headers.Add("X-Api-Key", "fixture-workspace");
        using var refused = await http.SendAsync(unauthorized, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(2, handler.Calls);

        using var wrong = JsonDocument.Parse("""{"projectId":"00000000-0000-0000-0000-000000000000","error":"invalid_request"}""");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertEvidence(wrong.RootElement, mode, value, status));
    }

    /// <summary>Binds the lifecycle controls and receipt assertions to the production SDK and REPL dispatch.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH7-001/002, FR-MCP-183 ac-EveryPluginUsesSameContract;
    /// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Theory]
    [InlineData("run", "seed", "copied", 200)]
    [InlineData("resume", "seed", "migration_source_changed", 409)]
    [InlineData("verify", "seed", "verified", 200)]
    [InlineData("status", "seed", "copied", 200)]
    [InlineData("abort", "seed", "aborted", 200)]
    [InlineData("run", "join", "reviewed-main", 200)]
    [InlineData("cutover", "join", "migration_verification_failed", 409)]
    [InlineData("export-project", "project", "archive-boundary", 200)]
    [InlineData("export-todos", "todos", "export_destination_exists", 409)]
    public async Task OperatorSdkAndReplBindTheWireContract(string operation, string mode, string value, int status)
    {
        using var handler = new LifecycleHandler(operation, mode, value, status);
        using var http = new HttpClient(handler);
        var sdk = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            BearerToken = "fixture-operator",
        });
        var decisions = mode == "join" ? new[]
        {
            new FederationMigrationJoinDecision("TodoItems", "K0", "S0", "C0", Migration, "manual",
                new Dictionary<string, JsonElement> { ["Revision"] = JsonSerializer.SerializeToElement(9007199254740993L) }),
        } : null;
        var request = new FederationMigrationExecutionRequest(Project, Migration, RegisteredSource, Manifest,
            SourceFingerprint, mode, decisions);
        var ct = TestContext.Current.CancellationToken;
        var policy = new KnownUnsafeClientMutationPolicy(() => new ClientMutationPolicyState(RequiredForMutations: true));
        var repl = new GenericClientPassthrough(sdk, policy);

        async Task<object?> InvokeAsync() => operation switch
        {
            "status" => await repl.InvokeAsync("federation", nameof(FederationClient.GetSeedMigrationStatusAsync),
                new Dictionary<string, object?> { ["request"] = request }, ct),
            "cutover" => await repl.InvokeAsync("federation", nameof(FederationClient.CheckJoinCutoverReadinessAsync),
                new Dictionary<string, object?> { ["request"] = request }, ct),
            "export-project" => await sdk.Federation.ExportMigrationProjectAsync(new(Project, OutputDirectory), ct),
            "export-todos" => await sdk.Federation.ExportMigrationTodosAsync(new(Project, OutputDirectory), ct),
            _ => await sdk.Federation.ExecuteMigrationAsync(Enum.Parse<FederationMigrationOperation>(operation, true), request, ct),
        };

        if (status == 409)
        {
            var refused = await Assert.ThrowsAsync<McpConflictException>(InvokeAsync);
            Assert.Equal(value, refused.ErrorCode);
        }
        else
        {
            var result = JsonSerializer.SerializeToElement(await InvokeAsync(), JsonSerializerOptions.Web);
            AssertEvidence(result, mode, value, status);
        }
        Assert.False(policy.Evaluate("federation", nameof(FederationClient.ExecuteMigrationAsync),
            new Dictionary<string, object?>()).Allowed);
        Assert.False(policy.Evaluate("federation", nameof(FederationClient.ExportMigrationProjectAsync),
            new Dictionary<string, object?>()).Allowed);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Uses exact pinned plan evidence for lifecycle calls and a new directory for recovery export.</summary>
    private static object CreateBody(string operation, string mode) => operation.StartsWith("export-", StringComparison.Ordinal)
        ? new { projectId = Project, outputDirectory = OutputDirectory }
        : new
        {
            projectId = Project, migrationId = Migration, source = RegisteredSource,
            manifestHash = Manifest, sourceFingerprint = SourceFingerprint, mode,
            joinReview = mode == "join" ? new[]
            {
                new { table = "TodoItems", keyHash = "K0", sourceHash = "S0", seedHash = "C0", reviewId = Migration,
                    choice = "manual", manualValues = new Dictionary<string, long> { ["Revision"] = 9007199254740993L } },
            } : null,
        };

    /// <summary>Rejects foreign scope, lost counters and unstable refusal codes.</summary>
    private static void AssertEvidence(JsonElement result, string mode, string value, int status)
    {
        if (status != 200)
        {
            Assert.True(result.TryGetProperty("error", out var error));
            Assert.Equal(value, error.GetString());
            return;
        }

        Assert.Equal(Project, result.GetProperty("projectId").GetGuid());
        if (mode is "project" or "todos")
        {
            Assert.Equal(mode, result.GetProperty("mode").GetString());
            Assert.Equal(value, result.GetProperty("boundary").GetString());
            Assert.Equal("head-0", Assert.Single(result.GetProperty("branches").EnumerateArray()).GetProperty("head").GetString());
            return;
        }

        Assert.Equal(Migration, result.GetProperty("migrationId").GetGuid());
        Assert.Equal(Manifest, result.GetProperty("manifestHash").GetString());
        if (mode == "join")
        {
            Assert.Equal(value, result.GetProperty("reviewedMain").GetString());
            Assert.Equal("join-head", result.GetProperty("importedHead").GetString());
        }
        else
        {
            Assert.Equal(value, result.GetProperty("state").GetString());
            Assert.Equal(9007199254740993L, result.GetProperty("rows").GetInt64());
        }
    }

    /// <summary>Serves deterministic receipts with explicit route, authorization and mutation-boundary assertions.</summary>
    private sealed class LifecycleHandler(string operation, string mode, string value, int status) : HttpMessageHandler
    {
        /// <summary>Counts requests to detect implicit retries or fallbacks.</summary>
        internal int Calls { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(Prefix + operation, request.RequestUri!.AbsolutePath);
            if (request.Headers.Authorization?.Parameter != "fixture-operator")
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);

            if (operation == "status")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(StatusQuery, request.RequestUri.Query);
                Assert.Null(request.Content);
            }
            else
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Empty(request.RequestUri.Query);
                using var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                var expected = JsonSerializer.SerializeToElement(CreateBody(operation, mode));
                Assert.False(sent.RootElement.TryGetProperty("joinReview", out _) && mode != "join" &&
                    sent.RootElement.GetProperty("joinReview").ValueKind != JsonValueKind.Null);
                var normalized = JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(expected)
                    !.Where(field => field.Value.ValueKind != JsonValueKind.Null).ToDictionary());
                var normalizedActual = JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(sent.RootElement)
                    !.Where(field => field.Value.ValueKind != JsonValueKind.Null).ToDictionary());
                Assert.True(JsonElement.DeepEquals(normalized, normalizedActual), sent.RootElement.GetRawText());
            }

            object envelope = status != 200 ? new { error = value } : mode switch
            {
                "project" or "todos" => new
                {
                    projectId = Project, mode, boundary = value, schemaVersion = "S1", retainedSourceSha256 = SourceFingerprint,
                    branches = new[] { new { branch = "main", head = "head-0", workingRoot = "root-0",
                        sqlitePath = "snapshot.sqlite", sqliteSha256 = Manifest, tables = Array.Empty<object>() } },
                },
                "join" => new
                {
                    projectId = Project, migrationId = Migration, sourceFingerprint = SourceFingerprint, manifestHash = Manifest,
                    branch = "migration/LG/" + Migration.ToString("D"), seedHead = "seed-head", importedHead = "join-head", reviewedMain = value,
                },
                _ => new
                {
                    projectId = Project, migrationId = Migration, manifestHash = Manifest, state = value,
                    rows = 9007199254740993L, appliedBatches = 1, recognizedBatches = 0, tables = Array.Empty<object>(),
                },
            };
            return new HttpResponseMessage((HttpStatusCode)status) { Content = JsonContent.Create(envelope) };
        }
    }
}