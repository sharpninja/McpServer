using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Binds the corrective authored-route contract to the existing transports and independent real stores.</summary>
/// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite,
/// FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies and FR-MCP-189 ac-ExpiredLeaseFenced.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Exercises the ordinary TODO tool with an exact local fence over both actual MCP transports.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite, TEST-MCP-222.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnrolledTodoUpdateThroughExistingMcpTransports(bool stdio)
    {
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await probe.PrepareAsync(migratedControl: stdio);
        await probe.VerifyExistingTodoToolAsync(stdio);
    }

    /// <summary>Authors a requirement and workspace memory through existing local HTTP routes while the hub is disconnected.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite, TR-MCP-FEDERATION-011.</remarks>
    [Fact]
    public async Task AuthoredRequirementAndPortableMemoryUseTheEnrolledProject()
    {
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await probe.PrepareAsync();
        await probe.VerifyRequirementsAndMemoryAsync();
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Invokes the same TODO tool with admitted, missing, stale, busy, and unauthorized requests.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies and FR-MCP-189 ac-ExpiredLeaseFenced.</remarks>
        internal async Task VerifyExistingTodoToolAsync(bool stdio)
        {
            var dolt = Assert.IsType<LocalProjectDoltFixture>(_dolt);
            dolt.SeedFeatureBranch();
            var token = Assert.IsType<FederationBranchEditToken>(_editToken);
            await VerifyTodoCallAsync(stdio, authorized: false, token, "foreign caller", "unauthorized_project");
            await VerifyTodoCallAsync(stdio, authorized: true, null, "missing fence", "lease_lost");
            await VerifyTodoCallAsync(stdio, authorized: true, token with { Fence = token.Fence + 1 }, "stale fence", "lease_lost");
            await VerifyTodoCallAsync(stdio, authorized: true, token with { SessionId = "second-agent" }, "occupied branch", "branch_busy");
            await VerifyTodoCallAsync(stdio, authorized: true, token, "authorized local edit", refusal: null);
        }

        /// <summary>Compares the real call's exact result with observations from the selected branch, the alternate branch, and the control store.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch.</remarks>
        private async Task VerifyTodoCallAsync(bool stdio, bool authorized, FederationBranchEditToken? token, string title, string? refusal)
        {
            var ct = TestContext.Current.CancellationToken;
            var before = ReadBranchState();
            await using var mcp = await OpenMcpClientAsync(stdio, authorized, token, ct);
            var parameters = new JsonObject
            {
                ["name"] = "todo_update",
                ["arguments"] = JsonSerializer.SerializeToNode(new { id = FederationLocalExecutionContract.TodoId, workspacePath = _workspace, title }),
            };
            if (stdio && token is not null)
                parameters["_meta"] = JsonSerializer.SerializeToNode(LeaseHeaders(token));
            var wire = await mcp.SendRequestAsync(new JsonRpcRequest
            {
                Id = new RequestId(10),
                Method = RequestMethods.ToolsCall,
                Params = parameters,
            }, ct);
            var response = Assert.IsType<CallToolResult>(wire.Result?.Deserialize<CallToolResult>(McpJsonUtilities.DefaultOptions));
            using var json = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(response.Content)).Text);
            await using var project = OpenAuthoredObserver("main");
            await using var alternate = OpenAuthoredObserver("feature/search");
            await using var controlScope = Host.Services.CreateAsyncScope();
            var control = controlScope.ServiceProvider.GetRequiredService<McpDbContext>();
            var id = FederationLocalExecutionContract.TodoId;
            var persisted = await project.TodoItems.Where(row => row.Id == id && row.Title == title).Select(row => row.Title).SingleOrDefaultAsync(ct);
            var other = await alternate.TodoItems.Where(row => row.Id == id && row.Title == title).Select(row => row.Title).SingleOrDefaultAsync(ct);
            var controlCopy = await control.TodoItems.IgnoreQueryFilters().Where(row => row.Id == id && row.Title == title)
                .Select(row => row.Title).SingleOrDefaultAsync(ct);
            var evidence = new AuthoredProjectEvidence(
                json.RootElement.TryGetProperty("success", out var success) && success.GetBoolean(),
                json.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null,
                persisted, other, controlCopy, _upstream.Count, before, ReadBranchState());
            if (refusal is null)
                AuthoredProjectRouteContract.AssertAuthorizedEdit(evidence, title);
            else
                AuthoredProjectRouteContract.AssertRefusedEdit(evidence, refusal);
        }

        /// <summary>Connects to the application's actual stdio process or TestServer's streamable HTTP route.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite.</remarks>
        private Task<McpClient> OpenMcpClientAsync(
            bool stdio, bool authorized, FederationBranchEditToken? token, CancellationToken cancellationToken)
        {
            IClientTransport transport;
            if (stdio)
            {
                var dolt = Assert.IsType<LocalProjectDoltFixture>(_dolt);
                transport = new StdioClientTransport(new StdioClientTransportOptions
                {
                    Command = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
                    Arguments = [typeof(McpApiEntryPoint).Assembly.Location, "--transport=stdio"],
                    WorkingDirectory = _workspace,
                    EnvironmentVariables = new Dictionary<string, string?>
                    {
                        ["DOTNET_ENVIRONMENT"] = "Test",
                        ["Mcp__RepoRoot"] = authorized ? _workspace : Path.Combine(_workspace, "unrelated"),
                        ["Mcp__DataDirectory"] = _workspace,
                        ["Mcp__UseInMemoryDatabaseForTests"] = "false",
                        ["Mcp__Database__Provider"] = "sqlite",
                        ["Mcp__Database__Role"] = "control",
                        ["Mcp__Database__AutoMigrate"] = "false",
                        ["Mcp__Database__Sqlite__ConnectionString"] = $"Data Source={Path.Combine(_workspace, "control.db")};Pooling=false",
                        ["Mcp__Federation__Enabled"] = "true",
                        ["Mcp__Federation__Role"] = "LocalProxy",
                        ["Mcp__Federation__HubBaseUrl"] = "http://unavailable.invalid",
                        ["Mcp__Federation__Projects__0__ProjectId"] = FederationLocalExecutionContract.Atlas.ToString("D"),
                        ["Mcp__Federation__Projects__0__NodeId"] = "LG",
                        ["Mcp__Federation__Projects__0__OwnerSubjectId"] = FederationLocalExecutionContract.AuthorizedOwner,
                        ["Mcp__Federation__Projects__0__SchemaVersion"] = "phase2",
                        ["Mcp__Federation__Projects__0__Branch"] = "main",
                        ["Mcp__Federation__Projects__0__LocalPath"] = _workspace,
                        ["Mcp__Federation__Projects__0__ConnectionName"] = "ProjectDolt",
                        ["ConnectionStrings__ProjectDolt"] = dolt.ProjectConnection,
                    },
                });
            }
            else
            {
                var headers = token is null ? new Dictionary<string, string>() : LeaseHeaders(token);
                var keys = Host.Services.GetRequiredService<WorkspaceTokenService>();
                headers["X-Api-Key"] = authorized
                    ? keys.GetToken(_workspace) ?? keys.GenerateToken(_workspace)
                    : keys.GenerateDefaultToken(_workspace);
                transport = new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = new Uri(Client.BaseAddress!, "/mcp-transport"),
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = headers,
                }, Client, ownsHttpClient: false);
            }
            return McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
        }

        /// <summary>Uses the existing lease field names in either MCP transport.</summary>
        private static Dictionary<string, string> LeaseHeaders(FederationBranchEditToken token) => new()
        {
            [FederationBranchEditToken.SessionHeader] = token.SessionId,
            [FederationBranchEditToken.FenceHeader] = token.Fence.ToString(CultureInfo.InvariantCulture),
        };

        /// <summary>Reads uncommitted local state through an independently opened real Dolt context.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch.</remarks>
        private McpDbContext OpenAuthoredObserver(string branch)
        {
            var dolt = Assert.IsType<LocalProjectDoltFixture>(_dolt);
            var route = new FederationProjectRoute(Route.ProjectId, "LG", Route.OwnerSubjectId,
                Route.LocalPath, Route.SchemaVersion, branch, dolt.ProjectConnection);
            var options = new DbContextOptionsBuilder<McpDbContext>();
            route.ConfigureDatabase(options);
            var workspace = new WorkspaceContext();
            workspace.BindProject(route);
            return new McpDbContext(options.Options, workspace);
        }

        /// <summary>Observes the local and remote refs and the working root separately from the app.</summary>
        private BranchProjectionState ReadBranchState()
        {
            var heads = Assert.IsType<LocalProjectDoltFixture>(_dolt).ReadHeads();
            return new BranchProjectionState(heads.Local, heads.Remote, WorkingRoot);
        }

        /// <summary>Verifies the requirement and memory paths alongside unchanged control data.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-011, TR-MCP-FEDERATION-011.</remarks>
        internal async Task VerifyRequirementsAndMemoryAsync()
        {
            const string reqId = "FR-FIXTURE-001";
            const string memoryId = "MEMORY-FIXTURE-001";
            const string globalId = "MEMORY-FIXTURE-002";
            const string title = "Offline authoring witness";
            var ct = TestContext.Current.CancellationToken;
            var dolt = Assert.IsType<LocalProjectDoltFixture>(_dolt);
            dolt.SeedFeatureBranch();
            await using var project = OpenAuthoredObserver("main");
            await using var other = OpenAuthoredObserver("feature/search");
            await using var controlScope = Host.Services.CreateAsyncScope();
            var control = controlScope.ServiceProvider.GetRequiredService<McpDbContext>();

            var layerTimestamp = DateTimeOffset.UnixEpoch.ToString("O", CultureInfo.InvariantCulture);
            await project.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO RequirementScopeLayers (WorkspaceId, `Key`, `Order`, Name, CreatedAtUtc, UpdatedAtUtc)
                VALUES ({project.CurrentWorkspaceId}, 'layer-1', 1, 'Layer 1', {layerTimestamp}, {layerTimestamp})
                """, ct);
            using var global = await PostAsync("/qbrainai/memory", new MemoryAddRequest
            {
                Id = globalId, Category = "FIXTURE", Scope = MemoryScope.Global, Text = "Host-global memory"
            }, ct);
            Assert.Equal(HttpStatusCode.Created, global.StatusCode);
            var beforeRequirement = ReadBranchState();
            using var requirement = await PostAsync("/qbrainai/requirements/fr", new { id = reqId, title, body = "Persist offline." }, ct);
            Assert.True(requirement.StatusCode == HttpStatusCode.Created, await requirement.Content.ReadAsStringAsync(ct));
            AuthoredProjectRouteContract.AssertAuthorizedEdit(new AuthoredProjectEvidence(
                requirement.IsSuccessStatusCode, null,
                await project.Requirements.Where(x => x.Id == reqId).Select(x => x.Title).SingleOrDefaultAsync(ct),
                await other.Requirements.Where(x => x.Id == reqId).Select(x => x.Title).SingleOrDefaultAsync(ct),
                await control.Requirements.IgnoreQueryFilters().Where(x => x.Id == reqId).Select(x => x.Title).SingleOrDefaultAsync(ct),
                _upstream.Count, beforeRequirement, ReadBranchState()), title);

            var beforeMemory = ReadBranchState();
            using var memory = await PostAsync("/qbrainai/memory", new MemoryAddRequest
            {
                Id = memoryId, Category = "FIXTURE", Scope = MemoryScope.Workspace, Text = title
            }, ct);
            Assert.True(memory.StatusCode == HttpStatusCode.Created, await memory.Content.ReadAsStringAsync(ct));
            AuthoredProjectRouteContract.AssertAuthorizedEdit(new AuthoredProjectEvidence(
                memory.IsSuccessStatusCode, null,
                await project.Memories.Where(x => x.Id == memoryId).Select(x => x.Text).SingleOrDefaultAsync(ct),
                await other.Memories.Where(x => x.Id == memoryId).Select(x => x.Text).SingleOrDefaultAsync(ct),
                await control.Memories.IgnoreQueryFilters().Where(x => x.Id == memoryId).Select(x => x.Text).SingleOrDefaultAsync(ct),
                _upstream.Count, beforeMemory, ReadBranchState()), title);
            Assert.Equal(title, await project.MemoryVersions.Where(x => x.MemoryId == memoryId).Select(x => x.Content).SingleAsync(ct));
            Assert.Equal("Host-global memory", await control.Memories.IgnoreQueryFilters().Where(x => x.Id == globalId).Select(x => x.Text).SingleAsync(ct));
            Assert.False(await project.Memories.IgnoreQueryFilters().AnyAsync(x => x.Id == globalId, ct));

            foreach (var (endpoint, id, status, payload) in new (string Endpoint, string Id, HttpStatusCode Status, object Payload)[]
            {
                ("/qbrainai/memory/remember", "MEMORY-FIXTURE-003", HttpStatusCode.Created,
                    new { id = "MEMORY-FIXTURE-003", category = "FIXTURE", content = title }),
                ("/qbrainai/memory/promote", "MEMORY-PROMOTED-001", HttpStatusCode.OK,
                    new { sourceKind = "context", sourceRef = "context://phase2-fixture", content = title }),
            })
            {
                var beforeCommand = ReadBranchState();
                using var authored = await PostAsync(endpoint, payload, ct);
                Assert.True(authored.StatusCode == status, await authored.Content.ReadAsStringAsync(ct));
                AuthoredProjectRouteContract.AssertAuthorizedEdit(new AuthoredProjectEvidence(
                    authored.IsSuccessStatusCode, null,
                    await project.Memories.Where(x => x.Id == id).Select(x => x.Text).SingleOrDefaultAsync(ct),
                    await other.Memories.Where(x => x.Id == id).Select(x => x.Text).SingleOrDefaultAsync(ct),
                    await control.Memories.IgnoreQueryFilters().Where(x => x.Id == id).Select(x => x.Text).SingleOrDefaultAsync(ct),
                    _upstream.Count, beforeCommand, ReadBranchState()), title);
                Assert.Equal(title, await project.MemoryVersions.Where(x => x.MemoryId == id).Select(x => x.Content).SingleAsync(ct));
            }

            var audit = await AuditLedger.ReadAsync(Route.ProjectId, Route.NodeId, ct);
            Assert.Equal(new[] { "MEMORY-FIXTURE-001|1", "MEMORY-FIXTURE-003|1", "MEMORY-PROMOTED-001|1" },
                audit.Where(record => record.EntityKind == nameof(MemoryVersionEntity))
                    .Select(record => record.EntityId).Order(StringComparer.Ordinal));
        }

        /// <summary>Sends a normal authenticated mutation to an existing HTTP route.</summary>
        private async Task<HttpResponseMessage> PostAsync<T>(string path, T body, CancellationToken cancellationToken)
        {
            using var request = CreateRequest(HttpMethod.Post, string.Empty);
            request.RequestUri = new Uri(path, UriKind.Relative);
            request.Content = JsonContent.Create(body);
            return await Client.SendAsync(request, cancellationToken);
        }
    }
}
