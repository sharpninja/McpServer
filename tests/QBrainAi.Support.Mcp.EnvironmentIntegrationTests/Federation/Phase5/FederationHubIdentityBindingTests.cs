using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Dolt.Services.Remotesapi.V1Alpha1;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Duende.IdentityServer;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using AuditContract = QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationControlTableContract;
using QBrainAi.Support.Mcp.Tests.Storage;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Runs hub enrollment and native Dolt authorization against issued and revoked Duende reference grants.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-UnauthorizedProjectDenied, FR-MCP-185 ac-RevokedCredentialFailsFetchAndPublish,
/// ac-ForeignProjectCloneDenied and ac-RawRemoteCannotBypassPublicationPolicy, TR-MCP-FEDERATION-003/012, TEST-MCP-224/233.</remarks>
[Trait("Category", "FederationProviders")]
public sealed partial class FederationHubIdentityBindingTests
{
    private const string Node = "node-a";
    private const string Owner = "owner-a";
    private const string ClientId = "fed.node." + Node;

    /// <summary>Checks fresh token issuance, owner and project isolation, replay and revoke-before-lookup.</summary>
    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("AuditBatchScopeAndAtomicity")]
    [InlineData("AuditReplay")]
    [InlineData("OfflineAudit")]
    [InlineData("ConcurrentReservation")]
    public async Task EnrollmentRequiresAnActiveDurableProjectReferenceToken(string controlCase)
    {
        var providerLane = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MCP_TEST_POSTGRES_CONNECTION"));
        string[] providers = providerLane ? ["sqlite", "postgresql", "sqlserver", "dolt"] : ["sqlite"];
        foreach (var provider in providers)
        {
            await RunEnrollmentWithControlProviderAsync(controlCase, provider);
            TestContext.Current.TestOutputHelper?.WriteLine($"{controlCase} passed with {provider} control storage.");
        }
    }

    /// <summary>Runs the same identity, audit and reservation scenario against an isolated control provider.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditReachesHub/ac-AuditRetryIdempotent,
    /// FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009/011, TEST-MCP-230/232.
    /// 2026-12-21: TASK-FEDPH8-002/003, TEST-MCP-234 ac-RealHostAcceptanceMatrix. Audit-only route
    /// or token issuance outage leaves the other routes and the same durable project heads readable.
    /// A control outage preserves the durable desired generation until the exact request can succeed.</remarks>
    internal static async Task RunEnrollmentWithControlProviderAsync(string controlCase, string providerKey,
        bool verifyReservationDiagnostics = false, bool verifyReservationAdapters = false, PathString offlinePath = default)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var publicRepository = new DoltNativeMigrationProbe();
        await using var databases = new OwnedSqlServerDatabases();
        await using var control = await Phase5ControlDatabaseFixture.CreateAsync(
            providerKey, new DirectoryInfo(Path.GetTempPath()), publicRepository.ConnectionString, cancellationToken);
        var provider = control.Provider;
        var runtime = new McpDatabaseRuntimeOptions(provider, new(false, null, null, null, null, null, null));
        await FederationHubControlDbContext.EnsureReadyAsync(runtime, cancellationToken);

        var projectScope = $"fed.project.{Atlas:D}.enroll";
        var controlScope = $"fed.project.{Atlas:D}.control";
        var readScope = $"fed.project.{Atlas:D}.read";
        var auditScope = $"fed.project.{Atlas:D}.audit";
        var publishScope = $"fed.project.{Atlas:D}.publish";
        using var foreignRepository = new DoltNativeMigrationProbe();
        var privateCredential = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var publicHead = "";
        var backend = new DoltProtectedReadService(privateCredential, () => publicHead);
        await using var backendHost = BuildPrivateBackend(backend);
        await backendHost.StartAsync(cancellationToken);
        var backendAddress = GetAddress(backendHost);
        const string uploadPath = "atlas/upload-test";
        var publicationRequest = Guid.Parse("571a7f9a-2615-4b50-ac2b-66d3abe31235");
        var uploadWitness = new UploadWitnessService(privateCredential, uploadPath);
        await using var uploadHost = BuildPrivateBackend(uploadWitness);
        await uploadHost.StartAsync(cancellationToken);
        var objectReads = 0;
        var objectWrites = 0;
        await using var objectHost = BuildPrivateObjectBackend(privateCredential, () => Interlocked.Increment(ref objectReads),
            () => Interlocked.Increment(ref objectWrites));
        await objectHost.StartAsync(cancellationToken);
        var objectAddress = GetAddress(objectHost);
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var identity = new IdentityServerOptions
        {
            FederationClients = [new()
            {
                NodeId = Node,
                OwnerSubjectId = Owner,
                SecretHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret))),
                AllowedScopes = [projectScope, readScope, publishScope, auditScope, controlScope],
            }, new()
            {
                NodeId = "node-b",
                OwnerSubjectId = "owner-b",
                SecretHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret))),
                AllowedScopes = [publishScope, readScope],
            }],
        };
        var options = new FederationOptions
        {
            Enabled = true,
            Role = FederationRole.Hub,
            HubPublicRepositories =
            [
                new()
                {
                    ProjectId = Atlas, ConnectionName = "public", WireRepositoryPath = "atlas/public",
                    PrivateRemoteGrpcOrigin = backendAddress, PrivateRemoteObjectOrigin = objectAddress,
                    PrivateRemoteCredentialName = "owned",
                },
                new()
                {
                    ProjectId = Secret, ConnectionName = "foreign", WireRepositoryPath = "foreign/public",
                    PrivateRemoteGrpcOrigin = backendAddress, PrivateRemoteObjectOrigin = objectAddress,
                    PrivateRemoteCredentialName = "owned",
                },
            ],
            HubUploadRepositories = [new()
            {
                ProjectId = Atlas, NodeId = Node, RequestId = publicationRequest, WireRepositoryPath = uploadPath,
                PrivateRemoteGrpcOrigin = GetAddress(uploadHost), PrivateRemoteObjectOrigin = objectAddress,
                PrivateRemoteCredentialName = "owned",
            }],
            HubMemberships =
            [
                new() { ProjectId = Atlas, NodeId = Node, OwnerSubjectId = Owner, SchemaVersion = "schema1" },
                new() { ProjectId = Atlas, NodeId = "node-b", OwnerSubjectId = "owner-b", SchemaVersion = "schema1" },
            ],
        };

        var stores = new FederationIdentityStores(
            identity, options, databases.ConfigurationConnection, databases.OperationalConnection);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:public"] = publicRepository.ConnectionString,
            ["ConnectionStrings:foreign"] = foreignRepository.ConnectionString,
            ["Mcp:Federation:BackendCredentials:owned"] = privateCredential,
        }).Build();
        var repositories = new FederationHubPublicRepositories(options, configuration, runtime);
        var enrollment = new FederationHubEnrollmentStore(provider, TimeProvider.System);
        await repositories.ProvisionMembershipsAsync(enrollment, cancellationToken);
        await using (var connection = new MySqlConnection(publicRepository.ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "CALL DOLT_BRANCH('feature/search')";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        publicHead = await ReadHeadAsync(publicRepository.ConnectionString, "feature/search", cancellationToken);
        var foreignHead = await ReadHeadAsync(foreignRepository.ConnectionString, "HEAD", cancellationToken);

        using var certificate = CreateCertificate();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(FederationHubIdentityBindingTests).Assembly.FullName,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
            server.Listen(IPAddress.Loopback, 0, listener =>
            {
                listener.Protocols = HttpProtocols.Http1AndHttp2;
                listener.UseHttps(certificate);
            }));
        builder.Services.AddGrpc();
        builder.Services.AddDbContext<McpDbContext>(db => McpDatabaseProviderFactory.Configure(db, provider));
        builder.Services.AddSingleton<FederationAuditLedger>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddOptions<SessionLogSanitizationOptions>();
        builder.Services.AddSingleton<ISessionLogSanitizer, SessionLogSanitizer>();
        builder.Services.AddSingleton(_ => new FederationNativeRemoteCatalog(options, configuration));
        var identityBuilder = builder.Services.AddIdentityServer(issuer =>
        {
            issuer.IssuerUri = "https://federation-issuer.test";
            issuer.EmitStaticAudienceClaim = true;
            issuer.KeyManagement.Enabled = false;
        }).AddSigningCredential(certificate);
        stores.AddTo(identityBuilder);
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(options));
        builder.Services.AddSingleton(enrollment);
        builder.Services.AddSingleton<FederationHubContractReadiness>();
        builder.Services.AddSingleton(repositories);
        builder.Services.AddScoped<FederationReferenceTokenAdmission>();
        var gateDirectory = Path.Combine(Path.GetTempPath(), "fed-hub-identity-gates-" + Guid.NewGuid().ToString("N"));
        builder.Services.AddSingleton(serviceProvider => new FederationBranchEditLeaseStore(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, gateDirectory));

        try
        {
            await using var app = builder.Build();
            var pathUnavailable = 0;
            var pathRequestRefused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (offlinePath.HasValue)
            {
                app.Use(async (context, next) =>
                {
                    if (Volatile.Read(ref pathUnavailable) != 0 && context.Request.Path.StartsWithSegments(offlinePath))
                    {
                        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                        pathRequestRefused.TrySetResult();
                        return;
                    }

                    await next(context);
                });
            }

            app.UseIdentityServer();
            FederationEnrollmentEndpoint.Map(app);
            FederationSyncEndpoint.Map(app);
            FederationAuditEndpoint.Map(app);
            FederationHumanIdEndpoint.Map(app);
            FederationNativeRemoteGateway.Map(app);
            await stores.InitializeAsync(app.Services, cancellationToken);
            await using (var scope = app.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.MigrateAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            var address = GetAddress(app);
            options.HubGatewayOrigin = address;
            backend.PublicPort = new Uri(address).Port;
            uploadWitness.Origin = address;
            using var client = CreateClient(new Uri(address), certificate);

            var token = await IssueAsync(client, projectScope, secret, cancellationToken);
            var request = new FederationHubEnrollmentRequest(EnrollmentRequestId, Atlas, Node, Owner, "feature/search", "schema1");
            using var authorized = await EnrollAsync(client, token, request, cancellationToken);
            using var replay = await EnrollAsync(client, token, request, cancellationToken);
            Assert.Equal(HttpStatusCode.Created, authorized.StatusCode);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var body = FederationEnrollmentJsonContext.Default.FederationHubEnrollmentResponse;
            var first = await authorized.Content.ReadFromJsonAsync(body, cancellationToken);
            Assert.Equal(new FederationHubEnrollmentResponse(1, request), first);
            Assert.Equal(first, await replay.Content.ReadFromJsonAsync(body, cancellationToken));
            await AssertDenialAsync(client, token, request with { ProjectId = Secret },
                HttpStatusCode.Forbidden, "unauthorized_project", cancellationToken);
            await AssertDenialAsync(client, token, request with { OwnerSubjectId = "owner-b" },
                HttpStatusCode.Forbidden, "unauthorized_project", cancellationToken);

            var auditToken = await IssueAsync(client, auditScope, secret, cancellationToken);
            var firstPublisher = await IssueAsync(client, publishScope, secret, cancellationToken);
            var secondPublisher = await IssueAsync(client, publishScope, secret, cancellationToken, clientId: "fed.node.node-b");
            var auditProbe = new FederationHubAuditProbe(client, app.Services, provider, auditToken, firstPublisher, secondPublisher, async () =>
            {
                var current = await ReadHeadAsync(publicRepository.ConnectionString, "feature/search", cancellationToken);
                var node = await ReadHeadAsync(foreignRepository.ConnectionString, "HEAD", cancellationToken);
                var count = await ReadCommitCountAsync(publicRepository.ConnectionString, cancellationToken) +
                    await ReadCommitCountAsync(foreignRepository.ConnectionString, cancellationToken);
                return (node == foreignHead ? "C0" : node, current == publicHead ? "C0" : current, count);
            }, cancellationToken);
            var firstReadGrant = await IssueAsync(client, readScope, secret, cancellationToken);
            var auditCase = Enum.Parse<AuditContract.ControlCase>(controlCase);

            async Task<string> ReadReservationAsync(Guid project, string readGrant, HttpStatusCode expectedStatus)
            {
                using var query = new HttpRequestMessage(HttpMethod.Get,
                    $"/qbrainai/federation/ids/reservations?projectId={project:D}&entityKind=Todo&humanId={AuditContract.HumanId}");
                query.Headers.Authorization = new AuthenticationHeaderValue("Bearer", readGrant);
                using var response = await client.SendAsync(query, cancellationToken);
                Assert.Equal(expectedStatus, response.StatusCode);
                if (expectedStatus != HttpStatusCode.OK)
                {
                    var fault = await response.Content.ReadFromJsonAsync(
                        FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken);
                    return Assert.IsType<FederationEnrollmentError>(fault).Code;
                }

                var outcome = Assert.IsType<FederationHumanIdReservationOutcome>(await response.Content.ReadFromJsonAsync(
                    FederationHumanIdJsonContext.Default.FederationHumanIdReservationOutcome, cancellationToken));
                Assert.Equal((1, Atlas, "Todo", AuditContract.HumanId),
                    (outcome.ContractVersion, outcome.ProjectId, outcome.EntityKind, outcome.HumanId));
                Assert.Equal(readGrant == firstReadGrant ? Node : "node-b", outcome.NodeId);
                return outcome.Outcome;
            }

            if (auditCase == AuditContract.ControlCase.OfflineAudit)
            {
                var identityOffline = offlinePath == "/connect/token";
                var controlOffline = offlinePath == "/qbrainai/federation/control";
                var cachedControl = identityOffline ? await IssueAsync(client, controlScope, secret, cancellationToken) : null;
                var beforeControlFault = controlOffline
                    ? await enrollment.PollAsync(Atlas, "feature/search", Node, Owner, cancellationToken)
                    : null;
                if (offlinePath.HasValue)
                    Interlocked.Exchange(ref pathUnavailable, 1);
                var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                await FederationLocalExecutionBindingTests.VerifyPhase5AuditOriginAsync(Atlas, Node, Owner,
                    address, pin, secret, app.Services.GetRequiredService<FederationAuditLedger>(), cancellationToken,
                    offlinePath.HasValue ? ObserveAndRestorePathAsync : null,
                    auditDeliveryContinues: controlOffline);

                async Task ObserveAndRestorePathAsync(FederationProjectRoute route, FederationAuditRecord pending,
                    CancellationToken tokenDuringFault)
                {
                    await pathRequestRefused.Task.WaitAsync(tokenDuringFault);
                    using var workerControl = new FederationNodeControlClient(new FederationOptions
                    {
                        HubGatewayOrigin = address,
                        HubGatewayCertificateSha256 = pin,
                    }, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [$"Mcp:Federation:NodeCredentials:{route.NodeId}"] = secret,
                    }).Build());

                    if (controlOffline)
                    {
                        var target = route.ForBranch("feature/search");
                        var requestId = Guid.NewGuid();
                        var refusal = await Assert.ThrowsAsync<FederationHistoryException>(
                            () => workerControl.RequestSyncAsync(target, requestId, tokenDuringFault));
                        Assert.Equal("remote_unavailable", refusal.Code);
                        var before = Assert.IsType<FederationSyncPoll>(beforeControlFault);
                        var during = await enrollment.PollAsync(Atlas, target.Branch, Node, Owner, tokenDuringFault);
                        Assert.Equal(before.HubEpoch, during.HubEpoch);
                        var expected = Assert.Single(before.Subscriptions);
                        Assert.Equal(expected, Assert.Single(during.Subscriptions));
                        await using var observed = FederationHubControlDbContext.Open(provider);
                        var rows = observed.Set<FederationSyncOperation>().AsNoTracking()
                            .Where(row => row.RequestId == requestId.ToString("D"));
                        Assert.Empty(await rows.ToArrayAsync(tokenDuringFault));

                        var ledger = app.Services.GetRequiredService<FederationAuditLedger>();
                        while ((await ledger.ReadAsync(Atlas, Node, tokenDuringFault)).Count == 0)
                            await Task.Delay(TimeSpan.FromMilliseconds(50), tokenDuringFault);
                        Assert.Equal(pending, Assert.Single(await ledger.ReadAsync(Atlas, Node, tokenDuringFault)));
                        await VerifyHistoryAndForeignProjectAsync(
                            await IssueAsync(client, readScope, secret, tokenDuringFault), tokenDuringFault);

                        Interlocked.Exchange(ref pathUnavailable, 0);
                        var accepted = await workerControl.RequestSyncAsync(target, requestId, tokenDuringFault);
                        Assert.Equal((requestId, before.HubEpoch, expected.DesiredGeneration + 1),
                            (accepted.RequestId, accepted.HubEpoch, accepted.ObservedGeneration.GetValueOrDefault()));
                        Assert.Equal(accepted, await workerControl.RequestSyncAsync(target, requestId, tokenDuringFault));
                        var durable = Assert.Single(await rows.ToArrayAsync(tokenDuringFault));
                        Assert.Equal((accepted.ReceiptId.ToString("D"), accepted.ObservedGeneration),
                            (durable.ReceiptId, durable.Generation));
                        var work = await observed.Set<FederationSyncSubscription>().AsNoTracking()
                            .SingleAsync(row => row.Key == durable.SubscriptionKey, tokenDuringFault);
                        Assert.Equal(before.HubEpoch.ToString("D"), work.HubEpoch);
                        Assert.Equal((expected.PublishedHead, expected.PublishedGeneration, accepted.ObservedGeneration.GetValueOrDefault()),
                            (work.PublishedHead, work.PublishedGeneration, work.DesiredGeneration));
                        TestContext.Current.TestOutputHelper?.WriteLine(
                            "Control route refused the request without a durable receipt; identity, audit and history stayed available. Exact replay used one receipt.");
                        return;
                    }

                    if (identityOffline)
                    {
                        var refusal = await Assert.ThrowsAsync<FederationHistoryException>(
                            () => workerControl.IssueInitialCloneGrantAsync(route, tokenDuringFault));
                        Assert.Equal("identity_unavailable", refusal.Code);
                    }

                    var controlGrant = cachedControl ?? await IssueAsync(client, controlScope, secret, tokenDuringFault);
                    using var poll = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/control/poll")
                    {
                        Content = JsonContent.Create(new FederationSyncPollRequest(Atlas, "feature/search"),
                            FederationSyncJsonContext.Default.FederationSyncPollRequest),
                    };
                    poll.Headers.Authorization = new AuthenticationHeaderValue("Bearer", controlGrant);
                    using var polled = await client.SendAsync(poll, tokenDuringFault);
                    Assert.Equal(HttpStatusCode.OK, polled.StatusCode);
                    var state = Assert.IsType<FederationSyncPoll>(await polled.Content.ReadFromJsonAsync(
                        FederationSyncJsonContext.Default.FederationSyncPoll, tokenDuringFault));
                    Assert.Equal(await enrollment.GetCurrentHubEpochAsync(tokenDuringFault), state.HubEpoch);

                    if (identityOffline)
                    {
                        var inventory = new FederationAuditHttpTransport(client, (_, _) => ValueTask.FromResult(auditToken),
                            () => true, state.HubEpoch);
                        var key = FederationAuditRecordKey.FromRecord(pending);
                        Assert.Equal(key, Assert.Single(await inventory.RequestMissingAsync(Atlas, [key], tokenDuringFault)));
                    }

                    var grant = identityOffline ? firstReadGrant : await IssueAsync(client, readScope, secret, tokenDuringFault);
                    await VerifyHistoryAndForeignProjectAsync(grant, tokenDuringFault);
                    Assert.Empty(await app.Services.GetRequiredService<FederationAuditLedger>()
                        .ReadAsync(Atlas, Node, tokenDuringFault));
                    Assert.Equal(1, Volatile.Read(ref pathUnavailable));
                    Interlocked.Exchange(ref pathUnavailable, 0);
                    TestContext.Current.TestOutputHelper?.WriteLine(identityOffline
                        ? "Identity route refused a worker grant before restore; existing grants retained control, audit and history access."
                        : "Audit route refused a worker request before restore; issuer, control and history stayed available.");
                }

                async Task VerifyHistoryAndForeignProjectAsync(string grant, CancellationToken tokenDuringFault)
                {
                    using var historyChannel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpClient = client });
                    var history = new ChunkStoreService.ChunkStoreServiceClient(historyChannel);
                    using var root = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
                        NativeHeaders(grant), cancellationToken: tokenDuringFault);
                    Assert.Equal(ByteString.CopyFrom(SHA256.HashData(Encoding.ASCII.GetBytes(publicHead)), 0, 20),
                        (await root.ResponseAsync).RootHash);
                    Assert.Equal(foreignHead, await ReadHeadAsync(foreignRepository.ConnectionString, "HEAD", tokenDuringFault));
                }
            }
            else
            {
                if (verifyReservationDiagnostics)
                {
                    var before = await auditProbe.ReadAsync();
                    Assert.Equal("human_id_unreserved", await ReadReservationAsync(Atlas, firstReadGrant, HttpStatusCode.OK));
                    var afterRead = await auditProbe.ReadAsync();
                    Assert.Equal(before.Reservations, afterRead.Reservations);
                    Assert.Equal((before.NodeHead, before.PublishedHead), (afterRead.NodeHead, afterRead.PublishedHead));
                }

                await auditProbe.RunAsync(auditCase);

                if (verifyReservationDiagnostics)
                {
                    var afterReserve = await auditProbe.ReadAsync();
                    var winner = Assert.Single(afterReserve.Reservations).Request.Node;
                    var secondRead = await IssueAsync(client, readScope, secret, cancellationToken, clientId: "fed.node.node-b");
                    Assert.Equal(winner == Node ? "reserved" : "human_id_reserved",
                        await ReadReservationAsync(Atlas, firstReadGrant, HttpStatusCode.OK));
                    Assert.Equal(winner == Node ? "human_id_reserved" : "reserved",
                        await ReadReservationAsync(Atlas, secondRead, HttpStatusCode.OK));
                    Assert.Equal("unauthorized_project", await ReadReservationAsync(Secret, firstReadGrant, HttpStatusCode.Forbidden));
                    Assert.Equal("unauthorized_project", await ReadReservationAsync(Atlas, firstPublisher, HttpStatusCode.Forbidden));
                    var final = await auditProbe.ReadAsync();
                    Assert.Equal(afterReserve.Reservations, final.Reservations);
                    Assert.Equal((afterReserve.NodeHead, afterReserve.PublishedHead), (final.NodeHead, final.PublishedHead));
                }
            }

            if (verifyReservationAdapters)
            {
                const string adapterHumanId = "PHASE7-RESERVATION-ADAPTER";
                var before = await auditProbe.ReadAsync();
                var reservation = await FederationLocalExecutionBindingTests.VerifyProjectReservationTransportAsync(Atlas,
                    Node, Owner, address, certificate.GetCertHashString(HashAlgorithmName.SHA256), secret,
                    adapterHumanId, cancellationToken);
                await using (var observed = FederationHubControlDbContext.Open(provider))
                {
                    var row = await observed.Set<FederationHubHumanIdReservation>().AsNoTracking()
                        .SingleAsync(item => item.HumanId == adapterHumanId, cancellationToken);
                    Assert.Equal(reservation, Guid.Parse(row.ReservationId));
                    Assert.Equal(Node, row.NodeId);
                    Assert.Equal(Atlas, Guid.Parse(row.ProjectId));
                }
                var after = await auditProbe.ReadAsync();
                Assert.Equal(before.Reservations.Count + 1, after.Reservations.Count);
                Assert.Equal((before.NodeHead, before.PublishedHead), (after.NodeHead, after.PublishedHead));
            }

            var readToken = firstReadGrant;
            var publishToken = await IssueAsync(client, publishScope, secret, cancellationToken);
            using var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpClient = client });
            var rpc = new ChunkStoreService.ChunkStoreServiceClient(channel);
            var native = NativeHeaders(readToken);
            var publisher = NativeHeaders(publishToken);
            var allowed = new RootRequest { RepoPath = "atlas/public" };
            var foreign = new RootRequest { RepoPath = "foreign/public" };
            var conflicting = new RootRequest { RepoPath = "atlas/public", RepoId = new() { Org = "foreign", RepoName = "public" } };
            var expectedRoot = ByteString.CopyFrom(SHA256.HashData(Encoding.ASCII.GetBytes(publicHead)), 0, 20);
            var earlierReads = backend.ReadCount;
            Assert.Equal(offlinePath.HasValue ? 1 : 0, earlierReads);
            using var allowedCall = rpc.RootAsync(allowed, native, cancellationToken: cancellationToken);
            Assert.Equal(expectedRoot, (await allowedCall.ResponseAsync).RootHash);
            Assert.Equal(earlierReads + 1, backend.ReadCount);
            await AssertRpcDenialAsync(() => rpc.RootAsync(foreign, native, cancellationToken: cancellationToken).ResponseAsync,
                StatusCode.PermissionDenied, "unauthorized_project");
            await AssertRpcDenialAsync(() => rpc.RootAsync(conflicting, native, cancellationToken: cancellationToken).ResponseAsync,
                StatusCode.PermissionDenied, "unauthorized_project");
            var mutation = new CommitRequest { RepoPath = "atlas/public" };
            await AssertRpcDenialAsync(() => rpc.CommitAsync(mutation, native, cancellationToken: cancellationToken).ResponseAsync,
                StatusCode.PermissionDenied, "unauthorized_project");
            await AssertRpcDenialAsync(() => rpc.CommitAsync(mutation, publisher, cancellationToken: cancellationToken).ResponseAsync,
                StatusCode.FailedPrecondition, "publication_required");
            Assert.Equal(earlierReads + 1, backend.ReadCount);

            using (var stream = rpc.StreamDownloadLocations(native, cancellationToken: cancellationToken))
            {
                var allowedPart = new GetDownloadLocsRequest { RepoPath = allowed.RepoPath, ChunkHashes = { expectedRoot } };
                await stream.RequestStream.WriteAsync(allowedPart, cancellationToken);
                Assert.True(await stream.ResponseStream.MoveNext(cancellationToken));
                var objectUrl = new Uri(Assert.Single(stream.ResponseStream.Current.Locs).HttpGetRange.Url);
                var priorResponseHash = SHA256.HashData(stream.ResponseStream.Current.ToByteArray());
                Assert.Equal(backend.StreamV1Hash, Convert.ToHexString(priorResponseHash));
                Assert.Equal(earlierReads + 2, backend.ReadCount);
                using var read = new HttpRequestMessage(HttpMethod.Get, objectUrl);
                read.Headers.Add("Proxy-Authorization", "Bearer " + readToken);
                read.Headers.Range = new RangeHeaderValue(0, 4);
                using var response = await client.SendAsync(read, cancellationToken);
                Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
                Assert.Equal("bytes 0-4/9", response.Content.Headers.ContentRange?.ToString());
                Assert.Equal("proof", await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal(1, Volatile.Read(ref objectReads));

                await stream.RequestStream.WriteAsync(new GetDownloadLocsRequest { RepoPath = foreign.RepoPath }, cancellationToken);
                await AssertRpcDenialAsync(() => stream.ResponseStream.MoveNext(cancellationToken),
                    StatusCode.PermissionDenied, "unauthorized_project");
                Assert.Equal(earlierReads + 2, backend.ReadCount);
            }

            var sealedUrl = new Uri(new Uri(address), "/single_symmetric_key_sealed_request/proof");
            var foreignObject = new Uri(new Uri(address), "/single_symmetric_key_sealed_request/foreign");
            await AssertObjectDenialAsync(client, readToken, HttpMethod.Get, foreignObject, HttpStatusCode.Forbidden,
                "unauthorized_project", cancellationToken);
            await AssertObjectDenialAsync(client, publishToken, HttpMethod.Put, sealedUrl, HttpStatusCode.Conflict,
                "publication_required", cancellationToken);
            Assert.Equal(1, Volatile.Read(ref objectReads));

            var upload = new RootRequest { RepoPath = uploadPath };
            var validUploadToken = await IssueAsync(client, publishScope, secret, cancellationToken, publicationRequest);
            var wrongUploadToken = await IssueAsync(client, publishScope, secret, cancellationToken, Guid.NewGuid());
            var scopedUpload = NativeHeaders(validUploadToken);
            foreach (var denied in new[] { native, publisher, NativeHeaders(wrongUploadToken) })
                await AssertRpcDenialAsync(() => rpc.RootAsync(upload, denied, cancellationToken: cancellationToken).ResponseAsync,
                    StatusCode.PermissionDenied, "unauthorized_project");
            Assert.Equal(0, uploadWitness.CallCount);
            using (var negotiation = rpc.RootAsync(upload, scopedUpload, cancellationToken: cancellationToken))
                Assert.Equal(UploadWitnessService.Witness, (await negotiation.ResponseAsync).RootHash);

            using var locations = rpc.GetUploadLocationsAsync(new GetUploadLocsRequest { RepoPath = uploadPath },
                scopedUpload, cancellationToken: cancellationToken);
            var uploadAddress = new Uri(Assert.Single((await locations.ResponseAsync).Locs).HttpPost.Url);
            await AssertObjectDenialAsync(client, wrongUploadToken, HttpMethod.Post, uploadAddress, HttpStatusCode.Forbidden,
                "unauthorized_project", cancellationToken);
            await AssertObjectDenialAsync(client, validUploadToken, HttpMethod.Get, uploadAddress, HttpStatusCode.Forbidden,
                "unauthorized_project", cancellationToken);
            Assert.Equal(0, Volatile.Read(ref objectWrites));
            using (var send = new HttpRequestMessage(HttpMethod.Post, uploadAddress) { Content = new StringContent("candidate") })
            {
                send.Headers.Add("Proxy-Authorization", "Bearer " + validUploadToken);
                using var uploaded = await client.SendAsync(send, cancellationToken);
                Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            }

            using var commit = rpc.CommitAsync(new CommitRequest { RepoPath = uploadPath }, scopedUpload,
                cancellationToken: cancellationToken);
            Assert.True((await commit.ResponseAsync).Success);
            Assert.Equal(3, uploadWitness.CallCount);
            Assert.Equal(1, Volatile.Read(ref objectWrites));

            var contractToken = await IssueAsync(client, controlScope, secret, cancellationToken);
            var hubEpoch = await enrollment.GetCurrentHubEpochAsync(cancellationToken);
            var inventory = new FederationMaintenanceInventory(Atlas, Node, "2.0.0", "schema1",
                [new("feature/search", publicHead, publicHead, publicHead, publicHead, [])], "");
            var fingerprint = FederationMaintenanceReadiness.InventoryFingerprint(inventory.ProjectId, inventory.NodeId,
                inventory.BinaryVersion, inventory.SchemaVersion, inventory.Branches);
            inventory = inventory with { Fingerprint = fingerprint };
            var target = new FederationMaintenanceRequest(Atlas, Guid.NewGuid(), Guid.NewGuid(), "contract",
                "2.0.0", "schema2", publicHead, fingerprint, HubEpoch: hubEpoch, ContractMigrationId: "20261215000100_Test");
            var evidence = new FederationContractEvidence(hubEpoch, new(target, inventory, Owner, DateTimeOffset.UtcNow));
            using var wrongScope = await SendContractEvidenceAsync(client, token, evidence, cancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, wrongScope.StatusCode);
            using var reportedFence = await SendContractEvidenceAsync(client, contractToken, evidence, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, reportedFence.StatusCode);
            Assert.Equal(new FederationContractEvidenceReceipt(Atlas, hubEpoch, target.MaintenanceEpoch, target.RequestId, fingerprint),
                await reportedFence.Content.ReadFromJsonAsync(FederationContractEvidenceJsonContext.Default.FederationContractEvidenceReceipt,
                    cancellationToken));

            await RevokeAsync(app.Services, cancellationToken);
            using var revokedFence = await SendContractEvidenceAsync(client, contractToken, evidence, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedFence.StatusCode);
            await stores.InitializeAsync(app.Services, cancellationToken);
            await AssertDenialAsync(client, token, request, HttpStatusCode.Unauthorized, "invalid_token", cancellationToken);
            await AssertRpcDenialAsync(() => rpc.RootAsync(allowed, native, cancellationToken: cancellationToken).ResponseAsync,
                StatusCode.Unauthenticated, "invalid_token");
            await AssertRpcDenialAsync(() => rpc.CommitAsync(mutation, publisher, cancellationToken: cancellationToken).ResponseAsync,
                StatusCode.Unauthenticated, "invalid_token");
            Assert.Equal(earlierReads + 2, backend.ReadCount);
            await AssertObjectDenialAsync(client, readToken, HttpMethod.Get, sealedUrl, HttpStatusCode.Unauthorized,
                "invalid_token", cancellationToken);
            Assert.Equal(1, Volatile.Read(ref objectReads));
            Assert.Equal(publicHead, await ReadHeadAsync(publicRepository.ConnectionString, "feature/search", cancellationToken));
            Assert.Equal(foreignHead, await ReadHeadAsync(foreignRepository.ConnectionString, "HEAD", cancellationToken));


            await using var observation = FederationHubControlDbContext.Open(provider);
            Assert.Equal(1, await observation.Set<FederationSyncSubscription>().CountAsync(cancellationToken));
            Assert.Equal(1, await observation.Set<FederationEnrollmentReceipt>().CountAsync(cancellationToken));
        }
        finally
        {
            if (Directory.Exists(gateDirectory))
                Directory.Delete(gateDirectory, recursive: true);
        }
    }

    /// <summary>Sends the bounded contract evidence through the same reference-grant admission as the node worker.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    private static async Task<HttpResponseMessage> SendContractEvidenceAsync(HttpClient client, string token,
        FederationContractEvidence evidence, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/control/maintenance-report");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(evidence, FederationContractEvidenceJsonContext.Default.FederationContractEvidence);
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>Independently counts commits in an owned native fixture while audit is delivered.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditRetryIdempotent and TEST-MCP-232.</remarks>
    private static async Task<int> ReadCommitCountAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dolt_log";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Hosts the real gRPC transport with the existing independently observed Dolt read fixture.</summary>
    private static WebApplication BuildPrivateBackend<TBackend>(TBackend backend) where TBackend : class
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
            listener => listener.Protocols = HttpProtocols.Http2));
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(backend);
        var app = builder.Build();
        app.MapGrpcService<TBackend>();
        return app;
    }

    /// <summary>Serves a fixed byte-range witness from a private HTTP listener.</summary>
    private static WebApplication BuildPrivateObjectBackend(string privateCredential, Action recordRead, Action recordWrite)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.MapGet("/single_symmetric_key_sealed_request/proof", (HttpContext context) =>
        {
            var expected = Encoding.UTF8.GetBytes("Bearer " + privateCredential);
            var actual = Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString());
            Assert.True(CryptographicOperations.FixedTimeEquals(expected, actual), "The private witness received an unexpected credential.");
            Assert.False(context.Request.Headers.ContainsKey("Proxy-Authorization"));
            Assert.Equal("bytes=0-4", context.Request.Headers.Range.ToString());
            recordRead();
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.Headers.ContentRange = "bytes 0-4/9";
            return context.Response.WriteAsync("proof", context.RequestAborted);
        });
        app.MapPost("/single_symmetric_key_sealed_request/upload", async (HttpContext context) =>
        {
            var expected = Encoding.UTF8.GetBytes("Bearer " + privateCredential);
            var actual = Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString());
            Assert.True(CryptographicOperations.FixedTimeEquals(expected, actual));
            Assert.False(context.Request.Headers.ContainsKey("Proxy-Authorization"));
            using var reader = new StreamReader(context.Request.Body);
            Assert.Equal("candidate", await reader.ReadToEndAsync(context.RequestAborted));
            recordWrite();
            context.Response.StatusCode = StatusCodes.Status200OK;
        });
        return app;
    }

    /// <summary>Observes exact request-scoped upload selection over an independent private gRPC listener.</summary>
    private sealed class UploadWitnessService(string credential, string path) : ChunkStoreService.ChunkStoreServiceBase
    {
        private int _callCount;
        internal static ByteString Witness { get; } = ByteString.CopyFrom("candidate"u8.ToArray());
        internal int CallCount => Volatile.Read(ref _callCount);
        internal string Origin { get; set; } = "";

        /// <inheritdoc />
        public override Task<RootResponse> Root(RootRequest request, ServerCallContext context)
        {
            Observe(request.RepoPath, context);
            return Task.FromResult(new RootResponse { RootHash = Witness });
        }

        /// <inheritdoc />
        public override Task<GetUploadLocsResponse> GetUploadLocations(GetUploadLocsRequest request, ServerCallContext context)
        {
            Observe(request.RepoPath, context);
            return Task.FromResult(new GetUploadLocsResponse
            {
                Locs = { new UploadLoc { HttpPost = new HttpPostTableFile
                    { Url = Origin + "/single_symmetric_key_sealed_request/upload" } } },
            });
        }

        /// <inheritdoc />
        public override Task<CommitResponse> Commit(CommitRequest request, ServerCallContext context)
        {
            Observe(request.RepoPath, context);
            return Task.FromResult(new CommitResponse { Success = true });
        }

        /// <summary>Checks that only the exact isolated repository and private credential reach the backend.</summary>
        private void Observe(string actualPath, ServerCallContext context)
        {
            Assert.Equal(path, actualPath);
            var actual = Encoding.UTF8.GetBytes(context.RequestHeaders.GetValue("authorization") ?? "");
            var expected = Encoding.UTF8.GetBytes("Bearer " + credential);
            Assert.True(CryptographicOperations.FixedTimeEquals(expected, actual));
            Assert.Null(context.RequestHeaders.GetValue("proxy-authorization"));
            Interlocked.Increment(ref _callCount);
        }
    }

    /// <summary>Requires a stable HTTP denial with no private resource detail.</summary>
    private static async Task AssertObjectDenialAsync(HttpClient client, string reference, HttpMethod method, Uri address,
        HttpStatusCode status, string code, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, address);
        request.Headers.Add("Proxy-Authorization", "Bearer " + reference);
        using var response = await client.SendAsync(request, cancellationToken);
        Assert.Equal(status, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    /// <summary>Returns the address bound by the disposable Kestrel listener.</summary>
    private static string GetAddress(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    /// <summary>Reads a named native Dolt ref independently of the gateway.</summary>
    private static async Task<string> ReadHeadAsync(string connectionString, string branch, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DOLT_HASHOF(@branch)";
        command.Parameters.AddWithValue("@branch", branch);
        return Assert.IsType<string>(await command.ExecuteScalarAsync(cancellationToken));
    }

    /// <summary>Checks the stable native status and code without exposing the credentials in diagnostics.</summary>
    private static async Task AssertRpcDenialAsync(Func<Task> send, StatusCode status, string code)
    {
        var exception = await Assert.ThrowsAsync<RpcException>(send);
        Assert.Equal(status, exception.StatusCode);
        Assert.Equal(code, exception.Status.Detail);
    }

    /// <summary>Supplies the single node credential channel used by the pinned native transport.</summary>
    private static Metadata NativeHeaders(string reference) => new() { { "proxy-authorization", "Bearer " + reference } };

    /// <summary>Creates an ephemeral root for native clients that require a CA in the trust bundle.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-002, FR-MCP-185 ac-UnknownCertificatePinRejected, TEST-MCP-233.</remarks>
    private static X509Certificate2 CreateFixtureAuthority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Federation fixture authority", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-2), now.AddMinutes(30));
    }

    /// <summary>Creates an ephemeral HTTPS and signing certificate for the owned loopback listener.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-002, TEST-MCP-233. The native lane supplies its issuing authority.
    /// 2026-12-15: FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit and TEST-MCP-237 reuse the owned listener certificate.
    /// 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix permits export for the owned gateway subprocess only.</remarks>
    /// <param name="issuer">Optional disposable issuing authority.</param>
    /// <param name="exportable">Whether the generated fixture certificate must also be loaded by an owned subprocess.</param>
    internal static X509Certificate2 CreateCertificate(X509Certificate2? issuer = null, bool exportable = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Federation enrollment fixture", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        var now = DateTimeOffset.UtcNow;
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection
        {
            new Oid("1.3.6.1.5.5.7.3.1"),
        }, true));
        using var issued = issuer is null ? request.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(20))
            : request.Create(issuer, now.AddMinutes(-1), now.AddMinutes(20), RandomNumberGenerator.GetBytes(16));
        using var signed = issuer is null ? null : issued.CopyWithPrivateKey(key);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var pfx = (signed ?? issued).Export(X509ContentType.Pkcs12, password);
        try
        {
            var storage = OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
            if (exportable)
                storage |= X509KeyStorageFlags.Exportable;
            return X509CertificateLoader.LoadPkcs12(pfx, password, storage);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    /// <summary>Accepts only the exact certificate of this test's loopback Kestrel listener.</summary>
    private static HttpClient CreateClient(Uri address, X509Certificate2 certificate)
    {
        var expected = certificate.GetCertHash(HashAlgorithmName.SHA256);
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        handler.ServerCertificateCustomValidationCallback = (message, offered, _, errors) =>
            message.RequestUri?.IsLoopback == true && offered is not null &&
            (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) == 0 &&
            CryptographicOperations.FixedTimeEquals(expected, offered.GetCertHash(HashAlgorithmName.SHA256));
        return new HttpClient(handler) { BaseAddress = address };
    }

    /// <summary>Obtains a real short-lived client-credentials token without returning it to test output.</summary>
    private static async Task<string> IssueAsync(HttpClient client, string scope, string secret, CancellationToken cancellationToken,
        Guid? publicationRequest = null, string clientId = ClientId, Guid? project = null)
    {
        using var response = await RequestGrantAsync(client, scope, secret, cancellationToken, publicationRequest, clientId, project);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    /// <summary>Sends an ordinary client-credentials request so fault tests can check its status without logging secrets.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    private static async Task<HttpResponseMessage> RequestGrantAsync(HttpClient client, string scope, string secret,
        CancellationToken cancellationToken, Guid? publicationRequest = null, string clientId = ClientId, Guid? project = null)
    {
        var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["scope"] = scope };
        if (publicationRequest is { } requestId)
            form[FederationUploadTokenRequestValidator.Parameter] = FederationUploadTokenRequestValidator.Binding(project ?? Atlas, requestId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "connect/token") { Content = new FormUrlEncodedContent(form) };
        request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + secret)));
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>Sends an enrollment using the canonical node API contract.</summary>
    private static async Task<HttpResponseMessage> EnrollAsync(
        HttpClient client, string token, FederationHubEnrollmentRequest enrollment, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "qbrainai/federation/enroll")
        {
            Content = JsonContent.Create(enrollment, FederationEnrollmentJsonContext.Default.FederationHubEnrollmentRequest),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>Checks the status and typed error while withholding all foreign project details.</summary>
    private static async Task AssertDenialAsync(HttpClient client, string token, FederationHubEnrollmentRequest request,
        HttpStatusCode status, string code, CancellationToken cancellationToken)
    {
        using var response = await EnrollAsync(client, token, request, cancellationToken);
        Assert.Equal(status, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync(
            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken);
        Assert.NotNull(error);
        Assert.Equal(code, error.Code);
        Assert.Null(error.Details);
    }

    /// <summary>Disables the durable client and removes only its reference grants through Duende.</summary>
    private static async Task RevokeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        var client = await configuration.Clients.SingleAsync(row => row.ClientId == ClientId, cancellationToken);
        client.Enabled = false;
        await configuration.SaveChangesAsync(cancellationToken);
        await scope.ServiceProvider.GetRequiredService<IPersistedGrantStore>().RemoveAllAsync(new()
        {
            ClientId = ClientId,
            Type = IdentityServerConstants.PersistedGrantTypes.ReferenceToken,
        });
    }

    /// <summary>Owns distinct, uniquely named SQL Server configuration and grant databases for this case.</summary>
    private sealed class OwnedSqlServerDatabases : IAsyncDisposable
    {
        private readonly string _configuration = "QBrainFedPh5_Configuration_" + Guid.NewGuid().ToString("N");
        private readonly string _operational = "QBrainFedPh5_Operational_" + Guid.NewGuid().ToString("N");

        internal string ConfigurationConnection => Connection(_configuration);
        internal string OperationalConnection => Connection(_operational);

        /// <summary>Drops only the two databases created for this test.</summary>
        public async ValueTask DisposeAsync()
        {
            await using var connection = new SqlConnection(Connection("master"));
            await connection.OpenAsync();
            foreach (var database in new[] { _configuration, _operational })
            {
                await using var command = connection.CreateCommand();
                command.CommandText = $"DROP DATABASE IF EXISTS [{database}]";
                await command.ExecuteNonQueryAsync();
            }
        }

        /// <summary>Uses the owning test lane's SQL Server, without pooling prepared databases.</summary>
        private static string Connection(string database) => new SqlConnectionStringBuilder(SqlServerTestConnection.Server)
        {
            InitialCatalog = database,
            Pooling = false,
        }.ConnectionString;
    }
}

