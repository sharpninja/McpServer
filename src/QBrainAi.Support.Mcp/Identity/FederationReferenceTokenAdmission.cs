using System.Data.Common;
using System.Net.Http.Headers;
using System.Security.Claims;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Validation;
using Microsoft.Extensions.Options;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Identity;

/// <summary>Identifies routes whose sole authentication mechanism is a Federation node reference token.</summary>
/// <remarks>2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied and ac-RevokedCredentialFailsFetchAndPublish,
/// TR-MCP-FEDERATION-012, TEST-MCP-233. Workspace API keys and human identities do not establish node identity.</remarks>
internal sealed class FederationNodeEndpoint { }

/// <summary>Contains the node and owner established through the current token's IdentityServer client.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-UnauthorizedProjectDenied, TR-MCP-FEDERATION-003/012,
/// TEST-MCP-224/233. The route still checks project scope and durable membership.</remarks>
internal sealed record FederationAuthenticatedNode(string NodeId, string OwnerSubjectId, ClaimsPrincipal Principal);

/// <summary>Validates the current reference grant at the hub on each protected request.</summary>
/// <remarks>2026-12-11: FR-MCP-185 ac-RevokedCredentialFailsFetchAndPublish, TR-MCP-FEDERATION-012,
/// TEST-MCP-233. This boundary does not cache positive grants or accept credentials from request URLs.</remarks>
internal sealed class FederationReferenceTokenAdmission(
    IServiceProvider services, IOptions<FederationOptions> options)
{
    internal const string Audience = "qbrain-federation";
    internal const string ClientPrefix = "fed.node.";

    /// <summary>Requires HTTPS and a current node reference token issued for the Federation audience.</summary>
    internal async Task<FederationAuthenticatedNode> AuthenticateAsync(HttpContext context, bool nativeTransport = false)
    {
        if (options.Value is not { Enabled: true, Role: FederationRole.Hub, HubPublicRepositories.Count: > 0 })
            throw new FederationHistoryException("unsupported_capability");

        var authorization = nativeTransport ? context.Request.Headers["Proxy-Authorization"] :
            context.Request.Headers.Authorization;
        var mixed = context.Request.Headers.ContainsKey(nativeTransport ? "Authorization" : "Proxy-Authorization");
        if (!context.Request.IsHttps || mixed || authorization.Count != 1 ||
            !AuthenticationHeaderValue.TryParse(authorization[0], out var header) ||
            !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(header.Parameter))
            throw new FederationHistoryException("invalid_token");

        if (services.GetService<PersistedGrantDbContext>() is null)
            throw new FederationHistoryException("identity_unavailable");

        var validator = services.GetService<ITokenValidator>() ??
            throw new FederationHistoryException("identity_unavailable");
        TokenValidationResult result;
        try
        {
            result = await validator.ValidateAccessTokenAsync(header.Parameter).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbException or TimeoutException or HttpRequestException)
        {
            throw new FederationHistoryException("identity_unavailable");
        }

        if (result.IsError || string.IsNullOrEmpty(result.ReferenceTokenId) ||
            result.Client is not { Enabled: true } client ||
            !client.ClientId.StartsWith(ClientPrefix, StringComparison.Ordinal) ||
            client.ClientId.Length == ClientPrefix.Length ||
            !client.Properties.TryGetValue("owner", out var approvedOwner) ||
            string.IsNullOrWhiteSpace(approvedOwner))
            throw new FederationHistoryException("invalid_token");

        if (result.Claims is null)
            throw new FederationHistoryException("invalid_token");

        var claims = result.Claims.ToArray();
        if (!claims.Any(claim => claim.Type == "aud" && claim.Value == Audience) ||
            !claims.Select(claim => claim.Type == "owner" ? claim.Value : null)
                .Where(value => value is not null).Distinct(StringComparer.Ordinal).SequenceEqual([approvedOwner]))
            throw new FederationHistoryException("invalid_token");

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, nameof(FederationNodeEndpoint)));
        return new(client.ClientId[ClientPrefix.Length..], approvedOwner, principal);
    }
}
