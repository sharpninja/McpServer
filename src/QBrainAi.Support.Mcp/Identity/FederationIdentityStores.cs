using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using DuendeClient = Duende.IdentityServer.Models.Client;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Identity;

/// <summary>Configures the durable Duende stores and initial Federation grants for an active hub.</summary>
/// <remarks>2026-12-11: FR-MCP-185 ac-RevokedNodeCannotPublish and ac-RevokedCredentialFailsFetchAndPublish,
/// TR-MCP-FEDERATION-012, TEST-MCP-233. A restart never re-enables an administratively disabled client.
/// The configuration and grant schemas reuse the exact SQL Server migrations proven during Phase 0.</remarks>
internal sealed class FederationIdentityStores(
    IdentityServerOptions identity, FederationOptions federation, string configurationConnection, string operationalConnection)
{
    private static readonly string[] s_permissions = ["read", "publish", "control", "audit", "enroll"];

    /// <summary>Returns the two configured SQL Server stores when embedded Federation identity is enabled.</summary>
    internal static FederationIdentityStores? Resolve(
        IConfiguration configuration, IdentityServerOptions identity, string humanIdentityConnection)
    {
        var federation = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>();
        if (federation is not { Enabled: true, Role: FederationRole.Hub, HubPublicRepositories.Count: > 0 })
            return null;

        var configName = identity.FederationConfigurationConnectionName;
        var operationalName = identity.FederationOperationalConnectionName;
        if (string.IsNullOrWhiteSpace(configName) && string.IsNullOrWhiteSpace(operationalName))
            return null;

        var configConnection = configuration.GetConnectionString(configName);
        var grantConnection = configuration.GetConnectionString(operationalName);
        if (string.IsNullOrWhiteSpace(configConnection) || string.IsNullOrWhiteSpace(grantConnection))
            throw new InvalidOperationException("Federation IdentityServer requires configuration and persisted-grant connections.");

        var connections = new[] { configConnection, grantConnection, humanIdentityConnection }
            .Select(value => new SqlConnectionStringBuilder(value)).ToArray();
        if (connections.Any(connection => string.IsNullOrWhiteSpace(connection.InitialCatalog)) ||
            connections.Select(connection => connection.InitialCatalog).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3)
            throw new InvalidOperationException("Federation IdentityServer requires three distinct named SQL Server databases.");

        return new(identity, federation, configConnection, grantConnection);
    }

    /// <summary>Uses the same embedded IdentityServer with durable configuration and operational storage.</summary>
    internal void AddTo(IIdentityServerBuilder builder)
    {
        builder.AddCustomTokenRequestValidator<FederationUploadTokenRequestValidator>();
        builder.AddConfigurationStore(options => options.ConfigureDbContext =
            db => Configure(db, configurationConnection, "__EFMigrationsHistory_Configuration"));
        builder.AddOperationalStore(options => options.ConfigureDbContext =
            db => Configure(db, operationalConnection, "__EFMigrationsHistory_Operational"));
    }

    /// <summary>Initializes separately owned SQL Server schemas and adds only missing configured data.</summary>
    internal async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var scopes = federation.HubPublicRepositories.SelectMany(repository => s_permissions.Select(permission =>
            Scope(repository.ProjectId, permission))).ToArray();
        var clients = CreateFederationClients(identity.FederationClients);
        await using var lifetime = services.CreateAsyncScope();
        var configuration = lifetime.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var grants = lifetime.ServiceProvider.GetRequiredService<PersistedGrantDbContext>();
        await configuration.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        await grants.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);

        var knownIdentityResources = await configuration.IdentityResources.Select(resource => resource.Name)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var resource in IdentityServerConfig.GetIdentityResources().Where(resource =>
            !knownIdentityResources.Contains(resource.Name, StringComparer.Ordinal)))
            configuration.IdentityResources.Add(resource.ToEntity());

        var knownScopes = await configuration.ApiScopes.Select(scope => scope.Name).ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var scope in IdentityServerConfig.GetApiScopes(identity).Concat(scopes.Select(name => new ApiScope(name)))
            .Where(scope => !knownScopes.Contains(scope.Name, StringComparer.Ordinal)))
            configuration.ApiScopes.Add(scope.ToEntity());

        var federationResource = new ApiResource(FederationReferenceTokenAdmission.Audience)
        {
            Scopes = scopes.ToList(),
            UserClaims = ["owner"],
        };
        var knownApiResources = await configuration.ApiResources.Include(resource => resource.Scopes)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var resource in IdentityServerConfig.GetApiResources(identity).Append(federationResource))
        {
            var existing = knownApiResources.SingleOrDefault(current => current.Name == resource.Name);
            if (existing is null)
            {
                configuration.ApiResources.Add(resource.ToEntity());
                continue;
            }

            if (resource.Name == FederationReferenceTokenAdmission.Audience)
            {
                var current = existing.Scopes.Select(scope => scope.Scope).ToHashSet(StringComparer.Ordinal);
                foreach (var scope in resource.Scopes.Where(current.Add))
                    existing.Scopes.Add(new() { Scope = scope });
            }
        }

        var knownClients = await configuration.Clients.Select(client => client.ClientId).ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var client in IdentityServerConfig.GetClients(identity).Concat(clients).Where(client =>
            !knownClients.Contains(client.ClientId, StringComparer.Ordinal)))
            configuration.Clients.Add(client.ToEntity());

        await configuration.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resolves a single explicitly configured node and owner using current protected configuration.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-012 and TEST-MCP-233.</remarks>
    internal DuendeClient GetApprovedClient(IConfiguration configuration, FederationOwnerManagementRequest request)
    {
        if (!federation.HubMemberships.Any(member => member.ProjectId == request.ProjectId &&
            member.NodeId == request.NodeId && member.OwnerSubjectId == request.OwnerSubjectId))
            throw new FederationHistoryException("unauthorized_project");

        var configured = configuration.GetSection(IdentityServerOptions.SectionName).Get<IdentityServerOptions>();
        var matches = configured?.FederationClients.Where(entry => entry.NodeId == request.NodeId).ToArray() ?? [];
        if (matches.Length != 1 || matches[0].OwnerSubjectId != request.OwnerSubjectId)
            throw new FederationHistoryException("unauthorized_project");

        try
        {
            return CreateFederationClients(matches).Single();
        }
        catch (InvalidOperationException)
        {
            throw new FederationHistoryException("identity_unavailable");
        }
    }

    /// <summary>Restricts each approved client to individually named scopes and its immutable owner.</summary>
    private DuendeClient[] CreateFederationClients(IEnumerable<FederationIdentityClientOptions> configured)
    {
        var nodes = new HashSet<string>(StringComparer.Ordinal);
        var clients = new List<DuendeClient>();
        foreach (var entry in configured)
        {
            var validScopes = federation.HubMemberships.Where(member =>
                string.Equals(member.NodeId, entry.NodeId, StringComparison.Ordinal) &&
                string.Equals(member.OwnerSubjectId, entry.OwnerSubjectId, StringComparison.Ordinal))
                .SelectMany(member => s_permissions.Select(permission => Scope(member.ProjectId, permission)))
                .ToHashSet(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(entry.NodeId) || string.IsNullOrWhiteSpace(entry.OwnerSubjectId) ||
                !nodes.Add(entry.NodeId) || !IsSha256(entry.SecretHash) || entry.AllowedScopes.Count == 0 ||
                !entry.AllowedScopes.All(validScopes.Contains))
                throw new InvalidOperationException("A Federation IdentityServer client requires an approved owner, membership, scopes and a secret hash.");

            clients.Add(new DuendeClient
            {
                ClientId = "fed.node." + entry.NodeId,
                Enabled = true,
                AllowedGrantTypes = GrantTypes.ClientCredentials,
                AllowedScopes = entry.AllowedScopes.Distinct(StringComparer.Ordinal).ToArray(),
                AccessTokenType = AccessTokenType.Reference,
                AccessTokenLifetime = 300,
                IncludeJwtId = false,
                AlwaysSendClientClaims = true,
                ClientClaimsPrefix = "",
                Claims = [new ClientClaim("owner", entry.OwnerSubjectId)],
                Properties = new Dictionary<string, string>(StringComparer.Ordinal) { ["owner"] = entry.OwnerSubjectId },
                ClientSecrets = [new Secret(entry.SecretHash)],
            });
        }

        return clients.ToArray();
    }

    /// <summary>Builds the canonical scope for one logical project and permission.</summary>
    private static string Scope(Guid projectId, string permission) => $"fed.project.{projectId:D}.{permission}";

    /// <summary>Accepts the canonical Base64 representation of a SHA-256 digest.</summary>
    private static bool IsSha256(string value)
    {
        Span<byte> digest = stackalloc byte[32];
        return Convert.TryFromBase64String(value, digest, out var bytes) && bytes == digest.Length &&
            string.Equals(Convert.ToBase64String(digest), value, StringComparison.Ordinal);
    }

    /// <summary>Selects the proven model and its own migration history without touching human identity.</summary>
    private static void Configure(DbContextOptionsBuilder db, string connection, string history) =>
        db.UseSqlServer(connection, sql =>
        {
            sql.MigrationsAssembly(typeof(FederationIdentityStores).Assembly.GetName().Name);
            sql.MigrationsHistoryTable(history);
        });
}
