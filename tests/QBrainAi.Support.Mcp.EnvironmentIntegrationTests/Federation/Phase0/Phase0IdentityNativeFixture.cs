using System.Net;
using System.Net.Http.Headers;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Duende.IdentityServer;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Describes one isolated native IdentityServer fixture without carrying credential material.</summary>
/// <param name="Issuer">Configured issuer claim.</param>
/// <param name="Audience">Configured API resource and introspection client.</param>
/// <param name="Project">Configured federation project.</param>
/// <param name="Action">Configured canonical action.</param>
/// <param name="NodeAClientId">Node A client identifier.</param>
/// <param name="NodeAOwner">Node A human owner subject.</param>
/// <param name="IncludeNodeA">Whether node A exists at fixture start.</param>
/// <param name="Member">Current Atlas membership.</param>
/// <param name="BranchAllowed">Current Atlas/main permission.</param>
/// <remarks>
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; acceptance criterion; change and reason</description></listheader>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185
/// ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233:
/// added the safe configuration boundary for the native Duende 7.4 binding.</description></item>
/// </list>
/// </remarks>
internal sealed record Phase0IdentityFixturePlan(
    string Issuer,
    string Audience,
    string Project,
    string Action,
    string NodeAClientId,
    string NodeAOwner,
    bool IncludeNodeA,
    bool Member,
    bool BranchAllowed);

/// <summary>
/// Runs the exact pinned Duende IdentityServer packages against three isolated SQL Server databases.
/// Raw client and introspection credentials and signing material remain in memory and never enter commands or receipts.
/// </summary>
/// <remarks>
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; acceptance criterion; change and reason</description></listheader>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185
/// ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233:
    /// added real reference-token issuance, introspection, durable restart, client disablement, grant removal,
    /// owner binding, rotation and current server authorization observations, deterministic unpooled
    /// cleanup, a finite fail-closed store-lock probe, loaded relational child state, RFC 6749 Basic credential encoding,
    /// concrete EF-store evidence behind Duende's validating decorator, and authoritative file-version evidence for
    /// each restored package binary.</description></item>
/// <item><term>2026-11-26</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: revoke through the actual persisted-grant store with exact client and
/// reference-token filters, and independently observe an unrelated same-client grant across restart.</description></item>
/// </list>
/// </remarks>
internal sealed class Phase0IdentityNativeFixture : IDisposable
{
    private const string NodeBClientId = "fed.node.B";
    private const string NodeBOwner = "owner-B";
    private const string RevocationControlKey = "task005-unrelated-grant-control";
    private const string RevocationControlType = "task005-fixture-control";
    private readonly Phase0IdentityFixturePlan plan;
    private readonly IClock? referenceTokenClock;
    private readonly FederationOptions? ownerManagement;
    private readonly string serverConnection;
    private readonly string configurationDatabase;
    private readonly string operationalDatabase;
    private readonly string protectedDatabase;
    private readonly string configurationConnection;
    private readonly string operationalConnection;
    private readonly string protectedConnection;
    private readonly X509Certificate2 signingCertificate;
    private readonly CountingUserValidator humanUserValidator = new();
    private readonly Dictionary<string, NodeCredentialSlots> credentials = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> tokens = new(StringComparer.Ordinal);
    private WebApplication? application;
    private HttpClient? client;
    private bool disposed;

    /// <summary>Creates one run-scoped fixture and starts the native IdentityServer host.</summary>
    /// <param name="plan">Non-secret client, claim and entitlement configuration.</param>
    /// <param name="referenceTokenClock">Optional Duende clock for the isolated reference-token boundary diagnostic.</param>
    /// <param name="ownerManagement">Optional approved memberships for binding the real owner-management service.</param>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, exact expiry fixture boundary. Supply the provider's clock only for the diagnostic.
    /// 2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial, TEST-MCP-233. Reuse the three isolated stores for the protected service binding.</remarks>
    internal Phase0IdentityNativeFixture(Phase0IdentityFixturePlan plan, IClock? referenceTokenClock = null,
        FederationOptions? ownerManagement = null)
    {
        this.plan = plan;
        this.referenceTokenClock = referenceTokenClock;
        this.ownerManagement = ownerManagement;
        var runId = Guid.NewGuid().ToString("N");
        serverConnection = BuildAdminConnection(SqlServerTestConnection.Server);
        configurationDatabase = "QBrainFedPh0_Configuration_" + runId;
        operationalDatabase = "QBrainFedPh0_Operational_" + runId;
        protectedDatabase = "QBrainFedPh0_HumanIdentity_" + runId;
        configurationConnection = BuildDatabaseConnection(serverConnection, configurationDatabase);
        operationalConnection = BuildDatabaseConnection(serverConnection, operationalDatabase);
        protectedConnection = BuildDatabaseConnection(serverConnection, protectedDatabase);
        signingCertificate = CreateSigningCertificate();
        credentials["A"] = NodeCredentialSlots.Create();
        credentials["B"] = NodeCredentialSlots.Create();
        try
        {
            CreateDatabase(configurationDatabase);
            CreateDatabase(operationalDatabase);
            CreateDatabase(protectedDatabase);
            Start();
            humanUserValidator.Reset();
        }
        catch
        {
            Stop();
            SqlConnection.ClearAllPools();
            DropDatabases();
            signingCertificate.Dispose();
            throw;
        }
    }

