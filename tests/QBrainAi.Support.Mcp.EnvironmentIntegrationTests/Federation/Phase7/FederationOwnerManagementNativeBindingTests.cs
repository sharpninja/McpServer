using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Exercises the protected owner-management service against the native Identity and Duende SQL stores.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// TR-MCP-FEDERATION-012 and TEST-MCP-233. Verify the stored identities and the issuer's actual credential decisions.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationOwnerManagementNativeBindingTests
{
    /// <summary>Proves exact approval, isolated human provisioning, enrollment, transactional rotation and durable refusal.</summary>
    [Fact]
    public async Task ProtectedLifecycleRetainsExactOwnerAndRejectsTheOldCredential()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var project = Guid.Parse("b14dc69f-89f3-4ed1-af30-b7240c7df64c");
        const string owner = "phase7-owner";
        const string clientId = "fed.node.A";
        using var fixture = new Phase0IdentityNativeFixture(
            new("https://fixture.identity", "federation-fixture", project.ToString("D"), "publish",
                clientId, owner, false, true, true),
            ownerManagement: new FederationOptions
            {
                HubMemberships = [new() { ProjectId = project, NodeId = "A", OwnerSubjectId = owner }],
            });

        fixture.ConfigureOwnerManagementCredential(rotate: false);
        var request = new FederationOwnerManagementRequest(project, "A", owner);
        var initialContent = fixture.ReadContentState();

        await RefusedAsync("enroll-node", request, "unauthorized_project");
        await RefusedAsync("provision-owner", request with { ProjectId = Guid.NewGuid() }, "unauthorized_project");
        using (var scope = fixture.OpenOwnerManagementScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            Assert.False(await store.Clients.AnyAsync(row => row.ClientId == clientId, cancellationToken));
        }

        Assert.Equal(new(1, project, "A", owner, "provision-owner", true),
            await ExecuteAsync("provision-owner", request));
        Assert.False((await ExecuteAsync("provision-owner", request)).Changed);
        using (var scope = fixture.OpenOwnerManagementScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<McpUser>>();
            var user = Assert.IsType<McpUser>(await users.FindByIdAsync(owner));
            Assert.Equal(owner, user.UserName);
            Assert.False(await users.HasPasswordAsync(user));
            Assert.Empty(await users.GetRolesAsync(user));
        }

        await RefusedAsync("rotate-client-secret", request, "not_found");
        Assert.True((await ExecuteAsync("enroll-node", request)).Changed);
        Assert.False((await ExecuteAsync("enroll-node", request)).Changed);
        Assert.Equal(new(200, null, "Reference"), fixture.Issue("A", "Old"));
        await RefusedAsync("enroll-node", request with { OwnerSubjectId = "owner-B" }, "unauthorized_project");

        fixture.ConfigureOwnerManagementCredential(rotate: true);
        await RefusedAsync("rotate-client-secret", request with { OwnerSubjectId = "owner-B" }, "unauthorized_project");
        Assert.Equal(new(200, null, "Reference"), fixture.Issue("A", "Old"));
        Assert.Equal("invalid_client", fixture.Issue("A", "New").Error);
        Assert.True((await ExecuteAsync("rotate-client-secret", request)).Changed);
        Assert.False((await ExecuteAsync("rotate-client-secret", request)).Changed);

        fixture.Restart();
        Assert.Equal("invalid_client", fixture.Issue("A", "Old").Error);
        Assert.Equal(new(200, null, "Reference"), fixture.Issue("A", "New"));
        using (var scope = fixture.OpenOwnerManagementScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            var client = await store.Clients.Include(row => row.Properties).Include(row => row.Claims)
                .Include(row => row.AllowedScopes).Include(row => row.AllowedGrantTypes)
                .Include(row => row.ClientSecrets)
                .SingleAsync(row => row.ClientId == clientId, cancellationToken);
            Assert.Equal(owner, Assert.Single(client.Properties, property => property.Key == "owner").Value);
            Assert.Equal(owner, Assert.Single(client.Claims, claim => claim.Type == "owner").Value);
            Assert.Equal($"fed.project.{project:D}.publish", Assert.Single(client.AllowedScopes).Scope);
            Assert.Equal("client_credentials", Assert.Single(client.AllowedGrantTypes).GrantType);
            Assert.Single(client.ClientSecrets);

            client.Enabled = false;
            await store.SaveChangesAsync(cancellationToken);
        }

        // Restarting reloads fixture configuration. Reapply the staged credential without changing its value.
        fixture.ConfigureOwnerManagementCredential(rotate: false);
        await RefusedAsync("enroll-node", request, "unauthorized_project");
        await RefusedAsync("rotate-client-secret", request, "unauthorized_project");
        Assert.Equal("invalid_client", fixture.Issue("A", "New").Error);
        Assert.Equal(initialContent, fixture.ReadContentState());

        async Task<FederationOwnerManagementResult> ExecuteAsync(string operation, FederationOwnerManagementRequest input)
        {
            using var scope = fixture.OpenOwnerManagementScope();
            return await FederationOwnerManagement.ExecuteAsync(scope.ServiceProvider, operation, input, cancellationToken);
        }

        async Task RefusedAsync(string operation, FederationOwnerManagementRequest input, string code)
        {
            var failure = await Assert.ThrowsAsync<FederationHistoryException>(() => ExecuteAsync(operation, input));
            Assert.Equal(code, failure.Code);
        }
    }
}
