using System.Data;
using System.Data.Common;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Identity;

/// <summary>Applies an explicitly requested operation to a preapproved Federation identity binding.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial and FR-MCP-183
/// ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.
/// The protected hub configuration supplies the scopes and node credential digest.</remarks>
internal static class FederationOwnerManagement
{
    /// <summary>Provisions, enrolls or rotates without replacing an incumbent owner or enabling a disabled client.</summary>
    internal static async Task<FederationOwnerManagementResult> ExecuteAsync(IServiceProvider services,
        string operation, FederationOwnerManagementRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await CommitAsync(services, operation, request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or DbUpdateException or TimeoutException)
        {
            throw new FederationHistoryException("identity_unavailable");
        }
    }

    /// <summary>Checks the configured approval before opening a protected write path.</summary>
    private static async Task<FederationOwnerManagementResult> CommitAsync(IServiceProvider services,
        string operation, FederationOwnerManagementRequest request, CancellationToken cancellationToken)
    {
        if (request.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(request.NodeId) ||
            string.IsNullOrWhiteSpace(request.OwnerSubjectId))
            throw new FederationHistoryException("invalid_request");

        if (operation is not ("provision-owner" or "enroll-node" or "rotate-client-secret"))
            throw new FederationHistoryException("unsupported_capability");

        var approval = services.GetService<FederationIdentityStores>()
            ?? throw new FederationHistoryException("identity_unavailable");
        var configuration = services.GetRequiredService<IConfiguration>();
        var desired = approval.GetApprovedClient(configuration, request);
        var users = services.GetRequiredService<UserManager<McpUser>>();
        var user = await users.FindByIdAsync(request.OwnerSubjectId).ConfigureAwait(false);
        if (user is not null && await users.IsLockedOutAsync(user).ConfigureAwait(false))
            throw new FederationHistoryException("unauthorized_project");

        bool changed;
        if (operation == "provision-owner")
        {
            changed = user is null;
            if (changed)
            {
                var result = await users.CreateAsync(new McpUser
                {
                    Id = request.OwnerSubjectId,
                    UserName = request.OwnerSubjectId,
                    DisplayName = request.OwnerSubjectId,
                }).ConfigureAwait(false);
                if (!result.Succeeded)
                    throw new FederationHistoryException("invalid_request");
            }
        }
        else
        {
            if (user is null)
                throw new FederationHistoryException("unauthorized_project");

            var store = services.GetRequiredService<ConfigurationDbContext>();
            await using var transaction = await store.Database.BeginTransactionAsync(IsolationLevel.Serializable,
                cancellationToken).ConfigureAwait(false);
            var client = await store.Clients.Include(entry => entry.Properties).Include(entry => entry.Claims)
                .Include(entry => entry.AllowedScopes).Include(entry => entry.AllowedGrantTypes)
                .Include(entry => entry.ClientSecrets).SingleOrDefaultAsync(entry => entry.ClientId == desired.ClientId,
                    cancellationToken).ConfigureAwait(false);

            if (client is null)
            {
                if (operation != "enroll-node")
                    throw new FederationHistoryException("not_found");

                store.Clients.Add(desired.ToEntity());
                changed = true;
            }
            else
            {
                var current = client.ToModel();
                if (!current.Enabled || current.AccessTokenType != desired.AccessTokenType ||
                    !current.Properties.TryGetValue("owner", out var owner) || owner != request.OwnerSubjectId ||
                    !current.Claims.Where(claim => claim.Type == "owner").Select(claim => claim.Value)
                        .SequenceEqual([owner], StringComparer.Ordinal) ||
                    !current.AllowedGrantTypes.ToHashSet(StringComparer.Ordinal).SetEquals(desired.AllowedGrantTypes) ||
                    !current.AllowedScopes.ToHashSet(StringComparer.Ordinal).SetEquals(desired.AllowedScopes))
                    throw new FederationHistoryException("unauthorized_project");

                var configuredSecret = desired.ToEntity().ClientSecrets.Single();
                changed = operation == "rotate-client-secret" &&
                    (client.ClientSecrets.Count != 1 || client.ClientSecrets.Any(secret =>
                        secret.Type != configuredSecret.Type || secret.Value != configuredSecret.Value || secret.Expiration.HasValue));

                if (changed)
                {
                    store.RemoveRange(client.ClientSecrets);
                    client.ClientSecrets.Clear();
                    client.ClientSecrets.Add(configuredSecret);
                }
            }

            if (changed)
                await store.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return new(1, request.ProjectId, request.NodeId, request.OwnerSubjectId, operation, changed);
    }
}
