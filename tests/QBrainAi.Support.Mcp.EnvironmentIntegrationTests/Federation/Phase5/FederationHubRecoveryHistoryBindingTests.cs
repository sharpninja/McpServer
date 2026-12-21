using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase6;
using QBrainAi.Support.Mcp.Tests.Storage;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Binds the restore oracle to a persisted node observation and the native hub acceptance endpoint.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
    private sealed class RecoveryHistoryFixture(string directory, string nodeCatalog, string candidateCatalog,
        string baseHead, string knownHead, string unpublishedHead, string divergedHead, Guid oldEpoch, string? sameEpochCandidate)
    {
        /// <summary>Retains the observed A1 and creates an independent, unpublished A2 on the disposable node.</summary>
        internal static async Task<RecoveryHistoryFixture> PrepareAsync(string sourceNode, string directory, string baseHead,
            string knownHead, string divergedHead, Guid epoch, CancellationToken cancellationToken)
        {
            var node = await RestorePublicationFixtureAsync(sourceNode, directory, "project_recovery_node", cancellationToken);
            var candidate = await RestorePublicationFixtureAsync(sourceNode, directory, "project_recovery_candidate", cancellationToken);
            await TransferPublicationFixtureAsync(sourceNode, node, "restore-retained-node", merge: false, directory, cancellationToken);
            await TransferPublicationFixtureAsync(sourceNode, candidate, "restore-upload-candidate", merge: false, directory, cancellationToken);
            Assert.Equal(knownHead, await ReadHeadAsync(node, "main", cancellationToken));
            Assert.Equal(knownHead, await ReadHeadAsync(candidate, "main", cancellationToken));
            await RunPublicationFixtureSqlAsync(node, "UPDATE TodoItems SET Note='unpublished local descendant' WHERE Id='T1'",
                cancellationToken);
            await RunPublicationFixtureSqlAsync(node, "CALL DOLT_COMMIT('-Am', 'unpublished local descendant')", cancellationToken);
            var unpublished = await ReadHeadAsync(node, "main", cancellationToken);
            Assert.NotEqual(knownHead, unpublished);

            await using var services = CreateHistoryServices(directory);
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(cancellationToken);

            var route = MakeRoute(directory, node);
            var history = services.GetRequiredService<FederationLocalHistoryService>();
            await history.ObservePublishedHeadAsync(route, knownHead, epoch, cancellationToken);
            var sameEpoch = await history.FindRestoredPublicationAsync(route, baseHead, epoch, cancellationToken);
            return new(directory, node, candidate, baseHead, knownHead, unpublished, divergedHead, epoch, sameEpoch?.Head);
        }

        /// <summary>Reads the retained head and stable recovery request from the ordinary node history service.</summary>
        internal async Task<Guid> ReadRequestAsync(Guid epoch, CancellationToken cancellationToken)
        {
            Assert.NotEqual(oldEpoch, epoch);
            await using var services = CreateHistoryServices(directory);
            var history = services.GetRequiredService<FederationLocalHistoryService>();
            var route = MakeRoute(directory, nodeCatalog);
            await history.ObservePublishedHeadAsync(route, baseHead, epoch, cancellationToken);
            return Assert.IsType<FederationPublicationIntent>(
                await history.FindRestoredPublicationAsync(route, baseHead, epoch, cancellationToken)).RequestId;
        }

        /// <summary>Restarts the node control scope, republishes the exact retained head and verifies the durable receipt.</summary>
        internal async Task VerifyAsync(HttpClient hub, FederationHubEnrollmentStore hubStore, string publicCatalog,
            string secret, string alternativeSecret, string archiveRoot, CancellationToken cancellationToken)
        {
            var epoch = await hubStore.GetCurrentHubEpochAsync(cancellationToken);
            var firstId = await ReadRequestAsync(epoch, cancellationToken);
            await using var restarted = CreateHistoryServices(directory);
            var route = MakeRoute(directory, nodeCatalog);
            var history = restarted.GetRequiredService<FederationLocalHistoryService>();
            var recovered = Assert.IsType<FederationPublicationIntent>(
                await history.FindRestoredPublicationAsync(route, baseHead, epoch, cancellationToken));
            var divergent = await history.FindRestoredPublicationAsync(route, divergedHead, epoch, cancellationToken);
            Assert.Equal(epoch, recovered.RecoveryEpoch);
            Assert.Equal(baseHead, recovered.RecoveryExpectedHead);
            var before = await ReadHeadAsync(publicCatalog, "main", cancellationToken);
            var nodeBefore = await ReadHeadAsync(nodeCatalog, "main", cancellationToken);

            var publisher = await IssueAsync(hub, $"fed.project.{Atlas:D}.publish", secret, cancellationToken);
            var otherPublisher = await IssueAsync(hub, $"fed.project.{Atlas:D}.publish", alternativeSecret, cancellationToken,
                clientId: "fed.node.node-b");
            var proposal = new FederationPublicationProposal(Atlas, "main", recovered.RequestId, recovered.Head,
                new(epoch, baseHead));
            var branch = new FederationBranchScope(Atlas, Node, "main");
            var staleProposal = proposal with
            {
                RequestId = FederationPublicationIntent.CreateRecoveryRequestId(branch, oldEpoch, baseHead, knownHead),
                Recovery = new(oldEpoch, baseHead),
            };
            var wrongTarget = proposal with
            {
                RequestId = FederationPublicationIntent.CreateRecoveryRequestId(branch, epoch, divergedHead, knownHead),
                Recovery = new(epoch, divergedHead),
            };
            using var wrongNode = await PrepareAsync(hub, otherPublisher, proposal, cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, wrongNode.StatusCode);
            using var wrongProject = await PrepareAsync(hub, publisher, proposal with { ProjectId = Guid.NewGuid() }, cancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, wrongProject.StatusCode);
            using var wrongBranch = await PrepareAsync(hub, publisher, proposal with { Branch = "unsubscribed" }, cancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, wrongBranch.StatusCode);
            using var wrongRequest = await PrepareAsync(hub, publisher, proposal with { RequestId = Guid.NewGuid() }, cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, wrongRequest.StatusCode);

            using var stale = await PrepareAsync(hub, publisher, staleProposal, cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using var wrongHead = await PrepareAsync(hub, publisher, wrongTarget, cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, wrongHead.StatusCode);
            using var wrongCandidate = await PrepareAsync(hub, publisher, proposal with { CandidateHead = unpublishedHead }, cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, wrongCandidate.StatusCode);
            Assert.Equal(before, await ReadHeadAsync(publicCatalog, "main", cancellationToken));
            using var prepared = await PrepareAsync(hub, publisher, proposal, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
            var accepted = Assert.IsType<FederationPreparedPublication>(await prepared.Content.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationPreparedPublication, cancellationToken));
            Assert.Equal(new FederationPublicationRequest(Atlas, "main", recovered.RequestId, knownHead, baseHead, epoch),
                accepted.Command);

            Assert.Equal("atlas/recovery-" + recovered.RequestId.ToString("N"), accepted.WirePath);
            Assert.True(await hubStore.HasActiveRecoveryUploadAsync(Node, accepted.Command, cancellationToken));
            using var stillPending = await PrepareAsync(hub, publisher, proposal, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, stillPending.StatusCode);
            Assert.Equal(accepted, await stillPending.Content.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationPreparedPublication, cancellationToken));
            Assert.Single(Directory.GetDirectories(archiveRoot));
            using var beforeUpload = await SubmitPublicationAsync(hub, publisher, accepted.Command, cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, beforeUpload.StatusCode);
            var pendingHead = await ReadHeadAsync(publicCatalog, "main", cancellationToken);
            var pending = await hubStore.ReadOrInitializeTargetAsync(Atlas, "main", pendingHead, cancellationToken);
            Assert.Equal((baseHead, 40L), (pending.Head, pending.Generation));

            var archive = new DirectoryInfo(Path.Combine(archiveRoot, "recovery-" + recovered.RequestId.ToString("N")));
            Assert.True(File.Exists(Path.Combine(archive.FullName, "manifest")));
            await using (var candidate = new MySqlConnection(candidateCatalog))
            {
                await candidate.OpenAsync(cancellationToken);
                await using var transfer = new FederationDetachedRefTransfer(candidate, archive, ownsSnapshot: false);
                await transfer.PushAsync(candidate, "main", cancellationToken);
            }

            using var acceptedResponse = await SubmitPublicationAsync(hub, publisher, accepted.Command, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, acceptedResponse.StatusCode);
            var receipt = Assert.IsType<FederationHubPublicationReceipt>(await acceptedResponse.Content.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationHubPublicationReceipt, cancellationToken));
            Assert.Equal(41, receipt.PublishedGeneration);
            Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
            Assert.Equal(receipt, await hubStore.ReadPublicationReceiptAsync(Node, accepted.Command, cancellationToken));
            using var replay = await SubmitPublicationAsync(hub, publisher, accepted.Command, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationHubPublicationReceipt, cancellationToken));
            using var repeatedPrepare = await PrepareAsync(hub, publisher, proposal, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, repeatedPrepare.StatusCode);
            var repeated = Assert.IsType<FederationPreparedPublication>(await repeatedPrepare.Content.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationPreparedPublication, cancellationToken));
            Assert.Null(repeated.WirePath);
            Assert.Equal(receipt, repeated.Receipt);
            Assert.False(await hubStore.HasActiveRecoveryUploadAsync(Node, accepted.Command, cancellationToken));

            var hubAfter = await ReadHeadAsync(publicCatalog, "main", cancellationToken);
            var nodeAfter = await ReadHeadAsync(nodeCatalog, "main", cancellationToken);
            await using var native = new MySqlConnection(publicCatalog);
            await native.OpenAsync(cancellationToken);
            var ancestors = await FederationHistorySql.ReadReachableCommitsAsync(native, hubAfter, cancellationToken);
            Assert.DoesNotContain(unpublishedHead, ancestors);
            FederationRestorePublicationContract.Verify(new(Label(before), Label(nodeBefore), Label(recovered.Head),
                Label(nodeAfter), Label(hubAfter), receipt.HubEpoch == epoch ? "E2" : "E1",
                firstId.ToString("D"), recovered.RequestId.ToString("D"),
                ancestors.Where(head => head == knownHead || head == baseHead).Select(Label).Order(StringComparer.Ordinal).ToArray(),
                divergent?.Head, sameEpochCandidate));
            FederationAutomaticRecoveryPublicationContract.Verify(new(0, Label(pending.Head), pending.Generation,
                wrongNode.IsSuccessStatusCode, wrongProject.IsSuccessStatusCode, wrongBranch.IsSuccessStatusCode,
                stale.IsSuccessStatusCode, wrongRequest.IsSuccessStatusCode, wrongCandidate.IsSuccessStatusCode,
                receipt.ReceiptId.ToString("D"), repeated.Receipt?.ReceiptId.ToString("D"),
                Label(hubAfter), receipt.PublishedGeneration, Label(nodeAfter)));
        }

        /// <summary>Checks the restored public ref and durable receipt after the ordinary node uploads over remotesapi.</summary>
        /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. The disposable hub starts with a
        /// project-level archive root. The test makes no per-request changes and writes no commit into the recovery archive.
        /// 2026-12-21: TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory. Retain independent reads for the combined restore.</remarks>
        internal async Task<(Guid Epoch, string PublicHead, string OriginHead, long Generation)> VerifyWorkerAsync(
            FederationHubEnrollmentStore hubStore, string publicCatalog, FederationNativeCloneRemote remote, string pin,
            string secret, string archiveRoot, CancellationToken cancellationToken)
        {
            var epoch = await hubStore.GetCurrentHubEpochAsync(cancellationToken);
            Assert.NotEqual(oldEpoch, epoch);
            var route = MakeRoute(directory, nodeCatalog);
            var requestId = FederationPublicationIntent.CreateRecoveryRequestId(route.Scope, epoch, baseHead, knownHead);
            var command = new FederationPublicationRequest(Atlas, "main", requestId, knownHead, baseHead, epoch);
            Assert.Equal(baseHead, await ReadHeadAsync(publicCatalog, "main", cancellationToken));
            Assert.Empty(Directory.EnumerateDirectories(archiveRoot, "recovery-*"));
            Assert.Null(await hubStore.ReadPublicationReceiptAsync(Node, command, cancellationToken));

            await Phase2.FederationLocalExecutionBindingTests.VerifyPhase6RecoveryOriginAsync(route, nodeCatalog, remote,
                pin, secret, knownHead, oldEpoch, unpublishedHead,
                async token => await hubStore.ReadPublicationReceiptAsync(Node, command, token) is not null);

            var receipt = Assert.IsType<FederationHubPublicationReceipt>(
                await hubStore.ReadPublicationReceiptAsync(Node, command, cancellationToken));
            Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
            Assert.Equal(epoch, receipt.HubEpoch);
            Assert.Equal(41L, receipt.PublishedGeneration);
            var publicHead = await ReadHeadAsync(publicCatalog, "main", cancellationToken);
            var originHead = await ReadHeadAsync(nodeCatalog, "main", cancellationToken);
            Assert.Equal(knownHead, publicHead);
            Assert.Equal(unpublishedHead, originHead);
            Assert.False(await hubStore.HasActiveRecoveryUploadAsync(Node, command, cancellationToken));
            var recoveryArchive = Assert.Single(Directory.EnumerateDirectories(archiveRoot, "recovery-*"));
            Assert.Equal("recovery-" + requestId.ToString("N"), Path.GetFileName(recoveryArchive));
            await using var native = new MySqlConnection(publicCatalog);
            await native.OpenAsync(cancellationToken);
            var ancestry = await FederationHistorySql.ReadReachableCommitsAsync(native, knownHead, cancellationToken);
            Assert.Contains(baseHead, ancestry);
            Assert.DoesNotContain(unpublishedHead, ancestry);
            return (receipt.HubEpoch, publicHead, originHead, receipt.PublishedGeneration);
        }

        /// <summary>Checks the captured native history and audit inventory against one restored hub epoch.</summary>
        /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory.</remarks>
        internal void VerifyCombinedRestore((Guid Epoch, string PublicHead, string OriginHead, long Generation) history,
            Guid auditEpoch, FederationRecoveryAuditContract.Observation audit)
        {
            FederationRecoveryAuditContract.VerifyRestoredHub(oldEpoch, knownHead, unpublishedHead, 40,
                new(history.Epoch, auditEpoch, history.PublicHead, history.OriginHead, history.Generation, audit));
        }

        /// <summary>Sends an exact recovery proposal through the authenticated publication endpoint.</summary>
        /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
        private static async Task<HttpResponseMessage> PrepareAsync(HttpClient hub, string publisher,
            FederationPublicationProposal proposal, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/publication/prepare")
            {
                Content = JsonContent.Create(proposal, FederationPublicationJsonContext.Default.FederationPublicationProposal),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", publisher);
            return await hub.SendAsync(request, cancellationToken);
        }

        /// <summary>Opens the retained project history services over the same node observation database on each restart.</summary>
        internal static ServiceProvider CreateHistoryServices(string directory) =>
            new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite(
                    CreateRecoveryAuditConnection(Path.Combine(directory, "node-history.db"))))
                .AddSingleton(TimeProvider.System)
                .AddSingleton<FederationPublishedObservationStore>()
                .AddSingleton<FederationCommitIntentStore>()
                .AddSingleton(services => new FederationBranchEditLeaseStore(
                    services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
                    Path.Combine(directory, "recovery-history-gates")))
                .AddSingleton(services => new FederationLocalHistoryService(
                    services.GetRequiredService<FederationBranchEditLeaseStore>(),
                    services.GetRequiredService<FederationCommitIntentStore>(),
                    services.GetRequiredService<FederationPublishedObservationStore>(),
                    value => value, () => true, TimeProvider.System))
                .BuildServiceProvider();

        /// <summary>Binds every reopened node inspection to the same owned branch catalog.</summary>
        private static FederationProjectRoute MakeRoute(string directory, string catalog) =>
            new(Atlas, Node, Owner, directory, FederationProjectRoute.SeedRecoverySchema, "main", catalog, "AA");

        /// <summary>Maps only independently pinned fixture refs to labels.</summary>
        private string Label(string head) => head == baseHead ? "C0" : head == knownHead ? "A1" :
            head == unpublishedHead ? "A2" : head;
    }
}

