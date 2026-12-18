using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using QBrainAi.Client;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Exercises the actual Phase 7 enrollment and clone paths with a nonempty real directory.</summary>
/// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics, ac-CloneRefusesNonemptyTarget and ac-UnauthorizedProjectDenied;
/// TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.
/// 2026-12-17: FR-MCP-184 ac-AuditReachesHub and ac-AuditRetryIdempotent, TR-MCP-AUDIT-004 and TEST-MCP-232.
/// The same workspace binding scopes local audit delivery evidence on REST and MCP.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationEnrollmentSurfaceBindingTests
{
    /// <summary>Discovers the exact project, refuses clone through the supported surfaces, and rereads the unchanged target.</summary>
    /// <remarks>2026-12-18: TEST-MCP-224. The opt-in installed wrapper run uses the same occupied directory and server.</remarks>
    [Fact]
    public async Task WorkspaceDiscoveryAndCloneUseExactProjectAndProtectTheDestination()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("qbrain-enrollment-surface-");
        try
        {
            var target = root.CreateSubdirectory("atlas");
            var original = Path.Combine(target.FullName, "todos");
            await File.WriteAllBytesAsync(original, "TODO-X"u8.ToArray(), ct);
            var projectId = Guid.NewGuid();
            var requestId = Guid.NewGuid();
            const string branch = "feature/search";
            const string enrollment = "Mcp:Federation:Projects:0:";
            var settings = new Dictionary<string, string?>
            {
                [HostDefaults.EnvironmentKey] = "Test",
                [HostDefaults.ContentRootKey] = root.FullName,
                ["DataFolder"] = root.FullName, ["Mcp:RepoRoot"] = root.FullName, ["Mcp:DataDirectory"] = root.FullName,
                ["Mcp:UseInMemoryDatabaseForTests"] = "false",
                ["Mcp:Database:Provider"] = "sqlite", ["Mcp:Database:Role"] = "control",
                ["Mcp:Database:Sqlite:ConnectionString"] = new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(root.FullName, "control.sqlite"), Pooling = false,
                }.ConnectionString,
                ["Mcp:GraphRag:Enabled"] = "false",
                ["Mcp:Federation:Enabled"] = "false",
                [enrollment + "ProjectId"] = projectId.ToString("D"), [enrollment + "LocalPath"] = target.FullName,
                [enrollment + "NodeId"] = "LG", [enrollment + "OwnerSubjectId"] = "fixture-owner",
                [enrollment + "Branch"] = branch, [enrollment + "SchemaVersion"] = "S1",
                [enrollment + "Provider"] = "dolt", [enrollment + "ConnectionName"] = "fixture",
                ["ConnectionStrings:fixture"] = "Server=127.0.0.1;Port=1;Database=clone_fixture;User ID=fixture",
                ["Mcp:Auth:Authority"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority,
                ["Mcp:Auth:Audience"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience,
            };
            var signingKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
            await using var host = new Phase3SeedPlanningServiceTests.SeedPlanningHost(settings, signingKey);
            var wrapperScript = Environment.GetEnvironmentVariable(InstalledDiagnosticWrapper.ScriptVariable);
            if (!string.IsNullOrWhiteSpace(wrapperScript))
                host.UseKestrel(0);
            using var http = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            if (!string.IsNullOrWhiteSpace(wrapperScript))
                http.BaseAddress = InstalledDiagnosticWrapper.GetSocketOrigin(host.Services);
            await using (var scope = host.Services.CreateAsyncScope())
            {
                var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
                await control.Database.EnsureCreatedAsync(ct);
                control.Workspaces.Add(new WorkspaceEntity
                {
                    WorkspaceId = WorkspaceIdentity.GetStorageKey(target.FullName), WorkspacePath = target.FullName,
                    Name = "Atlas", IsPrimary = true,
                });
                await control.SaveChangesAsync(ct);
            }

            var keys = host.Services.GetRequiredService<WorkspaceTokenService>();
            var fullKey = keys.GetToken(target.FullName) ?? keys.GenerateToken(target.FullName);
            var defaultKey = keys.GetDefaultToken(target.FullName) ?? keys.GenerateDefaultToken(target.FullName);
            FederationClient Client(string key) => new(http, new QBrainAiClientOptions
            {
                BaseUrl = http.BaseAddress!, WorkspacePath = target.FullName, ApiKey = key,
            });
            var sdk = Client(fullKey);
            var selection = await sdk.GetWorkspaceEnrollmentAsync(ct);
            Assert.Equal((1, projectId, branch, "S1"),
                (selection.ContractVersion, selection.ProjectId, selection.Branch, selection.SchemaVersion));
            var defaultDenied = await Assert.ThrowsAsync<QBrainAiException>(() => Client(defaultKey).GetWorkspaceEnrollmentAsync(ct));
            Assert.Equal(403, defaultDenied.StatusCode);
            var wrongProject = await Assert.ThrowsAsync<QBrainAiException>(() =>
                sdk.CloneProjectAsync(Guid.NewGuid(), new(requestId, branch), ct));
            Assert.Equal(403, wrongProject.StatusCode);
            var denied = await Assert.ThrowsAsync<McpConflictException>(() => sdk.CloneProjectAsync(projectId, new(requestId, branch), ct));
            Assert.Equal(409, denied.StatusCode);
            Assert.Equal("target_not_empty", denied.ErrorCode);
            AssertDiagnostic(denied.ErrorDetails!.Value, projectId, branch);

            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "/mcp-transport"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = fullKey },
            }, http, ownsHttpClient: false);
            await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: ct);
            var discovered = await CallAsync("federation_enrollment", new { workspacePath = target.FullName }, 1);
            Assert.Equal(projectId, discovered.GetProperty("projectId").GetGuid());
            Assert.Equal(branch, discovered.GetProperty("branch").GetString());
            var result = await CallAsync("federation_clone", new { workspacePath = target.FullName, projectId, branch, requestId }, 2);
            Assert.Equal("refused", result.GetProperty("outcome").GetString());
            Assert.Equal("target_not_empty", result.GetProperty("code").GetString());
            Assert.Equal(409, result.GetProperty("httpStatus").GetInt32());
            AssertDiagnostic(result.GetProperty("details"), projectId, branch);
            Assert.Equal(requestId, result.GetProperty("requestId").GetGuid());
            Assert.Equal("TODO-X"u8.ToArray(), await File.ReadAllBytesAsync(original, ct));
            Assert.Equal(original, Assert.Single(Directory.EnumerateFileSystemEntries(target.FullName)));

            if (!string.IsNullOrWhiteSpace(wrapperScript))
            {
                var wrapper = await InstalledDiagnosticWrapper.CreateAsync(wrapperScript, target.FullName,
                    Path.Combine(root.FullName, "wrapper-home"), http.BaseAddress!, fullKey, bearer: null, ct);
                var targetEntries = Directory.GetFileSystemEntries(target.FullName).OrderBy(path => path, StringComparer.Ordinal).ToArray();
                var expectedSelection = JsonSerializer.SerializeToElement(selection, JsonSerializerOptions.Web);
                await using var scope = host.Services.CreateAsyncScope();
                var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
                var before = await ReadWorkspaceRowsAsync();
                foreach (var layout in InstalledDiagnosticWrapper.SelectLayouts())
                {
                    var first = await wrapper.InvokeAsync(layout, "Enrollment", projectId, ct);
                    Assert.Equal("result", first.GetProperty("type").GetString());
                    Assert.True(JsonElement.DeepEquals(expectedSelection, first.GetProperty("result")));
                    var refusal = await wrapper.InvokeAsync(layout, "Clone", projectId, ct, "-Branch", branch,
                        "-RequestId", requestId.ToString("D"));
                    Assert.Equal("error", refusal.GetProperty("type").GetString());
                    Assert.Equal("target_not_empty", refusal.GetProperty("code").GetString());
                    Assert.Equal(409, refusal.GetProperty("httpStatus").GetInt32());
                    AssertDiagnostic(refusal.GetProperty("details"), projectId, branch);
                    var after = await wrapper.InvokeAsync(layout, "Enrollment", projectId, ct);
                    Assert.Equal("result", after.GetProperty("type").GetString());
                    Assert.True(JsonElement.DeepEquals(expectedSelection, after.GetProperty("result")));
                    Assert.Equal("TODO-X"u8.ToArray(), await File.ReadAllBytesAsync(original, ct));
                    Assert.Equal(targetEntries, Directory.GetFileSystemEntries(target.FullName).OrderBy(path => path, StringComparer.Ordinal));
                    Assert.Equal(before, await ReadWorkspaceRowsAsync());
                    TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
                    {
                        layout,
                        selection,
                        refused = refusal.GetProperty("code").GetString(),
                        filesUnchanged = true,
                        workspaceRowsUnchanged = true,
                    }));
                }

                Task<string[]> ReadWorkspaceRowsAsync() => control.Workspaces.AsNoTracking().OrderBy(row => row.WorkspaceId)
                    .Select(row => row.WorkspaceId + "|" + row.WorkspacePath + "|" + row.Name).ToArrayAsync(ct);
            }

            var initialAudit = await sdk.GetProjectAuditDeliveryStatusAsync(projectId, ct);
            Assert.Equal((projectId, "LG", 0, 0), (initialAudit.ProjectId, initialAudit.NodeId,
                initialAudit.Pending, initialAudit.LocallyAcknowledged));
            var ledger = host.Services.GetRequiredService<FederationAuditLedger>();
            var audit = new FederationAuditRecord("LG", Guid.NewGuid(), projectId, "Todo", "TODO-X", 1,
                DateTimeOffset.UnixEpoch, "fixture-owner", "update", 1, FederationAuditRecord.HashPayload("local"), "local");
            var intent = await ledger.PrepareAsync(audit, branch, "before-root", "after-root", ct);
            await ledger.ConfirmAsync(intent, ct);
            await ledger.ReceiveAsync(audit with { RecordId = Guid.NewGuid(), OriginSequence = 2 }, ct);
            var pendingAudit = await sdk.GetProjectAuditDeliveryStatusAsync(projectId, ct);
            Assert.Equal((1, 0), (pendingAudit.Pending, pendingAudit.LocallyAcknowledged));
            await ledger.AcknowledgeAsync(intent.Record,
                new FederationAuditReceipt(intent.Record.OriginNodeId, intent.Record.RecordId, intent.Record.PayloadHash), ct);
            var deliveredAudit = await sdk.GetProjectAuditDeliveryStatusAsync(projectId, ct);
            Assert.Equal((0, 1), (deliveredAudit.Pending, deliveredAudit.LocallyAcknowledged));
            var mcpAudit = await CallAsync("federation_audit_delivery_status", new { workspacePath = target.FullName, projectId }, 3);
            Assert.Equal(projectId, mcpAudit.GetProperty("projectId").GetGuid());
            Assert.Equal("LG", mcpAudit.GetProperty("nodeId").GetString());
            Assert.Equal(0, mcpAudit.GetProperty("pending").GetInt32());
            Assert.Equal(1, mcpAudit.GetProperty("locallyAcknowledged").GetInt32());
            Assert.Equal(5, mcpAudit.EnumerateObject().Count());
            var foreignAudit = await Assert.ThrowsAsync<QBrainAiException>(() =>
                sdk.GetProjectAuditDeliveryStatusAsync(Guid.NewGuid(), ct));
            Assert.Equal(403, foreignAudit.StatusCode);

            async Task<JsonElement> CallAsync(string name, object arguments, int id)
            {
                var wire = await mcp.SendRequestAsync(new JsonRpcRequest
                {
                    Id = new RequestId(id), Method = RequestMethods.ToolsCall,
                    Params = new JsonObject
                    {
                        ["name"] = name,
                        ["arguments"] = JsonSerializer.SerializeToNode(arguments, JsonSerializerOptions.Web),
                    },
                }, ct);
                var toolResult = Assert.IsType<CallToolResult>(wire.Result?.Deserialize<CallToolResult>(McpJsonUtilities.DefaultOptions));
                var text = Assert.IsType<TextContentBlock>(Assert.Single(toolResult.Content)).Text;
                Assert.False(toolResult.IsError == true, text);
                return JsonSerializer.Deserialize<JsonElement>(text);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Confirms both transport denials address the same project and give the same remedy.</summary>
    private static void AssertDiagnostic(JsonElement details, Guid projectId, string branch)
    {
        Assert.Equal(projectId, details.GetProperty("projectId").GetGuid());
        Assert.Equal(branch, details.GetProperty("branch").GetString());
        Assert.Equal("Select an empty clone destination for this project and retry.", details.GetProperty("remediation").GetString());
    }
}