/// <summary>Exercises an audit-only outage without stopping the enrolled Atlas worker or hub.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-002/003, TEST-MCP-234 ac-RealHostAcceptanceMatrix and
/// TEST-MCP-232 ac-AuditReachesHub. The persisted origin event must reach the real hub exactly once.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8AuditPathPartitionTests
{
    /// <summary>Verifies independent path availability and eventual delivery of the exact pending event.</summary>
    [Fact]
    public Task WorkerRetainsAndDeliversAuditWhileOtherPathsRemainAvailable() =>
        FederationHubIdentityBindingTests.RunEnrollmentWithControlProviderAsync("OfflineAudit", "sqlite",
            offlinePath: "/qbrainai/federation/audit");
}

/// <summary>Exercises a token issuance outage against a real Atlas worker and scoped hub grants.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-002/003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.
/// Existing control, history and audit grants retain their scope while the issuer cannot issue new grants.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8IdentityPathPartitionTests
{
    /// <summary>Verifies issuance refusal, still-authorized reads and recovery of the exact pending event.</summary>
    [Fact]
    public Task WorkerRecoversAfterIdentityIssuanceReturns() =>
        FederationHubIdentityBindingTests.RunEnrollmentWithControlProviderAsync("OfflineAudit", "sqlite",
            offlinePath: "/connect/token");
}

