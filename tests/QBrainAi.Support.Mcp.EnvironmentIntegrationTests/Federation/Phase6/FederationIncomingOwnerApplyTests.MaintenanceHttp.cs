using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using MySqlConnector;
using QBrainAi.Client;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Services;
using ClientMaintenanceRequest = QBrainAi.Client.Models.FederationMaintenanceRequest;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

using QBrainAi.Support.Mcp.Tests.Federation.Phase6;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Binds the Nuke preflight route to real operator authorization and native dirty inventory.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// Uses the hosted controller and an isolated project and control ledger.
    /// 2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.
    /// Binds the typed maintenance client to the same operator authorization and native status/attestation/preflight workflow.</remarks>
    [Fact]
    public async Task MaintenanceBinaryPreflightReturnsRealConflictForDirtyProject()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("qbrain-hosted-maintenance-");
        try
        {
            using var dolt = new LocalProjectDoltFixture(root.FullName);
            var project = Guid.NewGuid();
            await dolt.PrepareAsync(cancellation, project, schema: FederationProjectRoute.SeedRecoverySchema);
            const string owner = "owner-b";
            const string enrollment = "Mcp:Federation:Projects:0:";
            var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                [HostDefaults.EnvironmentKey] = "Test",
                [HostDefaults.ContentRootKey] = root.FullName,
                ["DataFolder"] = root.FullName,
                ["Mcp:RepoRoot"] = root.FullName,
                ["Mcp:DataDirectory"] = root.FullName,
                ["Mcp:UseInMemoryDatabaseForTests"] = "false",
                ["Mcp:Database:Sqlite:ConnectionString"] = $"Data Source={Path.Join(root.FullName, "maintenance.db")};Pooling=False",
                ["Mcp:Database:Provider"] = "sqlite",
                ["Mcp:Database:Role"] = "control",
                ["Mcp:GraphRag:Enabled"] = "false",
                ["Mcp:Auth:Authority"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority,
                ["Mcp:Auth:Audience"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience,
                [enrollment + "ProjectId"] = project.ToString("D"),
                [enrollment + "LocalPath"] = root.FullName,
                [enrollment + "NodeId"] = "node-b",
                [enrollment + "OwnerSubjectId"] = owner,
                [enrollment + "SchemaVersion"] = FederationProjectRoute.SeedRecoverySchema,
                [enrollment + "Branch"] = "main",
                [enrollment + "Provider"] = "dolt",
                [enrollment + "ConnectionName"] = "maintenance-fixture",
                ["ConnectionStrings:maintenance-fixture"] = dolt.ProjectConnection,
            };
            var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
            await using var host = new Phase3SeedPlanningServiceTests.SeedPlanningHost(settings, key);
            using var http = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            await using (var scope = host.Services.CreateAsyncScope())
            {
                var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
                await control.Database.EnsureCreatedAsync(cancellation);
                control.Workspaces.Add(new WorkspaceEntity
                {
                    WorkspaceId = WorkspaceIdentity.GetStorageKey(root.FullName),
                    WorkspacePath = root.FullName,
                    Name = "Maintenance fixture",
                    IsPrimary = true,
                });
                await control.SaveChangesAsync(cancellation);
            }

            string IssueOperatorToken(string subject, string role = "admin") => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority,
                Audience = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience,
                Subject = new ClaimsIdentity([new Claim("sub", subject), new Claim("realm_roles", role)]),
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            });

            async Task<HttpResponseMessage> SendAsync(string endpoint, HttpMethod method, object? body, string subject)
            {
                using var message = new HttpRequestMessage(method, "/qbrainai/federation/maintenance/" + endpoint);
                message.Headers.Add("X-Workspace-Path", root.FullName);
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueOperatorToken(subject));
                if (body is not null)
                    message.Content = JsonContent.Create(body);

                return await http.SendAsync(message, cancellation);
            }

            using var status = await SendAsync("status?projectId=" + project.ToString("D"), HttpMethod.Get, null, owner);
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var statusBody = await status.Content.ReadFromJsonAsync<JsonNode>(cancellation);
            var inventory = statusBody.Deserialize<FederationMaintenanceInventory>(JsonSerializerOptions.Web);
            Assert.NotNull(inventory);
            var request = new FederationMaintenanceRequest(project, Guid.NewGuid(), Guid.NewGuid(), "binary",
                "2.0.0", inventory.SchemaVersion, null, inventory.Fingerprint, new string('a', 64));
            using var attested = await SendAsync("attest", HttpMethod.Post, request, owner);
            Assert.Equal(HttpStatusCode.OK, attested.StatusCode);

            var typed = new FederationClient(http, new QBrainAiClientOptions
            {
                BaseUrl = http.BaseAddress!,
                WorkspacePath = root.FullName,
                BearerToken = IssueOperatorToken(owner),
            });
            var observed = await typed.GetMaintenanceStatusAsync(project, cancellation);
            Assert.Equal(inventory.Fingerprint, observed.Fingerprint);
            var nativeBranch = Assert.Single(inventory.Branches, branch => branch.Branch == "main");
            var typedBranch = Assert.Single(observed.Branches, branch => branch.Branch == "main");
            Assert.Equal(nativeBranch.Head, typedBranch.Head);
            Assert.Equal(nativeBranch.WorkingRoot, typedBranch.WorkingRoot);
            var exact = new ClientMaintenanceRequest(project, request.RequestId, request.MaintenanceEpoch,
                request.Operation, request.TargetBinaryVersion, request.TargetSchemaVersion, request.ExpandHead,
                observed.Fingerprint, request.TargetBinarySha256);
            var attestation = await typed.AttestMaintenanceAsync(exact, cancellation);
            var retained = await typed.PreflightMaintenanceAsync(exact, cancellation);
            Assert.Equal(exact, retained.Request);
            Assert.Equal(owner, retained.Actor);
            Assert.Equal(attestation.AttestedUtc, retained.AttestedUtc);
            Assert.Equal(observed.Fingerprint, retained.Inventory.Fingerprint);

            var tokens = host.Services.GetRequiredService<WorkspaceTokenService>();
            var workspaceKey = tokens.GetToken(root.FullName) ?? tokens.GenerateToken(root.FullName);
            async Task<JsonElement> CallMaintenanceMcpAsync(string operation, FederationMaintenanceRequest? target, string? subject,
                string role = "admin", bool rejectedByProjectBinding = false)
            {
                var headers = new Dictionary<string, string>
                {
                    ["X-Api-Key"] = workspaceKey,
                    ["X-Workspace-Path"] = root.FullName,
                };
                if (subject is not null)
                    headers["Authorization"] = "Bearer " + IssueOperatorToken(subject, role);
                var transport = new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = new Uri(http.BaseAddress!, "/mcp-transport"),
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = headers,
                }, http, ownsHttpClient: false);
                await using var client = await McpClient.CreateAsync(transport, cancellationToken: cancellation);
                var arguments = new Dictionary<string, object?> { ["workspacePath"] = root.FullName };
                if (target is null)
                    arguments["projectId"] = project;
                else
                    arguments["request"] = target;
                var response = await client.CallToolAsync("federation_maintenance_" + operation, arguments,
                    cancellationToken: cancellation);
                var content = Assert.IsType<TextContentBlock>(Assert.Single(response.Content)).Text;
                Assert.True((response.IsError == true) == rejectedByProjectBinding, content);
                return JsonSerializer.Deserialize<JsonElement>(content);
            }

            var attestedBody = await attested.Content.ReadFromJsonAsync<JsonNode>(cancellation);
            FederationMaintenanceMcpContract.AssertExact(statusBody!, await CallMaintenanceMcpAsync("status", null, owner));
            FederationMaintenanceMcpContract.AssertExact(attestedBody!, await CallMaintenanceMcpAsync("attest", request, owner));
            FederationMaintenanceMcpContract.AssertExact(attestedBody!, await CallMaintenanceMcpAsync("preflight", request, owner));

            var newTarget = request with { RequestId = Guid.NewGuid(), MaintenanceEpoch = Guid.NewGuid() };
            var mcpCreated = await CallMaintenanceMcpAsync("attest", newTarget, owner);
            using var independentlyRetained = await SendAsync("preflight", HttpMethod.Post, newTarget, owner);
            Assert.Equal(HttpStatusCode.OK, independentlyRetained.StatusCode);
            FederationMaintenanceMcpContract.AssertExact(
                (await independentlyRetained.Content.ReadFromJsonAsync<JsonNode>(cancellation))!, mcpCreated);

            var keyOnly = new FederationClient(http, new QBrainAiClientOptions
            {
                BaseUrl = http.BaseAddress!,
                WorkspacePath = root.FullName,
                ApiKey = workspaceKey,
            });
            var unauthorized = exact with { RequestId = Guid.NewGuid() };
            await Assert.ThrowsAsync<McpUnauthorizedException>(() => keyOnly.AttestMaintenanceAsync(unauthorized, cancellation));
            var deniedTarget = request with { RequestId = unauthorized.RequestId };
            var missingBearer = await CallMaintenanceMcpAsync("attest", deniedTarget, null);
            Assert.Equal("invalid_token", missingBearer.GetProperty("code").GetString());
            Assert.Equal(unauthorized.RequestId, missingBearer.GetProperty("requestId").GetGuid());
            var foreignBearer = await CallMaintenanceMcpAsync("attest", deniedTarget, "another-owner", rejectedByProjectBinding: true);
            Assert.Equal("unauthorized_project", foreignBearer.GetProperty("code").GetString());
            var nonAdmin = await CallMaintenanceMcpAsync("attest", deniedTarget, owner, role: "user");
            Assert.Equal("unauthorized_project", nonAdmin.GetProperty("code").GetString());
            var absent = await Assert.ThrowsAsync<McpConflictException>(() => typed.PreflightMaintenanceAsync(unauthorized, cancellation));
            Assert.Equal("maintenance_not_ready", absent.ErrorCode);

            var main = new MySqlConnectionStringBuilder(dolt.ProjectConnection) { Pooling = false }.ConnectionString;
            await RunInventorySqlAsync(main, "UPDATE TodoItems SET Title='retained draft' WHERE Id='T1'", cancellation);
            var before = await ReadInventoryPinsAsync(main, cancellation);
            using var refused = await SendAsync("preflight", HttpMethod.Post, request, owner);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var failure = await refused.Content.ReadFromJsonAsync<JsonElement>(cancellation);
            Assert.Equal("maintenance_not_ready", failure.GetProperty("code").GetString());
            Assert.Equal("main", failure.GetProperty("branch").GetString());
            var typedRefusal = await Assert.ThrowsAsync<McpConflictException>(() => typed.PreflightMaintenanceAsync(exact, cancellation));
            Assert.Equal("maintenance_not_ready", typedRefusal.ErrorCode);
            Assert.Equal("main", typedRefusal.ErrorDetails?.GetProperty("blockedBranch").GetString());
            var mcpRefusal = await CallMaintenanceMcpAsync("preflight", request, owner);
            foreach (var field in new[] { "code", "requestId", "projectId", "branch", "retryable", "details" })
                FederationMaintenanceMcpContract.AssertExact(JsonNode.Parse(failure.GetProperty(field).GetRawText())!,
                    mcpRefusal.GetProperty(field));
            using var foreign = await SendAsync("begin", HttpMethod.Post, request, "another-owner");
            Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
            Assert.Equal(before, await ReadInventoryPinsAsync(main, cancellation));
            Assert.Equal("retained draft", await RunInventorySqlAsync(main, "SELECT Title FROM TodoItems WHERE Id='T1'", cancellation));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}