/// <summary>Verifies automatic proposal staging against the native authenticated hub.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed class FederationAutomaticUploadBindingTests
{
    /// <summary>Stages an ordinary authenticated publication and accepts it after restarting the hub.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OrdinaryPublicationAllocatesPrivateSlotAndSurvivesHubRestart() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("AutomaticOrdinaryUpload", nativeUpload: true,
            recoveryBackend: FederationOrdinaryRecoveryBindingTests.ReadPinnedBackend());
}

/// <summary>Validates recovery from a restored isolated hub with the real background worker and native upload.</summary>
/// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
/// <para>2026-12-17: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006 and TEST-MCP-227. This test owns identity catalogs on the shared SQL Server fixture.</para></remarks>
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class FederationOrdinaryRecoveryBindingTests
{
    /// <summary>Runs the older-backup scenario and checks an ordinary peer with clean or conflicting history.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. The Nuke runner pins the native backend.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Integration")]
    public Task OrdinaryNodeRepublishesPreviouslyObservedHeadThroughNativeUpload(bool peerHasConflict) =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("Restore", nativeUpload: true,
            verifyRestoreHistory: true, recoveryBackend: ReadPinnedBackend(), verifyRecoveryReview: peerHasConflict);

    /// <summary>Restores one disposable hub and recovers both the accepted commit and the exact missing audit record.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OlderHubRestoreRepublishesHistoryAndReconcilesMissingAudit() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("Restore", nativeUpload: true,
            reconcileRestoreAudit: true, verifyRestoreHistory: true, recoveryBackend: ReadPinnedBackend());

    /// <summary>Verifies and returns the Nuke fixture executable used for dynamic private upload.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TEST-MCP-227 and TEST-MCP-235.</remarks>
    internal static string ReadPinnedBackend()
    {
        var backend = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_RECOVERY_BACKEND");
        var hash = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_RECOVERY_BACKEND_SHA256");
        Assert.False(string.IsNullOrWhiteSpace(backend));
        Assert.False(string.IsNullOrWhiteSpace(hash));
        using var stream = File.OpenRead(backend);
        Assert.Equal(hash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)));
        return backend;
    }
}
