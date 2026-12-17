using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Binds the Phase 7 alias contract to the authenticated native application fixture.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-PluginIdentityDiagnostics and
/// FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-009/010 and TEST-MCP-229/231.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Reads the same durable aliases through REST and MCP with exact scope and no side effects.</summary>
    [Fact]
    public Task ProjectAliasesPreserveOriginAndAccessAcrossTransports() =>
        ExecuteCommitContractAsync(probe => Assert.IsType<NativeLocalExecutionProbe>(probe).VerifyProjectAliasesAsync());

    /// <summary>Extends the native owner fixture with authenticated alias requests.</summary>
    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Checks fixed canonical IDs, scoped denial, ambiguous input and unchanged control state.</summary>
        internal async Task VerifyProjectAliasesAsync()
        {
            const string kind = "Todo";
            const string legacyId = "TODO-7";
            var store = Host.Services.GetRequiredService<FederationIdentityStore>();
            await store.AddAliasAsync(Route.ProjectId, "LAB", kind, legacyId, "LAB-7", CommitToken);
            await store.AddAliasAsync(Route.ProjectId, "LEGION", kind, legacyId, "LEGION-7", CommitToken);

            var owner = Assert.IsType<LocalTokenIssuer>(issuer).Issue(Route.OwnerSubjectId);
            await using var mcp = await OpenMcpClientAsync(false, true, null, CommitToken, owner);
            var before = CommitNative.ReadNativeHeads();
            await CheckAsync(Route.ProjectId, legacyId, "LAB", HttpStatusCode.OK, null, "LAB-7");
            await CheckAsync(Route.ProjectId, legacyId, "LEGION", HttpStatusCode.OK, null, "LEGION-7");
            await CheckAsync(Route.ProjectId, legacyId, null, HttpStatusCode.Conflict, "ambiguous_legacy_id", null);
            await CheckAsync(Route.ProjectId, "TODO-8", "LAB", HttpStatusCode.NotFound, "not_found", null);
            await CheckAsync(Guid.NewGuid(), legacyId, "LAB", HttpStatusCode.Forbidden, "unauthorized_project", null);
            Assert.Equal(before, CommitNative.ReadNativeHeads());

            await using var observer = Host.Services.CreateAsyncScope();
            var db = observer.ServiceProvider.GetRequiredService<McpDbContext>();
            Assert.Equal(2, await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters().CountAsync(
                row => row.WorkspaceId == Route.ProjectId.ToString("D") && row.SourceType == "FederationIdAlias", CommitToken));

            async Task CheckAsync(Guid projectId, string id, string? origin, HttpStatusCode status, string? code, string? canonical)
            {
                var query = $"entityKind={kind}&legacyId={id}" + (origin is null ? "" : $"&originNodeId={origin}");
                using var request = CreateRequest(HttpMethod.Get, "", subject: Route.OwnerSubjectId);
                request.RequestUri = new Uri($"/qbrainai/federation/projects/{projectId:D}/ids/aliases?{query}", UriKind.Relative);
                using var response = await Client.SendAsync(request, CommitToken);
                Assert.Equal(status, response.StatusCode);
                var rest = await response.Content.ReadFromJsonAsync<JsonElement>(CommitToken);
                var tools = await CallAsync(mcp, "federation_alias_resolve",
                    new { workspacePath = _workspace, projectId, entityKind = kind, legacyId = id, originNodeId = origin });

                foreach (var result in new[] { rest, tools })
                {
                    Assert.Equal(1, result.GetProperty("contractVersion").GetInt32());
                    Assert.Equal(projectId, result.GetProperty("projectId").GetGuid());
                    if (code is not null)
                    {
                        Assert.Equal(code, result.GetProperty("code").GetString());
                        Assert.False(result.TryGetProperty("canonicalId", out _));
                        continue;
                    }

                    Assert.Equal(kind, result.GetProperty("entityKind").GetString());
                    Assert.Equal(id, result.GetProperty("legacyId").GetString());
                    Assert.Equal(origin, result.GetProperty("originNodeId").GetString());
                    Assert.Equal(canonical, result.GetProperty("canonicalId").GetString());
                }
            }
        }
    }
}