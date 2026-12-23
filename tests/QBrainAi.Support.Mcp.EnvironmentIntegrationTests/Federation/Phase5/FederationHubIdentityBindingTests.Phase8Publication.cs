using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dolt.Services.Remotesapi.V1Alpha1;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5.FederationPinnedCloneBindingTests;
using FirstShare = QBrainAi.Support.Mcp.Tests.Federation.Phase8.FederationThreePeerAcceptanceContract;
using DeliveryTrace = QBrainAi.Support.Mcp.Tests.Federation.Phase8.FirstShareDeliveryTraceContract;
using GatewayReport = QBrainAi.Support.Mcp.Tests.Federation.Phase8.GatewayReportRecoveryContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Runs the native three-writer workload with an authenticated hub and its own public ref.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence and
    /// ac-ConcurrentPublishPreservesBothHistories, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    /// TR-MCP-FEDERATION-005/013, TEST-MCP-226/234. Each request resolves a separate staged catalog.
    /// 2026-12-21: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. Add the fault gate only for the owned first-share cases.</remarks>
    internal static async Task<T> WithPhase8PublicationHubAsync<T>(Guid project, string baseline, string publicConnection,
        string uploadConnection, DirectoryInfo directory, Func<Phase8PublicationHub, Task<T>> workload,
        CancellationToken token, char primary = 'A', bool automaticMerges = false, bool retainReviews = false,
        bool restartWorkerAtReport = false, Func<Task>? restartDoltAtReport = null,
        bool restartApplicationAtReport = false, bool restartGatewayAtReport = false, bool restartIssuerAtReport = false,
        bool restartControlAtReport = false, bool restartAuditAtReport = false,
        bool? interruptFirstShareAfterAcceptance = null,
        (Guid Request, bool AfterAcceptance)? interruptContinuation = null, bool supersedeGatewayReport = false)
    {
        const string branch = "main";
        var scopeName = $"fed.project.{project:D}.publish";
        var enrollmentScope = $"fed.project.{project:D}.enroll";
        var controlScope = $"fed.project.{project:D}.control";
        var readScope = $"fed.project.{project:D}.read";
        var auditScope = $"fed.project.{project:D}.audit";
        using var authority = CreateFixtureAuthority();
        using var certificate = CreateCertificate(authority, exportable: restartGatewayAtReport || restartIssuerAtReport);
        await using var native = await NativeCandidateUpload.StartAsync(directory.CreateSubdirectory("pinned-clone"),
            publicConnection, publicConnection, certificate, authority, token);
        var automaticRoot = automaticMerges || retainReviews ? directory.CreateSubdirectory("automatic-merge-uploads").FullName : null;
        await using var automatic = automaticRoot is null ? null : await NativeBackendFixture.StartAsync(
            FederationOrdinaryRecoveryBindingTests.ReadPinnedBackend(), automaticRoot, native.Origin, token);
        using var inspection = automaticRoot is null ? null :
            new LocalProjectDoltFixture(directory.CreateSubdirectory("automatic-merge-inspection").FullName);
        if (inspection is not null)
            await inspection.PrepareAsync(token);
        var writers = "ABH".Select(label => new Phase8Writer(label, Guid.NewGuid(),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))).ToArray();
        var primaryWriter = Assert.Single(writers, writer => writer.Label == primary);
        var firstShareGate = interruptFirstShareAfterAcceptance is { } afterAcceptance
            ? new Phase8FirstShareGate(project, primaryWriter.Request, afterAcceptance)
            : interruptContinuation is { } continuation
                ? new Phase8FirstShareGate(project, continuation.Request, continuation.AfterAcceptance)
                : null;
        await using var databases = new OwnedSqlServerDatabases();
        using var reportControlStore = restartControlAtReport
            ? new LocalProjectDoltFixture(directory.CreateSubdirectory("report-control-store").FullName)
            : null;
        if (reportControlStore is not null)
            await reportControlStore.StartEmptyAsync(token);
        await using var control = await Phase5ControlDatabaseFixture.CreateAsync(
            restartControlAtReport ? "dolt" : "sqlite", directory, reportControlStore?.ProjectConnection ?? publicConnection, token);
        using var reportAuditStore = restartAuditAtReport
            ? new LocalProjectDoltFixture(directory.CreateSubdirectory("report-audit-store").FullName)
            : null;
        var auditStoreProvider = reportAuditStore is null ? null : await StartAuditStoreAsync(reportAuditStore, token);
        var runtime = new McpDatabaseRuntimeOptions(control.Provider, new(false, null, null, null, null, null, null));
        await FederationHubControlDbContext.EnsureReadyAsync(runtime, token);
        var enrollments = new FederationHubEnrollmentStore(control.Provider, TimeProvider.System);
        var options = new FederationOptions
        {
            Enabled = true,
            Role = FederationRole.Hub,
            HubGatewayOrigin = native.Origin.GetLeftPart(UriPartial.Authority),
            HubMemberships = writers.Select(writer => new FederationHubMembershipOptions
            {
                ProjectId = project, NodeId = writer.Node, OwnerSubjectId = writer.Owner,
                SchemaVersion = FederationProjectRoute.SeedRecoverySchema,
            }).ToList(),
            HubPublicRepositories = [new()
            {
                ProjectId = project, ConnectionName = "phase8_public", WireRepositoryPath = "atlas/public",
                PrivateRemoteGrpcOrigin = native.Grpc, PrivateRemoteObjectOrigin = native.Objects,
                PrivateRemoteCredentialName = "pinned-reader",
            }],
            HubUploadRepositories = [new()
            {
                ProjectId = project, NodeId = primaryWriter.Node, RequestId = primaryWriter.Request, ConnectionName = "phase8_upload",
                WireRepositoryPath = "atlas/upload", PrivateRemoteGrpcOrigin = native.Grpc, PrivateRemoteObjectOrigin = native.Objects,
                PrivateRemoteCredentialName = "pinned-reader", UploadArchiveDirectory = native.Archive,
            }],
        };
        if (retainReviews)
        {
            var ingress = Assert.Single(options.HubUploadRepositories);
            ingress.NodeId = Assert.Single(writers, writer => writer.Label == 'B').Node;
            options.HubReviewIngressRepositories.Add(ingress);
            options.HubUploadRepositories.Clear();
        }
        var configValues = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ConnectionStrings:phase8_public"] = publicConnection,
            ["ConnectionStrings:phase8_upload"] = uploadConnection,
            ["Mcp:Federation:BackendCredentials:pinned-reader"] = native.Credential,
        };
        if (automatic is not null && inspection is not null)
        {
            options.HubRecoveryRepositories.Add(new()
            {
                ProjectId = project, WireRepositoryPath = "atlas/recovery", ArchiveRoot = automaticRoot!,
                PrivateRemoteGrpcOrigin = automatic.Grpc, PrivateRemoteObjectOrigin = automatic.Objects,
                PrivateRemoteCredentialName = "automatic-merge", InspectionConnectionName = "phase8_merge_inspection",
            });
            configValues.Add("Mcp:Federation:BackendCredentials:automatic-merge", automatic.Credential);
            configValues.Add("ConnectionStrings:phase8_merge_inspection", inspection.ProjectConnection);
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(configValues).Build();
        var repositories = new FederationHubPublicRepositories(options, configuration, runtime);
        await repositories.ProvisionMembershipsAsync(enrollments, token);
        var target = await enrollments.ReadOrInitializeTargetAsync(project, branch, baseline, token);


        var identity = new IdentityServerOptions
        {
            FederationClients = writers.Select(writer => new FederationIdentityClientOptions
            {
                NodeId = writer.Node, OwnerSubjectId = writer.Owner,
                AllowedScopes = restartDoltAtReport is null && !restartApplicationAtReport && !restartGatewayAtReport && !restartIssuerAtReport && !restartControlAtReport && !restartAuditAtReport
                    ? [scopeName, enrollmentScope, controlScope, readScope]
                    : [scopeName, enrollmentScope, controlScope, readScope, auditScope],
                SecretHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(writer.Secret))),
            }).ToList(),
        };
        var stores = new FederationIdentityStores(identity, options, databases.ConfigurationConnection, databases.OperationalConnection);
        var address = native.Origin.GetLeftPart(UriPartial.Authority);
        options.HubGatewayOrigin = address;
        var publicationStages = new ConcurrentQueue<(string Stage, int HttpStatus, int? GrpcStatus)>();
        var retainHeldReport = restartDoltAtReport is not null || restartApplicationAtReport || restartGatewayAtReport || restartIssuerAtReport || restartControlAtReport || restartAuditAtReport;
        await using var issuerProcess = restartIssuerAtReport ? CreateReportIssuer() : null;
        using var issuerForwarder = issuerProcess is null ? null : CreateClient(issuerProcess.Listener, certificate);


        // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Move issuance alone to the
        // owned process while hub restart and receiver refresh continue to use the original origin.
        Phase8GatewayProcess CreateReportIssuer()
        {
            var root = directory.CreateSubdirectory("issuer-report").FullName;
            var input = new Phase8GatewayProcess.Input(root, NativeCandidateUpload.ReserveLoopbackPort(),
                certificate.Export(X509ContentType.Pkcs12), options, configValues,
                databases.ConfigurationConnection, databases.OperationalConnection, control.Provider.ConnectionString,
                Path.Combine(directory.FullName, "public-gates"), IssuerOnly: true);
            return new(input, origin => CreateClient(origin, certificate));
        }
        var reportGate = restartWorkerAtReport || retainHeldReport
            ? new Phase8ReportRestartGate(passHeldRequest: retainHeldReport && !supersedeGatewayReport)
            : null;
        await using var host = await StartHostAsync(configuration);
        using var client = CreateClient(new Uri(address), certificate);
        var subscriptions = new List<Phase8Subscription>();
        foreach (var writer in writers)
        {
            var node = "fed.node." + writer.Node;
            Assert.False(await enrollments.HasBranchMembershipAsync(project, branch, writer.Node, writer.Owner, token));
            var reference = await IssueAsync(client, enrollmentScope, writer.Secret, token, clientId: node);
            var request = new FederationHubEnrollmentRequest(Guid.NewGuid(), project, writer.Node, writer.Owner, branch,
                FederationProjectRoute.SeedRecoverySchema);
            using var response = await EnrollAsync(client, reference, request, token);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(new FederationHubEnrollmentResponse(1, request), await response.Content.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationHubEnrollmentResponse, token));
            Assert.True(await enrollments.HasBranchMembershipAsync(project, branch, writer.Node, writer.Owner, token));

            using var poll = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/control/poll")
            {
                Content = JsonContent.Create(new FederationSyncPollRequest(project, branch),
                    FederationSyncJsonContext.Default.FederationSyncPollRequest),
            };
            poll.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                await IssueAsync(client, controlScope, writer.Secret, token, clientId: node));
            using var polled = await client.SendAsync(poll, token);
            Assert.Equal(HttpStatusCode.OK, polled.StatusCode);
            var reply = Assert.IsType<FederationSyncPoll>(await polled.Content.ReadFromJsonAsync(
                FederationSyncJsonContext.Default.FederationSyncPoll, token));
            var work = Assert.Single(reply.Subscriptions);
            Assert.Equal((project, branch, baseline, 0L, target.HubEpoch),
                (work.ProjectId, work.Branch, work.PublishedHead, work.PublishedGeneration, reply.HubEpoch));
            Assert.Null(work.AcceptedHead);
            subscriptions.Add(new(request.RequestId, writer.Node, writer.Owner, work.PublishedHead, reply.HubEpoch));
        }
        var initialHostStopped = false;
        var links = new List<Phase8.Phase8HubLink>();
        var clone = new FederationInitialCloneService(host.Services.GetRequiredService<FederationBranchEditLeaseStore>());
        var readRemote = native.Remote with { Endpoint = new Uri(native.Origin, "atlas/public") };
        (FederationNativeCloneRemote Remote, Phase8GatewayProcess Process)? reportGateway = null;
        try
        {
            return await workload(new(client, enrollments, publicConnection, project, target, scopeName, readScope, writers,
                subscriptions, clone, readRemote, native.Remote, certificate.GetCertHashString(HashAlgorithmName.SHA256),
                control.Provider, WithRefreshedReaderAsync, DisconnectPeer, token, reportGate, restartDoltAtReport, restartApplicationAtReport,
                host.Services.GetService<FederationAuditLedger>(), () => reportGateway, issuerProcess, reportControlStore, reportAuditStore,
                directory, firstShareGate, automaticRoot, supersedeGatewayReport));
        }
        catch (Xunit.Sdk.XunitException) when (automaticMerges || retainReviews)
        {
            // 2026-12-21: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
            // Preserve the failing assertion and expose the last observed transport stage without logging request contents.
            TestContext.Current.TestOutputHelper?.WriteLine($"Hub publication stages: {ReadPublicationStages()}.");
            throw;
        }

        // Preserve completion order and report only fixed endpoint labels and status codes (TEST-MCP-228/233).
        string ReadPublicationStages() => string.Join(", ", publicationStages.TakeLast(48).Select(entry =>
            entry.GrpcStatus is { } grpc ? $"{entry.Stage}={entry.HttpStatus}/grpc:{grpc}" : $"{entry.Stage}={entry.HttpStatus}")
            .DefaultIfEmpty("no publication requests"));

        Phase8.Phase8HubLink DisconnectPeer()
        {
            var link = new Phase8.Phase8HubLink();
            links.Add(link);
            return link;
        }

        async Task WithRefreshedReaderAsync(string branch, Func<Task> receive)
        {
            publicationStages.Clear();
            await native.MirrorPublicHeadAsync(publicConnection, token, branch);
            var readOrigin = restartGatewayAtReport
                ? new UriBuilder(native.Origin) { Port = NativeCandidateUpload.ReserveLoopbackPort() }.Uri
                : native.Origin;
            // The disposable backend caches its first opened store. Reopen it against the mirrored public archive.
            if (!initialHostStopped)
            {
                await host.StopAsync(token);
                initialHostStopped = true;
            }

            await using var reader = await NativeBackendFixture.StartAsync(GetPinnedUploadInputs().Backend,
                Path.Combine(directory.FullName, "pinned-clone", "native-backend"), readOrigin, token);
            var readRoute = Assert.Single(options.HubPublicRepositories);
            readRoute.PrivateRemoteGrpcOrigin = reader.Grpc;
            readRoute.PrivateRemoteObjectOrigin = reader.Objects;
            readRoute.PrivateRemoteCredentialName = "phase8-convergence-reader";
            var refreshedConfiguration = new ConfigurationBuilder().AddConfiguration(configuration)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Mcp:Federation:BackendCredentials:phase8-convergence-reader"] = reader.Credential,
                }).Build();
            // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The report fault begins with
            // an accepted publication. Route issuance through the owned child at the receiving boundary.
            if (issuerProcess is not null)
                await issuerProcess.StartAsync(token);
            await using var receivingHost = await StartHostAsync(refreshedConfiguration, relayIssuer: issuerProcess is not null);
            var peerResources = new Stack<IAsyncDisposable>();
            try
            {
                foreach (var link in links)
                {
                    var peerOrigin = new UriBuilder(native.Origin) { Port = link.Port }.Uri;
                    var peerHost = await StartPeerGatewayAsync(peerOrigin, refreshedConfiguration, peerResources);
                    link.SetUpstream(new Uri(GetAddress(peerHost)).Port);
                }
                if (restartGatewayAtReport)
                    await ReceiveThroughOwnedGatewayAsync(readOrigin, refreshedConfiguration, receive);
                else
                    await receive();
            }
            catch (InvalidOperationException exception)
            {
                throw new InvalidOperationException($"Native reconciliation failed. Hub publication stages: {ReadPublicationStages()}.", exception);
            }
            finally
            {
                foreach (var link in links)
                    link.SetUpstream(0);
                while (peerResources.TryPop(out var resource))
                    await resource.DisposeAsync();
            }
        }

        // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Route actual receive/history calls to a
        // disposable process while the ordinary identity and control routes stay on their original listener.
        async Task ReceiveThroughOwnedGatewayAsync(Uri readOrigin, IConfiguration nativeConfiguration, Func<Task> receive)
        {
            var gatewayDirectory = directory.CreateSubdirectory("gateway-report").FullName;
            var gatewayOptions = Assert.IsType<FederationOptions>(
                JsonSerializer.Deserialize<FederationOptions>(JsonSerializer.Serialize(options)));
            gatewayOptions.HubGatewayOrigin = readOrigin.GetLeftPart(UriPartial.Authority);
            var keys = nativeConfiguration.AsEnumerable().ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
            var input = new Phase8GatewayProcess.Input(gatewayDirectory, readOrigin.Port,
                certificate.Export(X509ContentType.Pkcs12), gatewayOptions, keys, databases.ConfigurationConnection,
                databases.OperationalConnection, control.Provider.ConnectionString, Path.Combine(directory.FullName, "public-gates"));
            var files = GetPinnedUploadInputs();
            var ca = Path.Combine(gatewayDirectory, "ca.pem");
            var policy = Path.Combine(gatewayDirectory, "transport.json");
            await File.WriteAllTextAsync(ca, authority.ExportCertificatePem(), token);
            var pin = Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
            await WritePolicyAsync(policy, readOrigin, ca, pin, files.Helper, files.Pwsh, token);
            await using var gateway = new Phase8GatewayProcess(input, origin => CreateClient(origin, certificate));
            await gateway.StartAsync(token);
            reportGateway = (new FederationNativeCloneRemote(new Uri(readOrigin, "atlas/public"), files.Dolt, files.ClientSha, policy), gateway);
            try
            {
                await receive();
            }
            finally
            {
                reportGateway = null;
            }
        }

        // U06 (TEST-MCP-233) needs the same authority in backend-issued URLs, gateway admission and the peer policy.
        async Task<WebApplication> StartPeerGatewayAsync(Uri peerOrigin, IConfiguration sharedConfiguration,
            Stack<IAsyncDisposable> resources)
        {
            var publicArchive = Path.Combine(directory.FullName, "pinned-clone", "native-backend");
            var peerReader = await NativeBackendFixture.StartAsync(GetPinnedUploadInputs().Backend, publicArchive, peerOrigin, token);
            resources.Push(peerReader);
            var recovery = Assert.Single(options.HubRecoveryRepositories);
            var peerUploader = await NativeBackendFixture.StartAsync(FederationOrdinaryRecoveryBindingTests.ReadPinnedBackend(),
                recovery.ArchiveRoot, peerOrigin, token);
            resources.Push(peerUploader);
            var publicRoute = Assert.Single(options.HubPublicRepositories);
            var peerOptions = new FederationOptions
            {
                Enabled = options.Enabled,
                Role = options.Role,
                HubGatewayOrigin = peerOrigin.GetLeftPart(UriPartial.Authority),
                HubMemberships = options.HubMemberships,
                HubPublicRepositories = [new()
                {
                    ProjectId = publicRoute.ProjectId,
                    WireRepositoryPath = publicRoute.WireRepositoryPath,
                    ConnectionName = publicRoute.ConnectionName,
                    PrivateRemoteGrpcOrigin = peerReader.Grpc,
                    PrivateRemoteObjectOrigin = peerReader.Objects,
                    PrivateRemoteCredentialName = "phase8-peer-reader",
                }],
                HubRecoveryRepositories = [new()
                {
                    ProjectId = recovery.ProjectId,
                    WireRepositoryPath = recovery.WireRepositoryPath,
                    ArchiveRoot = recovery.ArchiveRoot,
                    InspectionConnectionName = recovery.InspectionConnectionName,
                    PrivateRemoteGrpcOrigin = peerUploader.Grpc,
                    PrivateRemoteObjectOrigin = peerUploader.Objects,
                    PrivateRemoteCredentialName = "phase8-peer-upload",
                }],
            };
            var peerConfiguration = new ConfigurationBuilder().AddConfiguration(sharedConfiguration)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Mcp:Federation:BackendCredentials:phase8-peer-reader"] = peerReader.Credential,
                    ["Mcp:Federation:BackendCredentials:phase8-peer-upload"] = peerUploader.Credential,
                }).Build();
            var peerHost = await StartHostAsync(peerConfiguration, peerOptions);
            resources.Push(peerHost);
            return peerHost;
        }

        async Task<WebApplication> StartHostAsync(IConfiguration nativeConfiguration, FederationOptions? peerOptions = null,
            bool relayIssuer = false)
        {
            var advertised = peerOptions ?? options;
            var port = peerOptions is null ? native.Origin.Port : 0;
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, port, endpoint =>
            {
                endpoint.Protocols = HttpProtocols.Http1AndHttp2;
                endpoint.UseHttps(certificate);
            }));
            builder.Services.AddGrpc();
            var identityBuilder = builder.Services.AddIdentityServer(issuer =>
            {
                issuer.IssuerUri = "https://federation-phase8.test";
                issuer.EmitStaticAudienceClaim = true;
                issuer.KeyManagement.Enabled = false;
            }).AddSigningCredential(certificate);
            stores.AddTo(identityBuilder);
            builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(advertised));
            builder.Services.AddSingleton(repositories);
            builder.Services.AddSingleton(enrollments);
            builder.Services.AddSingleton(_ => new FederationNativeRemoteCatalog(advertised, nativeConfiguration));
            builder.Services.AddSingleton<FederationHubCandidateValidator>();
            builder.Services.AddSingleton<FederationHubRecovery>();
            builder.Services.AddSingleton<ISessionLogSanitizer, SessionLogSanitizer>();
            builder.Services.AddOptions<SessionLogSanitizationOptions>();
            builder.Services.AddScoped<FederationReferenceTokenAdmission>();
            builder.Services.AddSingleton(services => new FederationBranchEditLeaseStore(
                services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, Path.Combine(directory.FullName, "public-gates")));

            if (retainReviews)
            {
                var receiptFile = Path.Combine(directory.FullName, "protected-review.db");
                builder.Services.AddDbContext<QBrainAi.Support.Mcp.Storage.McpDbContext>(
                    options => options.UseSqlite($"Data Source={receiptFile};Pooling=False"));
                builder.Services.AddSingleton(services => new FederationHubReviewReceiptStore(
                    services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
                    Path.Combine(directory.FullName, "protected-review-retention")));
            }

            if (retainHeldReport)
            {
                var auditFile = Path.Combine(directory.FullName, "report-restart-audit.db");
                builder.Services.AddDbContext<QBrainAi.Support.Mcp.Storage.McpDbContext>(
                    options => ConfigureRestartAuditStore(options, auditFile, auditStoreProvider));
                builder.Services.AddSingleton<FederationAuditLedger>();
                builder.Services.AddSingleton(TimeProvider.System);
            }

            var application = builder.Build();
            try
            {
                if (retainReviews || automaticMerges)
                {
                    application.Use(async (context, next) =>
                    {
                        var path = context.Request.Path.Value;
                        var stage = path switch
                        {
                            "/qbrainai/federation/publication/prepare" => "prepare",
                            "/qbrainai/federation/publication/accept" => "accept",
                            "/connect/token" => "identity",
                            "/dolt.services.remotesapi.v1alpha1.ChunkStoreService/GetRepoMetadata" => "native-metadata",
                            "/dolt.services.remotesapi.v1alpha1.ChunkStoreService/Root" => "native-root",
                            "/dolt.services.remotesapi.v1alpha1.ChunkStoreService/HasChunks" => "native-chunks",
                            "/dolt.services.remotesapi.v1alpha1.ChunkStoreService/GetUploadLocations" => "native-upload-locations",
                            "/dolt.services.remotesapi.v1alpha1.ChunkStoreService/Commit" => "native-commit",
                            _ when path?.StartsWith(FederationNativeRemoteCatalog.ObjectPathPrefix, StringComparison.Ordinal) == true
                                && context.Request.Method is "PUT" or "POST" => "native-object-write",
                            _ => null,
                        };
                        if (stage is null)
                        {
                            await next(context);
                            return;
                        }

                        context.Response.OnCompleted(() =>
                        {
                            var trailers = context.Features.Get<IHttpResponseTrailersFeature>()?.Trailers;
                            var status = trailers is not null && trailers.TryGetValue("grpc-status", out var trailer)
                                ? trailer.ToString() : context.Response.Headers["grpc-status"].ToString();
                            int? grpcStatus = int.TryParse(status, out var code) && code is >= 0 and <= 16 ? code : null;
                            publicationStages.Enqueue((stage, context.Response.StatusCode, grpcStatus));
                            return Task.CompletedTask;
                        });
                        await next(context);
                    });
                }

                if (firstShareGate is not null)
                    application.Use(firstShareGate.InvokeAsync);

                if (reportGate is not null)
                    application.Use(async (context, next) =>
                    {
                        if (!await reportGate.TryHoldAsync(context))
                            await next(context);
                    });

                if (relayIssuer && issuerProcess is not null)
                {
                    application.Use(async (context, next) =>
                    {
                        if (Phase8GatewayProcess.IsIssuerPath(context.Request.Path))
                            await issuerProcess.ForwardAsync(context, issuerForwarder!);
                        else
                            await next(context);
                    });
                }
                application.UseIdentityServer();
                FederationEnrollmentEndpoint.Map(application);
                FederationNativeRemoteGateway.Map(application);
                FederationSyncEndpoint.Map(application);
                FederationPublicationEndpoint.Map(application);
                if (retainReviews)
                    FederationReviewRetentionEndpoint.Map(application);
                if (retainHeldReport)
                    FederationAuditEndpoint.Map(application);
                if (retainReviews || retainHeldReport)
                {
                    await using var scope = application.Services.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<QBrainAi.Support.Mcp.Storage.McpDbContext>()
                        .Database.EnsureCreatedAsync(token);
                }
                await stores.InitializeAsync(application.Services, token);
                await application.StartAsync(token);
                return application;
            }
            catch
            {
                await application.DisposeAsync();
                throw;
            }
        }
    }

    /// <summary>Holds report traffic at the observed report boundary for the selected component fault.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix. The actual authorized
    /// report endpoint handles both the replacement and the delayed old report after the test releases the gate.</remarks>
    internal sealed class Phase8ReportRestartGate(bool passHeldRequest)
    {
        private readonly TaskCompletionSource<FederationSyncCommand> _firstReport = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _held;

        /// <summary>Returns the first held command with its real worker epoch, request and observed generation.</summary>
        internal Task<FederationSyncCommand> FirstReport => _firstReport.Task;

        /// <summary>Closes reports only for the duration of the receiver's first worker process.</summary>
        internal void Hold() => Interlocked.Exchange(ref _held, 1);

        /// <summary>Allows replacement and delayed report requests through the regular endpoint.</summary>
        internal void Release()
        {
            Interlocked.Exchange(ref _held, 0);
            _released.TrySetResult();
        }

        /// <summary>Records the exact request the ordinary worker tried to send before returning a temporary outage.</summary>
        internal async Task<bool> TryHoldAsync(HttpContext context)
        {
            if (Volatile.Read(ref _held) == 0 || context.Request.Path != "/qbrainai/federation/control/report")
                return false;

            if (passHeldRequest)
                context.Request.EnableBuffering();

            var command = Assert.IsType<FederationSyncCommand>(await context.Request.ReadFromJsonAsync(
                FederationSyncJsonContext.Default.FederationSyncCommand, context.RequestAborted));
            _firstReport.TrySetResult(command);
            if (passHeldRequest)
            {
                context.Request.Body.Position = 0;
                await _released.Task.WaitAsync(context.RequestAborted);
                return false;
            }

            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return true;
        }
    }

    /// <summary>Interrupts one disposable fixture request at the selected first-share acceptance boundary.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
    /// Holds the response while the test reads the private and public refs, then lets the ordinary worker retry.</remarks>
    internal sealed class Phase8FirstShareGate(Guid project, Guid request, bool afterAcceptance)
    {
        private const string PublicationPath = "/qbrainai/federation/publication/";
        private readonly TaskCompletionSource<FederationPreparedPublication> _prepared = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<FederationPublicationRequest> _interrupted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<FederationHubPublicationReceipt> _retried = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _claimed;

        /// <summary>Returns the real first prepare response, including the private wire selector.</summary>
        internal Task<FederationPreparedPublication> Prepared => _prepared.Task;

        /// <summary>Identifies the fault that interrupts acceptance before any public effect.</summary>
        /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
        internal bool InterruptsBeforeAcceptance => !afterAcceptance;

        /// <summary>Identifies the one fixture request whose delivery this gate interrupts.</summary>
        /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
        internal bool Targets(Guid requestId) => request == requestId;

        /// <summary>Returns the first bound acceptance request after it reaches the chosen boundary.</summary>
        internal Task<FederationPublicationRequest> Interrupted => _interrupted.Task;

        /// <summary>Returns the receipt sent on the worker's recovery request.</summary>
        internal Task<FederationHubPublicationReceipt> Retried => _retried.Task;

        /// <summary>Releases the held response and permits ordinary retry.</summary>
        internal void Release() => _release.TrySetResult();

        /// <summary>Buffers only the disposable fixture's publication responses to observe or drop them.</summary>
        internal async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            var path = context.Request.Path.Value;
            if (path is not (PublicationPath + "prepare" or PublicationPath + "accept" or PublicationPath + "status"))
            {
                await next(context);
                return;
            }

            var cancellation = context.RequestAborted;
            FederationPublicationRequest? interrupted = null;
            if (path == PublicationPath + "accept")
            {
                context.Request.EnableBuffering();
                var command = await context.Request.ReadFromJsonAsync(
                    FederationPublicationJsonContext.Default.FederationPublicationRequest, cancellation);
                context.Request.Body.Position = 0;
                if (command is not null && Matches(command.ProjectId, command.RequestId, command.Branch) &&
                    Interlocked.CompareExchange(ref _claimed, 1, 0) == 0)
                {
                    interrupted = command;
                    if (!afterAcceptance)
                    {
                        await DropAsync(context, command);
                        return;
                    }
                }
            }

            if (interrupted is null && Volatile.Read(ref _claimed) != 0)
                await _release.Task.WaitAsync(cancellation);

            var response = context.Response.Body;
            using var buffer = new MemoryStream();
            context.Response.Body = buffer;
            try
            {
                await next(context);
            }
            finally
            {
                context.Response.Body = response;
            }

            if (context.Response.StatusCode == StatusCodes.Status200OK)
            {
                var receipt = await ObserveResponseAsync(path, buffer, cancellation);
                if (interrupted is not null && receipt?.RequestId == request)
                {
                    await DropAsync(context, interrupted);
                    return;
                }

                if (_release.Task.IsCompleted && receipt?.RequestId == request)
                    _retried.TrySetResult(receipt);
            }

            buffer.Position = 0;
            await buffer.CopyToAsync(response, cancellation);
        }

        /// <summary>Matches the one request created for the fixture's feature branch.</summary>
        private bool Matches(Guid actualProject, Guid actualRequest, string branch) =>
            actualProject == project && actualRequest == request && branch == "feature/search";

        /// <summary>Reads only typed, value-free publication evidence from the fixture response.</summary>
        private async Task<FederationHubPublicationReceipt?> ObserveResponseAsync(string path, Stream body,
            CancellationToken cancellation)
        {
            body.Position = 0;
            if (path == PublicationPath + "prepare")
            {
                var prepared = await JsonSerializer.DeserializeAsync(body,
                    FederationPublicationJsonContext.Default.FederationPreparedPublication, cancellation);
                if (prepared is null || !Matches(prepared.Command.ProjectId, prepared.Command.RequestId, prepared.Command.Branch))
                    return null;
                if (prepared.WirePath is not null)
                    _prepared.TrySetResult(prepared);
                return prepared.Receipt;
            }

            if (path == PublicationPath + "status")
            {
                var status = await JsonSerializer.DeserializeAsync(body,
                    FederationPublicationJsonContext.Default.FederationPublicationLookupResult, cancellation);
                return status is not null && Matches(status.ProjectId, status.RequestId, status.Branch) ? status.Receipt : null;
            }

            return await JsonSerializer.DeserializeAsync(body,
                FederationPublicationJsonContext.Default.FederationHubPublicationReceipt, cancellation);
        }

        /// <summary>Signals the observed boundary and closes its connection without delivering a reply.</summary>
        private async Task DropAsync(HttpContext context, FederationPublicationRequest command)
        {
            _interrupted.TrySetResult(command);
            await _release.Task.WaitAsync(context.RequestAborted);
            context.Abort();
        }
    }

    /// <summary>Submits a candidate as its assigned node and checks the durable public ref independently.</summary>
    internal sealed class Phase8PublicationHub(HttpClient client, FederationHubEnrollmentStore enrollments,
        string publicConnection, Guid project, FederationHubPublishedTarget target, string publishScope, string readScope,
        Phase8Writer[] writers, IReadOnlyList<Phase8Subscription> subscriptions, FederationInitialCloneService clone,
        FederationNativeCloneRemote remote, FederationNativeCloneRemote writeRemote, string certificatePin,
        McpDatabaseProviderOptions controlProvider, Func<string, Func<Task>, Task> refreshReader,
        Func<Phase8.Phase8HubLink> disconnectPeer, CancellationToken token, Phase8ReportRestartGate? reportGate,
        Func<Task>? restartDoltAtReport, bool restartApplicationAtReport, FederationAuditLedger? auditLedger,
        Func<(FederationNativeCloneRemote Remote, Phase8GatewayProcess Process)?> currentReportGateway,
        Phase8GatewayProcess? reportIssuer, LocalProjectDoltFixture? reportControlStore,
        LocalProjectDoltFixture? reportAuditStore, DirectoryInfo directory, Phase8FirstShareGate? firstShareGate,
        string? automaticRoot, bool supersedeGatewayReport)
    {
        /// <summary>Gets enrollment and initial polling evidence for the three isolated writers.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-176 ac-DifferentHostPathsSameProject,
        /// TR-MCP-FEDERATION-003 and TEST-MCP-224.</remarks>
        internal IReadOnlyList<Phase8Subscription> Subscriptions => subscriptions;

        /// <summary>Creates a disconnected link unique to one test peer and bound to this disposable gateway.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174 ac-NodeWorksWithHubUnavailable and TEST-MCP-222.</remarks>
        internal Phase8.Phase8HubLink DisconnectPeer() => disconnectPeer();

        /// <summary>Runs one test peer on either its isolated link or the hub's own local gateway.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174 ac-HubUsesSameLocalExecution and TEST-MCP-222.</remarks>
        internal async Task<T> WithPartitionPeerAsync<T>(FederationProjectRoute route, string connection, Phase8.Phase8HubLink? link,
            Func<FederationLocalExecutionBindingTests.Phase8PartitionPeer, Task<T>> work)
        {
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            var endpoint = writeRemote;
            if (link is not null)
            {
                var address = new UriBuilder(remote.Endpoint) { Port = link.Port }.Uri;
                var originalPolicy = Assert.IsType<string>(remote.TransportPolicyPath);
                var policy = Assert.IsType<JsonObject>(JsonNode.Parse(await File.ReadAllTextAsync(originalPolicy, token)));
                policy["gatewayOrigin"] = address.GetLeftPart(UriPartial.Authority);
                var policyPath = Path.Combine(Path.GetDirectoryName(originalPolicy)!, $"peer-{writer.Label}-transport.json");
                await File.WriteAllTextAsync(policyPath, policy.ToJsonString(), token);
                endpoint = remote with { Endpoint = address, TransportPolicyPath = policyPath };
            }
            return await FederationLocalExecutionBindingTests.WithPhase8PartitionPeerAsync(route, connection, endpoint,
                certificatePin, writer.Secret, work);
        }

        /// <summary>Checks which exact head the hub exposed while both remote peers were offline.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174/175, TEST-MCP-222/223.</remarks>
        internal async Task AssertPublicHeadAsync(string branch, string expected) =>
            Assert.Equal(expected, await ReadHeadAsync(publicConnection, branch, token));

        /// <summary>Clones the public C0 over the authenticated native gateway and exports those received bytes.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-176 ac-DifferentHostPathsSameProject and
        /// ac-CloneRefusesNonemptyTarget, FR-MCP-185, TR-MCP-FEDERATION-003/012 and TEST-MCP-224/233.</remarks>
        internal async Task<Phase8ClonedBaseline> CloneBaselineAsync(FederationProjectRoute route, DirectoryInfo archive)
        {
            var writer = Assert.Single(writers, writer => writer.Node == route.NodeId && writer.Owner == route.OwnerSubjectId);
            Assert.Equal(project, route.ProjectId);
            var reference = await IssueAsync(client, readScope, writer.Secret, token, clientId: "fed.node." + writer.Node);
            await clone.CloneAsync(route, remote, _ => ValueTask.FromResult<string?>(reference), token);
            var head = await RunLocalDoltAsync(route.LocalPath, "sql", "-r", "csv", "-q", "SELECT DOLT_HASHOF('HEAD')");
            var actual = Assert.Single(head.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1));
            Assert.Equal(target.Head, actual);

            // The source is now nonempty. An attempted second clone must preserve its verified HEAD.
            var refusal = await RefuseNonemptyCloneAsync(route);
            Assert.Equal(head, await RunLocalDoltAsync(route.LocalPath, "sql", "-r", "csv", "-q", "SELECT DOLT_HASHOF('HEAD')"));

            await RunLocalDoltAsync(route.LocalPath, "remote", "add", "phase8-sql-peer", new Uri(archive.FullName).AbsoluteUri);
            await RunLocalDoltAsync(route.LocalPath, "push", "phase8-sql-peer", route.Branch);
            return new(route.NodeId, route.CreatorTag, route.LocalPath, actual, refusal);
        }

        /// <summary>Checks that a nonempty local target is rejected before requesting remote authorization.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-176 ac-CloneRefusesNonemptyTarget, TEST-MCP-224.</remarks>
        internal async Task<string> RefuseNonemptyCloneAsync(FederationProjectRoute route)
        {
            var failure = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                clone.CloneAsync(route, remote, _ => throw new InvalidOperationException("A rejected target must not request a grant."), token));
            Assert.Equal("target_not_empty", failure.Code);
            return failure.Code;
        }

        /// <summary>Runs the already verified native CLI inside one owned clone.</summary>
        private async Task<string> RunLocalDoltAsync(string workingDirectory, params string[] arguments)
        {
            await using var process = new FixtureProcess(remote.ExecutablePath, workingDirectory, arguments);
            process.Input.Close();
            var output = await process.ReadOutputAsync(token);
            var code = await process.WaitAsync(token);
            Assert.True(code == 0, $"The pinned native clone witness exited {code} ({await process.DiagnosticAsync() ?? "unclassified"}).");
            return output;
        }

        /// <summary>Identifies the exact request slot for the designated author's commit.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-VersionCommitTriggersSync,
        /// TR-MCP-FEDERATION-002 and TEST-MCP-223.</remarks>
        internal Guid PublicationRequest(char author) => Assert.Single(writers, writer => writer.Label == author).Request;

        /// <summary>Subscribes a second peer to the public feature using its own authenticated enrollment.</summary>
        /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge, FR-MCP-177, TR-MCP-FEDERATION-004.</remarks>
        internal async Task SubscribeFeatureAsync(FederationProjectRoute route)
        {
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            Assert.Equal(project, route.ProjectId);
            var grant = await IssueAsync(client, $"fed.project.{project:D}.enroll", writer.Secret, token,
                clientId: "fed.node." + writer.Node);
            var request = new FederationHubEnrollmentRequest(Guid.NewGuid(), project, writer.Node, writer.Owner,
                route.Branch, route.SchemaVersion);
            using var response = await EnrollAsync(client, grant, request, token);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(new FederationHubEnrollmentResponse(1, request), await response.Content.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationHubEnrollmentResponse, token));
        }

        /// <summary>Waits for ordinary continuation and independently checks the receipt, ref and timeout state.</summary>
        /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge, FR-MCP-177, TR-MCP-FEDERATION-004.
        /// 2026-12-22: Observe the intent and public and peer refs before stopping a timed-out feature worker.</remarks>
        internal async Task<FederationHubPublicationReceipt> PublishContinuationAsync(FederationProjectRoute route,
            string connection, Guid requestId, string candidate, string previousHead, long nextGeneration,
            (string Expected, Func<CancellationToken, Task<string[]>> Read)? mainReadback = null)
        {
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            var request = new FederationPublicationRequest(project, route.Branch, requestId, candidate, previousHead, target.HubEpoch);
            Assert.Null(await enrollments.ReadPublicationReceiptAsync(writer.Node, request, token));
            var trace = new FirstShareTrace(requestId);
            using var listener = mainReadback.HasValue ? FederationNodePublicationTransport.DeliveryDiagnostics.Subscribe(trace) : null;
            DeliveryTrace.ContinuationWitness? witness = null;
            try
            {
                await refreshReader(route.Branch, () => FederationLocalExecutionBindingTests.VerifyPhase8PublicationWorkerAsync(
                    route, connection, writeRemote, certificatePin, writer.Secret, new(route.Scope, candidate, requestId, writer.Owner),
                    recordFailure: mainReadback.HasValue ? ReadFailureAsync : null,
                    workerVerified: mainReadback.HasValue ? () => trace.Add(DeliveryTrace.Stage.WorkerAcknowledged) : null,
                    workerStopping: mainReadback.HasValue ? () => trace.Add(DeliveryTrace.Stage.FixtureStopsWorker) : null));
            }
            catch when (mainReadback is { } readback && witness is not null)
            {
                DeliveryTrace.AssertContinuationWitness(witness with { Entries = trace.ReadEntries() },
                    requestId, previousHead, candidate, readback.Expected, witness.ReceiptId);
                throw;
            }
            finally
            {
                if (mainReadback.HasValue)
                    TestContext.Current.TestOutputHelper?.WriteLine("Continuation delivery " + JsonSerializer.Serialize(new
                    {
                        requestId,
                        stages = trace.ReadEntries().Select(entry => new { entry.Sequence, stage = entry.Stage.ToString() }).ToArray(),
                        witness,
                    }));
            }

            var receipt = Assert.IsType<FederationHubPublicationReceipt>(
                await enrollments.ReadPublicationReceiptAsync(writer.Node, request, token));
            ValidateReceipt(receipt);
            await AssertPublicHeadAsync(route.Branch, candidate);
            return receipt;

            async Task ReadFailureAsync(FederationLocalExecutionBindingTests.Phase8PublicationFailure node,
                CancellationToken cancellation)
            {
                var durable = await enrollments.ReadPublicationReceiptAsync(writer.Node, request, cancellation);
                if (durable is not null)
                    ValidateReceipt(durable);
                await using var database = new MySqlConnection(publicConnection);
                await database.OpenAsync(cancellation);
                await using var query = database.CreateCommand();
                query.CommandText = "SELECT hash FROM dolt_branches WHERE name = @name";
                query.Parameters.AddWithValue("@name", route.Branch);
                var feature = (string?)await query.ExecuteScalarAsync(cancellation);
                var mains = await mainReadback!.Value.Read(cancellation);
                Assert.Equal(node.LocalMainHead, mains[1]);
                trace.Add(DeliveryTrace.Stage.FailureSnapshot);
                witness = new(node.Pending, node.Acknowledged, node.LocalHead, mains, feature, durable?.ReceiptId, []);
            }

            void ValidateReceipt(FederationHubPublicationReceipt observed)
            {
                Assert.Equal((requestId, target.HubEpoch, candidate, nextGeneration),
                    (observed.RequestId, observed.HubEpoch, observed.PublishedHead, observed.PublishedGeneration));
                Assert.NotEqual(Guid.Empty, observed.ReceiptId);
            }
        }

        /// <summary>Exercises the enrolled feature writer's real worker at the two acceptance interruptions.</summary>
        /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
        internal async Task<(FederationHubPublicationReceipt Receipt, DeliveryTrace.ContinuationRecoveryState Interrupted,
            DeliveryTrace.ContinuationRecoveryState Recovered)> PublishInterruptedContinuationAsync(
            FederationProjectRoute route, string connection, Guid requestId, string candidate, string previousHead,
            long nextGeneration, Func<CancellationToken, Task<string[]>> readMains)
        {
            var gate = Assert.IsType<Phase8FirstShareGate>(firstShareGate);
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            var request = new FederationPublicationRequest(project, route.Branch, requestId, candidate, previousHead, target.HubEpoch);
            var intent = new FederationPublicationIntent(route.Scope, candidate, requestId, writer.Owner);
            DeliveryTrace.ContinuationRecoveryState? interrupted = null;
            DeliveryTrace.ContinuationRecoveryState? recovered = null;
            Assert.Null(await enrollments.ReadPublicationReceiptAsync(writer.Node, request, token));

            await refreshReader(route.Branch, () => FederationLocalExecutionBindingTests.VerifyPhase8PublicationWorkerAsync(
                route, connection, writeRemote, certificatePin, writer.Secret, intent,
                observeInterruption: ObserveInterruptionAsync,
                recordRecovery: async (state, cancellation) =>
                    recovered = await ReadStateAsync(state, stagingHead: null, cancellation)));

            var finalReceipt = Assert.IsType<FederationHubPublicationReceipt>(
                await enrollments.ReadPublicationReceiptAsync(writer.Node, request, token));
            Assert.True(gate.Retried.IsCompletedSuccessfully, "The resumed worker received no retry receipt.");
            Assert.Equal(finalReceipt, await gate.Retried);
            return (finalReceipt, Assert.IsType<DeliveryTrace.ContinuationRecoveryState>(interrupted),
                Assert.IsType<DeliveryTrace.ContinuationRecoveryState>(recovered));

            async Task ObserveInterruptionAsync(Func<CancellationToken, Task<FederationLocalExecutionBindingTests.Phase8PublicationFailure>> readNode)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(60));
                var cancellation = deadline.Token;
                try
                {
                    Assert.Equal(request, await gate.Interrupted.WaitAsync(cancellation));
                    var prepared = await gate.Prepared.WaitAsync(cancellation);
                    Assert.Equal(request, prepared.Command);
                    Assert.Equal(request, await enrollments.ReadPreparedPublicationAsync(
                        writer.Node, project, route.Branch, requestId, candidate, cancellation));
                    var slot = $"recovery-{requestId:N}";
                    Assert.Equal($"atlas/{slot}", prepared.WirePath);
                    var archive = Path.Combine(Assert.IsType<string>(automaticRoot), slot);
                    var witness = directory.CreateSubdirectory("continuation-upload-witness").FullName;
                    await RunLocalDoltAsync(witness, "clone", new Uri(archive).AbsoluteUri, "candidate");
                    var csv = await RunLocalDoltAsync(Path.Combine(witness, "candidate"),
                        "sql", "-r", "csv", "-q", "SELECT DOLT_HASHOF('HEAD') AS head");
                    using var rows = new StringReader(csv);
                    Assert.Equal("head", rows.ReadLine());
                    var staging = Assert.IsType<string>(rows.ReadLine());
                    Assert.Null(rows.ReadLine());
                    interrupted = await ReadStateAsync(await readNode(cancellation), staging, cancellation);
                }
                finally
                {
                    gate.Release();
                }
            }

            async Task<DeliveryTrace.ContinuationRecoveryState> ReadStateAsync(
                FederationLocalExecutionBindingTests.Phase8PublicationFailure state, string? stagingHead,
                CancellationToken cancellation)
            {
                var receipt = await enrollments.ReadPublicationReceiptAsync(writer.Node, request, cancellation);
                if (receipt is not null)
                    Assert.Equal((requestId, target.HubEpoch, candidate, nextGeneration),
                        (receipt.RequestId, receipt.HubEpoch, receipt.PublishedHead, receipt.PublishedGeneration));
                await using var database = new MySqlConnection(publicConnection);
                await database.OpenAsync(cancellation);
                await using var query = database.CreateCommand();
                query.CommandText = "SELECT hash FROM dolt_branches WHERE name = @name";
                query.Parameters.AddWithValue("@name", route.Branch);
                var feature = Assert.IsType<string>(await query.ExecuteScalarAsync(cancellation));
                var mains = await readMains(cancellation);
                Assert.Equal(state.LocalMainHead, mains[1]);
                await using var control = FederationHubControlDbContext.Open(controlProvider);
                var count = await control.Set<FederationHubPublication>().AsNoTracking()
                    .CountAsync(row => row.NodeId == writer.Node && row.Generation != null, cancellation);
                return new(requestId, state.LocalHead, stagingHead, feature, mains, receipt?.ReceiptId, count,
                    state.Pending, state.Acknowledged);
            }
        }

        /// <summary>Checks that a project publish grant cannot prepare an exact feature without branch permission.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177 / TR-MCP-FEDERATION-004 /
        /// TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. Reads the hub's durable request state after refusal.</remarks>
        internal async Task AssertUnsharedFeatureDeniedAsync(FederationProjectRoute route, Guid requestId, string candidate)
        {
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            Assert.Equal(project, route.ProjectId);
            Assert.True(await enrollments.HasBranchMembershipAsync(project, "main", writer.Node, writer.Owner, token));
            Assert.False(await enrollments.HasBranchMembershipAsync(project, route.Branch, writer.Node, writer.Owner, token));

            using var prepare = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/publication/prepare")
            {
                Content = JsonContent.Create(new FederationPublicationProposal(project, route.Branch, requestId, candidate),
                    FederationPublicationJsonContext.Default.FederationPublicationProposal),
            };
            prepare.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                await IssueAsync(client, publishScope, writer.Secret, token, clientId: "fed.node." + writer.Node));
            using var response = await client.SendAsync(prepare, token);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var failure = Assert.IsType<FederationEnrollmentError>(await response.Content.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationEnrollmentError, token));
            Assert.Equal(("unauthorized_project", requestId, project, route.Branch),
                (failure.Code, failure.RequestId.GetValueOrDefault(), failure.ProjectId.GetValueOrDefault(), failure.Branch));
            Assert.Null(await enrollments.ReadPreparedPublicationAsync(writer.Node, project, route.Branch, requestId, candidate, token));
        }

        /// <summary>Runs the designated first publisher's node worker and reads its exact hub receipt independently.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart,
        /// FR-MCP-178, TR-MCP-FEDERATION-002/005 and TEST-MCP-223/226.</remarks>
        internal async Task<FederationHubPublicationReceipt> PublishFirstWithWorkerAsync(FederationProjectRoute route,
            string connection, string candidate, bool firstShare = false)
        {
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            var request = new FederationPublicationRequest(project, route.Branch, writer.Request, candidate, target.Head, target.HubEpoch);
            Assert.Null(await enrollments.ReadPublicationReceiptAsync(writer.Node, request, token));
            var intent = new FederationPublicationIntent(route.Scope, candidate, writer.Request, writer.Owner);
            if (!firstShare)
            {
                await FederationLocalExecutionBindingTests.VerifyPhase8PublicationWorkerAsync(route, connection, writeRemote,
                    certificatePin, writer.Secret, intent);
                return await ReadFirstPublicationAsync(route, intent);
            }

            var trace = new FirstShareTrace(intent.RequestId);
            using var listener = FederationNodePublicationTransport.DeliveryDiagnostics.Subscribe(trace);
            try
            {
                await FederationLocalExecutionBindingTests.VerifyPhase8PublicationWorkerAsync(route, connection, writeRemote,
                    certificatePin, writer.Secret, intent, firstShare: true, recordFailure: ReadFailureAsync,
                    workerVerified: () => trace.Add(DeliveryTrace.Stage.WorkerAcknowledged),
                    workerStopping: () => trace.Add(DeliveryTrace.Stage.FixtureStopsWorker));
                if (firstShareGate is { } gate && gate.Targets(intent.RequestId))
                    trace.AssertRecoveredAcceptance(gate.InterruptsBeforeAcceptance);
                return await ReadFirstPublicationAsync(route, intent);
            }
            finally
            {
                TestContext.Current.TestOutputHelper?.WriteLine("First-share delivery " + trace.Describe());
            }

            async Task ReadFailureAsync(FederationLocalExecutionBindingTests.Phase8PublicationFailure node,
                CancellationToken cancellation)
            {
                var receipt = await enrollments.ReadPublicationReceiptAsync(writer.Node, request, cancellation);
                await using var database = new MySqlConnection(publicConnection);
                await database.OpenAsync(cancellation);
                await using var query = database.CreateCommand();
                query.CommandText = "SELECT hash FROM dolt_branches WHERE name = @name";
                var branchName = query.Parameters.AddWithValue("@name", "main");
                var main = Assert.IsType<string>(await query.ExecuteScalarAsync(cancellation));
                branchName.Value = route.Branch;
                var feature = (string?)await query.ExecuteScalarAsync(cancellation);
                var origin = firstShareGate?.Interrupted.IsCompletedSuccessfully == true
                    ? DeliveryTrace.Origin.InjectedInterruption : DeliveryTrace.Origin.OrdinaryDelivery;
                trace.RecordFailure(node, origin, main, feature, receipt?.ReceiptId);
            }
        }

        /// <summary>Captures only the test request's ordered worker events and independent failure state.</summary>
        /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
        private sealed class FirstShareTrace(Guid requestId) : IObserver<KeyValuePair<string, object?>>
        {
            private readonly object _sync = new();
            private readonly List<DeliveryTrace.Entry> _entries = [];
            private DeliveryTrace.Witness? _failure;
            private string? _localMainHead;

            /// <inheritdoc />
            public void OnNext(KeyValuePair<string, object?> message)
            {
                if (message.Value is FederationNodePublicationTransport.DeliveryMilestone milestone &&
                    milestone.RequestId == requestId && Enum.TryParse<DeliveryTrace.Stage>(milestone.Stage.ToString(), out var stage))
                    Add(stage);
            }

            /// <inheritdoc />
            public void OnCompleted() { }

            /// <inheritdoc />
            public void OnError(Exception error) { }

            /// <summary>Records a confirmed stage in the order it was observed.</summary>
            internal void Add(DeliveryTrace.Stage stage)
            {
                lock (_sync)
                    _entries.Add(new(requestId, _entries.Count + 1, stage));
            }

            /// <summary>Records the independent state read immediately before fixture cleanup begins.</summary>
            internal void RecordFailure(FederationLocalExecutionBindingTests.Phase8PublicationFailure node,
                DeliveryTrace.Origin origin, string main, string? feature, Guid? receiptId)
            {
                lock (_sync)
                {
                    _entries.Add(new(requestId, _entries.Count + 1, DeliveryTrace.Stage.FailureSnapshot));
                    _failure = new(requestId, origin, node.Pending, node.Acknowledged, node.LocalHead, main, feature, receiptId, []);
                    _localMainHead = node.LocalMainHead;
                }
            }

            /// <summary>Applies the mock-proven recovery assertions to the recorded native stages.</summary>
            /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
            internal void AssertRecoveredAcceptance(bool interruptedBeforeAcceptance)
            {
                lock (_sync)
                {
                    if (interruptedBeforeAcceptance)
                        DeliveryTrace.AssertRecoveredAcceptance(requestId, _entries);
                    else
                        DeliveryTrace.AssertLostReplyRecovered(requestId, _entries);
                }
            }

            /// <summary>Copies the ordered milestones without holding the observer lock while asserting.</summary>
            /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
            internal DeliveryTrace.Entry[] ReadEntries()
            {
                lock (_sync)
                    return _entries.ToArray();
            }

            /// <summary>Formats credential-free evidence without inferring missing milestones.</summary>
            internal string Describe()
            {
                lock (_sync)
                    return JsonSerializer.Serialize(new
                    {
                        requestId,
                        stages = _entries.Select(entry => new { entry.Sequence, stage = entry.Stage.ToString() }).ToArray(),
                        failure = _failure is { } failure ? failure with { Entries = _entries.ToArray() } : null,
                        localMainHead = _localMainHead,
                    });
            }
        }

        /// <summary>Records the two native first-share snapshots and the receipt returned to the ordinary worker.</summary>
        /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
        internal async Task<(FederationHubPublicationReceipt Publication, FirstShare.FirstFeatureShareInterruptionReadback Evidence)>
            PublishFirstWithInterruptionAsync(FederationProjectRoute route, string connection, string candidate,
                Func<FederationHubPublicationReceipt?, int, Task<FirstShare.FirstFeatureShareReadback>> readRefs)
        {
            var gate = Assert.IsType<Phase8FirstShareGate>(firstShareGate);
            var worker = PublishFirstWithWorkerAsync(route, connection, candidate, firstShare: true);
            try
            {
                if (await Task.WhenAny(worker, gate.Interrupted).WaitAsync(token) == worker)
                {
                    await worker;
                    Assert.Fail("The ordinary worker finished without reaching the first-share interruption.");
                }

                var interrupted = await gate.Interrupted.WaitAsync(token);
                var prepared = await gate.Prepared.WaitAsync(token);
                Assert.Equal(interrupted, prepared.Command);
                Assert.Equal(interrupted, await enrollments.ReadPreparedPublicationAsync(route.NodeId, route.ProjectId,
                    route.Branch, interrupted.RequestId, candidate, token));
                var selector = Assert.IsType<string>(prepared.WirePath);
                var slot = $"recovery-{interrupted.RequestId:N}";
                Assert.Equal($"atlas/{slot}", selector);
                var archive = Path.Combine(Assert.IsType<string>(automaticRoot), slot);
                var witness = directory.CreateSubdirectory("first-share-upload-witness").FullName;
                await RunLocalDoltAsync(witness, "clone", new Uri(archive).AbsoluteUri, "candidate");
                var csv = await RunLocalDoltAsync(Path.Combine(witness, "candidate"),
                    "sql", "-r", "csv", "-q", "SELECT DOLT_HASHOF('HEAD') AS head");
                using var rows = new StringReader(csv);
                Assert.Equal("head", rows.ReadLine());
                var uploadedHead = Assert.IsType<string>(rows.ReadLine());
                Assert.Null(rows.ReadLine());

                var atInterruption = await ReadSnapshotAsync(interrupted);
                var pendingAtInterruption = await enrollments.HasFirstShareReservationAsync(route.NodeId, interrupted, token);
                gate.Release();
                var publication = await worker;
                Assert.True(gate.Retried.IsCompletedSuccessfully, "The ordinary worker received no retry receipt.");
                var retry = await gate.Retried;
                Assert.Equal(publication, retry);
                var afterRetry = await ReadSnapshotAsync(interrupted);
                var pendingAfterRetry = await enrollments.HasFirstShareReservationAsync(route.NodeId, interrupted, token);
                return (publication, new(prepared.Command.RequestId, prepared.Command.CandidateHead, selector, uploadedHead,
                    true, retry.RequestId, retry.ReceiptId, atInterruption, afterRetry, pendingAtInterruption, pendingAfterRetry));
            }
            finally
            {
                gate.Release();
                if (!worker.IsCompleted)
                    await worker;
            }

            async Task<FirstShare.FirstFeatureShareReadback> ReadSnapshotAsync(FederationPublicationRequest command)
            {
                var receipt = await enrollments.ReadPublicationReceiptAsync(route.NodeId, command, token);
                await using var db = FederationHubControlDbContext.Open(controlProvider);
                var count = await db.Set<FederationHubPublication>().AsNoTracking()
                    .CountAsync(row => row.NodeId == route.NodeId && row.Generation != null, token);
                return await readRefs(receipt, count);
            }
        }

        /// <summary>Validates the exact initial worker publication against the hub's durable receipt and public ref.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-VersionCommitTriggersSync and TEST-MCP-223.</remarks>
        internal async Task<FederationHubPublicationReceipt> ReadFirstPublicationAsync(FederationProjectRoute route,
            FederationPublicationIntent intent)
        {
            var request = new FederationPublicationRequest(project, route.Branch, intent.RequestId, intent.Head, target.Head, target.HubEpoch);
            var receipt = Assert.IsType<FederationHubPublicationReceipt>(
                await enrollments.ReadPublicationReceiptAsync(route.NodeId, request, token));
            Assert.Equal((intent.RequestId, intent.Head, target.HubEpoch, 1L),
                (receipt.RequestId, receipt.PublishedHead, receipt.HubEpoch, receipt.PublishedGeneration));
            await AssertPublicHeadAsync(route.Branch, intent.Head);
            return receipt;
        }

        /// <summary>Runs both receiving workers and verifies their exact acknowledgments in the hub's control database.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
        /// FR-MCP-179 ac-PollReadDoesNotAcknowledge, TR-MCP-FEDERATION-005/006 and TEST-MCP-226/227.</remarks>
        internal async Task<Phase8ReceivedGeneration[]> ReceiveConvergenceAsync(
            FederationHubPublicationReceipt receipt, params (FederationProjectRoute Route, string Connection)[] receivers)
        {
            var observations = new List<Phase8ReceivedGeneration>();
            var branch = Assert.Single(receivers.Select(receiver => receiver.Route.Branch).Distinct(StringComparer.Ordinal));
            await refreshReader(branch, async () =>
            {
                foreach (var (route, connection) in receivers)
                {
                    var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
                    var pending = Assert.Single((await enrollments.PollAsync(project, route.Branch, writer.Node, writer.Owner, token)).Subscriptions);
                    Assert.Equal((receipt.PublishedHead, receipt.PublishedGeneration), (pending.PublishedHead, pending.PublishedGeneration));
                    if (reportGate is not null && writer.Label == 'B')
                    {
                        observations.Add(await ReplaceReportingWorkerAsync(route, connection, receipt, writer, reportGate));
                        continue;
                    }

                    Phase8ReceivedGeneration? observation = null;
                    await FederationLocalExecutionBindingTests.VerifyPhase6IncomingOriginAsync(route, connection, remote,
                        certificatePin, writer.Secret, receipt.PublishedHead, async cancellation =>
                        {
                            await using var db = FederationHubControlDbContext.Open(controlProvider);
                            var row = await (from subscription in db.Set<FederationSyncSubscription>().AsNoTracking()
                                             join membership in db.Set<FederationHubMembership>() on subscription.MembershipKey equals membership.Key
                                             where membership.ProjectId == project.ToString("D") && membership.NodeId == writer.Node &&
                                                 membership.OwnerSubjectId == writer.Owner && subscription.Branch == route.Branch
                                             select subscription).SingleAsync(cancellation);
                            observation = new(writer.Node, row.HubEpoch, row.NodeAcceptedHead, row.NodeReportedGeneration, row.Outcome);
                            return observation == new Phase8ReceivedGeneration(writer.Node, receipt.HubEpoch.ToString("D"),
                                receipt.PublishedHead, receipt.PublishedGeneration, "accepted");
                        }, () => $"Last hub acknowledgment: {observation}");
                    Assert.Empty((await enrollments.PollAsync(project, route.Branch, writer.Node, writer.Owner, token)).Subscriptions);
                    observations.Add(Assert.IsType<Phase8ReceivedGeneration>(observation));
                }
            });
            return [.. observations];
        }

        /// <summary>Replaces the reporting worker, admits its new claim, and submits the old report through the real endpoint.</summary>
        /// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix and TEST-MCP-229
        /// ac-OldWorkerEpochCannotReportSuccess. Verifies the durable report store by exact subscription and request.</remarks>
        private async Task<Phase8ReceivedGeneration> ReplaceReportingWorkerAsync(FederationProjectRoute route, string connection,
            FederationHubPublicationReceipt publication, Phase8Writer writer, Phase8ReportRestartGate gate)
        {
            var publishedBy = Assert.Single(writers, item => item.Request == publication.RequestId);
            var publicationRequest = new FederationPublicationRequest(project, route.Branch, publication.RequestId,
                publication.PublishedHead, target.Head, publication.HubEpoch);
            var value = await ReadBackAsync(token);
            Assert.True(value.Reported < value.Desired);
            Assert.Empty(value.Receipts);
            var desired = value.Desired;
            FederationSyncCommand? prior = null;
            FederationSyncOperationReceipt? accepted = null;

            gate.Hold();
            try
            {
                if (currentReportGateway() is { } supersededGateway && supersedeGatewayReport)
                {
                    await FederationLocalExecutionBindingTests.VerifyPhase8WorkerProcessReportAsync(route, connection,
                        supersededGateway.Remote, certificatePin, writer.Secret, publication.PublishedHead, gate.FirstReport,
                        async localHead =>
                        {
                            Assert.Equal(publication.PublishedHead, localHead);
                            Assert.False(await ObserveHeldReportAsync(null, token));
                        }, VerifyReplacementAsync, client.BaseAddress);
                }
                else if (currentReportGateway() is { } gateway)
                {
                    await FederationLocalExecutionBindingTests.VerifyPhase6IncomingOriginAsync(route, connection,
                        gateway.Remote, certificatePin, writer.Secret, publication.PublishedHead,
                        cancellation => ObserveHeldReportAsync(null, cancellation),
                        () => $"Held report: {prior?.RequestId}, accepted: {accepted?.ReceiptId}", client.BaseAddress,
                        controlRequestTimeout: TimeSpan.FromMinutes(2));
                }
                else if (restartApplicationAtReport)
                {
                    await FederationLocalExecutionBindingTests.VerifyPhase8ApplicationProcessReportAsync(route, connection,
                        remote, certificatePin, writer.Secret, publication.PublishedHead, ObserveHeldReportAsync);
                }
                else if (restartDoltAtReport is null && reportIssuer is null && reportControlStore is null && reportAuditStore is null)
                {
                    await FederationLocalExecutionBindingTests.VerifyPhase8WorkerProcessReportAsync(route, connection,
                        remote, certificatePin, writer.Secret, publication.PublishedHead, gate.FirstReport,
                        ObserveStoppedAsync, VerifyReplacementAsync);
                }
                else
                {
                    await FederationLocalExecutionBindingTests.VerifyPhase6IncomingOriginAsync(route, connection,
                        remote, certificatePin, writer.Secret, publication.PublishedHead,
                        cancellation => ObserveHeldReportAsync(restartDoltAtReport, cancellation),
                        () => $"Held report: {prior?.RequestId}, accepted: {accepted?.ReceiptId}");
                }
            }
            finally
            {
                gate.Release();
            }

            var result = Assert.IsType<FederationSyncOperationReceipt>(accepted);
            return new Phase8ReceivedGeneration(writer.Node, result.HubEpoch.ToString("D"), result.AcceptedHead,
                Assert.IsType<long>(result.ObservedGeneration), result.Outcome);

            // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Hold the request across the selected process fault.
            async Task<bool> ObserveHeldReportAsync(Func<Task>? replaceComponent, CancellationToken cancellation)
            {
                if (prior is null)
                {
                    var held = await gate.FirstReport.WaitAsync(cancellation);
                    var pending = await ReadBackAsync(cancellation);
                    Assert.Equal((project, route.Branch, publication.HubEpoch), (held.ProjectId, held.Branch, held.HubEpoch));
                    Assert.Equal(((long?)pending.Worker, (long?)desired, publication.PublishedHead, "accepted"),
                        (held.WorkerEpoch, held.ObservedGeneration, held.AcceptedHead, held.Outcome));
                    Assert.Equal((value.Reported, desired), (pending.Reported, pending.Desired));
                    Assert.Empty(pending.Receipts);
                    var connections = new[] { connection, publicConnection };
                    var before = await ReadDoltRestartSnapshotsAsync(connections, cancellation);
                    Assert.All(before, snapshot => Assert.Equal(publication.PublishedHead, snapshot.State.Head));
                    Assert.False(before[0].State.Dirty);
                    var component = currentReportGateway() is not null ? "gateway" :
                        reportIssuer is not null ? "IdentityServer" : reportControlStore is not null ? "control-store" :
                        reportAuditStore is not null ? "audit-store" : restartApplicationAtReport ? "application" : "Dolt";
                    var payload = JsonSerializer.Serialize(new { kind = component + "-report-witness" });
                    var auditRecord = new FederationAuditRecord(writer.Node, Guid.NewGuid(), project, "Todo", "T1", 10001,
                        DateTimeOffset.FromUnixTimeSeconds(1_787_664_000), writer.Owner, "updated", 1,
                        FederationAuditRecord.HashPayload(payload), payload);
                    var grant = await IssueAsync(client, $"fed.project.{project:D}.audit", writer.Secret, cancellation,
                        clientId: "fed.node." + writer.Node);
                    var transport = new FederationAuditHttpTransport(client, (_, _) => ValueTask.FromResult(grant),
                        () => true, publication.HubEpoch);
                    var auditReceipt = await transport.DeliverAsync(auditRecord, cancellation);

                    if (currentReportGateway() is { } isolated)
                    {
                        var historyGrant = await IssueAsync(client, readScope, writer.Secret, cancellation,
                            clientId: "fed.node." + writer.Node);
                        // 2026-12-22: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Observe a separate pending peer during the gateway outage.
                        var peer = Assert.Single(writers, candidate => candidate.Label == 'H');
                        var controlGrant = await IssueAsync(client, $"fed.project.{project:D}.control", peer.Secret,
                            cancellation, clientId: "fed.node." + peer.Node);
                        var witness = await enrollments.PollAsync(project, route.Branch, peer.Node, peer.Owner, cancellation);
                        var peerPending = Assert.Single(witness.Subscriptions);
                        Assert.Equal((publication.PublishedHead, desired), (peerPending.PublishedHead, peerPending.PublishedGeneration));
                        await isolated.Process.RestartAsync(NativeHeaders(historyGrant), async () =>
                        {
                            await VerifyUnaffectedPathsAsync(controlGrant, witness, independentPeer: peer.Node);
                            TestContext.Current.TestOutputHelper?.WriteLine(
                                $"While the gateway was down and the report was pending, peer {peer.Node} polled " +
                                $"head {peerPending.PublishedHead}, epoch {witness.HubEpoch}, generation {peerPending.PublishedGeneration}, " +
                                "and the independent audit path retained the exact record.");
                        }, cancellation);
                        var peerAfter = await enrollments.PollAsync(project, route.Branch, peer.Node, peer.Owner, cancellation);
                        GatewayReport.AssertPendingPeer(writer.Node, peer.Node, witness.HubEpoch, peerPending, peerAfter);
                    }
                    else if (reportIssuer is not null)
                    {
                        var clientId = "fed.node." + writer.Node;
                        var controlGrant = await IssueAsync(client, $"fed.project.{project:D}.control", writer.Secret,
                            cancellation, clientId: clientId);
                        var historyGrant = await IssueAsync(client, readScope, writer.Secret, cancellation, clientId: clientId);
                        await reportIssuer.RestartIssuerAsync(
                            () => IssueAsync(client, readScope, writer.Secret, cancellation, clientId: clientId),
                            async () =>
                            {
                                using var denied = await RequestGrantAsync(client, readScope, writer.Secret, cancellation, clientId: clientId);
                                Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.StatusCode);
                                await VerifyUnaffectedPathsAsync(controlGrant);
                                using var channel = GrpcChannel.ForAddress(client.BaseAddress!, new GrpcChannelOptions { HttpClient = client });
                                var history = new ChunkStoreService.ChunkStoreServiceClient(channel);
                                using var root = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
                                    NativeHeaders(historyGrant), cancellationToken: cancellation);
                                Assert.NotEmpty((await root.ResponseAsync).RootHash);
                                TestContext.Current.TestOutputHelper?.WriteLine(
                                    "Identity issuance returned 503 while control, native history and audit remained available and the exact report was pending.");
                            }, cancellation);
                    }
                    else if (reportControlStore is not null)
                    {
                        var peer = Assert.Single(writers, candidate => candidate.Label == 'H');
                        var controlGrant = await IssueAsync(client, $"fed.project.{project:D}.control", peer.Secret,
                            cancellation, clientId: "fed.node." + peer.Node);
                        var peerBefore = await enrollments.PollAsync(project, route.Branch, peer.Node, peer.Owner, cancellation);
                        Assert.Equal(held.HubEpoch, peerBefore.HubEpoch);
                        var peerPending = Assert.Single(peerBefore.Subscriptions);
                        Assert.Equal((publication.PublishedHead, desired), (peerPending.PublishedHead, peerPending.PublishedGeneration));
                        await VerifyUnaffectedPathsAsync(controlGrant, peerBefore);
                        var processes = await reportControlStore.RestartOnOriginalPortAsync(cancellation, async () =>
                        {
                            using var poll = CreateReportWitnessPoll(controlGrant);
                            using var denied = await client.SendAsync(poll, cancellation);
                            Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.StatusCode);
                            var historyGrant = await IssueAsync(client, readScope, writer.Secret, cancellation,
                                clientId: "fed.node." + writer.Node);
                            using var channel = GrpcChannel.ForAddress(client.BaseAddress!, new GrpcChannelOptions { HttpClient = client });
                            var history = new ChunkStoreService.ChunkStoreServiceClient(channel);
                            using var root = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
                                NativeHeaders(historyGrant), cancellationToken: cancellation);
                            var refusal = await Assert.ThrowsAsync<Grpc.Core.RpcException>(async () => await root.ResponseAsync);
                            Assert.Equal(Grpc.Core.StatusCode.Unavailable, refusal.StatusCode);

                            var inventory = new FederationAuditInventoryRequest(project, held.HubEpoch,
                                [FederationAuditRecordKey.FromRecord(auditRecord)]);
                            using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/audit/inventory")
                            {
                                Content = JsonContent.Create(inventory, FederationAuditJsonContext.Default.FederationAuditInventoryRequest),
                            };
                            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant);
                            using var deniedInventory = await client.SendAsync(request, cancellation);
                            Assert.Equal(HttpStatusCode.ServiceUnavailable, deniedInventory.StatusCode);
                            Assert.Equal(before, await ReadDoltRestartSnapshotsAsync(connections, cancellation));
                            var retainedLedger = Assert.IsType<FederationAuditLedger>(auditLedger);
                            var retainedRecords = await retainedLedger.ReadAsync(project, writer.Node, cancellation);
                            Assert.Equal(auditRecord, Assert.Single(retainedRecords, item => item.RecordId == auditRecord.RecordId));
                            TestContext.Current.TestOutputHelper?.WriteLine(
                                "Control poll, native history and audit inventory refused while fresh identity issuance and the retained project and audit stores remained available.");
                        });
                        await VerifyUnaffectedPathsAsync(controlGrant, peerBefore);
                        var peerAfter = await enrollments.PollAsync(project, route.Branch, peer.Node, peer.Owner, cancellation);
                        Assert.Equal(peerBefore.HubEpoch, peerAfter.HubEpoch);
                        Assert.Equal(peerPending, Assert.Single(peerAfter.Subscriptions));
                        TestContext.Current.TestOutputHelper?.WriteLine(
                            $"Report control-store process {processes.OriginalPid} stopped at {processes.Stopped:s}; " +
                            $"replacement {processes.ReplacementPid} ready at {processes.Ready:s} on the original endpoint. " +
                            $"Peer {peer.Node} retained its epoch {peerAfter.HubEpoch} and exact subscription state.");
                    }
                    else if (reportAuditStore is not null)
                    {
                        var peer = Assert.Single(writers, candidate => candidate.Label == 'H');
                        var controlGrant = await IssueAsync(client, $"fed.project.{project:D}.control", peer.Secret,
                            cancellation, clientId: "fed.node." + peer.Node);
                        var witness = await enrollments.PollAsync(project, route.Branch, peer.Node, peer.Owner, cancellation);
                        Assert.Equal(held.HubEpoch, witness.HubEpoch);
                        var peerPending = Assert.Single(witness.Subscriptions);
                        Assert.Equal((publication.PublishedHead, desired), (peerPending.PublishedHead, peerPending.PublishedGeneration));
                        await VerifyUnaffectedPathsAsync(controlGrant, witness);
                        var retainedLedger = Assert.IsType<FederationAuditLedger>(auditLedger);
                        await VerifyAuditStoreRestartAsync(reportAuditStore, directory, transport, retainedLedger, auditRecord, async () =>
                        {
                            await VerifyUnaffectedPathsAsync(controlGrant, witness, verifyAudit: false);
                            await VerifyNativeHistoryAvailableAsync(client, readScope, writer.Secret, "fed.node." + writer.Node, cancellation);
                            Assert.Equal(before, await ReadDoltRestartSnapshotsAsync(connections, cancellation));
                        }, cancellation);
                        await VerifyUnaffectedPathsAsync(controlGrant, witness);
                    }
                    else
                    {
                        await (replaceComponent ?? throw new InvalidOperationException("Missing report fault callback."))();
                    }

                    // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The exact receipt is still outstanding
                    // while the affected component is down and the independent control and audit paths respond.
                    HttpRequestMessage CreateReportWitnessPoll(string controlGrant)
                    {
                        var poll = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/control/poll")
                        {
                            Content = JsonContent.Create(new FederationSyncPollRequest(project, route.Branch),
                                FederationSyncJsonContext.Default.FederationSyncPollRequest),
                        };
                        poll.Headers.Authorization = new AuthenticationHeaderValue("Bearer", controlGrant);
                        return poll;
                    }

                    async Task VerifyUnaffectedPathsAsync(string controlGrant, FederationSyncPoll? witness = null,
                        bool verifyAudit = true, string? independentPeer = null)
                    {
                        using var poll = CreateReportWitnessPoll(controlGrant);
                        using var response = await client.SendAsync(poll, cancellation);
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        var reply = Assert.IsType<FederationSyncPoll>(await response.Content.ReadFromJsonAsync(
                            FederationSyncJsonContext.Default.FederationSyncPoll, cancellation));
                        Assert.Equal(held.HubEpoch, reply.HubEpoch);
                        if (independentPeer is not null)
                            GatewayReport.AssertPendingPeer(writer.Node, independentPeer, held.HubEpoch,
                                Assert.Single(Assert.IsType<FederationSyncPoll>(witness).Subscriptions), reply);
                        else if (witness is not null)
                            Assert.Equal(Assert.Single(witness.Subscriptions), Assert.Single(reply.Subscriptions));
                        var outstanding = await ReadBackAsync(cancellation);
                        Assert.Equal((pending.Worker, pending.Reported), (outstanding.Worker, outstanding.Reported));
                        Assert.Empty(outstanding.Receipts);
                        if (verifyAudit)
                            Assert.Empty(await transport.RequestMissingAsync(project,
                                [FederationAuditRecordKey.FromRecord(auditRecord)], cancellation));
                    }

                    Assert.Equal(before, await ReadDoltRestartSnapshotsAsync(connections, cancellation));
                    var unchanged = await ReadBackAsync(cancellation);
                    Assert.Equal((pending.Worker, pending.Desired, pending.Reported, pending.Revision, pending.Head, pending.Outcome),
                        (unchanged.Worker, unchanged.Desired, unchanged.Reported, unchanged.Revision, unchanged.Head, unchanged.Outcome));
                    Assert.Empty(unchanged.Receipts);
                    Assert.Equal(publication, await enrollments.ReadPublicationReceiptAsync(publishedBy.Node, publicationRequest, cancellation));
                    var ledger = Assert.IsType<FederationAuditLedger>(auditLedger);
                    var records = await ledger.ReadAsync(project, writer.Node, cancellation);
                    Assert.Equal(auditRecord, Assert.Single(records, item => item.RecordId == auditRecord.RecordId));
                    Assert.Equal(auditReceipt, await transport.DeliverAsync(auditRecord, cancellation));
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Held exact report {held.RequestId} at worker epoch {held.WorkerEpoch} and hub epoch {held.HubEpoch}, " +
                        $"desired generation {desired}, publication receipt {publication.ReceiptId}, audit receipt {auditReceipt.RecordId}/{auditReceipt.PayloadHash}. " +
                        $"Exact receiver/public heads, working roots, ancestry, rows and refs preserved: {JsonSerializer.Serialize(before)}");
                    prior = held;
                    gate.Release();
                }

                var current = await ReadBackAsync(cancellation);
                if (current.Reported != desired)
                    return false;

                // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix and TEST-MCP-229
                // ac-OldWorkerEpochCannotReportSuccess. A real timeout may supersede the held claim.
                // Validate its refusal and the replacement receipt without replaying a completed effect.
                // 2026-12-22: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The gateway can also outlast the captured report claim.
                if ((currentReportGateway() is not null || reportIssuer is not null ||
                    reportControlStore is not null || reportAuditStore is not null) &&
                    current.Worker > prior.WorkerEpoch)
                {
                    Assert.True(currentReportGateway() is null,
                        $"The isolated current-claim fixture superseded worker epoch {prior.WorkerEpoch} with {current.Worker}.");
                    await VerifyReplacementAsync(cancellation);
                    return true;
                }

                var receipt = Assert.Single(current.Receipts);
                Assert.Equal((prior.RequestId, prior.HubEpoch, prior.WorkerEpoch, prior.ObservedGeneration, prior.AcceptedHead, prior.Outcome),
                    (receipt.RequestId, receipt.HubEpoch, (long?)receipt.WorkerEpoch, receipt.ObservedGeneration, receipt.AcceptedHead, receipt.Outcome));
                Assert.Equal((prior.WorkerEpoch, desired, publication.PublishedHead, "accepted"),
                    ((long?)current.Worker, current.Desired, current.Head, current.Outcome));
                Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
                using var response = await SendReportAsync(prior, cancellation);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var replay = await response.Content.ReadFromJsonAsync(FederationSyncJsonContext.Default.FederationSyncOperationReceipt, cancellation);
                GatewayReport.AssertCurrent(prior, receipt, replay);
                var final = await ReadBackAsync(cancellation);
                Assert.Equal((current.Worker, current.Desired, current.Reported, current.Revision, current.Head, current.Outcome),
                    (final.Worker, final.Desired, final.Reported, final.Revision, final.Head, final.Outcome));
                Assert.Equal(receipt, Assert.Single(final.Receipts));
                Assert.Equal(publication, await enrollments.ReadPublicationReceiptAsync(publishedBy.Node, publicationRequest, cancellation));
                await AssertPublicHeadAsync(route.Branch, publication.PublishedHead);
                accepted = receipt;
                if (currentReportGateway() is not null)
                    TestContext.Current.TestOutputHelper?.WriteLine("Gateway report claim outcome: current");
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"The ordinary worker sent the held report {receipt.RequestId} after {(currentReportGateway() is not null ? "gateway" : reportIssuer is not null ? "IdentityServer" : reportControlStore is not null ? "control-store" : reportAuditStore is not null ? "audit-store" : restartApplicationAtReport ? "application" : "Dolt")} replacement at worker epoch {receipt.WorkerEpoch}. " +
                    $"Replay returned the single durable report receipt {receipt.ReceiptId} without changing generation {desired}.");
                return true;
            }

            async Task ObserveStoppedAsync(string localHead)
            {
                prior = await gate.FirstReport.WaitAsync(token);
                var state = await ReadBackAsync(token);
                Assert.Equal((project, route.Branch, publication.HubEpoch), (prior.ProjectId, prior.Branch, prior.HubEpoch));
                Assert.Equal((state.Worker, (long?)desired, localHead, "accepted"),
                    (prior.WorkerEpoch, prior.ObservedGeneration, prior.AcceptedHead, prior.Outcome));
                Assert.Equal(publication.PublishedHead, localHead);
                Assert.NotEqual(Guid.Empty, prior.RequestId);
                Assert.Equal(value.Reported, state.Reported);
                Assert.Equal(value.Desired, state.Desired);
                Assert.Empty(state.Receipts);
                Assert.Equal(publication, await enrollments.ReadPublicationReceiptAsync(publishedBy.Node, publicationRequest, token));
                await AssertPublicHeadAsync(route.Branch, publication.PublishedHead);
                gate.Release();
            }

            async Task VerifyReplacementAsync(CancellationToken cancellation)
            {
                var oldReport = Assert.IsType<FederationSyncCommand>(prior);
                var oldWorker = Assert.IsType<long>(oldReport.WorkerEpoch);
                var current = await ReadBackAsync(cancellation);
                while (current.Worker <= oldWorker || current.Reported != desired)
                {
                    await Task.Delay(50, cancellation);
                    current = await ReadBackAsync(cancellation);
                }

                var currentReceipt = Assert.Single(current.Receipts);
                Assert.Equal(oldWorker + 1, current.Worker);
                Assert.Equal((desired, publication.PublishedHead, "accepted"), (current.Desired, current.Head, current.Outcome));
                Assert.Equal((publication.HubEpoch, current.Worker, (long?)desired, publication.PublishedHead, "accepted"),
                    (currentReceipt.HubEpoch, currentReceipt.WorkerEpoch, currentReceipt.ObservedGeneration,
                        currentReceipt.AcceptedHead, currentReceipt.Outcome));
                Assert.NotEqual(oldReport.RequestId, currentReceipt.RequestId);
                Assert.NotEqual(Guid.Empty, currentReceipt.ReceiptId);

                var gatewayReplaced = currentReportGateway() is not null;
                var beforeReplay = gatewayReplaced
                    ? await ReadDoltRestartSnapshotsAsync([connection, publicConnection], cancellation)
                    : null;
                using var response = await SendReportAsync(oldReport, cancellation);
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                var refusal = Assert.IsType<FederationEnrollmentError>(await response.Content.ReadFromJsonAsync(
                    FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellation));
                Assert.Equal("stale_worker_epoch", refusal.Code);
                var after = await ReadBackAsync(cancellation);
                Assert.Equal((current.Worker, current.Desired, current.Reported, current.Revision, current.Head, current.Outcome),
                    (after.Worker, after.Desired, after.Reported, after.Revision, after.Head, after.Outcome));
                Assert.Equal(currentReceipt, Assert.Single(after.Receipts));
                if (beforeReplay is not null)
                {
                    var afterReplay = await ReadDoltRestartSnapshotsAsync([connection, publicConnection], cancellation);
                    Assert.Equal(beforeReplay, afterReplay);
                    Assert.True(supersedeGatewayReport);
                    GatewayReport.AssertSuperseded(oldReport,
                        new(currentReceipt, current.Desired, current.Revision, JsonSerializer.Serialize(beforeReplay.Select(snapshot => snapshot.Refs))),
                        new(Assert.Single(after.Receipts), after.Desired, after.Revision, JsonSerializer.Serialize(afterReplay.Select(snapshot => snapshot.Refs))),
                        response.StatusCode, refusal.Code);
                }
                Assert.Equal(publication, await enrollments.ReadPublicationReceiptAsync(publishedBy.Node, publicationRequest, cancellation));
                await AssertPublicHeadAsync(route.Branch, publication.PublishedHead);
                Assert.Empty((await enrollments.PollAsync(project, route.Branch, writer.Node, writer.Owner, cancellation)).Subscriptions);
                accepted = currentReceipt;
                if (gatewayReplaced)
                    TestContext.Current.TestOutputHelper?.WriteLine("Gateway report claim outcome: superseded");
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"Worker report epoch {oldWorker} refused with 409 stale_worker_epoch after replacement claim {after.Worker}. " +
                    $"Old request {oldReport.RequestId}, replacement request {currentReceipt.RequestId}, unchanged report receipt {currentReceipt.ReceiptId}, " +
                    $"publication receipt {publication.ReceiptId}, hub epoch {currentReceipt.HubEpoch}, generation {desired}.");
            }

            async Task<HttpResponseMessage> SendReportAsync(FederationSyncCommand report, CancellationToken cancellation)
            {
                var grant = await IssueAsync(client, $"fed.project.{project:D}.control", writer.Secret,
                    cancellation, clientId: "fed.node." + writer.Node);
                using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/control/report")
                {
                    Content = JsonContent.Create(report, FederationSyncJsonContext.Default.FederationSyncCommand),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant);
                return await client.SendAsync(request, cancellation);
            }

            async Task<(long Worker, long Desired, long Reported, long Revision, string? Head, string? Outcome,
                FederationSyncOperationReceipt[] Receipts)> ReadBackAsync(CancellationToken cancellation)
            {
                await using var db = FederationHubControlDbContext.Open(controlProvider);
                var row = await (from subscription in db.Set<FederationSyncSubscription>().AsNoTracking()
                                 join membership in db.Set<FederationHubMembership>() on subscription.MembershipKey equals membership.Key
                                 where membership.ProjectId == project.ToString("D") && membership.NodeId == writer.Node &&
                                     membership.OwnerSubjectId == writer.Owner && subscription.Branch == route.Branch
                                 select subscription).SingleAsync(cancellation);
                var stored = await db.Set<FederationSyncOperation>().AsNoTracking()
                    .Where(operation => operation.SubscriptionKey == row.Key && !operation.IsClaim && operation.Outcome == "accepted")
                    .ToArrayAsync(cancellation);
                return (row.WorkerEpoch, row.DesiredGeneration, row.NodeReportedGeneration, row.Revision,
                    row.NodeAcceptedHead, row.Outcome, stored.Select(operation => new FederationSyncOperationReceipt(
                        Guid.Parse(operation.RequestId), Guid.Parse(operation.ReceiptId), Guid.Parse(operation.HubEpoch),
                        operation.WorkerEpoch, operation.Generation, operation.Head, operation.Outcome)).ToArray());
            }
        }

        /// <summary>Waits for the exact acknowledgment from a peer already running through its restored link.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-179 ac-PollReadDoesNotAcknowledge and TEST-MCP-227.</remarks>
        internal async Task<Phase8ReceivedGeneration> WaitForAcknowledgmentAsync(FederationProjectRoute route,
            FederationHubPublicationReceipt receipt)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            var expected = new Phase8ReceivedGeneration(route.NodeId, receipt.HubEpoch.ToString("D"),
                receipt.PublishedHead, receipt.PublishedGeneration, "accepted");
            await refreshReader(route.Branch, ObserveAsync);
            return expected;

            async Task ObserveAsync()
            {
                while (true)
                {
                    await using var db = FederationHubControlDbContext.Open(controlProvider);
                    var row = await (from subscription in db.Set<FederationSyncSubscription>().AsNoTracking()
                                     join membership in db.Set<FederationHubMembership>() on subscription.MembershipKey equals membership.Key
                                     where membership.ProjectId == project.ToString("D") && membership.NodeId == route.NodeId &&
                                           membership.OwnerSubjectId == route.OwnerSubjectId && subscription.Branch == route.Branch
                                     select subscription).SingleAsync(deadline.Token);
                    var actual = new Phase8ReceivedGeneration(route.NodeId, row.HubEpoch, row.NodeAcceptedHead,
                        row.NodeReportedGeneration, row.Outcome);
                    if (actual == expected)
                        return;
                    await Task.Delay(100, deadline.Token);
                }
            }
        }

        /// <summary>Lets the ordinary node worker fetch, merge, and publish a clean divergent head.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence and
        /// ac-ConcurrentPublishPreservesBothHistories, TR-MCP-FEDERATION-005 and TEST-MCP-226.
        /// The automatic upload backend admits the exact generated integration request.</remarks>
        internal Task<FederationHubPublicationReceipt> MergeAndPublishAsync(FederationProjectRoute route,
            string connection, string localHead, FederationHubPublicationReceipt preceding)
        {
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            return ObserveIntegrationAsync(route, localHead, preceding, readReceipt =>
                FederationLocalExecutionBindingTests.VerifyPhase8MergeWorkerAsync(
                    route, connection, remote, certificatePin, writer.Secret, readReceipt));
        }

        /// <summary>Restores one peer's connection and observes its existing worker recover and publish automatically.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174/178/179, TEST-MCP-222/226/227.</remarks>
        internal Task<FederationHubPublicationReceipt> RestorePeerAsync(FederationProjectRoute route, string localHead,
            FederationHubPublicationReceipt preceding, Phase8.Phase8HubLink link,
            FederationLocalExecutionBindingTests.Phase8PartitionPeer peer) =>
            ObserveIntegrationAsync(route, localHead, preceding, readReceipt =>
            {
                link.Restore();
                return peer.Merge(readReceipt);
            });

        /// <summary>Checks a worker-authored integration against its independently retained exact hub receipt.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence, TEST-MCP-226.</remarks>
        private async Task<FederationHubPublicationReceipt> ObserveIntegrationAsync(FederationProjectRoute route,
            string localHead, FederationHubPublicationReceipt preceding,
            Func<Func<CancellationToken, Task<FederationHubPublicationReceipt?>>, Task<FederationHubPublicationReceipt>> observe)
        {
            var requestId = FederationCommitTrailer.CreateIncoming(route.Scope, localHead, preceding.PublishedHead).RequestId;
            FederationHubPublicationReceipt? accepted = null;
            await refreshReader(route.Branch, async () =>
            {
                Assert.Null(await ReadReceiptAsync(token));
                accepted = await observe(ReadReceiptAsync);
            });
            var verified = Assert.IsType<FederationHubPublicationReceipt>(accepted);
            Assert.Equal((requestId, preceding.HubEpoch, preceding.PublishedGeneration + 1),
                (verified.RequestId, verified.HubEpoch, verified.PublishedGeneration));
            Assert.NotEqual(Guid.Empty, verified.ReceiptId);
            Assert.NotEqual(localHead, verified.PublishedHead);
            Assert.NotEqual(preceding.PublishedHead, verified.PublishedHead);
            Assert.Equal(verified.PublishedHead, await ReadHeadAsync(publicConnection, route.Branch, token));
            return verified;

            Task<FederationHubPublicationReceipt?> ReadReceiptAsync(CancellationToken cancellation) =>
                ReadWorkerReceiptAsync(route, requestId, preceding.PublishedHead, cancellation);
        }

        /// <summary>Waits for a retained conflict without changing the public head, then verifies the reviewed merge receipt.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-180 ac-SameCellConflictNeedsReview and
        /// ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
        internal async Task<(Guid ReviewId, Guid ArchiveReceiptId, FederationHubPublicationReceipt Publication)> ReviewAndPublishAsync(
            FederationProjectRoute route, string connection, string localHead, FederationHubPublicationReceipt preceding,
            (string Base, string Local, string Incoming) titles)
        {
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            var requestId = Guid.NewGuid();
            string? hubOutcome = null;
            (Guid ReviewId, Guid ArchiveReceiptId, FederationHubPublicationReceipt Publication) result = default;
            await refreshReader(route.Branch, async () =>
            {
                Assert.Null(await ReadReceiptAsync(token));
                result = await FederationLocalExecutionBindingTests.VerifyPhase8ReviewedMergeAsync(route, connection, remote,
                    certificatePin, writer.Secret, ReviewReportedAsync, () => hubOutcome ?? "no report",
                    target.Head, localHead, preceding.PublishedHead, titles, requestId, VerifyUnchangedAsync, ReadReceiptAsync);
            });
            var publication = Assert.IsType<FederationHubPublicationReceipt>(result.Publication);
            Assert.NotEqual(Guid.Empty, result.ReviewId);
            Assert.NotEqual(Guid.Empty, result.ArchiveReceiptId);
            Assert.Equal((requestId, preceding.HubEpoch, preceding.PublishedGeneration + 1),
                (publication.RequestId, publication.HubEpoch, publication.PublishedGeneration));
            Assert.Equal(publication.PublishedHead, await ReadHeadAsync(publicConnection, route.Branch, token));
            return (result.ReviewId, result.ArchiveReceiptId, publication);

            async Task<bool> ReviewReportedAsync(CancellationToken cancellation)
            {
                await using var db = FederationHubControlDbContext.Open(controlProvider);
                var record = await (from subscription in db.Set<FederationSyncSubscription>().AsNoTracking()
                                    join membership in db.Set<FederationHubMembership>() on subscription.MembershipKey equals membership.Key
                                    where membership.ProjectId == project.ToString("D") && membership.NodeId == writer.Node &&
                                        membership.OwnerSubjectId == writer.Owner && subscription.Branch == route.Branch
                                    select subscription).SingleAsync(cancellation);
                hubOutcome = record.Outcome;
                if (hubOutcome != "needs_review")
                    return false;

                Assert.Equal((preceding.HubEpoch.ToString("D"), preceding.PublishedHead, preceding.PublishedGeneration),
                    (record.HubEpoch, record.PublishedHead, record.PublishedGeneration));
                Assert.True(record.NodeReportedGeneration < preceding.PublishedGeneration);
                Assert.Null(record.NodeAcceptedHead);
                await VerifyUnchangedAsync(cancellation);
                return true;
            }

            async Task VerifyUnchangedAsync(CancellationToken cancellation)
            {
                Assert.Null(await ReadReceiptAsync(cancellation));
                Assert.Equal(preceding.PublishedHead, await ReadHeadAsync(publicConnection, route.Branch, cancellation));
            }

            Task<FederationHubPublicationReceipt?> ReadReceiptAsync(CancellationToken cancellation) =>
                ReadWorkerReceiptAsync(route, requestId, preceding.PublishedHead, cancellation);
        }

        /// <summary>Verifies the hub sees a waiting worktree, then witnesses the worker's exact post-commit merge.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
        internal async Task<(string DraftCommit, FederationHubPublicationReceipt Publication)> CommitAndMergeWaitingDraftAsync(
            FederationProjectRoute route, string connection, FederationHubPublicationReceipt preceding)
        {
            var writer = Assert.Single(writers, item => item.Node == route.NodeId && item.Owner == route.OwnerSubjectId);
            (string DraftCommit, FederationHubPublicationReceipt Publication) result = default;
            await refreshReader(route.Branch, async () =>
            {
                result = await FederationLocalExecutionBindingTests.VerifyPhase8DirtyDraftCommitAsync(route, connection, remote,
                    certificatePin, writer.Secret, target.Head, preceding.PublishedHead, DeferredAsync, ReadReceiptAsync);
            });
            var publication = Assert.IsType<FederationHubPublicationReceipt>(result.Publication);
            var draft = Assert.IsType<string>(result.DraftCommit);
            Assert.Equal((preceding.HubEpoch, preceding.PublishedGeneration + 1), (publication.HubEpoch, publication.PublishedGeneration));
            Assert.Equal(publication.PublishedHead, await ReadHeadAsync(publicConnection, route.Branch, token));
            return (draft, publication);

            async Task<bool> DeferredAsync(CancellationToken cancellation)
            {
                var poll = await enrollments.PollAsync(project, route.Branch, writer.Node, writer.Owner, cancellation);
                var pending = Assert.Single(poll.Subscriptions);
                if (pending.Outcome != "waiting_local_work")
                    return false;
                Assert.Equal((preceding.HubEpoch, preceding.PublishedHead, preceding.PublishedGeneration),
                    (poll.HubEpoch, pending.PublishedHead, pending.PublishedGeneration));
                Assert.Null(pending.AcceptedHead);
                Assert.Equal(preceding.PublishedHead, await ReadHeadAsync(publicConnection, route.Branch, cancellation));
                return true;
            }

            Task<FederationHubPublicationReceipt?> ReadReceiptAsync(string draftHead, CancellationToken cancellation)
            {
                var request = FederationCommitTrailer.CreateIncoming(route.Scope, draftHead, preceding.PublishedHead).RequestId;
                return ReadWorkerReceiptAsync(route, request, preceding.PublishedHead, cancellation);
            }
        }

        /// <summary>Reads an ordinary worker's exact durable publication by scope, request and preceding head.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178/180, TR-MCP-FEDERATION-005/007 and TEST-MCP-226/228.</remarks>
        private async Task<FederationHubPublicationReceipt?> ReadWorkerReceiptAsync(
            FederationProjectRoute route, Guid requestId, string precedingHead, CancellationToken cancellation)
        {
            await using var db = FederationHubControlDbContext.Open(controlProvider);
            var row = await (from publication in db.Set<FederationHubPublication>().AsNoTracking()
                             join branch in db.Set<FederationHubPublishedBranch>() on publication.BranchKey equals branch.Key
                             where branch.ProjectId == project.ToString("D") && branch.Branch == route.Branch &&
                                 publication.NodeId == route.NodeId && publication.RequestId == requestId.ToString("D") &&
                                 publication.ExpectedHead == precedingHead && publication.Generation != null
                             select publication).SingleOrDefaultAsync(cancellation);
            return row?.Generation is { } generation
                ? new(requestId, Guid.Parse(row.HubEpoch), row.CandidateHead, generation, Guid.Parse(row.ReceiptId))
                : null;
        }

        /// <summary>Rejects the stale public expectation before creating a receipt or moving the ref.</summary>
        internal async Task<Guid> RejectStaleAsync(char author, string staleHead, string candidate, string currentHead)
        {
            var writer = writers.Single(writer => writer.Label == author);
            var request = new FederationPublicationRequest(project, "main", Guid.NewGuid(), candidate, staleHead, target.HubEpoch);
            var reference = await IssueAsync(client, publishScope, writer.Secret, token, clientId: "fed.node." + writer.Node);
            using var response = await SubmitPublicationAsync(client, reference, request, token);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var failure = await response.Content.ReadFromJsonAsync(FederationEnrollmentJsonContext.Default.FederationEnrollmentError, token);
            Assert.Equal("head_changed", failure?.Code);
            Assert.Null(await enrollments.ReadPublicationReceiptAsync(writer.Node, request, token));
            Assert.Equal(currentHead, await ReadHeadAsync(publicConnection, "main", token));
            return request.RequestId;
        }
    }

    /// <summary>Records a node's enrollment and exact initial authenticated subscription.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-176 ac-DifferentHostPathsSameProject,
    /// TR-MCP-FEDERATION-003 and TEST-MCP-224.</remarks>
    internal sealed record Phase8Subscription(Guid RequestId, string Node, string Owner, string Head, Guid Epoch);

    /// <summary>Records the hub's durable readback of a worker's exact generation acknowledgment.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-179 ac-PollReadDoesNotAcknowledge, TEST-MCP-227.</remarks>
    internal sealed record Phase8ReceivedGeneration(string Node, string Epoch, string? Head, long Generation, string? Outcome);

    /// <summary>Records the exact received baseline and retained nonempty clone.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-176 ac-DifferentHostPathsSameProject
    /// and ac-CloneRefusesNonemptyTarget, TR-MCP-FEDERATION-003 and TEST-MCP-224.</remarks>
    internal sealed record Phase8ClonedBaseline(string Node, string? CreatorTag, string LocalPath, string Head, string Refusal);

    /// <summary>Private fixture connection and authorization for one writer and one publish request.</summary>
    internal sealed record Phase8Writer(char Label, Guid Request, string Secret)
    {
        internal string Node => "node-" + char.ToLowerInvariant(Label);
        internal string Owner => "owner-" + char.ToLowerInvariant(Label);
    }
}
