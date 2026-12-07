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
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Proves existing use-case carriers use the approved enrolled working set.</summary>
/// <remarks>2026-12-07: F1-R, TEST-MCP-222/225/237 and FR-MCP-174 ac-OfflineLocalReadAfterWrite.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Creates and rereads a linked aggregate through each ordinary carrier with the hub unavailable.</summary>
    /// <remarks>2026-12-07: F1-R, FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch, FR-MCP-189 ac-ExpiredLeaseFenced.</remarks>
    [Theory]
    [InlineData("rest")]
    [InlineData("stdio")]
    [InlineData("streamable-http")]
    public async Task EnrolledUseCaseCreateAndReadRequiresProjectFence(string carrier)
    {
        var issuer = carrier == "rest" ? new LocalTokenIssuer() : null;
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy", issuer: issuer);
        await probe.PrepareAsync(migratedControl: carrier == "stdio");
        await probe.VerifyUseCaseRouteAsync(carrier);
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Proves authority, fencing, scope identity, and a fresh aggregate read using actual databases.</summary>
        /// <remarks>2026-12-07: F1-R, FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies and TR-MCP-USECASE-002.</remarks>
        internal async Task VerifyUseCaseRouteAsync(string carrier)
        {
            const string frId = "FR-FIXTURE-UC";
            var ct = TestContext.Current.CancellationToken;
            var dolt = Assert.IsType<LocalProjectDoltFixture>(_dolt);
            dolt.SeedFeatureBranch();
            await using var project = OpenAuthoredObserver("main");
            await using var alternate = OpenAuthoredObserver("feature/search");
            await using var controlScope = Host.Services.CreateAsyncScope();
            var control = controlScope.ServiceProvider.GetRequiredService<McpDbContext>();

            var layerTimestamp = DateTimeOffset.UnixEpoch.ToString("O", CultureInfo.InvariantCulture);
            await project.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO RequirementScopeLayers (WorkspaceId, `Key`, `Order`, Name, CreatedAtUtc, UpdatedAtUtc)
                VALUES ({project.CurrentWorkspaceId}, 'layer-1', 1, 'Layer 1', {layerTimestamp}, {layerTimestamp})
                """, ct);
            using var requirement = await PostAsync("/qbrainai/requirements/fr", new
            {
                id = frId,
                title = "A local use-case requirement",
                body = "Observe the selected project.",
            }, ct);
            Assert.True(requirement.StatusCode == HttpStatusCode.Created, await requirement.Content.ReadAsStringAsync(ct));

            var token = Assert.IsType<FederationBranchEditToken>(_editToken);
            var auditBefore = (await AuditLedger.ReadAsync(Route.ProjectId, Route.NodeId, ct)).Count;
            if (carrier == "rest")
                await VerifyRejectedUseCaseWithInvalidChildAsync(frId, ct);

            var title = carrier + " offline use case";
            foreach (var (authorized, admission, refusal) in new (bool, FederationBranchEditToken?, string?)[]
            {
                (false, token, "unauthorized_project"),
                (true, null, "lease_lost"),
                (true, token with { Fence = token.Fence + 1 }, "lease_lost"),
                (true, token, null),
            })
            {
                var before = ReadBranchState();
                var response = await CreateEnrolledUseCaseAsync(carrier, title, frId, authorized, admission, ct);
                var authored = await project.UseCases.IgnoreQueryFilters()
                    .Where(row => row.Title == title)
                    .Select(row => new { row.Title, row.WorkspaceId }).SingleOrDefaultAsync(ct);
                var other = await alternate.UseCases.IgnoreQueryFilters().Where(row => row.Title == title)
                    .Select(row => row.Title).SingleOrDefaultAsync(ct);
                var controlCopy = await control.UseCases.IgnoreQueryFilters().Where(row => row.Title == title)
                    .Select(row => row.Title).SingleOrDefaultAsync(ct);
                var accepted = response.TryGetProperty("useCaseId", out var id);
                var error = response.TryGetProperty("error", out var failure) ? failure.GetString() : null;
                var evidence = new AuthoredProjectEvidence(
                    accepted, error, authored?.Title, other, controlCopy, _upstream.Count, before, ReadBranchState());

                if (refusal is not null)
                {
                    var auditAfter = await AuditLedger.ReadAsync(Route.ProjectId, Route.NodeId, ct);
                    AuthoredProjectRouteContract.AssertRefusedUseCase(evidence, refusal, auditBefore, auditAfter.Count);
                    continue;
                }

                Assert.True(accepted, response.GetRawText());
                var reread = await ReadEnrolledUseCaseAsync(carrier, id.GetInt64(), ct);
                Assert.True(reread.TryGetProperty("title", out var rereadTitle), reread.GetRawText());
                var observation = new AuthoredUseCaseObservation(
                    evidence,
                    rereadTitle.GetString(),
                    authored?.WorkspaceId,
                    reread.GetProperty("workspaceId").GetString(),
                    Assert.Single(reread.GetProperty("flows").EnumerateArray()).GetProperty("name").GetString(),
                    Assert.Single(reread.GetProperty("frLinks").EnumerateArray()).GetProperty("frId").GetString());
                AuthoredProjectRouteContract.AssertAuthorizedUseCase(observation, title, Route.ProjectId.ToString("D"), frId);
                var audit = await AuditLedger.ReadAsync(Route.ProjectId, Route.NodeId, ct);
                AuthoredProjectRouteContract.AssertUseCaseAuditIdentity(id.GetInt64(), audit
                    .Where(record => record.EntityKind == nameof(UseCaseEntity) && record.Action == "create")
                    .Select(record => record.EntityId));
                Assert.Equal(evidence.After, ReadBranchState());
            }
        }

        /// <summary>Checks that validation after an otherwise valid child leaves no committed partial graph or audit.</summary>
        /// <remarks>2026-12-07: F1-R, FR-MCP-189 ac-LeaseLostDuringWriteRejected and TR-MCP-AUDIT-004.</remarks>
        private async Task VerifyRejectedUseCaseWithInvalidChildAsync(string frId, CancellationToken ct)
        {
            const string title = "Refused linked aggregate";
            var before = ReadBranchState();
            var auditBefore = await AuditLedger.ReadAsync(Route.ProjectId, Route.NodeId, ct);
            using var response = await PostAsync("/qbrainai/usecases", new
            {
                title,
                frId,
                initialSteps = new[] { new { action = "Valid first action" }, new { action = "" } },
            }, ct);
            var error = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, error.GetRawText());

            await using var project = OpenAuthoredObserver("main");
            await using var other = OpenAuthoredObserver("feature/search");
            await using var controlScope = Host.Services.CreateAsyncScope();
            var control = controlScope.ServiceProvider.GetRequiredService<McpDbContext>();
            var evidence = new AuthoredProjectEvidence(response.IsSuccessStatusCode, error.GetProperty("error").GetString(),
                await project.UseCases.IgnoreQueryFilters().Where(row => row.Title == title).Select(row => row.Title).SingleOrDefaultAsync(ct),
                await other.UseCases.IgnoreQueryFilters().Where(row => row.Title == title).Select(row => row.Title).SingleOrDefaultAsync(ct),
                await control.UseCases.IgnoreQueryFilters().Where(row => row.Title == title).Select(row => row.Title).SingleOrDefaultAsync(ct),
                _upstream.Count, before, ReadBranchState());
            var auditAfter = await AuditLedger.ReadAsync(Route.ProjectId, Route.NodeId, ct);
            AuthoredProjectRouteContract.AssertRefusedUseCase(evidence, "validation_error", auditBefore.Count, auditAfter.Count);
        }

        /// <summary>Sends the same aggregate shape to an existing REST or MCP write entry point.</summary>
        private async Task<JsonElement> CreateEnrolledUseCaseAsync(
            string carrier, string title, string frId, bool authorized, FederationBranchEditToken? token, CancellationToken ct)
        {
            if (carrier == "rest")
            {
                using var request = CreateRequest(HttpMethod.Post, string.Empty, token, authorized
                    ? FederationLocalExecutionContract.AuthorizedOwner
                    : "other-subject");
                request.RequestUri = new Uri("/qbrainai/usecases", UriKind.Relative);
                request.Content = JsonContent.Create(new { title, frId, createBasicFlow = true });
                if (token is null)
                {
                    request.Headers.Remove(FederationBranchEditToken.SessionHeader);
                    request.Headers.Remove(FederationBranchEditToken.FenceHeader);
                }

                using var response = await Client.SendAsync(request, ct);
                var expected = !authorized ? HttpStatusCode.Forbidden : token == _editToken
                    ? HttpStatusCode.Created : HttpStatusCode.Conflict;
                var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                Assert.True(response.StatusCode == expected, body.GetRawText());
                return body;
            }

            return await CallUseCaseToolAsync(carrier == "stdio", authorized, token, "usecase_create",
                new { workspacePath = _workspace, title, frId, createBasicFlow = true }, ct);
        }

        /// <summary>Opens a fresh carrier invocation and rereads with no edit fence.</summary>
        private async Task<JsonElement> ReadEnrolledUseCaseAsync(string carrier, long useCaseId, CancellationToken ct)
        {
            if (carrier == "rest")
            {
                using var request = CreateRequest(HttpMethod.Get, string.Empty, subject: FederationLocalExecutionContract.AuthorizedOwner);
                request.RequestUri = new Uri($"/qbrainai/usecases/{useCaseId}", UriKind.Relative);
                request.Headers.Remove(FederationBranchEditToken.SessionHeader);
                request.Headers.Remove(FederationBranchEditToken.FenceHeader);
                using var response = await Client.SendAsync(request, ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            }

            return await CallUseCaseToolAsync(carrier == "stdio", true, null, "usecase_get",
                new { workspacePath = _workspace, useCaseId }, ct);
        }

        /// <summary>Calls the public MCP tool with the carrier's standard admission metadata.</summary>
        private async Task<JsonElement> CallUseCaseToolAsync(
            bool stdio, bool authorized, FederationBranchEditToken? token, string name, object arguments, CancellationToken ct)
        {
            await using var mcp = await OpenMcpClientAsync(stdio, authorized, token, ct);
            var parameters = new JsonObject
            {
                ["name"] = name,
                ["arguments"] = JsonSerializer.SerializeToNode(arguments),
            };
            if (stdio && token is not null)
                parameters["_meta"] = JsonSerializer.SerializeToNode(LeaseHeaders(token));

            var wire = await mcp.SendRequestAsync(new JsonRpcRequest
            {
                Id = new RequestId(11),
                Method = RequestMethods.ToolsCall,
                Params = parameters,
            }, ct);
            var response = Assert.IsType<CallToolResult>(wire.Result?.Deserialize<CallToolResult>(McpJsonUtilities.DefaultOptions));
            return JsonSerializer.Deserialize<JsonElement>(Assert.IsType<TextContentBlock>(Assert.Single(response.Content)).Text);
        }
    }
}