using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Uses the disposable node application for the Phase 7 reservation transport contract.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-SimultaneousHumanIdReservation,
/// TR-MCP-FEDERATION-009/010 and TEST-MCP-230/231.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Connects a disposable local application to the pinned and independently observed test hub.</summary>
    internal static async Task<Guid> VerifyProjectReservationTransportAsync(Guid projectId, string nodeId, string owner,
        string hubOrigin, string pin, string secret, string humanId, CancellationToken cancellationToken)
    {
        var issuer = new LocalTokenIssuer($"fed.project.{projectId:D}.publish");
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Mcp:Federation:Projects:0:ProjectId"] = projectId.ToString("D"),
            ["Mcp:Federation:Projects:0:OwnerSubjectId"] = owner,
            ["Mcp:Federation:Projects:0:CreatorTag"] = "LG",
            ["Mcp:Federation:HubGatewayOrigin"] = hubOrigin,
            ["Mcp:Federation:HubGatewayCertificateSha256"] = pin,
            [$"Mcp:Federation:NodeCredentials:{nodeId}"] = secret,
        };
        await using var node = new NativeLocalExecutionProbe(nodeId, "LocalProxy", issuer: issuer, settings: settings);
        await node.PrepareAsync();
        return await node.VerifyReservationRequestsAsync(humanId, cancellationToken);
    }

    /// <summary>Exercises the ordinary REST and MCP entry points in the same fixture as local editing.</summary>
    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Checks local scope denial, exact authorized creation and stable replay through another transport.</summary>
        internal async Task<Guid> VerifyReservationRequestsAsync(string humanId, CancellationToken token)
        {
            var localIssuer = Assert.IsType<LocalTokenIssuer>(issuer);
            var requestId = Guid.NewGuid();
            const string entityKind = "Todo";
            using var request = CreateRequest(HttpMethod.Post, "", subject: Route.OwnerSubjectId);
            request.RequestUri = new Uri($"/qbrainai/federation/projects/{Route.ProjectId:D}/ids/reservations", UriKind.Relative);
            request.Content = JsonContent.Create(new { requestId, entityKind, humanId });
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                localIssuer.Issue(Route.OwnerSubjectId, includeScope: false));
            using var denied = await Client.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal("unauthorized_project",
                (await denied.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("code").GetString());

            var before = await ObserveAsync(Route.NodeId);
            using var create = CreateRequest(HttpMethod.Post, "", subject: Route.OwnerSubjectId);
            create.RequestUri = request.RequestUri;
            create.Content = JsonContent.Create(new { requestId, entityKind, humanId });
            using var created = await Client.SendAsync(create, token);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var original = await created.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.True(original.GetProperty("created").GetBoolean());
            var reservationId = original.GetProperty("reservationId").GetGuid();
            Assert.NotEqual(Guid.Empty, reservationId);

            await using var mcp = await OpenMcpClientAsync(false, true, null, token, localIssuer.Issue(Route.OwnerSubjectId));
            var replay = await CallAsync(mcp, "federation_human_id_reserve",
                new { workspacePath = _workspace, projectId = Route.ProjectId, requestId, entityKind, humanId });
            Assert.False(replay.GetProperty("created").GetBoolean());
            Assert.Equal(reservationId, replay.GetProperty("reservationId").GetGuid());

            foreach (var result in new[] { original, replay })
            {
                Assert.Equal(1, result.GetProperty("contractVersion").GetInt32());
                var tuple = result.GetProperty("request");
                Assert.Equal(requestId, tuple.GetProperty("requestId").GetGuid());
                Assert.Equal(Route.ProjectId, tuple.GetProperty("projectId").GetGuid());
                Assert.Equal(Route.NodeId, tuple.GetProperty("nodeId").GetString());
                Assert.Equal(entityKind, tuple.GetProperty("entityKind").GetString());
                Assert.Equal(humanId, tuple.GetProperty("humanId").GetString());
            }

            var after = await ObserveAsync(Route.NodeId);
            Assert.Equal((before.LocalHead, before.RemoteHead), (after.LocalHead, after.RemoteHead));
            return reservationId;
        }
    }
}