    /// <summary>Opens an isolated scope over the real protected Identity and Duende contexts.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial, TEST-MCP-233.</remarks>
    internal IServiceScope OpenOwnerManagementScope() => RequiredApplication.Services.CreateScope();

    /// <summary>Stages a digest in fixture-only configuration while keeping the raw value private.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial, TEST-MCP-233.</remarks>
    internal void ConfigureOwnerManagementCredential(bool rotate)
    {
        var slots = credentials["A"];
        if (rotate)
            slots.Rotate();

        var prefix = IdentityServerOptions.SectionName + ":FederationClients:0:";
        RequiredApplication.Configuration[prefix + "NodeId"] = "A";
        RequiredApplication.Configuration[prefix + "OwnerSubjectId"] = plan.NodeAOwner;
        RequiredApplication.Configuration[prefix + "AllowedScopes:0"] = ScopeName("A");
        RequiredApplication.Configuration[prefix + "SecretHash"] = slots.Current.Sha256();
    }

    /// <summary>Returns exact package versions observed from loaded runtime assemblies.</summary>
    internal IReadOnlyDictionary<string, string> ReadPackageVersions() => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Duende.IdentityServer"] = ReadAssemblyVersion("Duende.IdentityServer"),
        ["Duende.IdentityServer.Storage"] = ReadAssemblyVersion("Duende.IdentityServer.Storage"),
        ["Duende.IdentityServer.AspNetIdentity"] = ReadAssemblyVersion("Duende.IdentityServer.AspNetIdentity"),
        ["Duende.IdentityServer.EntityFramework"] = ReadAssemblyVersion("Duende.IdentityServer.EntityFramework"),
        ["Duende.IdentityServer.EntityFramework.Storage"] = ReadAssemblyVersion("Duende.IdentityServer.EntityFramework.Storage"),
    };

    /// <summary>Returns the actual client and grant store implementation types selected by dependency injection.</summary>
    internal IReadOnlyDictionary<string, string> ReadStoreTypes()
    {
        using var scope = RequiredApplication.Services.CreateScope();
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Client"] = scope.ServiceProvider
                .GetRequiredService<Duende.IdentityServer.EntityFramework.Stores.ClientStore>()
                .GetType().FullName!,
            ["Grant"] = scope.ServiceProvider.GetRequiredService<IPersistedGrantStore>().GetType().FullName!,
        };
    }

    /// <summary>Issues a client-credentials token and retains the raw reference handle privately.</summary>
    /// <param name="alias">Safe A or B fixture alias.</param>
    /// <param name="slot">Current, Old or New protected credential slot.</param>
    /// <returns>Safe native OAuth outcome.</returns>
    internal Phase0NodeTokenIssue Issue(string alias, string slot = "Current")
    {
        var slots = credentials[alias];
        var secret = slot switch { "Old" => slots.Old, "New" => slots.New, _ => slots.Current };
        if (secret is null) return new Phase0NodeTokenIssue(401, "invalid_client", null);
        var clientId = alias == "A" ? plan.NodeAClientId : NodeBClientId;
        using var response = RequiredClient.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = secret,
            ["scope"] = ScopeName(alias),
        })).GetAwaiter().GetResult();
        using var body = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        if (!response.IsSuccessStatusCode)
        {
            return new Phase0NodeTokenIssue((int)response.StatusCode, ReadString(body.RootElement, "error"), null);
        }

        tokens[alias] = body.RootElement.GetProperty("access_token").GetString()!;
        return new Phase0NodeTokenIssue((int)response.StatusCode, null, ReadConfiguredTokenType(clientId));
    }

    /// <summary>Introspects the privately retained reference handle through the actual protocol endpoint.</summary>
    /// <param name="alias">Safe A or B fixture alias.</param>
    /// <returns>Safe claim and activity observations.</returns>
    internal Phase0NodeIntrospection Introspect(string alias) => Introspect(alias, out _);

    /// <summary>Introspects the genuine reference handle and records the safe raw protocol fields alongside the existing claim observation.</summary>
    /// <param name="alias">Safe A or B fixture alias.</param>
    /// <param name="protocol">Observed response fields, or null when no request could be made for the alias.</param>
    /// <returns>Safe claim and activity observations.</returns>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment. Observe returned fields even when inactive and preserve their absence.</remarks>
    internal Phase0NodeIntrospection Introspect(string alias, out Phase0IdentityExpiryIntrospection? protocol)
    {
        protocol = null;
        if (!tokens.TryGetValue(alias, out var token))
        {
            return new Phase0NodeIntrospection(200, false, null, null, null, null, []);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "connect/introspect")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(
            System.Text.Encoding.UTF8.GetBytes(
                Uri.EscapeDataString(plan.Audience) + ":" + Uri.EscapeDataString(ApiSecret))));
        using var response = RequiredClient.Send(request);
        var responseText = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (string.IsNullOrWhiteSpace(responseText))
        {
            throw new InvalidOperationException(
                $"Introspection endpoint returned HTTP {(int)response.StatusCode} with an empty response body.");
        }

        using var body = JsonDocument.Parse(responseText);
        var root = body.RootElement;
        var hasActivity = root.TryGetProperty("active", out var activeElement);
        var active = hasActivity && activeElement.GetBoolean();
        protocol = new Phase0IdentityExpiryIntrospection((int)response.StatusCode, active, ReadString(root, "iss"),
            ReadIntrospectionNumericDate(root, "iat"), ReadIntrospectionNumericDate(root, "exp"),
            hasActivity && root.EnumerateObject().Count() == 1);
        if (!active)
        {
            return new Phase0NodeIntrospection((int)response.StatusCode, false, null, null, null, null, []);
        }

        return new Phase0NodeIntrospection((int)response.StatusCode, true, ReadString(root, "client_id"), ReadAudience(root),
            ReadString(root, "project"), ReadString(root, "owner"), ReadScopes(root));
    }

    /// <summary>Reads one optional integer-valued NumericDate from an introspection response.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, exact expiry fixture boundary. Observe timestamps without filling in absent claims.</remarks>
    private static long? ReadIntrospectionNumericDate(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var seconds)
            ? seconds
            : null;

    /// <summary>Restarts the issuer while retaining databases, signing material, credentials and captured reference handles.</summary>
    internal void Restart()
    {
        Stop();
        Start();
    }

    /// <summary>Disables node A and removes its persisted reference grants through supported durable stores.</summary>
    /// <returns>The method and exact filter used for the completed real persisted-grant call.</returns>
    internal Phase0IdentityGrantRevocation RevokeNodeA()
    {
        using var scope = RequiredApplication.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var clientEntity = configuration.Clients.Single(x => x.ClientId == plan.NodeAClientId);
        clientEntity.Enabled = false;
        configuration.SaveChanges();
        var store = scope.ServiceProvider.GetRequiredService<IPersistedGrantStore>();
        var filter = new PersistedGrantFilter
        {
            ClientId = plan.NodeAClientId,
            Type = IdentityServerConstants.PersistedGrantTypes.ReferenceToken,
        };
        store.RemoveAllAsync(filter).GetAwaiter().GetResult();
        return new Phase0IdentityGrantRevocation(nameof(IPersistedGrantStore.RemoveAllAsync), filter.ClientId, filter.Type);
    }

    /// <summary>Persists an inert non-reference grant for A in the isolated platform lifecycle.</summary>
    internal void SeedNodeARevocationControl()
    {
        using var scope = RequiredApplication.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IPersistedGrantStore>();
        store.StoreAsync(new PersistedGrant
        {
            Key = RevocationControlKey,
            Type = RevocationControlType,
            ClientId = plan.NodeAClientId,
            CreationTime = DateTime.UtcNow,
            Data = "{}",
        }).GetAwaiter().GetResult();
    }

    /// <summary>Independently verifies the exact inert same-client grant in the durable operational database.</summary>
    /// <returns>Whether the original key, grant type, client and inert payload are still present.</returns>
    internal bool ReadNodeARevocationControl()
    {
        using var scope = RequiredApplication.Services.CreateScope();
        var operational = scope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>();
        return operational.PersistedGrants.Any(x => x.Key == RevocationControlKey && x.Type == RevocationControlType &&
            x.ClientId == plan.NodeAClientId && x.Data == "{}");
    }

    /// <summary>Reads the durable client enabled state and current persisted-reference grant count.</summary>
    internal (bool Enabled, int Grants) ReadClientState(string alias)
    {
        var clientId = alias == "A" ? plan.NodeAClientId : NodeBClientId;
        using var scope = RequiredApplication.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var enabled = configuration.Clients.Where(x => x.ClientId == clientId).Select(x => x.Enabled).SingleOrDefault();
        var operational = scope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>();
        return (enabled, operational.PersistedGrants.Count(x => x.ClientId == clientId &&
            x.Type == IdentityServerConstants.PersistedGrantTypes.ReferenceToken));
    }

    /// <summary>Reads durable protected human and node metadata independently of command replies.</summary>
    internal Phase0IdentityManagementState ReadManagementState()
    {
        var users = ReadUsers();
        var nodes = new Dictionary<string, Phase0ManagedNode>(StringComparer.Ordinal);
        using var scope = RequiredApplication.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var operational = scope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>();
        var humanIdentity = scope.ServiceProvider.GetRequiredService<McpIdentityDbContext>();
        foreach (var entity in configuration.Clients.AsNoTracking()
                     .Include(x => x.Properties)
                     .Include(x => x.AllowedScopes)
                     .Where(x => x.ClientId.StartsWith("fed.node.")))
        {
            var model = entity.ToModel();
            var alias = model.ClientId["fed.node.".Length..];
            var generation = int.Parse(model.Properties["secret_generation"], System.Globalization.CultureInfo.InvariantCulture);
            nodes[alias] = new Phase0ManagedNode(model.Properties["owner"], model.ClientId, model.Enabled, generation,
                model.AllowedScopes.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        var state = ReadProtectedState();
        return new Phase0IdentityManagementState(users, nodes,
            ["DuendeConfiguration", "DuendeOperational", "HumanIdentity"],
            state.Head, state.Draft, state.PublishedObjects, 0, 0,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DuendeConfiguration"] = configuration.Database.ProviderName!,
                ["DuendeOperational"] = operational.Database.ProviderName!,
                ["HumanIdentity"] = humanIdentity.Database.ProviderName!,
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DuendeConfiguration"] = configuration.GetType().Name,
                ["DuendeOperational"] = operational.GetType().Name,
                ["HumanIdentity"] = humanIdentity.GetType().Name,
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DuendeConfiguration"] = Phase0IdentitySqlServerLayout.ConfigurationHistory,
                ["DuendeOperational"] = Phase0IdentitySqlServerLayout.OperationalHistory,
                ["HumanIdentity"] = Phase0IdentitySqlServerLayout.HumanIdentityHistory,
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DuendeConfiguration"] = configurationDatabase,
                ["DuendeOperational"] = operationalDatabase,
                ["HumanIdentity"] = protectedDatabase,
            },
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["DuendeConfiguration"] = configuration.Database.GetAppliedMigrations().ToArray(),
                ["DuendeOperational"] = operational.Database.GetAppliedMigrations().ToArray(),
                ["HumanIdentity"] = humanIdentity.Database.GetAppliedMigrations().ToArray(),
            },
            "UserManager<McpUser>",
            ReadHumanUserStoreBoundary(scope.ServiceProvider),
            humanUserValidator.ValidationCalls);
    }

    /// <summary>Executes one host-authorized owner, enrollment or rotation command over durable protected stores.</summary>
    internal Phase0IdentityCommandReply Execute(Phase0IdentityCommand command)
    {
        if (!command.StoreAvailable)
        {
            VerifyProtectedStoreFailure();
            return new Phase0IdentityCommandReply("Unavailable", 503, "identity_unavailable");
        }

        if (!command.OperatorAuthorized || !command.BindingApproved) return Denied();
        if (command.Operation == "ProvisionOwner")
        {
            if (command.Owner != "new-owner") return Denied();
            CreateUser(command.Owner);
            return Applied();
        }

        if (command.Node != "A" || command.Owner != "owner-A" ||
            !command.Scopes.SequenceEqual(["fed.project.Atlas.publish"], StringComparer.Ordinal)) return Denied();

        using var scope = RequiredApplication.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var existing = configuration.Clients.SingleOrDefault(x => x.ClientId == plan.NodeAClientId);
        if (command.Operation == "EnrollNode")
        {
            if (existing is not null) return Denied();
            configuration.Clients.Add(CreateClient("A", plan.NodeAClientId, command.Owner, command.Scopes,
                credentials["A"].Current, 1).ToEntity());
            configuration.SaveChanges();
            return Applied();
        }

        if (command.Operation != "RotateClientSecret" || existing is null) return Denied();
        var slots = credentials["A"];
        slots.Rotate();
        configuration.Clients.Remove(existing);
        configuration.SaveChanges();
        configuration.Clients.Add(CreateClient("A", plan.NodeAClientId, command.Owner, command.Scopes,
            slots.Current, 2).ToEntity());
        configuration.SaveChanges();
        return Applied();
    }

    /// <summary>Builds the disposable gateway admission observation from current authorization and separately captured token fields.</summary>
    /// <param name="action">Requested canonical action.</param>
    /// <param name="current">Current activity from the real introspection endpoint.</param>
    /// <param name="captured">Claim observations from the original reference grant while active.</param>
    /// <param name="originalProtocol">Issuer and timing observed at the original active introspection.</param>
    /// <param name="now">Independently observed issuer clock for the current request.</param>
    /// <returns>Safe gateway outcome plus the original grant metadata, including during denial.</returns>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment. Admission follows the provider's activity, and originally observed claims remain separate from the current response.</remarks>
    internal Phase0IdentityAdmission ReadAdmission(string action, Phase0NodeIntrospection current,
        Phase0NodeIntrospection captured, Phase0IdentityExpiryIntrospection originalProtocol, DateTimeOffset now)
    {
        var protectedState = ReadProtectedState();
        var invalidToken = !current.Active || captured.Audience != "qbrain-federation" ||
            captured.ClientId != "fed.node.A" || originalProtocol.Issuer != "https://issuer.fixture.test";
        var expectedScope = "fed.project.Atlas." + action;
        var authorized = captured.Owner == "owner-A" && captured.Scopes is not null &&
            captured.Scopes.SequenceEqual([expectedScope], StringComparer.Ordinal) &&
            protectedState.Member && protectedState.BranchAllowed;
        return new Phase0IdentityAdmission(originalProtocol.Issuer, captured.Audience, captured.ClientId, captured.Owner, captured.Scopes,
            protectedState.Member, protectedState.BranchAllowed,
            originalProtocol.IssuedAt ?? throw new InvalidOperationException("Original introspection omitted iat."),
            originalProtocol.ExpiresAt ?? throw new InvalidOperationException("Original introspection omitted exp."),
            now.ToUnixTimeSeconds(),
            invalidToken ? 401 : authorized ? 200 : 403,
            invalidToken ? "invalid_token" : authorized ? "" : "unauthorized_project");
    }

    /// <summary>Independently looks up the original opaque handle in the real durable reference-token store.</summary>
    /// <param name="alias">Safe alias for the original privately retained handle.</param>
    /// <returns>Whether the original grant is still present before the protocol request can validate its lifetime.</returns>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment. Use the same handle and the real store lookup while leaving the grant untouched.</remarks>
    internal bool HasStoredReferenceGrant(string alias)
    {
        using var scope = RequiredApplication.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IReferenceTokenStore>();
        return store.GetReferenceTokenAsync(tokens[alias]).GetAwaiter().GetResult() is not null;
    }

    /// <summary>Returns immutable public and local test state observed from the protected fixture store.</summary>
    internal (string Head, string Draft, int Objects) ReadContentState()
    {
        var state = ReadProtectedState();
        return (state.Head, state.Draft, state.PublishedObjects);
    }

    /// <summary>Releases the isolated host and drops its three run-scoped SQL Server databases.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        signingCertificate.Dispose();
        SqlConnection.ClearAllPools();
        DropDatabases();
    }

    /// <summary>Starts the in-process Kestrel host and initializes exact Duende EF stores when first created.</summary>
    private void Start()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
            ApplicationName = typeof(Phase0IdentityNativeFixture).Assembly.FullName,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddDbContext<McpIdentityDbContext>(database => ConfigureSqlServer(
            database, protectedConnection, Phase0IdentitySqlServerLayout.HumanIdentityHistory));
        builder.Services.AddIdentity<McpUser, IdentityRole>()
            .AddEntityFrameworkStores<McpIdentityDbContext>()
            .AddDefaultTokenProviders();
        builder.Services.AddSingleton(humanUserValidator);
        builder.Services.AddSingleton<IUserValidator<McpUser>>(serviceProvider =>
            serviceProvider.GetRequiredService<CountingUserValidator>());
        var identity = builder.Services.AddIdentityServer(options => options.IssuerUri = plan.Issuer)
            .AddConfigurationStore(options => options.ConfigureDbContext = database => ConfigureSqlServer(
                database, configurationConnection, Phase0IdentitySqlServerLayout.ConfigurationHistory))
            .AddOperationalStore(options => options.ConfigureDbContext = database => ConfigureSqlServer(
                database, operationalConnection, Phase0IdentitySqlServerLayout.OperationalHistory))
            .AddAspNetIdentity<McpUser>();
        identity.AddSigningCredential(signingCertificate);
        if (referenceTokenClock is not null) builder.Services.AddSingleton(referenceTokenClock);
        if (ownerManagement is { } memberships)
        {
            builder.Services.AddSingleton(new FederationIdentityStores(new IdentityServerOptions(), memberships,
                configurationConnection, operationalConnection));
        }

        application = builder.Build();
        application.UseIdentityServer();
        EnsureStores();
        application.StartAsync().GetAwaiter().GetResult();
        var addresses = application.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        var endpoint = addresses!.Addresses.Single().TrimEnd('/') + "/";
        client = new HttpClient { BaseAddress = new Uri(endpoint, UriKind.Absolute) };
    }

    /// <summary>Stops and releases the current in-process host without deleting durable stores.</summary>
    private void Stop()
    {
        client?.Dispose();
        client = null;
        if (application is null) return;
        application.StopAsync().GetAwaiter().GetResult();
        application.DisposeAsync().AsTask().GetAwaiter().GetResult();
        application = null;
    }

    /// <summary>Applies the three context-specific migrations and creates the first durable rows exactly once.</summary>
    private void EnsureStores()
    {
        using var scope = RequiredApplication.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var operational = scope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>();
        var humanIdentity = scope.ServiceProvider.GetRequiredService<McpIdentityDbContext>();
        configuration.Database.Migrate();
        operational.Database.Migrate();
        humanIdentity.Database.Migrate();
        InitializeProtectedState();
        EnsureUser(scope.ServiceProvider, "owner-A");
        EnsureUser(scope.ServiceProvider, "owner-B");
        if (configuration.Clients.Any()) return;

        var scopes = new HashSet<string>(StringComparer.Ordinal) { ScopeName("B") };
        if (plan.IncludeNodeA || ownerManagement is not null) scopes.Add(ScopeName("A"));
        foreach (var scopeName in scopes) configuration.ApiScopes.Add(new ApiScope(scopeName).ToEntity());
        var resource = new ApiResource(plan.Audience)
        {
            Scopes = scopes.ToList(),
            UserClaims = ["owner", "project"],
            ApiSecrets = { new Secret(ApiSecret.Sha256()) },
        };
        configuration.ApiResources.Add(resource.ToEntity());
        configuration.Clients.Add(CreateClient("B", NodeBClientId, NodeBOwner, [ScopeName("B")],
            credentials["B"].Current, 1).ToEntity());
        if (plan.IncludeNodeA)
        {
            configuration.Clients.Add(CreateClient("A", plan.NodeAClientId, plan.NodeAOwner, [ScopeName("A")],
                credentials["A"].Current, 1).ToEntity());
        }
        configuration.SaveChanges();
    }

    /// <summary>Creates a client-per-node model with reference tokens, owner/project claims and one canonical action scope.</summary>
    private Duende.IdentityServer.Models.Client CreateClient(
        string alias,
        string clientId,
        string owner,
        IReadOnlyList<string> scopes,
        string secret,
        int generation)
    {
        var model = new Duende.IdentityServer.Models.Client
        {
            ClientId = clientId,
            ClientName = "Phase 0 node " + alias,
            Enabled = true,
            AllowedGrantTypes = GrantTypes.ClientCredentials,
            AccessTokenType = AccessTokenType.Reference,
            AccessTokenLifetime = 300,
            AlwaysSendClientClaims = true,
            ClientClaimsPrefix = string.Empty,
            Properties = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["owner"] = owner,
                ["project"] = plan.Project,
                ["secret_generation"] = generation.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
        };
        model.ClientSecrets.Add(new Secret(secret.Sha256()));
        foreach (var scope in scopes) model.AllowedScopes.Add(scope);
        model.Claims.Add(new ClientClaim("owner", owner));
        model.Claims.Add(new ClientClaim("project", plan.Project));
        return model;
    }

    /// <summary>Creates protected authorization and immutable-content tables and their baseline rows.</summary>
    /// <remarks>
    /// 2026-11-24, TASK-FEDPH0-005; FR-MCP-185 ac-RevokedNodeCannotPublish; TR-MCP-FEDERATION-012;
    /// TEST-MCP-233: delimit the SQL Server authorization table name in the fixture schema and queries.
    /// </remarks>
    private void InitializeProtectedState()
    {
        using var connection = new SqlConnection(protectedConnection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            IF OBJECT_ID(N'dbo.[authorization]', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.[authorization](
                    project nvarchar(128) NOT NULL,
                    branch nvarchar(128) NOT NULL,
                    owner nvarchar(256) NOT NULL,
                    member bit NOT NULL,
                    branch_allowed bit NOT NULL,
                    CONSTRAINT PK_phase0_authorization PRIMARY KEY(project, branch, owner));
            END;
            IF OBJECT_ID(N'dbo.content_state', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.content_state(
                    id int NOT NULL CONSTRAINT PK_phase0_content_state PRIMARY KEY,
                    public_head nvarchar(128) NOT NULL,
                    local_title nvarchar(512) NOT NULL,
                    published_objects int NOT NULL,
                    CONSTRAINT CK_phase0_content_state_singleton CHECK(id = 1));
            END;
            IF NOT EXISTS (SELECT 1 FROM dbo.[authorization] WHERE project = N'Atlas' AND branch = N'main' AND owner = N'owner-A')
                INSERT INTO dbo.[authorization](project, branch, owner, member, branch_allowed)
                VALUES (N'Atlas', N'main', N'owner-A', @member, @branchAllowed);
            IF NOT EXISTS (SELECT 1 FROM dbo.content_state WHERE id = 1)
                INSERT INTO dbo.content_state(id, public_head, local_title, published_objects)
                VALUES (1, N'C0', N'offline draft café 雪', 0);
            """;
        command.Parameters.AddWithValue("@member", plan.Member);
        command.Parameters.AddWithValue("@branchAllowed", plan.BranchAllowed);
        command.ExecuteNonQuery();
    }

    /// <summary>Reads all host-managed user subjects and enabled state from the protected store.</summary>
    private IReadOnlyDictionary<string, bool> ReadUsers()
    {
        using var scope = RequiredApplication.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<McpIdentityDbContext>().Users.AsNoTracking()
            .OrderBy(user => user.UserName)
            .ToArray();
        return users.ToDictionary(
            user => user.UserName ?? throw new InvalidOperationException("A protected host user has no user name."),
            user => !user.LockoutEnd.HasValue || user.LockoutEnd <= DateTimeOffset.UtcNow,
            StringComparer.Ordinal);
    }

    /// <summary>Adds one host-managed human subject through the integrated UserManager boundary.</summary>
    private void CreateUser(string subject)
    {
        using var scope = RequiredApplication.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<McpUser>>();
        var result = manager.CreateAsync(new McpUser { UserName = subject, DisplayName = subject })
            .GetAwaiter().GetResult();
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Code + ": " + error.Description)));
    }

    /// <summary>Reads current membership, branch permission and immutable public/local content.</summary>
    private ProtectedState ReadProtectedState()
    {
        using var connection = new SqlConnection(protectedConnection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.member, a.branch_allowed, c.public_head, c.local_title, c.published_objects
            FROM dbo.[authorization] a CROSS JOIN content_state c
            WHERE a.project = 'Atlas' AND a.branch = 'main' AND a.owner = 'owner-A' AND c.id = 1
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return new ProtectedState(reader.GetBoolean(0), reader.GetBoolean(1),
            reader.GetString(2), reader.GetString(3), reader.GetInt32(4));
    }

    /// <summary>
    /// Takes the isolated human-identity database offline, verifies a real SQL Server read fails closed, and restores it.
    /// </summary>
    /// <remarks>
    /// 2026-11-24, TASK-FEDPH0-005; FR-MCP-185 ac-RevokedNodeCannotPublish; TR-MCP-FEDERATION-012;
    /// TEST-MCP-233: use an unpooled offline probe so SqlClient cannot cache the expected rejection for host restart.
    /// </remarks>
    private void VerifyProtectedStoreFailure()
    {
        Stop();
        SqlConnection.ClearAllPools();
        try
        {
            SetDatabaseOnlineState(protectedDatabase, online: false);
            var probeConnection = new SqlConnectionStringBuilder(protectedConnection) { Pooling = false };
            using var blocked = new SqlConnection(probeConnection.ConnectionString);
            Assert.Throws<SqlException>(() => blocked.Open());
        }
        finally
        {
            SetDatabaseOnlineState(protectedDatabase, online: true);
            Start();
        }
    }

    /// <summary>Reads the configured access token type from the durable client row.</summary>
    private string ReadConfiguredTokenType(string clientId)
    {
        using var scope = RequiredApplication.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var entity = configuration.Clients.AsNoTracking().Single(x => x.ClientId == clientId);
        return entity.AccessTokenType == (int)AccessTokenType.Reference ? "Reference" : "Jwt";
    }

    /// <summary>Builds the canonical scope selected for a safe node alias.</summary>
    private string ScopeName(string alias) => alias == "A"
        ? $"fed.project.{plan.Project}.{plan.Action}"
        : "fed.project.Atlas.publish";

    /// <summary>Returns the file version as major.minor.patch from the actual loaded package binary.</summary>
    private static string ReadAssemblyVersion(string name)
    {
        var assembly = Assembly.Load(name);
        var fileVersion = FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion
            ?? throw new InvalidOperationException("Assembly has no file version: " + name);
        var version = Version.Parse(fileVersion);
        return $"{version.Major}.{version.Minor}.{version.Build}";
    }

    /// <summary>Creates one ephemeral signing key retained only by this fixture instance.</summary>
    private static X509Certificate2 CreateSigningCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=qbrain-phase0-task005", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
    }

    /// <summary>Configures one protected context for its test-owned SQL Server migrations and history table.</summary>
    private static void ConfigureSqlServer(DbContextOptionsBuilder builder, string connection, string historyTable) =>
        builder.UseSqlServer(connection, sql =>
        {
            sql.MigrationsAssembly(Phase0IdentitySqlServerLayout.MigrationsAssembly);
            sql.MigrationsHistoryTable(historyTable);
            sql.CommandTimeout(SqlServerTestConnection.ConnectTimeoutSeconds);
        });

    /// <summary>Removes any database selection from the server connection and targets master for lifecycle commands.</summary>
    private static string BuildAdminConnection(string connection) => new SqlConnectionStringBuilder(connection)
    {
        InitialCatalog = "master",
        ConnectTimeout = SqlServerTestConnection.ConnectTimeoutSeconds,
    }.ToString();

    /// <summary>Creates a connection string for one generated run-specific database.</summary>
    private static string BuildDatabaseConnection(string adminConnection, string database) =>
        new SqlConnectionStringBuilder(adminConnection)
        {
            InitialCatalog = database,
            ConnectTimeout = SqlServerTestConnection.ConnectTimeoutSeconds,
        }.ToString();

    /// <summary>Creates one generated run-specific database on the already provisioned test server.</summary>
    private void CreateDatabase(string database)
    {
        using var connection = new SqlConnection(serverConnection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandTimeout = SqlServerTestConnection.ConnectTimeoutSeconds;
        command.CommandText = $"CREATE DATABASE [{database}]";
        command.ExecuteNonQuery();
    }

    /// <summary>Seeds one human owner through UserManager only when the protected identity record is absent.</summary>
    private static void EnsureUser(IServiceProvider serviceProvider, string subject)
    {
        var manager = serviceProvider.GetRequiredService<UserManager<McpUser>>();
        if (manager.FindByNameAsync(subject).GetAwaiter().GetResult() is not null) return;
        var result = manager.CreateAsync(new McpUser { UserName = subject, DisplayName = subject })
            .GetAwaiter().GetResult();
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Code + ": " + error.Description)));
    }

    /// <summary>Identifies the resolved ASP.NET Identity EF store and verifies the context instance it uses.</summary>
    /// <param name="serviceProvider">Scoped identity services from the running host.</param>
    /// <returns>The verified boundary label or the unexpected store type name.</returns>
    /// <remarks>
    /// 2026-11-24, TASK-FEDPH0-005; FR-MCP-185 ac-RevokedNodeCannotPublish;
    /// TR-MCP-FEDERATION-012; TEST-MCP-233: verify the Identity 10 store, including its passkey type,
    /// and require the same scoped McpIdentityDbContext that supplies the observed database and migrations.
    /// </remarks>
    private static string ReadHumanUserStoreBoundary(IServiceProvider serviceProvider)
    {
        var store = serviceProvider.GetRequiredService<IUserStore<McpUser>>();
        var context = serviceProvider.GetRequiredService<McpIdentityDbContext>();
        return store is UserStore<McpUser, IdentityRole, McpIdentityDbContext, string,
            IdentityUserClaim<string>, IdentityUserRole<string>, IdentityUserLogin<string>,
            IdentityUserToken<string>, IdentityRoleClaim<string>, IdentityUserPasskey<string>> efStore
            && ReferenceEquals(efStore.Context, context)
            ? "UserStore<McpUser,McpIdentityDbContext>"
            : store.GetType().Name;
    }

    /// <summary>Transitions only the generated human-identity database between offline and online states.</summary>
    private void SetDatabaseOnlineState(string database, bool online)
    {
        using var connection = new SqlConnection(serverConnection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandTimeout = SqlServerTestConnection.ConnectTimeoutSeconds;
        command.CommandText = online
            ? $"ALTER DATABASE [{database}] SET ONLINE"
            : $"ALTER DATABASE [{database}] SET OFFLINE WITH ROLLBACK IMMEDIATE";
        command.ExecuteNonQuery();
    }

    /// <summary>Drops only the three generated databases owned by this fixture.</summary>
    private void DropDatabases()
    {
        foreach (var database in new[] { configurationDatabase, operationalDatabase, protectedDatabase })
        {
            try
            {
                using var connection = new SqlConnection(serverConnection);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandTimeout = SqlServerTestConnection.ConnectTimeoutSeconds;
                command.CommandText =
                    $"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END";
                command.ExecuteNonQuery();
            }
            catch (SqlException)
            {
                // Best-effort cleanup is limited to unique databases created by this fixture.
            }
        }
    }

    /// <summary>Reads an optional string property from a JSON object.</summary>
    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Reads an introspection audience whether emitted as a single string or array.</summary>
    private static string? ReadAudience(JsonElement root)
    {
        if (!root.TryGetProperty("aud", out var value)) return null;
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(x => x.GetString()).SingleOrDefault()
            : value.GetString();
    }

    /// <summary>Reads the complete introspected scope set in protocol order.</summary>
    private static IReadOnlyList<string> ReadScopes(JsonElement root)
    {
        var scope = ReadString(root, "scope");
        return string.IsNullOrWhiteSpace(scope) ? [] : scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Returns a stable denied management result.</summary>
    private static Phase0IdentityCommandReply Denied() => new("Denied", 403, "unauthorized_project");

    /// <summary>Returns a successful internal management result.</summary>
    private static Phase0IdentityCommandReply Applied() => new("Applied", null, null);

    /// <summary>Gets the running web application or fails the test immediately.</summary>
    private WebApplication RequiredApplication => application ?? throw new InvalidOperationException("IdentityServer is not running.");

    /// <summary>Gets the protocol client or fails the test immediately.</summary>
    private HttpClient RequiredClient => client ?? throw new InvalidOperationException("IdentityServer client is not available.");

    /// <summary>Returns the private introspection secret. It is generated once and never exposed.</summary>
    private string ApiSecret { get; } = CreateSecret();

    /// <summary>Creates a high-entropy private fixture credential.</summary>
    private static string CreateSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>Supplies an independently controlled timestamp to IdentityServer without changing the host clock.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.</remarks>
    internal sealed class ReferenceTokenClock(DateTimeOffset start) : IClock
    {
        private long utcTicks = start.UtcTicks;

        /// <inheritdoc />
        public DateTimeOffset UtcNow => new(Interlocked.Read(ref utcTicks), TimeSpan.Zero);

        /// <summary>Sets the exact UTC instant for the next endpoint request.</summary>
        internal void Set(DateTimeOffset instant) => Interlocked.Exchange(ref utcTicks, instant.UtcTicks);
    }

    /// <summary>Tracks old/current/new raw credentials only inside fixture memory.</summary>
    private sealed class NodeCredentialSlots
    {
        /// <summary>Gets the first credential for negative rotation proof.</summary>
        internal string Old { get; private set; } = string.Empty;
        /// <summary>Gets the active credential.</summary>
        internal string Current { get; private set; } = string.Empty;
        /// <summary>Gets the rotated credential after rotation.</summary>
        internal string? New { get; private set; }

        /// <summary>Creates the first active protected slot.</summary>
        internal static NodeCredentialSlots Create()
        {
            var secret = CreateSecret();
            return new NodeCredentialSlots { Old = secret, Current = secret };
        }

        /// <summary>Replaces the active slot while retaining the old value only for the negative control.</summary>
        internal void Rotate()
        {
            New = CreateSecret();
            Current = New;
        }
    }

    /// <summary>Counts real UserManager validation calls without changing the platform's validation result.</summary>
    private sealed class CountingUserValidator : IUserValidator<McpUser>
    {
        private int validationCalls;

        /// <summary>Gets the number of UserManager validation calls after fixture initialization.</summary>
        internal int ValidationCalls => Volatile.Read(ref validationCalls);

        /// <summary>Clears initialization calls while retaining later observations across issuer restarts.</summary>
        internal void Reset() => Interlocked.Exchange(ref validationCalls, 0);

        /// <inheritdoc />
        public Task<IdentityResult> ValidateAsync(UserManager<McpUser> manager, McpUser user)
        {
            ArgumentNullException.ThrowIfNull(manager);
            ArgumentNullException.ThrowIfNull(user);
            Interlocked.Increment(ref validationCalls);
            return Task.FromResult(IdentityResult.Success);
        }
    }

    /// <summary>Protected authorization and content observations.</summary>
    private sealed record ProtectedState(bool Member, bool BranchAllowed, string Head, string Draft, int PublishedObjects);
}
