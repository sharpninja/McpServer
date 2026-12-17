using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using QBrainAi.Support.Mcp.Identity;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Binds the Phase 7 protected owner authorization checks to the real REST and MCP transports.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationOwnerManagementTransportBindingTests
{
    /// <summary>Verifies authorization before access to protected identity and unchanged project heads on refusal.</summary>
    [Fact]
    public Task OnlyTheExactLocalOperatorReachesTheProtectedStore() =>
        FederationLocalExecutionBindingTests.VerifyOwnerManagementTransportAsync();
}

/// <summary>Reuses the native node fixture with its real application middleware and signed local bearer tokens.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial and TEST-MCP-233.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Opens the ordinary node transports with a deliberately absent hub identity store.</summary>
    internal static Task VerifyOwnerManagementTransportAsync() =>
        ExecuteCommitContractAsync(probe => Assert.IsType<NativeLocalExecutionProbe>(probe).VerifyOwnerManagementAsync());

    /// <summary>Executes the real REST and MCP owner management routes against the scoped project.</summary>
    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Separates route authorization failures from a store refusal after exact authorization.</summary>
        internal async Task VerifyOwnerManagementAsync()
        {
            var tokens = Assert.IsType<LocalTokenIssuer>(issuer);
            var input = new FederationOwnerManagementRequest(Route.ProjectId, Route.NodeId, Route.OwnerSubjectId);
            var before = CommitNative.ReadNativeHeads();
            var owner = tokens.Issue(Route.OwnerSubjectId);
            var ownerAdmin = tokens.Issue(Route.OwnerSubjectId, admin: true);
            var unrelatedAdmin = tokens.Issue("unrelated-admin", admin: true);

            await CheckRestAsync(null, input, HttpStatusCode.Unauthorized, null);
            await CheckRestAsync(owner, input, HttpStatusCode.Forbidden, null);
            await CheckRestAsync(unrelatedAdmin, input, HttpStatusCode.Forbidden, "unauthorized_project", "error");
            var otherProject = input with { ProjectId = Guid.NewGuid() };
            await CheckRestAsync(ownerAdmin, otherProject, HttpStatusCode.Forbidden, "unauthorized_project");
            await CheckRestAsync(ownerAdmin, input, HttpStatusCode.ServiceUnavailable, "identity_unavailable");

            await CheckMcpAsync(null, input, "unauthorized_project");
            await CheckMcpAsync(owner, input, "unauthorized_project");
            await CheckMcpAsync(ownerAdmin, otherProject, "unauthorized_project");
            await CheckMcpAsync(ownerAdmin, input, "identity_unavailable");
            Assert.Equal(before, CommitNative.ReadNativeHeads());

            async Task CheckRestAsync(string? bearer, FederationOwnerManagementRequest body,
                HttpStatusCode expectedStatus, string? expectedCode, string codeField = "code")
            {
                using var request = CreateRequest(HttpMethod.Post, "");
                request.RequestUri = new Uri("/qbrainai/federation/identity-management/rotate-client-secret", UriKind.Relative);
                if (bearer is not null)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                request.Content = JsonContent.Create(body);
                using var response = await Client.SendAsync(request, CommitToken);
                Assert.Equal(expectedStatus, response.StatusCode);
                if (expectedCode is not null)
                {
                    var result = await response.Content.ReadFromJsonAsync<JsonElement>(CommitToken);
                    Assert.Equal(expectedCode, result.GetProperty(codeField).GetString());
                }
            }

            async Task CheckMcpAsync(string? bearer, FederationOwnerManagementRequest body, string expectedCode)
            {
                await using var client = await OpenMcpClientAsync(false, true, null, CommitToken, bearer);
                var result = await CallAsync(client, "federation_owner_manage",
                    new { workspacePath = _workspace, operation = "rotate-client-secret", request = body });
                Assert.Equal(expectedCode, result.GetProperty("code").GetString());
            }
        }
    }
}