/// <summary>Exercises independent control-path interruption and exact request recovery against a real hub.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-002/003, TEST-MCP-234 ac-RealHostAcceptanceMatrix and
/// TEST-MCP-227 ac-PollReadDoesNotAcknowledge. A refused sync leaves desired work and published history unchanged.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8ControlPathPartitionTests
{
    /// <summary>Verifies that one recovered control request persists one receipt while other routes stay live.</summary>
    [Fact]
    public Task WorkerRecoversTheExactControlRequestAfterRouteRestoration() =>
        FederationHubIdentityBindingTests.RunEnrollmentWithControlProviderAsync("OfflineAudit", "sqlite",
            offlinePath: "/qbrainai/federation/control");
}

/// <summary>Exercises read-only identity diagnostics with real scoped node grants and a durable hub reservation.</summary>
/// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
public sealed class FederationHumanIdDiagnosticsBindingTests
{
    /// <summary>Verifies the local adapters create and replay one reservation through the authenticated hub.</summary>
    /// <remarks>2026-12-17: FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009/010 and TEST-MCP-230/231.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task ProjectAdaptersUsePinnedReservationHub() =>
        FederationHubIdentityBindingTests.RunEnrollmentWithControlProviderAsync("ConcurrentReservation", "sqlite",
            verifyReservationAdapters: true);

    /// <summary>Reads an empty slot and each node's outcome without changing the reservation or either project head.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public Task ReadsExactReservationStateWithoutWriting() =>
        FederationHubIdentityBindingTests.RunEnrollmentWithControlProviderAsync("ConcurrentReservation", "sqlite",
            verifyReservationDiagnostics: true);
}
