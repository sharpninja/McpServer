using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Binds the Nuke preflight route to real operator authorization and native dirty inventory.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// Uses the hosted controller and an isolated project and control ledger.</remarks>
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

            async Task<HttpResponseMessage> SendAsync(string endpoint, HttpMethod method, object? body, string subject)
            {
                using var message = new HttpRequestMessage(method, "/qbrainai/federation/maintenance/" + endpoint);
                message.Headers.Add("X-Workspace-Path", root.FullName);
                var jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority,
                    Audience = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience,
                    Subject = new ClaimsIdentity([new Claim("sub", subject), new Claim("realm_roles", "admin")]),
                    Expires = DateTime.UtcNow.AddMinutes(5),
                    SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
                });
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
                if (body is not null)
                    message.Content = JsonContent.Create(body);

                return await http.SendAsync(message, cancellation);
            }

            using var status = await SendAsync("status?projectId=" + project.ToString("D"), HttpMethod.Get, null, owner);
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var inventory = await status.Content.ReadFromJsonAsync<FederationMaintenanceInventory>(cancellation);
            Assert.NotNull(inventory);
            var request = new FederationMaintenanceRequest(project, Guid.NewGuid(), Guid.NewGuid(), "binary",
                "2.0.0", inventory.SchemaVersion, null, inventory.Fingerprint, new string('a', 64));
            using var attested = await SendAsync("attest", HttpMethod.Post, request, owner);
            Assert.Equal(HttpStatusCode.OK, attested.StatusCode);

            var main = new MySqlConnectionStringBuilder(dolt.ProjectConnection) { Pooling = false }.ConnectionString;
            await RunInventorySqlAsync(main, "UPDATE TodoItems SET Title='retained draft' WHERE Id='T1'", cancellation);
            var before = await ReadInventoryPinsAsync(main, cancellation);
            using var refused = await SendAsync("preflight", HttpMethod.Post, request, owner);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var failure = await refused.Content.ReadFromJsonAsync<JsonElement>(cancellation);
            Assert.Equal("maintenance_not_ready", failure.GetProperty("code").GetString());
            Assert.Equal("main", failure.GetProperty("branch").GetString());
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