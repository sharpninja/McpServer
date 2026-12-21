using System.Net;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Dolt.Services.Remotesapi.V1Alpha1;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using Control = QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationControlTableContract;
using Polling = QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationPollingContract;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationPublicationContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Provisions an owned standalone native audit database on a dedicated endpoint.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The fixed catalog is private to this process.</remarks>
    private static async Task<McpDatabaseProviderOptions> StartAuditStoreAsync(LocalProjectDoltFixture store,
        CancellationToken token)
    {
        await store.StartEmptyAsync(token);
        var connection = new MySqlConnectionStringBuilder(store.ProjectConnection) { Database = "audit_store" };
        var admin = new MySqlConnectionStringBuilder(connection.ConnectionString) { Database = "" };
        await RunPublicationFixtureSqlAsync(admin.ConnectionString, "CREATE DATABASE audit_store", token);
        return McpDatabaseProviderFactory.CreateOptions("dolt", connection.ConnectionString);
    }

    /// <summary>Uses the separately hosted audit ledger for process-restart scenarios.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Other workloads use their existing owned SQLite ledgers.</remarks>
    private static void ConfigureRestartAuditStore(DbContextOptionsBuilder options, string auditFile,
        McpDatabaseProviderOptions? provider)
    {
        if (provider is null)
            options.UseSqlite(CreateRecoveryAuditConnection(auditFile));
        else
            McpDatabaseProviderFactory.Configure(options, provider);
    }

    /// <summary>Obtains a fresh grant and reads normal native history through the pinned origin.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    private static async Task VerifyNativeHistoryAvailableAsync(HttpClient client, string readScope, string secret,
        string clientId, CancellationToken token)
    {
        var grant = await IssueAsync(client, readScope, secret, token, clientId: clientId);
        using var channel = GrpcChannel.ForAddress(client.BaseAddress!, new GrpcChannelOptions { HttpClient = client });
        var history = new ChunkStoreService.ChunkStoreServiceClient(channel);
        using var root = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
            NativeHeaders(grant), cancellationToken: token);
        Assert.NotEmpty((await root.ResponseAsync).RootHash);
    }

    /// <summary>Observes durable origin and hub audit state across an actual store restart and ordinary transport retries.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The authored event and retained event have distinct IDs.</remarks>
    private static async Task VerifyAuditStoreRestartAsync(LocalProjectDoltFixture store, DirectoryInfo directory,
        FederationAuditHttpTransport transport, FederationAuditLedger hubLedger, FederationAuditRecord retained,
        Func<Task> verifyIndependentPaths, CancellationToken token)
    {
        var originFile = Path.Combine(directory.FullName, "pending-origin-audit.db");
        await using var origin = new ServiceCollection()
            .AddDbContext<QBrainAi.Support.Mcp.Storage.McpDbContext>(options => options.UseSqlite(CreateRecoveryAuditConnection(originFile)))
            .AddSingleton<FederationAuditLedger>()
            .BuildServiceProvider();
        await using (var scope = origin.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<QBrainAi.Support.Mcp.Storage.McpDbContext>()
                .Database.EnsureCreatedAsync(token);
        var ledger = origin.GetRequiredService<FederationAuditLedger>();
        var payload = JsonSerializer.Serialize(new { kind = "pending-audit-store-restart" });
        var intent = await ledger.PrepareAsync(retained with
        {
            RecordId = Guid.NewGuid(),
            OriginSequence = 0,
            Payload = payload,
            PayloadHash = FederationAuditRecord.HashPayload(payload),
        }, "main", "before-root", "after-root", token);
        await ledger.ConfirmAsync(intent, token);
        var pending = intent.Record;
        var retainedKey = FederationAuditRecordKey.FromRecord(retained);
        var pendingKey = FederationAuditRecordKey.FromRecord(pending);
        var expectedReceipt = await transport.DeliverAsync(retained, token);
        Assert.Equal(pendingKey, Assert.Single(await transport.RequestMissingAsync(retained.ProjectId, [retainedKey, pendingKey], token)));
        var processes = await store.RestartOnOriginalPortAsync(token, async () =>
        {
            var inventory = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                transport.RequestMissingAsync(retained.ProjectId, [retainedKey, pendingKey], token));
            var delivery = await Assert.ThrowsAsync<FederationHistoryException>(() => transport.DeliverAsync(pending, token));
            Assert.Equal("remote_unavailable", inventory.Code);
            Assert.Equal("remote_unavailable", delivery.Code);
            Assert.Equal(pending, Assert.Single(await ledger.ReadOutboxAsync(pending.ProjectId, pending.OriginNodeId, token)));
            await verifyIndependentPaths();
        });
        Assert.Equal(pendingKey, Assert.Single(await transport.RequestMissingAsync(retained.ProjectId, [retainedKey, pendingKey], token)));
        Assert.Equal(expectedReceipt, await transport.DeliverAsync(retained, token));
        var receipt = await transport.DeliverAsync(pending, token);
        await ledger.AcknowledgeAsync(pending, receipt, token);
        Assert.Equal(receipt, await transport.DeliverAsync(pending, token));
        Assert.Empty(await ledger.ReadOutboxAsync(pending.ProjectId, pending.OriginNodeId, token));
        Assert.Empty(await transport.RequestMissingAsync(retained.ProjectId, [retainedKey, pendingKey], token));
        var records = await hubLedger.ReadAsync(retained.ProjectId, retained.OriginNodeId, token);
        Assert.Equal(retained, Assert.Single(records, record => record.RecordId == retained.RecordId));
        Assert.Equal(pending, Assert.Single(records, record => record.RecordId == pending.RecordId));
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Audit-store process {processes.OriginalPid} stopped at {processes.Stopped:s}; " +
            $"replacement {processes.ReplacementPid} ready at {processes.Ready:s}. Retained receipt {expectedReceipt.RecordId}; " +
            $"pending record {receipt.RecordId}/{receipt.PayloadHash} delivered once and replayed idempotently.");
    }

    /// <summary>Accepts a real isolated candidate through the live authenticated hub endpoint and replays the durable receipt.</summary>
    /// <remarks>
    /// 2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote and FR-MCP-181
    /// ac-LostPushAckDoesNotDuplicateCommit, TR-MCP-FEDERATION-005/008, TEST-MCP-226/229.
    /// 2026-12-11: TASK-FEDPH5-004, FR-MCP-179/181, TR-MCP-FEDERATION-006/008, TEST-MCP-227/229.
    /// 2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-OfflineHumanIdPublicationDenied, TEST-MCP-230.
    /// The provider lane supplies PostgreSQL and exercises the existing polling and provisional ID cases for each control provider.
    /// </remarks>
    [Theory]
    [InlineData(nameof(PublicationCase.HubDraft))]
    [InlineData(nameof(PublicationCase.ConcurrentCandidates))]
    [InlineData(nameof(PublicationCase.LostAcknowledgment))]
    [InlineData(nameof(Control.ControlCase.UnreservedOfflineId))]
    [InlineData("StructuralChange")]
    [InlineData("SenderReconciledSchema")]
    [InlineData("SenderReconciledSchemaChangedStoredValue")]
    [InlineData("Preparation")]
    [InlineData(nameof(Polling.PollingCase.RepeatedRead))]
    [InlineData(nameof(Polling.PollingCase.DelayedReport))]
    [InlineData(nameof(Polling.PollingCase.Reconciliation))]
    [InlineData(nameof(Polling.PollingCase.OldWorker))]
    [InlineData(nameof(Polling.PollingCase.Restore))]
    [InlineData(nameof(Polling.PollingCase.OnDemand))]
    [Trait("Category", "Integration")]
    public async Task PublicationAcceptMovesOnlyThePublicRefAndReplaysAnIdenticalReceipt(string publicationCase)
    {
        var providerLane = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MCP_TEST_POSTGRES_CONNECTION"));
        var usesProviderMatrix = Enum.TryParse<Polling.PollingCase>(publicationCase, out _) ||
            publicationCase == nameof(Control.ControlCase.UnreservedOfflineId);
        string[] providers = providerLane && usesProviderMatrix
            ? ["sqlite", "postgresql", "sqlserver", "dolt"]
            : ["sqlite"];
        foreach (var provider in providers)
        {
            await RunPublicationAcceptanceAsync(publicationCase, nativeUpload: false, controlProviderKey: provider);
            TestContext.Current.TestOutputHelper?.WriteLine($"{publicationCase} passed with {provider} control storage.");
        }
    }

    /// <summary>Replays the exact lost publication acknowledgement after restarting the disposable hub.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229. The original and restarted hosts use the same durable stores.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task RecoveryReplaysLostAcknowledgmentAfterHubRestart() =>
        RunPublicationAcceptanceAsync(nameof(PublicationCase.LostAcknowledgment), nativeUpload: false, restartAfterLostAck: true);

    /// <summary>Recovers missing permanent audit records from the originating node after an older hub restore.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup,
    /// TR-MCP-FEDERATION-006/008 and TEST-MCP-227. Reuse the native restore's durable epoch and public-ref assertions.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OlderHubRestoreRequestsExactMissingAuditRecords() =>
        RunPublicationAcceptanceAsync(nameof(Polling.PollingCase.Restore), nativeUpload: false, reconcileRestoreAudit: true);

    /// <summary>Republishes only verified prior history while preserving the node's unpublished descendant.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
    /// Provisions an exact private upload slot in the disposable fixture to exercise guarded acceptance.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OlderHubRestoreRepublishesOnlyPreviouslyAcceptedHistory() =>
        RunPublicationAcceptanceAsync(nameof(Polling.PollingCase.Restore), nativeUpload: false, verifyRestoreHistory: true);

    /// <summary>Runs the same publication contract with either pre-staged SQL or the pinned native upload boundary.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TR-MCP-FEDERATION-005 and TEST-MCP-226.
    /// 2026-12-16: TASK-FEDPH6-004, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TEST-MCP-229. Enable
    /// the hub restart in the recovery case while preserving the other publication cases' fixture lifecycle.
    /// 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. Bind ledger recovery to the same epoch rotation
    /// and let the ordinary worker deliver through native remotesapi when given the pinned recovery fixture.
    /// 2026-12-18: TEST-MCP-229. Reuse the hub assertions when an installed wrapper drives the recovery commands.
    /// 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Gate only publication/history in the disposable host and
    /// allow the ordinary worker to be replaced through two independently launched processes.
    /// Independently replace the native gateway while ordinary publication keeps its pinned origin.
    /// 2026-12-21: TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory. Observe both reconciliations after the same restore.</remarks>
    internal static async Task RunPublicationAcceptanceAsync(string publicationCase, bool nativeUpload,
        bool ordinaryUpload = false, string controlProviderKey = "sqlite", bool ordinaryReceive = false,
        bool restartAfterLostAck = false, bool reconcileRestoreAudit = false, bool verifyRestoreHistory = false,
        string? recoveryBackend = null, bool verifyRecoveryReview = false, bool loseOrdinaryReply = false,
        bool holdOrdinaryReply = false, (string Script, string Layout)? wrapper = null,
        bool restartOrdinaryPublisher = false, bool partitionPublicationHistory = false,
        bool replaceOrdinaryPublisherProcess = false, bool observeCredentialRefusal = false)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("phase5-native-accept-");
        try
        {
            using var dolt = new LocalProjectDoltFixture(directory.FullName);
            // 2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and TEST-MCP-234.
            var schemaCatchUp = publicationCase == "AuthorizedSchemaCatchUp";
            var resumeJoinThroughMcp = publicationCase == "ReviewedJoinMcpResume";
            var automaticJoin = publicationCase == "AutomaticReviewedJoin" || resumeJoinThroughMcp;
            var automaticUpload = automaticJoin || publicationCase == "AutomaticOrdinaryUpload";
            var restartAtWorkerCommit = publicationCase == Phase8WorkerProcessPublicationTests.CommitBoundaryCase;
            var restartDoltBeforePublication = publicationCase == Phase8.Phase8DoltPublicationRestartTests.CommitBoundaryCase;
            var restartDoltAfterPublication = publicationCase == Phase8.Phase8DoltPublicationRestartTests.PublicationBoundaryCase;
            var restartDolt = restartDoltBeforePublication || restartDoltAfterPublication;
            var restartApplicationBeforePublication = publicationCase == Phase8ApplicationProcessPublicationTests.CommitBoundaryCase;
            var restartApplicationAfterPublication = publicationCase == Phase8ApplicationProcessPublicationTests.PublicationBoundaryCase;
            var restartApplication = restartApplicationBeforePublication || restartApplicationAfterPublication;
            var restartGatewayBeforePublication = publicationCase == Phase8.Phase8GatewayPublicationRestartTests.CommitBoundaryCase;
            var restartGatewayAfterPublication = publicationCase == Phase8.Phase8GatewayPublicationRestartTests.PublicationBoundaryCase;
            var restartGateway = restartGatewayBeforePublication || restartGatewayAfterPublication;
            var restartIssuerBeforePublication = publicationCase == Phase8.Phase8IdentityPublicationRestartTests.CommitBoundaryCase;
            var restartIssuerAfterPublication = publicationCase == Phase8.Phase8IdentityPublicationRestartTests.PublicationBoundaryCase;
            var restartIssuer = restartIssuerBeforePublication || restartIssuerAfterPublication;
            var restartControlBeforePublication = publicationCase == Phase8.Phase8ControlStorePublicationRestartTests.CommitBoundaryCase;
            var restartControlAfterPublication = publicationCase == Phase8.Phase8ControlStorePublicationRestartTests.PublicationBoundaryCase;
            var restartControl = restartControlBeforePublication || restartControlAfterPublication;
            var restartAuditBeforePublication = publicationCase == Phase8.Phase8AuditStorePublicationRestartTests.CommitBoundaryCase;
            var restartAuditAfterPublication = publicationCase == Phase8.Phase8AuditStorePublicationRestartTests.PublicationBoundaryCase;
            var restartAudit = restartAuditBeforePublication || restartAuditAfterPublication;
            var restartBeforePublication = restartDoltBeforePublication || restartApplicationBeforePublication ||
                restartGatewayBeforePublication || restartIssuerBeforePublication || restartControlBeforePublication || restartAuditBeforePublication;
            var restartAfterPublication = restartDoltAfterPublication || restartApplicationAfterPublication ||
                restartGatewayAfterPublication || restartIssuerAfterPublication || restartControlAfterPublication || restartAuditAfterPublication;
            var restartBoundary = restartDolt || restartApplication || restartGateway || restartIssuer || restartControl || restartAudit;
            var restartComponent = restartDolt ? "Dolt" : restartGateway ? "gateway" :
                restartIssuer ? "IdentityServer" : restartControl ? "control-store" : restartAudit ? "audit-store" : "application";
            await dolt.PrepareAsync(cancellationToken, Atlas, schema: FederationProjectRoute.SeedRecoverySchema,
                seedOldSchema: schemaCatchUp);
            var provisional = publicationCase == nameof(Control.ControlCase.UnreservedOfflineId);
            var effectIsolation = publicationCase == "EffectIsolation";
            var (publicConnection, uploadConnection, expectedHead, candidateHead) =
                await StageNativeCandidateAsync(dolt.ProjectConnection, directory.FullName, cancellationToken,
                    makeCandidate: !provisional && !ordinaryUpload && !effectIsolation &&
                        publicationCase is not ("SenderReconciledSchema" or "SenderReconciledSchemaChangedStoredValue"));
            await using var identityDatabases = new OwnedSqlServerDatabases();

            using var controlStore = restartControl
                ? new LocalProjectDoltFixture(directory.CreateSubdirectory("control-store").FullName)
                : null;
            if (controlStore is not null)
                await controlStore.StartEmptyAsync(cancellationToken);
            using var auditStore = restartAudit
                ? new LocalProjectDoltFixture(directory.CreateSubdirectory("audit-store").FullName)
                : null;
            var auditStoreProvider = auditStore is null ? null : await StartAuditStoreAsync(auditStore, cancellationToken);
            await using var control = await Phase5ControlDatabaseFixture.CreateAsync(
                restartControl ? "dolt" : controlProviderKey, directory,
                controlStore?.ProjectConnection ?? dolt.ProjectConnection, cancellationToken);
            var provider = control.Provider;
            var runtime = new McpDatabaseRuntimeOptions(provider, new(false, null, null, null, null, null, null));
            await FederationHubControlDbContext.EnsureReadyAsync(runtime, cancellationToken);
            var enrollment = new FederationHubEnrollmentStore(provider, TimeProvider.System);
            const string secondNode = "node-b";
            const string secondOwner = "owner-b";
            var alternative = await RestorePublicationFixtureAsync(dolt.ProjectConnection, directory.FullName,
                "project_alternative", cancellationToken);
            var mergeA = await RestorePublicationFixtureAsync(dolt.ProjectConnection, directory.FullName, "project_merge_a", cancellationToken);
            var mergeB = await RestorePublicationFixtureAsync(dolt.ProjectConnection, directory.FullName, "project_merge_b", cancellationToken);
            var peer = await RestorePublicationFixtureAsync(dolt.ProjectConnection, directory.FullName, "project_peer", cancellationToken);
            var workerReview = publicationCase == "ReviewWorker";
            if (!workerReview)
            {
                var alternativeEdit = schemaCatchUp ? "UPDATE TodoItems SET Priority='high' WHERE Id='T1'" :
                    "UPDATE TodoItems SET Note='second writer' WHERE Id='T1'";
                await RunPublicationFixtureSqlAsync(alternative, alternativeEdit, cancellationToken);
                await RunPublicationFixtureSqlAsync(alternative,
                    "CALL DOLT_COMMIT('-am', 'second node candidate', '--author', 'Peer <peer@example.invalid>')", cancellationToken);
            }

            var alternativeHead = await ReadHeadAsync(alternative, "main", cancellationToken);
            var mixedSchema = publicationCase is "SenderReconciledSchema" or "SenderReconciledSchemaChangedStoredValue";
            if (mixedSchema)
            {
                await RunPublicationFixtureSqlAsync(publicConnection, "ALTER TABLE TodoItems ADD COLUMN TargetValue INT NULL",
                    cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection,
                    "UPDATE TodoItems SET TargetValue=47, Title='public typed schema' WHERE Id='T1'", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection, "CALL DOLT_COMMIT('-Am', 'fixture public schema release')",
                    cancellationToken);
                expectedHead = await ReadHeadAsync(publicConnection, "main", cancellationToken);
                await TransferPublicationFixtureAsync(publicConnection, uploadConnection, "mixed-public", merge: false,
                    directory.FullName, cancellationToken);
                await TransferPublicationFixtureAsync(alternative, uploadConnection, "mixed-source", merge: true,
                    directory.FullName, cancellationToken, beforeCommit: publicationCase == "SenderReconciledSchemaChangedStoredValue"
                        ? "UPDATE TodoItems SET TargetValue=91 WHERE Id='T1'" : null);
                candidateHead = await ReadHeadAsync(uploadConnection, "main", cancellationToken);
                var parents = await RunPublicationFixtureSqlAsync(uploadConnection,
                    "SELECT GROUP_CONCAT(parent_hash ORDER BY parent_index) FROM dolt_commit_ancestors " +
                    "WHERE commit_hash = DOLT_HASHOF('HEAD')", cancellationToken);
                Assert.Equal(expectedHead + "," + alternativeHead, parents);
                Assert.Equal(publicationCase == "SenderReconciledSchema" ? 47 : 91,
                    Convert.ToInt32(await RunPublicationFixtureSqlAsync(uploadConnection,
                        "SELECT TargetValue FROM TodoItems WHERE Id='T1'", cancellationToken)));
            }

            var retainReviews = workerReview || verifyRecoveryReview || publicationCase == "ReviewPins";
            var receiverBase = expectedHead;
            var receiverMigration = schemaCatchUp ? "20261204221312_Schema2" : "20261215_RequiredReceiverValue";
            const string receiverSchema = "2";
            string? receiverSchemaHead = null;
            // 2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TEST-MCP-229.
            if (publicationCase == "RequireReceiverSchema" || schemaCatchUp)
            {
                if (schemaCatchUp)
                    await RunPublicationFixtureSqlAsync(publicConnection,
                        "ALTER TABLE TodoItems ADD COLUMN Note VARCHAR(4096) COLLATE utf8mb4_0900_bin NULL", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection,
                    "ALTER TABLE TodoItems ADD COLUMN ReceiverValue INT NOT NULL DEFAULT 0", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection, "CREATE TABLE IF NOT EXISTS __EFMigrationsHistory " +
                    "(MigrationId VARCHAR(150) PRIMARY KEY, ProductVersion VARCHAR(32) NOT NULL)", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection,
                    $"INSERT INTO __EFMigrationsHistory VALUES ('{receiverMigration}', '10.0.0')", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection,
                    "CALL DOLT_COMMIT('-Am', 'required receiver schema release')", cancellationToken);
                receiverSchemaHead = await ReadHeadAsync(publicConnection, "main", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection,
                    $"CALL DOLT_BRANCH('maintenance/schema-{receiverSchema}')", cancellationToken);
            }

            if (schemaCatchUp)
                expectedHead = Assert.IsType<string>(receiverSchemaHead);
            else if (ordinaryReceive || workerReview)
            {
                if (receiverSchemaHead is not null)
                    await RunPublicationFixtureSqlAsync(publicConnection,
                        "UPDATE TodoItems SET ReceiverValue=47 WHERE Id='T1'", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection,
                    "UPDATE TodoItems SET Title='published for receiver' WHERE Id='T1'", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection,
                    "CALL DOLT_COMMIT('-am', 'public fixture change', '--author', 'Hub <hub@example.invalid>')", cancellationToken);
                expectedHead = await ReadHeadAsync(publicConnection, "main", cancellationToken);
                Assert.NotEqual(receiverBase, expectedHead);
            }
            if (effectIsolation)
                expectedHead = await WritePublishedEffectFixtureAsync(publicConnection, cancellationToken);
            var otherDirectory = workerReview ? directory.CreateSubdirectory("unrelated-project") : null;
            using var otherProject = otherDirectory is null ? null : new LocalProjectDoltFixture(otherDirectory.FullName);
            var otherProjectId = Guid.NewGuid();
            var featureRequest = Guid.NewGuid();
            var otherRequest = Guid.NewGuid();
            var otherScope = $"fed.project.{otherProjectId:D}.publish";
            (string Public, string Candidate, string Base, string Head)? other = null;
            string? featureCandidate = null;
            string? featureBase = null;
            string? featureHead = null;
            if (otherProject is not null)
            {
                await otherProject.PrepareAsync(cancellationToken, otherProjectId, schema: FederationProjectRoute.SeedRecoverySchema);
                other = await StageNativeCandidateAsync(otherProject.ProjectConnection, otherDirectory!.FullName,
                    cancellationToken, makeCandidate: true);
                featureCandidate = await RestorePublicationFixtureAsync(dolt.ProjectConnection, directory.FullName,
                    "project_feature_candidate", cancellationToken);
                await RunPublicationFixtureSqlAsync(publicConnection, "CALL DOLT_BRANCH('feature', 'HEAD~1')", cancellationToken);
                featureBase = await ReadHeadAsync(publicConnection, "feature", cancellationToken);
                Assert.Equal(receiverBase, featureBase);
                await RunPublicationFixtureSqlAsync(featureCandidate, "UPDATE TodoItems SET Note='feature change' WHERE Id='T1'", cancellationToken);
                await RunPublicationFixtureSqlAsync(featureCandidate, "CALL DOLT_COMMIT('-Am', 'feature publication')", cancellationToken);
                featureHead = await ReadHeadAsync(featureCandidate, "main", cancellationToken);
            }

            using var authority = nativeUpload ? CreateFixtureAuthority() : null;
            using var certificate = CreateCertificate(authority, exportable: restartGateway || restartIssuer);
            await using var native = authority is null ? null :
                await NativeCandidateUpload.StartAsync(directory, publicConnection, uploadConnection, certificate, authority, cancellationToken);
            await using var nativeRecovery = recoveryBackend is null ? null : await NativeBackendFixture.StartAsync(
                recoveryBackend, directory.CreateSubdirectory("automatic-recovery").FullName, native!.Origin, cancellationToken);
            var inspection = native is null ? uploadConnection : await RestorePublicationFixtureAsync(dolt.ProjectConnection,
                directory.FullName, "project_inspection", cancellationToken);
            if (native is not null && mixedSchema)
            {
                // 2026-12-13: TEST-MCP-229 uses the same pre-upload public baseline for both fixture slots.
                await TransferPublicationFixtureAsync(publicConnection, inspection, "mixed-inspection", merge: false,
                    directory.FullName, cancellationToken);
                await TransferPublicationFixtureAsync(publicConnection, peer, "mixed-foreign", merge: false,
                    directory.FullName, cancellationToken);
            }

            var privateOrigin = native?.Grpc ?? "http://127.0.0.1:1";
            var objectOrigin = native?.Objects ?? privateOrigin;
            var hubOptions = new FederationOptions
            {
                Enabled = true,
                Role = FederationRole.Hub,
                HubGatewayOrigin = native?.Origin.GetLeftPart(UriPartial.Authority) ?? "https://127.0.0.1:1",
                Projects = [new() { ConnectionName = "working" }],
                HubPublicRepositories = [new()
                {
                    ProjectId = Atlas, ConnectionName = "public", WireRepositoryPath = "atlas/public",
                    SchemaRelease = receiverSchemaHead is null
                        ? null : new() { Version = receiverSchema, Head = receiverSchemaHead, MigrationId = receiverMigration },
                    PrivateRemoteGrpcOrigin = privateOrigin, PrivateRemoteObjectOrigin = objectOrigin,
                    PrivateRemoteCredentialName = "owned",
                }],
                HubUploadRepositories = [new()
                {
                    ProjectId = Atlas, NodeId = Node, RequestId = RequestA, ConnectionName = "candidate",
                    WireRepositoryPath = native is null ? "atlas/candidate" : "atlas/upload",
                    PrivateRemoteGrpcOrigin = privateOrigin, PrivateRemoteObjectOrigin = objectOrigin,
                    PrivateRemoteCredentialName = "owned", UploadArchiveDirectory = native?.Archive,
                }, UploadRepository(secondNode, RequestB, "alternative", privateOrigin),
                    UploadRepository(Node, MergeRequest, "mergea", privateOrigin),
                    UploadRepository(secondNode, MergeRequest, "mergeb", privateOrigin)],
                HubMemberships = [new()
                {
                    ProjectId = Atlas, NodeId = Node, OwnerSubjectId = Owner, SchemaVersion = FederationProjectRoute.SeedRecoverySchema,
                }, new()
                {
                    ProjectId = Atlas, NodeId = secondNode, OwnerSubjectId = secondOwner, SchemaVersion = FederationProjectRoute.SeedRecoverySchema,
                }],
            };
            if (retainReviews)
            {
                if (verifyRecoveryReview)
                    hubOptions.HubUploadRepositories[0].NodeId = secondNode;
                hubOptions.HubReviewIngressRepositories.Add(hubOptions.HubUploadRepositories[0]);
                hubOptions.HubUploadRepositories.RemoveAt(0);
            }

            if (otherProject is not null)
            {
                hubOptions.HubPublicRepositories.Add(new()
                {
                    ProjectId = otherProjectId, ConnectionName = "other_public", WireRepositoryPath = "other/public",
                    PrivateRemoteGrpcOrigin = privateOrigin, PrivateRemoteObjectOrigin = objectOrigin,
                    PrivateRemoteCredentialName = "owned",
                });
                hubOptions.HubUploadRepositories.Add(UploadRepository(secondNode, featureRequest, "feature_candidate", privateOrigin));
                var otherUpload = UploadRepository(secondNode, otherRequest, "other_candidate", privateOrigin);
                otherUpload.ProjectId = otherProjectId;
                otherUpload.WireRepositoryPath = "other/candidate";
                hubOptions.HubUploadRepositories.Add(otherUpload);
                hubOptions.HubMemberships.Add(new()
                {
                    ProjectId = otherProjectId, NodeId = secondNode, OwnerSubjectId = secondOwner,
                    SchemaVersion = FederationProjectRoute.SeedRecoverySchema,
                });
            }

            var publishScope = $"fed.project.{Atlas:D}.publish";
            var readScope = $"fed.project.{Atlas:D}.read";
            var controlScope = $"fed.project.{Atlas:D}.control";
            var auditScope = $"fed.project.{Atlas:D}.audit";
            var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var alternativeSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var identityOptions = new IdentityServerOptions
            {
                FederationClients = [new()
                {
                    NodeId = Node,
                    OwnerSubjectId = Owner,
                    SecretHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret))),
                    AllowedScopes = reconcileRestoreAudit || automaticJoin || partitionPublicationHistory || restartBoundary
                        ? [publishScope, readScope, controlScope, auditScope]
                        : [publishScope, readScope, controlScope],
                }, new()
                {
                    NodeId = secondNode,
                    OwnerSubjectId = secondOwner,
                    SecretHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(alternativeSecret))),
                    AllowedScopes = workerReview ? [publishScope, otherScope] :
                        effectIsolation ? [publishScope, auditScope] :
                        restartGateway || restartIssuer || restartControl || restartAudit ? [publishScope, controlScope] :
                        ordinaryReceive || recoveryBackend is not null ? [publishScope, readScope, controlScope] : [publishScope],
                }],
            };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:working"] = dolt.ProjectConnection,
                ["ConnectionStrings:public"] = publicConnection,
                ["ConnectionStrings:candidate"] = inspection,
                ["ConnectionStrings:alternative"] = alternative,
                ["ConnectionStrings:mergea"] = mergeA,
                ["ConnectionStrings:mergeb"] = mergeB,
                ["ConnectionStrings:feature_candidate"] = featureCandidate,
                ["ConnectionStrings:other_public"] = other?.Public,
                ["ConnectionStrings:other_candidate"] = other?.Candidate,
                ["Mcp:Federation:BackendCredentials:owned"] = native?.Credential ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
            }).Build();
            using var automaticInspection = automaticUpload
                ? new LocalProjectDoltFixture(directory.CreateSubdirectory("automatic-inspection").FullName)
                : null;
            if (automaticInspection is not null)
            {
                Assert.NotNull(nativeRecovery);
                await automaticInspection.PrepareAsync(cancellationToken, Atlas, schema: FederationProjectRoute.SeedRecoverySchema);
                Assert.Equal(1, hubOptions.HubUploadRepositories.RemoveAll(item => item.RequestId == RequestA));
                hubOptions.HubRecoveryRepositories.Add(new()
                {
                    ProjectId = Atlas, WireRepositoryPath = "atlas/recovery",
                    PrivateRemoteGrpcOrigin = nativeRecovery.Grpc, PrivateRemoteObjectOrigin = nativeRecovery.Objects,
                    PrivateRemoteCredentialName = "automatic", InspectionConnectionName = "automatic_inspection",
                    ArchiveRoot = Path.Combine(directory.FullName, "automatic-recovery"),
                });
                configuration = new ConfigurationBuilder().AddConfiguration(configuration)
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:automatic_inspection"] = automaticInspection.ProjectConnection,
                        ["Mcp:Federation:BackendCredentials:automatic"] = nativeRecovery.Credential,
                    }).Build();
            }

            var repositories = new FederationHubPublicRepositories(hubOptions, configuration, runtime);
            await repositories.ProvisionMembershipsAsync(enrollment, cancellationToken);
            await enrollment.EnrollAsync(Node, new(Guid.NewGuid(), Atlas, Node, Owner, "main", FederationProjectRoute.SeedRecoverySchema),
                (_, _, ct) => enrollment.ReadOrInitializeTargetAsync(Atlas, "main", expectedHead, ct), cancellationToken);
            var target = await enrollment.ReadOrInitializeTargetAsync(Atlas, "main", expectedHead, cancellationToken);
            await enrollment.EnrollAsync(secondNode,
                new(Guid.NewGuid(), Atlas, secondNode, secondOwner, "main", FederationProjectRoute.SeedRecoverySchema),
                (_, _, ct) => enrollment.ReadOrInitializeTargetAsync(Atlas, "main", expectedHead, ct), cancellationToken);
            if (otherProject is not null)
            {
                await enrollment.EnrollAsync(secondNode,
                    new(Guid.NewGuid(), Atlas, secondNode, secondOwner, "feature", FederationProjectRoute.SeedRecoverySchema),
                    (_, _, ct) => enrollment.ReadOrInitializeTargetAsync(Atlas, "feature", featureBase!, ct), cancellationToken);
                await enrollment.EnrollAsync(secondNode,
                    new(Guid.NewGuid(), otherProjectId, secondNode, secondOwner, "main", FederationProjectRoute.SeedRecoverySchema),
                    (_, _, ct) => enrollment.ReadOrInitializeTargetAsync(otherProjectId, "main", other?.Base ?? throw new InvalidOperationException("Unrelated project fixture was not staged."), ct), cancellationToken);
            }

            var stores = new FederationIdentityStores(identityOptions, hubOptions,
                identityDatabases.ConfigurationConnection, identityDatabases.OperationalConnection);
            var synchronizationTrace = new System.Collections.Concurrent.ConcurrentDictionary<(string Operation, int Status), int>();
            var reportErrors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            string DescribeHubWork(FederationSyncWork? current)
            {
                var work = current is null ? "no subscription observed" :
                    $"target={current.PublishedHead} workerEpoch={current.WorkerEpoch} outcome={current.Outcome} accepted={current.AcceptedHead}";
                var calls = synchronizationTrace.OrderBy(pair => pair.Key.Operation, StringComparer.Ordinal)
                    .ThenBy(pair => pair.Key.Status)
                    .Select(pair => $"{pair.Key.Operation}/{pair.Key.Status}={pair.Value}");
                return $"{work}, report errors=[{string.Join(", ", reportErrors)}], calls=[{string.Join(", ", calls)}]";
            }

            var preparationSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var publicationHistoryRestored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var publicationHistoryUnavailable = new TaskCompletionSource<DateTimeOffset>(TaskCreationOptions.RunContinuationsAsynchronously);
            // 2026-12-18: TEST-MCP-229/ac-PluginRecoveryControls. Separate hub acceptance, delayed reply, and the node's next poll.
            var restartOrdinaryRetry = restartOrdinaryPublisher || restartBoundary
                ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
                : null;
            var acceptedOrdinaryReply = loseOrdinaryReply || holdOrdinaryReply || restartAfterPublication ||
                (restartOrdinaryPublisher && !restartAtWorkerCommit)
                ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
                : null;
            var releaseOrdinaryReply = holdOrdinaryReply
                ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
                : null;
            var polledAfterOrdinaryReply = holdOrdinaryReply
                ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
                : null;
            var recoveryWriteInterrupted = 0;
            string? recoveryHeadAtFailure = null;
            long recoveryGenerationAtFailure = 0;
            var joinPrepareInterrupted = 0;
            var hubAuditFile = Path.Combine(directory.FullName, "hub-audit-original.db");
            var restoredAuditFile = Path.Combine(directory.FullName, "hub-audit-restored.db");
            const string issuerUri = "https://federation-issuer.test";
            var gateDirectory = Path.Combine(directory.FullName, "federation-branch-gates");
            await using var gateway = restartGateway ? CreateEndpointProcess(issuerOnly: false) : null;
            await using var issuerProcess = restartIssuer ? CreateEndpointProcess(issuerOnly: true) : null;
            var isolated = gateway ?? issuerProcess;
            using var forwarder = isolated is null ? null : CreateClient(isolated.Listener, certificate);
            if (isolated is not null)
                await isolated.StartAsync(cancellationToken);

            // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Use the shared disposable stores
            // and branch gates, while only the selected real component runs in a separate process.
            Phase8GatewayProcess CreateEndpointProcess(bool issuerOnly)
            {
                Assert.Equal("sqlite", controlProviderKey);
                Assert.NotNull(native);
                var home = directory.CreateSubdirectory(issuerOnly ? "issuer-publication" : "gateway-publication").FullName;
                var options = new Phase8GatewayProcess.Input(home, NativeCandidateUpload.ReserveLoopbackPort(),
                    certificate.Export(X509ContentType.Pkcs12), hubOptions,
                    configuration.AsEnumerable().ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase),
                    identityDatabases.ConfigurationConnection, identityDatabases.OperationalConnection, provider.ConnectionString,
                    gateDirectory, issuerUri, issuerOnly);
                return new(options, origin => CreateClient(origin, certificate));
            }

            // 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
            // Run the same authenticated endpoint against each hub's independently owned audit store.
            async Task<WebApplication> StartHubAsync(FederationHubPublicRepositories publicRepositories,
                FederationHubEnrollmentStore controlStore, IConfiguration hubConfiguration, string? auditFile = null)
            {
                var builder = WebApplication.CreateSlimBuilder();
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, native?.Origin.Port ?? 0, listener =>
                {
                    listener.Protocols = HttpProtocols.Http1AndHttp2;
                    listener.UseHttps(certificate);
                }));
                builder.Services.AddGrpc();
                var identityBuilder = builder.Services.AddIdentityServer(issuer =>
                {
                    issuer.IssuerUri = issuerUri;
                    issuer.EmitStaticAudienceClaim = true;
                    issuer.KeyManagement.Enabled = false;
                }).AddSigningCredential(certificate);
                stores.AddTo(identityBuilder);
                builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(hubOptions));
                builder.Services.AddSingleton(publicRepositories);
                builder.Services.AddSingleton(controlStore);
                builder.Services.AddSingleton(_ => new FederationNativeRemoteCatalog(hubOptions, hubConfiguration));
                builder.Services.AddSingleton<FederationHubCandidateValidator>();
                builder.Services.AddSingleton<FederationHubRecovery>();
                builder.Services.AddSingleton<ISessionLogSanitizer, SessionLogSanitizer>();
                builder.Services.AddOptions<SessionLogSanitizationOptions>();
                builder.Services.AddScoped<FederationReferenceTokenAdmission>();
                builder.Services.AddSingleton(services => new FederationBranchEditLeaseStore(
                    services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, gateDirectory));

                if (auditFile is not null)
                {
                    builder.Services.AddDbContext<QBrainAi.Support.Mcp.Storage.McpDbContext>(
                        options => ConfigureRestartAuditStore(options, auditFile, auditStoreProvider));
                    builder.Services.AddSingleton<FederationAuditLedger>();
                    builder.Services.AddSingleton(TimeProvider.System);
                }

                if (retainReviews || effectIsolation)
                {
                    var receiptFile = Path.Combine(directory.FullName, retainReviews ? "protected-review.db" : "effect-control.db");
                    builder.Services.AddDbContext<QBrainAi.Support.Mcp.Storage.McpDbContext>(
                        options => options.UseSqlite($"Data Source={receiptFile};Pooling=False"));
                }
                if (effectIsolation)
                {
                    builder.Services.AddSingleton<FederationAuditLedger>();
                    builder.Services.AddSingleton(TimeProvider.System);
                }
                if (retainReviews)
                {
                    builder.Services.AddSingleton(services => new FederationHubReviewReceiptStore(
                        services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
                        Path.Combine(directory.FullName, "protected-review-retention")));
                }

                var host = builder.Build();
                try
                {
                    if (ordinaryUpload)
                    {
                        host.Use(async (context, next) =>
                        {
                            if (context.Request.Path == "/qbrainai/federation/control/poll" &&
                                releaseOrdinaryReply?.Task.IsCompletedSuccessfully == true)
                                polledAfterOrdinaryReply?.TrySetResult();

                            var path = context.Request.Path;
                            var preparing = path == "/qbrainai/federation/publication/prepare";
                            if (partitionPublicationHistory && !publicationHistoryRestored.Task.IsCompleted &&
                                (preparing || (publicationHistoryUnavailable.Task.IsCompleted &&
                                    (path.StartsWithSegments("/qbrainai/federation/publication") ||
                                     path.StartsWithSegments("/dolt.services.remotesapi.v1alpha1.ChunkStoreService") ||
                                     path.StartsWithSegments(FederationNativeRemoteCatalog.ObjectPathPrefix.TrimEnd('/'))))))
                            {
                                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                                publicationHistoryUnavailable.TrySetResult(DateTimeOffset.Now);
                                if (preparing)
                                    preparationSeen.TrySetResult();
                                return;
                            }

                            if (preparing)
                            {
                                preparationSeen.TrySetResult();
                                if ((restartAtWorkerCommit || restartBeforePublication || acceptedOrdinaryReply?.Task.IsCompleted == true) &&
                                    restartOrdinaryRetry?.Task.IsCompletedSuccessfully != true)
                                {
                                    // Keep retries pending until the plugin resumes or the ordinary node closes for restart.
                                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                                    return;
                                }
                            }

                            if (acceptedOrdinaryReply is null || context.Request.Path != "/qbrainai/federation/publication/accept")
                            {
                                await next(context);
                                return;
                            }

                            // 2026-12-17: FR-MCP-181 ac-PluginRecoveryControls and TEST-MCP-229.
                            // Run normal acceptance, withhold its bytes, then close the connection after commit.
                            var destination = context.Response.Body;
                            await using var buffered = new MemoryStream();
                            context.Response.Body = buffered;
                            try
                            {
                                await next(context);
                            }
                            finally
                            {
                                context.Response.Body = destination;
                            }

                            if (observeCredentialRefusal)
                                TestContext.Current.TestOutputHelper?.WriteLine(
                                    "Protected publication accept returned HTTP {0}.", context.Response.StatusCode);

                            if (context.Response.StatusCode == StatusCodes.Status200OK)
                            {
                                if (releaseOrdinaryReply is null)
                                {
                                    if (!restartAfterPublication || !acceptedOrdinaryReply.Task.IsCompleted)
                                    {
                                        context.Abort();
                                        acceptedOrdinaryReply.TrySetResult();
                                        return;
                                    }
                                }
                                else
                                {
                                    acceptedOrdinaryReply.TrySetResult();
                                    await releaseOrdinaryReply.Task.WaitAsync(context.RequestAborted);
                                }
                            }

                            buffered.Position = 0;
                            await buffered.CopyToAsync(destination, context.RequestAborted);
                        });
                    }
                    if (ordinaryReceive || workerReview || recoveryBackend is not null || publicationCase == nameof(Polling.PollingCase.RepeatedRead))
                    {
                        host.Use(async (context, next) =>
                        {
                            var path = context.Request.Path.Value ?? "";
                            var operation = path switch
                            {
                                "/connect/token" => "grant",
                                "/qbrainai/federation/control/poll" => "poll",
                                "/qbrainai/federation/control/claim" => "claim",
                                "/qbrainai/federation/control/report" => "report",
                                FederationReviewRetentionEndpoint.PrepareRoute => "review-prepare",
                                FederationReviewRetentionEndpoint.RetainRoute => "review-retain",
                                "/qbrainai/federation/publication/prepare" => "publication-prepare",
                                "/qbrainai/federation/publication/accept" => "publication-accept",
                                _ when path.StartsWith(FederationNativeRemoteCatalog.ObjectPathPrefix, StringComparison.Ordinal) =>
                                    "native-object-" + context.Request.Method,
                                _ when context.Request.ContentType?.StartsWith("application/grpc", StringComparison.Ordinal) is true =>
                                    "native-grpc-" + path[(path.LastIndexOf('/') + 1)..],
                                _ => null,
                            };
                            if (operation is null)
                            {
                                await next(context);
                                return;
                            }

                            synchronizationTrace.AddOrUpdate((operation, 0), 1, static (_, count) => count + 1);
                            if (automaticJoin && operation == "publication-prepare" &&
                                Interlocked.CompareExchange(ref joinPrepareInterrupted, 1, 0) == 0)
                            {
                                // 2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain and TEST-MCP-235.
                                // Leave J1 and the local M1 intent intact on the published C0.
                                await Results.Json(new FederationEnrollmentError(1, "remote_unavailable", "Injected join interruption.",
                                    null, Atlas, "main", true, null), FederationEnrollmentJsonContext.Default.FederationEnrollmentError,
                                    statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
                                return;
                            }

                            if (!automaticJoin && !automaticUpload && recoveryBackend is not null && operation == "native-object-PUT" &&
                                Interlocked.CompareExchange(ref recoveryWriteInterrupted, 1, 0) == 0)
                            {
                                // 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
                                // Refuse one native write and record the independently observed public state before retry.
                                recoveryHeadAtFailure = await publicRepositories.ReadHeadAsync(Atlas, "main", cancellationToken);
                                var targetAtFailure = await controlStore.ReadOrInitializeTargetAsync(Atlas, "main",
                                    recoveryHeadAtFailure, cancellationToken);
                                recoveryGenerationAtFailure = targetAtFailure.Generation;
                                context.Response.StatusCode = 503;
                                synchronizationTrace.AddOrUpdate((operation, 503), 1, static (_, count) => count + 1);
                                return;
                            }
                            if (operation == "report")
                            {
                                // 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
                                // Keep the public report error code in fixture evidence without logging the response body.
                                var destination = context.Response.Body;
                                await using var capture = new MemoryStream();
                                context.Response.Body = capture;
                                try
                                {
                                    await next(context);
                                    if (context.Response.StatusCode == StatusCodes.Status409Conflict)
                                    {
                                        capture.Position = 0;
                                        var failure = await JsonSerializer.DeserializeAsync(capture,
                                            FederationEnrollmentJsonContext.Default.FederationEnrollmentError, context.RequestAborted);
                                        if (failure?.Code is { Length: > 0 and <= 64 } code &&
                                            code.All(character => char.IsAsciiLetterLower(character) || character == '_'))
                                            reportErrors.Enqueue(code);
                                    }

                                    capture.Position = 0;
                                    await capture.CopyToAsync(destination, context.RequestAborted);
                                }
                                finally
                                {
                                    context.Response.Body = destination;
                                }
                            }
                            else
                            {
                                await next(context);
                            }

                            var trailers = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseTrailersFeature>()?.Trailers;
                            var grpcStatus = trailers?["grpc-status"].ToString();
                            if (string.IsNullOrEmpty(grpcStatus))
                                grpcStatus = context.Response.Headers["grpc-status"].ToString();
                            var status = int.TryParse(grpcStatus, out var grpc) ? 600 + grpc : context.Response.StatusCode;
                            synchronizationTrace.AddOrUpdate((operation, status), 1, static (_, count) => count + 1);
                        });
                    }

                    if (issuerProcess is not null)
                    {
                        host.Use(async (context, next) =>
                        {
                            if (Phase8GatewayProcess.IsIssuerPath(context.Request.Path))
                                await issuerProcess.ForwardAsync(context, forwarder!);
                            else
                                await next(context);
                        });
                    }
                    host.UseIdentityServer();
                    if (gateway is not null)
                    {
                        host.Use(async (context, next) =>
                        {
                            if (Phase8GatewayProcess.IsGatewayPath(context.Request.Path))
                                await gateway.ForwardAsync(context, forwarder!);
                            else
                                await next(context);
                        });
                    }
                    else if (native is not null)
                        FederationNativeRemoteGateway.Map(host);
                    FederationPublicationEndpoint.Map(host);
                    FederationHumanIdEndpoint.Map(host);
                    FederationSyncEndpoint.Map(host);
                    if (retainReviews)
                        FederationReviewRetentionEndpoint.Map(host);
                    if (effectIsolation)
                        FederationAuditEndpoint.Map(host);
                    if (retainReviews || effectIsolation)
                    {
                        await using var scope = host.Services.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<QBrainAi.Support.Mcp.Storage.McpDbContext>()
                            .Database.EnsureCreatedAsync(cancellationToken);
                    }
                    if (auditFile is not null)
                    {
                        FederationAuditEndpoint.Map(host);
                        await using var scope = host.Services.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<QBrainAi.Support.Mcp.Storage.McpDbContext>()
                            .Database.EnsureCreatedAsync(cancellationToken);
                    }

                    await stores.InitializeAsync(host.Services, cancellationToken);
                    await host.StartAsync(cancellationToken);
                    return host;
                }
                catch
                {
                    await host.DisposeAsync();
                    throw;
                }
            }

            await using var app = await StartHubAsync(repositories, enrollment, configuration,
                reconcileRestoreAudit || automaticJoin || partitionPublicationHistory || restartBoundary ? hubAuditFile : null);
            using var client = CreateClient(new Uri(GetAddress(app)), certificate);
            if (effectIsolation)
            {
                Assert.NotNull(native);
                var route = new FederationProjectRoute(Atlas, Node, Owner, directory.FullName,
                    FederationProjectRoute.SeedRecoverySchema, "main", uploadConnection, "AA");
                var remote = native.Remote with { Endpoint = new Uri(native.Origin, "atlas/public") };
                var senderAuditToken = await IssueAsync(client, auditScope, alternativeSecret, cancellationToken,
                    clientId: "fed.node." + secondNode);
                var ledger = app.Services.GetRequiredService<FederationAuditLedger>();
                await VerifyOrdinaryEffectReceiverAsync(route, secondNode, uploadConnection, expectedHead, receiverBase, remote,
                    certificate.GetCertHashString(HashAlgorithmName.SHA256), secret, enrollment, provider, ledger, client, senderAuditToken,
                    cancellationToken);
                return;
            }
            // 2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, TR-MCP-FEDERATION-014 and TEST-MCP-235.
            if (automaticJoin)
            {
                Assert.NotNull(native);
                NativeBackendFixture? refreshedReader = null;
                WebApplication? reopenedHub = null;
                try
                {
                    await VerifyAuthenticatedJoinAsync(directory, native.Remote with { Endpoint = new Uri(native.Origin, "atlas/public") },
                        certificate.GetCertHashString(HashAlgorithmName.SHA256), secret, uploadConnection, publicConnection,
                        expectedHead, enrollment, async () =>
                        {
                            await native.MirrorPublicHeadAsync(publicConnection, cancellationToken);
                            // This disposable read server caches its first opened detached store. Production reads the hub's authorized public store.
                            await app.StopAsync(cancellationToken);
                            refreshedReader = await NativeBackendFixture.StartAsync(FederationPinnedCloneBindingTests.GetPinnedUploadInputs().Backend,
                                Path.Combine(directory.FullName, "native-backend"), native.Origin, cancellationToken);
                            var readRoute = Assert.Single(hubOptions.HubPublicRepositories, item => item.ProjectId == Atlas);
                            readRoute.PrivateRemoteGrpcOrigin = refreshedReader.Grpc;
                            readRoute.PrivateRemoteObjectOrigin = refreshedReader.Objects;
                            readRoute.PrivateRemoteCredentialName = "refreshed-join-read";
                            var refreshedConfiguration = new ConfigurationBuilder().AddConfiguration(configuration)
                                .AddInMemoryCollection(new Dictionary<string, string?>
                                {
                                    ["Mcp:Federation:BackendCredentials:refreshed-join-read"] = refreshedReader.Credential,
                                }).Build();
                            reopenedHub = await StartHubAsync(new(hubOptions, refreshedConfiguration, runtime), enrollment,
                                refreshedConfiguration, hubAuditFile);
                            return reopenedHub.Services.GetRequiredService<FederationAuditLedger>();
                        }, resumeJoinThroughMcp, cancellationToken);
                }
                finally
                {
                    if (reopenedHub is not null)
                        await reopenedHub.DisposeAsync();
                    if (refreshedReader is not null)
                        await refreshedReader.DisposeAsync();
                }
                return;
            }

            if (automaticUpload)
            {
                Assert.NotNull(native);
                var routes = app.Services.GetRequiredService<FederationNativeRemoteCatalog>();
                var hasStatic = routes.TryResolveUpload(Atlas, Node, RequestA, out _);
                var writer = await IssueAsync(client, publishScope, secret, cancellationToken);
                var command = new FederationPublicationRequest(Atlas, "main", RequestA, candidateHead,
                    expectedHead, target.HubEpoch);
                using var unprepared = await SubmitPublicationAsync(client, writer, command, cancellationToken);
                Assert.Equal(HttpStatusCode.Forbidden, unprepared.StatusCode);
                var beforePreparation = await ReadHeadAsync(publicConnection, "main", cancellationToken);
                var probe = new NativePreparationProbe(client, writer, writer, enrollment, publicConnection,
                    command, candidateHead, cancellationToken);
                var prepared = await probe.PrepareAsync(RequestA, "A1");
                Assert.Equal((200, "C0"), (prepared.Status, prepared.ExpectedHead));
                Assert.NotNull(prepared.Selector);
                var replay = await probe.PrepareAsync(RequestA, "A1");
                var uploader = await IssueAsync(client, publishScope, secret, cancellationToken, RequestA);
                await native.PushPreparedAsync(prepared.Selector, uploader, cancellationToken);
                var beforeAcceptance = await ReadHeadAsync(publicConnection, "main", cancellationToken);

                await app.StopAsync(cancellationToken);
                await using var restarted = await StartHubAsync(new(hubOptions, configuration, runtime),
                    new FederationHubEnrollmentStore(provider, TimeProvider.System), configuration);
                using var retry = CreateClient(new Uri(GetAddress(restarted)), certificate);
                var retryWriter = await IssueAsync(retry, publishScope, secret, cancellationToken);
                using var accepted = await SubmitPublicationAsync(retry, retryWriter, command, cancellationToken);
                Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
                var receipt = Assert.IsType<FederationHubPublicationReceipt>(await accepted.Content.ReadFromJsonAsync(
                    FederationPublicationJsonContext.Default.FederationHubPublicationReceipt, cancellationToken));
                Assert.Equal((RequestA, candidateHead, 1L), (receipt.RequestId, receipt.PublishedHead, receipt.PublishedGeneration));
                var publishedHead = await ReadHeadAsync(publicConnection, "main", cancellationToken);
                AssertPublication(
                    RequestA, expectedHead, candidateHead, new(hasStatic, beforePreparation, prepared.Selector,
                        replay.Selector, beforeAcceptance, publishedHead));
                return;
            }

            if (publicationCase == "Preparation")
            {
                var firstWriter = await IssueAsync(client, publishScope, secret, cancellationToken);
                var secondWriter = await IssueAsync(client, publishScope, alternativeSecret, cancellationToken,
                    clientId: "fed.node." + secondNode);
                await AssertPreparationAsync(new NativePreparationProbe(client, firstWriter, secondWriter, enrollment,
                    publicConnection, new(Atlas, "main", RequestB, alternativeHead, expectedHead, target.HubEpoch),
                    candidateHead, cancellationToken));
                return;
            }

            if (native is not null && publicationCase == "ReviewPins")
            {
                var routes = app.Services.GetRequiredService<FederationNativeRemoteCatalog>();
                Assert.Equal("unauthorized_project",
                    Assert.Throws<FederationHistoryException>(() => routes.ResolveUpload(Atlas, Node, RequestA)).Code);
                Assert.Equal(RequestA, routes.ResolveReviewIngress(Atlas, Node).Upload?.RequestId);
                Assert.Equal("unauthorized_project",
                    Assert.Throws<FederationHistoryException>(() => routes.ResolveReviewIngress(Atlas, secondNode)).Code);
                await RunPublicationFixtureSqlAsync(alternative, "UPDATE TodoItems SET Title='incoming review' WHERE Id='T1'", cancellationToken);
                await RunPublicationFixtureSqlAsync(alternative, "CALL DOLT_COMMIT('-Am', 'incoming review')", cancellationToken);
                await native.VerifyReviewPinTransportAsync(client, secret, uploadConnection, alternative, expectedHead, candidateHead,
                    Path.Combine(directory.FullName, "protected-review-retention"), cancellationToken);
                Assert.Equal(expectedHead, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                Assert.Equal(expectedHead, await ReadHeadAsync(dolt.ProjectConnection, "main", cancellationToken));
                return;
            }

            if (native is not null && ordinaryUpload)
            {
                var route = new FederationProjectRoute(Atlas, Node, Owner, directory.FullName,
                    FederationProjectRoute.SeedRecoverySchema, "main", uploadConnection, "AA");
                FederationHubPublicationReceipt? beforeRestart = null;
                async Task ObserveRestartAsync(string head)
                {
                    var original = new FederationPublicationRequest(Atlas, "main", RequestA, head, expectedHead, target.HubEpoch);
                    beforeRestart = await enrollment.ReadPublicationReceiptAsync(Node, original, cancellationToken);
                    var publicHead = await ReadHeadAsync(publicConnection, "main", cancellationToken);
                    if (restartAtWorkerCommit)
                    {
                        Assert.Null(beforeRestart);
                        Assert.Null(await enrollment.ReadPreparedPublicationAsync(Node, Atlas, "main", RequestA, head, cancellationToken));
                        Assert.Equal(expectedHead, publicHead);
                        Assert.Equal(expectedHead, await ReadHeadAsync(dolt.ProjectConnection, "main", cancellationToken));
                        Assert.Equal("hub draft", await RunPublicationFixtureSqlAsync(dolt.ProjectConnection,
                            "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                        TestContext.Current.TestOutputHelper?.WriteLine(
                            $"Original worker exited before any hub preparation or receipt. Public base {publicHead}, local commit {head}, epoch {target.HubEpoch}.");
                    }
                    else
                    {
                        Assert.IsType<FederationHubPublicationReceipt>(beforeRestart);
                        Assert.Equal(head, publicHead);
                    }
                    restartOrdinaryRetry!.SetResult();
                }

                var baselineTitle = partitionPublicationHistory
                    ? await RunPublicationFixtureSqlAsync(publicConnection, "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken)
                    : null;
                async Task ObservePartitionAsync(FederationPublicationIntent intent)
                {
                    var started = await publicationHistoryUnavailable.Task.WaitAsync(cancellationToken);
                    var original = new FederationPublicationRequest(Atlas, "main", intent.RequestId, intent.Head,
                        expectedHead, target.HubEpoch);
                    Assert.Null(await enrollment.ReadPreparedPublicationAsync(Node, Atlas, "main", intent.RequestId, intent.Head, cancellationToken));
                    Assert.Null(await enrollment.ReadPublicationReceiptAsync(Node, original, cancellationToken));
                    Assert.Equal(expectedHead, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                    Assert.Equal(expectedHead, await ReadHeadAsync(dolt.ProjectConnection, "main", cancellationToken));
                    Assert.Equal(baselineTitle, await RunPublicationFixtureSqlAsync(publicConnection,
                        "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                    Assert.Equal("node candidate", await RunPublicationFixtureSqlAsync(uploadConnection,
                        "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                    Assert.Equal("hub draft", await RunPublicationFixtureSqlAsync(dolt.ProjectConnection,
                        "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));

                    var readGrant = await IssueAsync(client, readScope, secret, cancellationToken);
                    using var channel = GrpcChannel.ForAddress(native.Origin, new GrpcChannelOptions { HttpClient = client });
                    var history = new ChunkStoreService.ChunkStoreServiceClient(channel);
                    using var unavailable = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
                        NativeHeaders(readGrant), cancellationToken: cancellationToken);
                    var refusal = await Assert.ThrowsAsync<RpcException>(() => unavailable.ResponseAsync);
                    Assert.Equal(StatusCode.Unavailable, refusal.StatusCode);

                    var controlGrant = await IssueAsync(client, controlScope, secret, cancellationToken);
                    using var poll = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/control/poll")
                    {
                        Content = JsonContent.Create(new FederationSyncPollRequest(Atlas, "main"),
                            FederationSyncJsonContext.Default.FederationSyncPollRequest),
                    };
                    poll.Headers.Authorization = new AuthenticationHeaderValue("Bearer", controlGrant);
                    using var response = await client.SendAsync(poll, cancellationToken);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    var state = Assert.IsType<FederationSyncPoll>(await response.Content.ReadFromJsonAsync(
                        FederationSyncJsonContext.Default.FederationSyncPoll, cancellationToken));
                    Assert.Equal(target.HubEpoch, state.HubEpoch);
                    Assert.Equal(expectedHead, Assert.Single(state.Subscriptions).PublishedHead);

                    var auditGrant = await IssueAsync(client, auditScope, secret, cancellationToken);
                    var audit = new FederationAuditHttpTransport(client, (_, _) => ValueTask.FromResult(auditGrant),
                        () => true, state.HubEpoch);
                    var probeKey = new FederationAuditRecordKey(intent.RequestId, new string('0', 64));
                    Assert.Equal(probeKey, Assert.Single(await audit.RequestMissingAsync(Atlas, [probeKey], cancellationToken)));

                    publicationHistoryRestored.SetResult();
                    using var restored = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
                        NativeHeaders(readGrant), cancellationToken: cancellationToken);
                    Assert.False((await restored.ResponseAsync).RootHash.IsEmpty);
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Publication/history unavailable {started:s} through {DateTimeOffset.Now:s}. " +
                        $"Control, audit and issuer available. Base {expectedHead}, local {intent.Head}, epoch {state.HubEpoch}, request {intent.RequestId}.");
                }

                FederationHubPublicationReceipt? boundaryReceipt = null;
                async Task ObserveDoltRestartAsync(FederationPublicationIntent intent)
                {
                    await ObserveBoundaryRestartAsync(intent.RequestId, intent.Head, async _ =>
                    {
                        var processes = await dolt.RestartOnOriginalPortAsync(cancellationToken);
                        var phase = restartBeforePublication ? "commit" : "publication";
                        TestContext.Current.TestOutputHelper?.WriteLine(
                            $"Dolt {phase} process {processes.OriginalPid} stopped at {processes.Stopped:s}; " +
                            $"replacement {processes.ReplacementPid} ready on original endpoint at {processes.Ready:s}.");
                    });
                }

                // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Measure the real gateway outage
                // through the worker's ordinary origin and verify the independent paths during that interval.
                async Task ObserveGatewayRestartAsync(FederationPublicationIntent intent) =>
                    await ObserveBoundaryRestartAsync(intent.RequestId, intent.Head, async _ =>
                    {
                        var process = Assert.IsType<Phase8GatewayProcess>(gateway);
                        Assert.Equal(restartAfterPublication, process.NativeCommits > 0);
                        var historyGrant = await IssueAsync(client, readScope, secret, cancellationToken);
                        var witness = await ReadPendingControlWitnessAsync(intent);
                        await process.RestartAsync(NativeHeaders(historyGrant), async () =>
                        {
                            await VerifyControlWitnessAsync(await IssueWitnessGrantAsync(), witness);
                            var auditGrant = await IssueAsync(client, auditScope, secret, cancellationToken);
                            var audit = new FederationAuditHttpTransport(client, (_, _) => ValueTask.FromResult(auditGrant),
                                () => true, target.HubEpoch);
                            var missing = new FederationAuditRecordKey(intent.RequestId, new string('0', 64));
                            Assert.Equal(missing, Assert.Single(await audit.RequestMissingAsync(Atlas, [missing], cancellationToken)));
                            TestContext.Current.TestOutputHelper?.WriteLine(
                                "Native gateway was unavailable through the ordinary origin while identity, control and audit remained available.");
                        }, cancellationToken, client.BaseAddress);
                    });

                // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Issue before and after through the
                // normal origin and keep previously granted access to independent routes during the outage.
                async Task ObserveIssuerRestartAsync(FederationPublicationIntent intent) =>
                    await ObserveBoundaryRestartAsync(intent.RequestId, intent.Head, async _ =>
                    {
                        var process = Assert.IsType<Phase8GatewayProcess>(issuerProcess);
                        var controlGrant = await IssueWitnessGrantAsync();
                        var historyGrant = await IssueAsync(client, readScope, secret, cancellationToken);
                        var auditGrant = await IssueAsync(client, auditScope, secret, cancellationToken);
                        var witness = await ReadPendingControlWitnessAsync(intent);
                        await process.RestartIssuerAsync(() => IssueAsync(client, readScope, secret, cancellationToken), async () =>
                        {
                            using var denied = await RequestGrantAsync(client, readScope, secret, cancellationToken);
                            Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.StatusCode);
                            await VerifyControlWitnessAsync(controlGrant, witness);
                            using var channel = GrpcChannel.ForAddress(client.BaseAddress!, new GrpcChannelOptions { HttpClient = client });
                            var history = new ChunkStoreService.ChunkStoreServiceClient(channel);
                            using var root = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
                                NativeHeaders(historyGrant), cancellationToken: cancellationToken);
                            Assert.NotEmpty((await root.ResponseAsync).RootHash);
                            var audit = new FederationAuditHttpTransport(client, (_, _) => ValueTask.FromResult(auditGrant),
                                () => true, target.HubEpoch);
                            var missing = new FederationAuditRecordKey(intent.RequestId, new string('0', 64));
                            Assert.Equal(missing, Assert.Single(await audit.RequestMissingAsync(Atlas, [missing], cancellationToken)));
                            TestContext.Current.TestOutputHelper?.WriteLine(
                                "Identity issuance returned 503 through the ordinary origin while control, native history and audit remained available.");
                        }, cancellationToken);
                    });

                // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Restart the owned control store
                // while the normal host and its independent issuer, project and audit stores stay up.
                async Task ObserveControlStoreRestartAsync(FederationPublicationIntent intent) =>
                    await ObserveBoundaryRestartAsync(intent.RequestId, intent.Head, async auditRecord =>
                    {
                        var store = Assert.IsType<LocalProjectDoltFixture>(controlStore);
                        var witness = await ReadPendingControlWitnessAsync(intent);
                        var witnessGrant = await IssueWitnessGrantAsync();
                        await VerifyControlWitnessAsync(witnessGrant, witness);
                        var expectedPublicHead = restartAfterPublication ? intent.Head : expectedHead;
                        var processes = await store.RestartOnOriginalPortAsync(cancellationToken, async () =>
                        {
                            Assert.Equal(HttpStatusCode.ServiceUnavailable, await PollWitnessStatusAsync(witnessGrant));

                            var readGrant = await IssueAsync(client, readScope, secret, cancellationToken);
                            using var channel = GrpcChannel.ForAddress(client.BaseAddress!, new GrpcChannelOptions { HttpClient = client });
                            var history = new ChunkStoreService.ChunkStoreServiceClient(channel);
                            using var root = history.RootAsync(new RootRequest { RepoPath = "atlas/public" },
                                NativeHeaders(readGrant), cancellationToken: cancellationToken);
                            var refusal = await Assert.ThrowsAsync<RpcException>(async () => await root.ResponseAsync);
                            Assert.Equal(StatusCode.Unavailable, refusal.StatusCode);

                            var auditGrant = await IssueAsync(client, auditScope, secret, cancellationToken);
                            var key = new FederationAuditRecordKey(auditRecord.RecordId, auditRecord.PayloadHash);
                            using var inventory = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/audit/inventory")
                            {
                                Content = JsonContent.Create(new FederationAuditInventoryRequest(Atlas, witness.HubEpoch, [key]),
                                    FederationAuditJsonContext.Default.FederationAuditInventoryRequest),
                            };
                            inventory.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auditGrant);
                            using var response = await client.SendAsync(inventory, cancellationToken);
                            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

                            var snapshots = await ReadDoltRestartSnapshotsAsync([publicConnection, dolt.ProjectConnection], cancellationToken);
                            Assert.Equal(new[] { expectedPublicHead, expectedHead }, snapshots.Select(snapshot => snapshot.State.Head));
                            var retained = await app.Services.GetRequiredService<FederationAuditLedger>().ReadAsync(Atlas, Node, cancellationToken);
                            Assert.Equal(auditRecord, Assert.Single(retained, item => item.RecordId == auditRecord.RecordId));
                            TestContext.Current.TestOutputHelper?.WriteLine(
                                "Control poll, native history and audit inventory refused while the issuer and retained project and audit stores remained available.");
                        });
                        await VerifyControlWitnessAsync(witnessGrant, witness);
                        TestContext.Current.TestOutputHelper?.WriteLine(
                            $"Control-store process {processes.OriginalPid} stopped at {processes.Stopped:s}; " +
                            $"replacement {processes.ReplacementPid} ready at {processes.Ready:s} on the original endpoint in epoch {witness.HubEpoch}.");
                    });

                // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. While the audit store is unavailable,
                // an independent enrolled peer and the native public route still authorize read-only work.
                async Task ObserveAuditStoreRestartAsync(FederationPublicationIntent intent) =>
                    await ObserveBoundaryRestartAsync(intent.RequestId, intent.Head, async record =>
                    {
                        var store = Assert.IsType<LocalProjectDoltFixture>(auditStore);
                        var witness = await ReadPendingControlWitnessAsync(intent);
                        var controlGrant = await IssueWitnessGrantAsync();
                        await VerifyControlWitnessAsync(controlGrant, witness);
                        var grant = await IssueAsync(client, auditScope, secret, cancellationToken);
                        var transport = new FederationAuditHttpTransport(client, (_, _) => ValueTask.FromResult(grant),
                            () => true, witness.HubEpoch);
                        var ledger = app.Services.GetRequiredService<FederationAuditLedger>();
                        await VerifyAuditStoreRestartAsync(store, directory, transport, ledger, record, async () =>
                        {
                            await VerifyControlWitnessAsync(controlGrant, witness);
                            await VerifyNativeHistoryAvailableAsync(client, readScope, secret, "fed.node." + Node, cancellationToken);
                        }, cancellationToken);
                        await VerifyControlWitnessAsync(controlGrant, witness);
                    });

                async Task<HttpStatusCode> PollWitnessStatusAsync(string grant)
                {
                    using var poll = CreateWitnessPoll(grant);
                    using var response = await client.SendAsync(poll, cancellationToken);
                    return response.StatusCode;
                }

                // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The separately enrolled witness
                // never runs a worker, so its exact pending subscription does not depend on writer timing.
                Task<string> IssueWitnessGrantAsync() =>
                    IssueAsync(client, controlScope, alternativeSecret, cancellationToken, clientId: "fed.node." + secondNode);

                async Task<FederationSyncPoll> ReadPendingControlWitnessAsync(FederationPublicationIntent intent)
                {
                    var witness = await enrollment.PollAsync(Atlas, "main", secondNode, secondOwner, cancellationToken);
                    var pending = Assert.Single(witness.Subscriptions);
                    Assert.Equal(target.HubEpoch, witness.HubEpoch);
                    Assert.Equal(restartAfterPublication ? intent.Head : expectedHead, pending.PublishedHead);
                    Assert.Equal(restartAfterPublication ? 1L : 0L, pending.PublishedGeneration);
                    return witness;
                }

                HttpRequestMessage CreateWitnessPoll(string grant)
                {
                    var poll = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/control/poll")
                    {
                        Content = JsonContent.Create(new FederationSyncPollRequest(Atlas, "main"),
                            FederationSyncJsonContext.Default.FederationSyncPollRequest),
                    };
                    poll.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant);
                    return poll;
                }

                async Task VerifyControlWitnessAsync(string grant, FederationSyncPoll before)
                {
                    using var poll = CreateWitnessPoll(grant);
                    using var response = await client.SendAsync(poll, cancellationToken);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    var state = Assert.IsType<FederationSyncPoll>(await response.Content.ReadFromJsonAsync(
                        FederationSyncJsonContext.Default.FederationSyncPoll, cancellationToken));
                    var expected = Assert.Single(before.Subscriptions);
                    Assert.Equal(before.HubEpoch, state.HubEpoch);
                    Assert.Equal(expected, Assert.Single(state.Subscriptions));
                    var retained = await enrollment.PollAsync(Atlas, "main", secondNode, secondOwner, cancellationToken);
                    Assert.Equal(expected, Assert.Single(retained.Subscriptions));
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Control witness retained pending head {expected.PublishedHead}, epoch {before.HubEpoch}, generation {expected.PublishedGeneration} without acknowledgement.");
                }

                // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Independently read durable project,
                // published and control data at the actual fault boundary, with the same assertions for each component.
                async Task ObserveBoundaryRestartAsync(Guid requestId, string head, Func<FederationAuditRecord, Task> restart)
                {
                    if (restartAfterPublication)
                        await acceptedOrdinaryReply!.Task.WaitAsync(cancellationToken);
                    var request = new FederationPublicationRequest(Atlas, "main", requestId, head, expectedHead, target.HubEpoch);
                    var publicHead = restartBeforePublication ? expectedHead : head;
                    await RunPublicationFixtureSqlAsync(dolt.ProjectConnection,
                        "CALL DOLT_BRANCH('feature/retained-draft')", cancellationToken);
                    var connections = new[] { uploadConnection, publicConnection, dolt.ProjectConnection };
                    var before = await ReadDoltRestartSnapshotsAsync(connections, cancellationToken);
                    Assert.Equal(new[] { head, publicHead, expectedHead }, before.Select(snapshot => snapshot.State.Head));
                    Assert.Equal("node candidate", before[0].Title);
                    Assert.Equal("hub draft", before[2].Title);
                    Assert.True(before[2].State.Dirty);
                    Assert.Contains($"feature/retained-draft={expectedHead}", before[2].Refs);
                    var prepared = await enrollment.ReadPreparedPublicationAsync(Node, Atlas, "main", requestId,
                        head, cancellationToken);
                    boundaryReceipt = await enrollment.ReadPublicationReceiptAsync(Node, request, cancellationToken);
                    if (restartBeforePublication)
                    {
                        Assert.Null(prepared);
                        Assert.Null(boundaryReceipt);
                    }
                    else
                    {
                        Assert.Equal(request, prepared);
                        var prior = Assert.IsType<FederationHubPublicationReceipt>(boundaryReceipt);
                        Assert.Equal((publicHead, 1L, target.HubEpoch),
                            (prior.PublishedHead, prior.PublishedGeneration, prior.HubEpoch));
                    }

                    var payload = JsonSerializer.Serialize(new { kind = $"{restartComponent}-restart-witness" });
                    var auditRecord = new FederationAuditRecord(Node, Guid.NewGuid(), Atlas, "Todo", "T1", 10001,
                        DateTimeOffset.FromUnixTimeSeconds(1_787_664_000), Owner, "updated", 1, FederationAuditRecord.HashPayload(payload), payload);
                    var auditGrant = await IssueAsync(client, auditScope, secret, cancellationToken);
                    var audit = new FederationAuditHttpTransport(client, (_, _) => ValueTask.FromResult(auditGrant),
                        () => true, target.HubEpoch);
                    var auditBefore = await audit.DeliverAsync(auditRecord, cancellationToken);
                    var unrelated = directory.CreateSubdirectory("restart-unrelated");
                    var untouchedBefore = DoltFixtureSqliteWitness.Seed(unrelated.FullName);

                    await restart(auditRecord);
                    Assert.Equal(before, await ReadDoltRestartSnapshotsAsync(connections, cancellationToken));
                    Assert.Equal(prepared, await enrollment.ReadPreparedPublicationAsync(Node, Atlas, "main", requestId,
                        head, cancellationToken));
                    Assert.Equal(boundaryReceipt, await enrollment.ReadPublicationReceiptAsync(Node, request, cancellationToken));
                    Assert.Equal(target.HubEpoch, await enrollment.GetCurrentHubEpochAsync(cancellationToken));
                    var auditLedger = app.Services.GetRequiredService<FederationAuditLedger>();
                    var auditAfter = await auditLedger.ReadAsync(Atlas, Node, cancellationToken);
                    Assert.Equal(auditRecord, Assert.Single(auditAfter, item => item.RecordId == auditRecord.RecordId));
                    Assert.Equal(auditBefore, await audit.DeliverAsync(auditRecord, cancellationToken));
                    Assert.Equal(untouchedBefore.OrderBy(item => item.Key, StringComparer.Ordinal),
                        DoltFixtureSqliteWitness.Snapshot(unrelated.FullName).OrderBy(item => item.Key, StringComparer.Ordinal));
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Request {requestId}, local {head}, public {publicHead}, epoch {target.HubEpoch}, " +
                        $"publication receipt {boundaryReceipt?.ReceiptId}, audit receipt {auditBefore.RecordId}/{auditBefore.PayloadHash}. " +
                        $"Exact heads, roots, ancestry, refs, draft and unrelated SQLite witness preserved: {JsonSerializer.Serialize(before)}");
                    restartOrdinaryRetry!.SetResult();
                }

                // 2026-12-21: TEST-MCP-232 ac-ReceiptsAndLogsContainNoCredentials.
                // Refuse the same publish request ID with different input after proving durable retry.
                async Task ObserveCredentialRefusalAsync(string head)
                {
                    var original = new FederationPublicationRequest(Atlas, "main", RequestA, head, expectedHead, target.HubEpoch);
                    var before = Assert.IsType<FederationHubPublicationReceipt>(
                        await enrollment.ReadPublicationReceiptAsync(Node, original, cancellationToken));
                    var writer = await IssueAsync(client, publishScope, secret, cancellationToken);
                    using var rejected = await SubmitPublicationAsync(client, writer,
                        original with { CandidateHead = alternativeHead }, cancellationToken);
                    Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
                    var body = await rejected.Content.ReadAsStringAsync(cancellationToken);
                    Assert.False(body.Contains(secret, StringComparison.Ordinal), "Protected publication refusal exposed its fixture value.");
                    var error = Assert.IsType<FederationEnrollmentError>(JsonSerializer.Deserialize(body,
                        FederationEnrollmentJsonContext.Default.FederationEnrollmentError));
                    Assert.Equal("request_id_conflict", error.Code);
                    Assert.Equal(before, await enrollment.ReadPublicationReceiptAsync(Node, original, cancellationToken));
                    Assert.Equal(head, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                }

                var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                string committed;
                if (restartApplication)
                {
                    committed = await FederationLocalExecutionBindingTests.VerifyPhase8ApplicationProcessPublicationAsync(
                        route, uploadConnection, native.Remote, pin, secret, RequestA,
                        restartBeforePublication ? preparationSeen.Task : acceptedOrdinaryReply!.Task,
                        (head, restart) => ObserveBoundaryRestartAsync(RequestA, head, _ => restart()));
                }
                else if (replaceOrdinaryPublisherProcess)
                {
                    committed = await FederationLocalExecutionBindingTests.VerifyPhase8WorkerProcessPublicationAsync(
                        route, uploadConnection, native.Remote, pin, secret, RequestA,
                        restartAtWorkerCommit ? preparationSeen.Task : acceptedOrdinaryReply!.Task, ObserveRestartAsync, restartAtWorkerCommit);
                }
                else
                {
                    committed = await FederationLocalExecutionBindingTests.VerifyPhase5PublicationOriginAsync(route, uploadConnection,
                        native.Remote, pin, secret, RequestA, preparationSeen.Task,
                        restartDolt || restartGateway || restartIssuer || restartControl || restartAudit ? null : acceptedOrdinaryReply?.Task,
                        releaseOrdinaryReply, polledAfterOrdinaryReply?.Task, wrapper,
                        restartOrdinaryPublisher ? ObserveRestartAsync : null,
                        restartDolt ? ObserveDoltRestartAsync : restartGateway ? ObserveGatewayRestartAsync :
                            restartIssuer ? ObserveIssuerRestartAsync : restartControl ? ObserveControlStoreRestartAsync :
                            restartAudit ? ObserveAuditStoreRestartAsync : partitionPublicationHistory ? ObservePartitionAsync : null,
                        observeCredentialRefusal ? ObserveCredentialRefusalAsync : null);
                }
                var accepted = new FederationPublicationRequest(Atlas, "main", RequestA, committed, expectedHead, target.HubEpoch);
                var receipt = Assert.IsType<FederationHubPublicationReceipt>(
                    await enrollment.ReadPublicationReceiptAsync(Node, accepted, cancellationToken));
                Assert.Equal((RequestA, committed, 1L), (receipt.RequestId, receipt.PublishedHead, receipt.PublishedGeneration));
                if (restartAtWorkerCommit)
                {
                    Assert.Equal(target.HubEpoch, receipt.HubEpoch);
                    Assert.Equal(receipt, await enrollment.ReadPublicationReceiptAsync(Node, accepted, cancellationToken));
                    Assert.Equal("node candidate", await RunPublicationFixtureSqlAsync(publicConnection,
                        "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Replacement published original local commit with durable receipt {receipt.ReceiptId}. " +
                        $"Hub epoch {receipt.HubEpoch}, base {expectedHead}, generation {receipt.PublishedGeneration}.");
                }
                else if (restartOrdinaryPublisher)
                {
                    Assert.Equal(Assert.IsType<FederationHubPublicationReceipt>(beforeRestart), receipt);
                    if (replaceOrdinaryPublisherProcess)
                        TestContext.Current.TestOutputHelper?.WriteLine(
                            $"Durable receipt {receipt.ReceiptId} unchanged after OS process replacement. " +
                            $"Hub epoch {receipt.HubEpoch}, base {expectedHead}, generation {receipt.PublishedGeneration}.");
                }
                if (restartBoundary)
                {
                    if (gateway is not null)
                    {
                        Assert.True(gateway.NativeCommits > 0);
                        TestContext.Current.TestOutputHelper?.WriteLine(
                            $"Native gateway child handled {gateway.NativeCommits} successful native commit calls from the ordinary publisher.");
                    }
                    Assert.Equal(target.HubEpoch, receipt.HubEpoch);
                    Assert.Equal(receipt, await enrollment.ReadPublicationReceiptAsync(Node, accepted, cancellationToken));
                    if (restartAfterPublication)
                        Assert.Equal(boundaryReceipt, receipt);
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"The ordinary worker reconciled after {restartComponent} replacement with durable receipt {receipt.ReceiptId}, " +
                        $"commit {receipt.PublishedHead}, generation {receipt.PublishedGeneration}.");
                }

                if (partitionPublicationHistory)
                {
                    Assert.Equal(target.HubEpoch, receipt.HubEpoch);
                    Assert.Equal(receipt, await enrollment.ReadPublicationReceiptAsync(Node, accepted, cancellationToken));
                    Assert.Equal("node candidate", await RunPublicationFixtureSqlAsync(publicConnection,
                        "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Ordinary worker recovered publication {receipt.RequestId} at generation {receipt.PublishedGeneration} for {receipt.PublishedHead}.");
                }
                Assert.Equal(committed, await ReadHeadAsync(inspection, "main", cancellationToken));
                Assert.Equal(committed, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                Assert.Equal(expectedHead, await ReadHeadAsync(dolt.ProjectConnection, "main", cancellationToken));
                Assert.Equal("hub draft", await RunPublicationFixtureSqlAsync(dolt.ProjectConnection,
                    "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                return;
            }

            if (native is not null && workerReview)
            {
                var route = new FederationProjectRoute(Atlas, Node, Owner, directory.FullName,
                    FederationProjectRoute.SeedRecoverySchema, "main", uploadConnection, "AA");
                var readRemote = native.Remote with { Endpoint = new Uri(native.Origin, "atlas/public") };
                var latest = expectedHead;
                async Task<string> AdvanceHubAsync(CancellationToken token)
                {
                    var staged = other ?? throw new InvalidOperationException("Unrelated project fixture was not staged.");
                    await VerifyUnrelatedPublicationAsync(client, enrollment, secondNode, alternativeSecret, publicConnection,
                        uploadConnection, staged.Public, expectedHead, candidateHead,
                        new(Atlas, "feature", featureRequest, featureHead!, featureBase!, target.HubEpoch),
                        new(otherProjectId, "main", otherRequest, staged.Head, staged.Base, target.HubEpoch), token);

                    var basis = directory.CreateSubdirectory("next-review-base");
                    await using (var source = new MySqlConnection(publicConnection))
                    {
                        await source.OpenAsync(token);
                        await using var transfer = new FederationDetachedRefTransfer(source, basis, ownsSnapshot: false);
                        await transfer.PushAsync(source, "main", token);
                    }

                    await using (var alternativeCatalog = new MySqlConnection(alternative))
                    {
                        await alternativeCatalog.OpenAsync(token);
                        await using var transfer = new FederationDetachedRefTransfer(alternativeCatalog, basis, ownsSnapshot: false);
                        await transfer.FetchAsync("main", expectedHead, token);
                        await FederationDetachedRefTransfer.ScalarAsync(alternativeCatalog,
                            "CALL DOLT_MERGE('--ff-only', @head)", token, ("@head", expectedHead));
                    }

                    await RunPublicationFixtureSqlAsync(alternative, "UPDATE TodoItems SET Title='new incoming' WHERE Id='T1'", token);
                    await RunPublicationFixtureSqlAsync(alternative, "CALL DOLT_COMMIT('-am', 'advance reviewed incoming')", token);
                    latest = await ReadHeadAsync(alternative, "main", token);
                    var allowed = await IssueAsync(client, publishScope, alternativeSecret, token, RequestB, "fed.node." + secondNode);
                    using var accepted = await SubmitPublicationAsync(client, allowed,
                        new(Atlas, "main", RequestB, latest, expectedHead, target.HubEpoch), token);
                    Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
                    var next = Assert.Single((await enrollment.PollAsync(Atlas, "main", Node, Owner, token)).Subscriptions);
                    Assert.Equal(latest, next.PublishedHead);
                    await native.MirrorPublicHeadAsync(publicConnection, token);
                    return latest;
                }

                FederationSyncWork? latestReviewWork = null;
                var archived = await FederationLocalExecutionBindingTests.VerifyPhase6ReviewOriginAsync(route, uploadConnection, readRemote,
                    certificate.GetCertHashString(HashAlgorithmName.SHA256), secret, async token =>
                    {
                        var work = Assert.Single((await enrollment.PollAsync(Atlas, "main", Node, Owner, token)).Subscriptions);
                        latestReviewWork = work;
                        Assert.Equal(expectedHead, work.PublishedHead);
                        Assert.Null(work.AcceptedHead);
                        return work.Outcome == "needs_review";
                    }, AdvanceHubAsync, () => DescribeHubWork(latestReviewWork),
                    Environment.GetEnvironmentVariable(InstalledDiagnosticWrapper.ScriptVariable));
                Assert.Equal((receiverBase, candidateHead, expectedHead),
                    (archived.BaseHead, archived.LocalHead, archived.IncomingHead));
                Assert.Equal(candidateHead, await ReadHeadAsync(uploadConnection, "main", cancellationToken));
                Assert.Equal(latest, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                Assert.Equal(receiverBase, await ReadHeadAsync(dolt.ProjectConnection, "main", cancellationToken));
                var cell = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<FederationReviewRow>>(archived.ConflictRows));
                Assert.Equal("node candidate", cell.Local!["Title"].GetString());
                Assert.Equal("published for receiver", cell.Incoming!["Title"].GetString());

                await using var scope = app.Services.CreateAsyncScope();
                var hubDatabase = scope.ServiceProvider.GetRequiredService<QBrainAi.Support.Mcp.Storage.McpDbContext>();
                var retained = await hubDatabase.DataAuditLogs.IgnoreQueryFilters()
                    .SingleAsync(row => row.SourceType == "FederationRetainedReview", cancellationToken);
                Assert.Equal(archived.Id.ToString("D"), retained.RequestId);
                using var metadata = JsonDocument.Parse(retained.MetadataJson!);
                Assert.Equal(archived.HubReceiptId!.Value,
                    metadata.RootElement.GetProperty("Receipt").GetProperty("ReceiptId").GetGuid());
                Assert.True(Directory.Exists(metadata.RootElement.GetProperty("ArchivePath").GetString()));
                return;
            }

            if (native is not null && ordinaryReceive)
            {
                Assert.Equal(receiverBase, await ReadHeadAsync(peer, "main", cancellationToken));
                var receivingRoute = new FederationProjectRoute(Atlas, secondNode, secondOwner, directory.FullName,
                    FederationProjectRoute.SeedRecoverySchema, "main", peer, "BB");
                var readRemote = native.Remote with { Endpoint = new Uri(native.Origin, "atlas/public") };
                var pending = await enrollment.PollAsync(Atlas, "main", secondNode, secondOwner, cancellationToken);
                Assert.Equal(expectedHead, Assert.Single(pending.Subscriptions).PublishedHead);

                var readGrant = await IssueAsync(client, readScope, alternativeSecret, cancellationToken,
                    clientId: "fed.node." + secondNode);
                var readback = await FederationInitialCloneService.CloneIncomingAsync("main",
                    directory.CreateSubdirectory("verify-receiver-source"), readRemote,
                    _ => ValueTask.FromResult<string?>(readGrant), cancellationToken);
                await using (var nativeReader = new FederationPinnedCloneBindingTests.FixtureProcess(
                    readRemote.ExecutablePath, readback.FullName, "sql", "-r", "csv", "-q",
                    "SELECT HASHOF('HEAD') AS head"))
                {
                    nativeReader.Input.Close();
                    var observed = await nativeReader.ReadOutputAsync(cancellationToken);
                    Assert.Equal(0, await nativeReader.WaitAsync(cancellationToken));
                    Assert.Equal(new[] { "head", expectedHead },
                        observed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }

                if (schemaCatchUp)
                {
                    var release = Assert.IsType<string>(receiverSchemaHead);
                    await VerifyAuthorizedSchemaCatchUpAsync(receivingRoute, peer, publicConnection, readRemote,
                        certificate.GetCertHashString(HashAlgorithmName.SHA256), alternativeSecret, receiverBase, release,
                        receiverMigration, pending.HubEpoch, directory.FullName, cancellationToken);
                    Assert.Equal(release, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                    return;
                }

                if (receiverSchemaHead is not null)
                {
                    var originalTitle = await RunPublicationFixtureSqlAsync(peer,
                        "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken);
                    await FederationLocalExecutionBindingTests.VerifyPhase6RequiredSchemaAsync(receivingRoute, peer, readRemote,
                        certificate.GetCertHashString(HashAlgorithmName.SHA256), alternativeSecret,
                        receiverBase, expectedHead, receiverSchema, receiverSchemaHead, pending.HubEpoch, async token =>
                        {
                            var work = Assert.Single((await enrollment.PollAsync(Atlas, "main", secondNode, secondOwner, token)).Subscriptions);
                            Assert.Equal(expectedHead, work.PublishedHead);
                            Assert.Null(work.AcceptedHead);
                            return work.Outcome == "incompatible_schema";
                        }, (requestId, token) => enrollment.RequestSyncAsync(
                            new(Atlas, "main", pending.HubEpoch, requestId), secondNode, secondOwner, token));
                    Assert.Equal(receiverBase, await ReadHeadAsync(peer, "main", cancellationToken));
                    Assert.Equal(originalTitle, await RunPublicationFixtureSqlAsync(peer,
                        "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                    Assert.Equal(0L, Convert.ToInt64(await RunPublicationFixtureSqlAsync(peer,
                        "SELECT COUNT(*) FROM information_schema.columns WHERE TABLE_SCHEMA = DATABASE() " +
                        "AND TABLE_NAME = 'TodoItems' AND COLUMN_NAME = 'ReceiverValue'", cancellationToken)));
                    Assert.Equal(expectedHead, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                    Assert.Equal(47, Convert.ToInt32(await RunPublicationFixtureSqlAsync(publicConnection,
                        "SELECT ReceiverValue FROM TodoItems WHERE Id='T1'", cancellationToken)));
                    return;
                }

                if (publicationCase == "DirtyReceiver")
                {
                    // 2026-12-15: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.
                    await RunPublicationFixtureSqlAsync(peer, "UPDATE TodoItems SET Title='draft' WHERE Id='T1'", cancellationToken);
                    FederationSyncWork? lastDirtyWork = null;
                    await FederationLocalExecutionBindingTests.VerifyPhase6DirtyReceiveAsync(receivingRoute, peer, readRemote,
                        certificate.GetCertHashString(HashAlgorithmName.SHA256), alternativeSecret, receiverBase, expectedHead,
                        async token =>
                        {
                            var work = Assert.Single((await enrollment.PollAsync(Atlas, "main", secondNode, secondOwner, token)).Subscriptions);
                            Assert.Equal(expectedHead, work.PublishedHead);
                            Assert.Null(work.AcceptedHead);
                            return work.Outcome == "waiting_local_work";
                        },
                        async token =>
                        {
                            Assert.Equal(receiverBase, await ReadHeadAsync(peer, "main", token));
                            Assert.Equal("draft", await RunPublicationFixtureSqlAsync(peer,
                                "SELECT Title FROM TodoItems WHERE Id='T1'", token));
                            // The disposable owner explicitly chooses to restore its draft to the committed value.
                            await RunPublicationFixtureSqlAsync(peer, "CALL DOLT_RESET('--hard', 'HEAD')", token);
                        },
                        async token =>
                        {
                            var work = (await enrollment.PollAsync(Atlas, "main", secondNode, secondOwner, token)).Subscriptions;
                            lastDirtyWork = work.SingleOrDefault();
                            return work.Count == 0;
                        },
                        () => DescribeHubWork(lastDirtyWork));
                    Assert.Equal(expectedHead, await ReadHeadAsync(peer, "main", cancellationToken));
                    Assert.Equal("published for receiver", await RunPublicationFixtureSqlAsync(peer,
                        "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                    Assert.Equal(expectedHead, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                    return;
                }

                FederationSyncWork? latestHubWork = null;
                await FederationLocalExecutionBindingTests.VerifyPhase6IncomingOriginAsync(receivingRoute, peer, readRemote,
                    certificate.GetCertHashString(HashAlgorithmName.SHA256), alternativeSecret, expectedHead,
                    async token =>
                    {
                        var pendingReadback = await enrollment.PollAsync(Atlas, "main", secondNode, secondOwner, token);
                        latestHubWork = pendingReadback.Subscriptions.SingleOrDefault();
                        return pendingReadback.Subscriptions.Count == 0;
                    },
                    () => DescribeHubWork(latestHubWork));
                Assert.Equal(expectedHead, await ReadHeadAsync(peer, "main", cancellationToken));
                Assert.Equal("published for receiver", await RunPublicationFixtureSqlAsync(peer,
                    "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
                Assert.Equal(expectedHead, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                Assert.Equal(receiverBase, await ReadHeadAsync(dolt.ProjectConnection, "main", cancellationToken));
                return;
            }

            if (native is not null && recoveryBackend is null)
            {
                await AssertCandidateUploadAsync(native.Observe(client, secret, publicConnection, peer, expectedHead,
                    candidateHead, cancellationToken));
                Assert.Equal(expectedHead, await ReadHeadAsync(inspection, "main", cancellationToken));
            }

            if (Enum.TryParse<Polling.PollingCase>(publicationCase, out var scenario))
            {
                var worker = await IssueAsync(client, controlScope, secret, cancellationToken);
                var pollingProbe = new NativePollingProbe(client, worker, enrollment, app.Services.GetRequiredService<FederationHubRecovery>(),
                    control, publicConnection, uploadConnection, peer, directory.FullName, expectedHead, candidateHead, cancellationToken);
                await pollingProbe.PrepareAsync(scenario);
                if (scenario != Polling.PollingCase.Restore)
                {
                    await Polling.AssertScenarioAsync(scenario, pollingProbe);
                    if (scenario == Polling.PollingCase.RepeatedRead)
                    {
                        var route = new FederationProjectRoute(Atlas, Node, Owner, directory.FullName,
                            FederationProjectRoute.SeedRecoverySchema, "main", uploadConnection, "AA");
                        var nodeConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            [$"Mcp:Federation:NodeCredentials:{Node}"] = secret,
                        }).Build();
                        using var nodeControl = new FederationNodeControlClient(new()
                        {
                            HubGatewayOrigin = GetAddress(app),
                            HubGatewayCertificateSha256 = certificate.GetCertHashString(HashAlgorithmName.SHA256),
                        }, nodeConfiguration);
                        var controlGrant = await nodeControl.IssueControlGrantAsync(route, cancellationToken);
                        var poll = await nodeControl.PollAsync(Atlas, controlGrant, cancellationToken);
                        Assert.Equal(1, poll.ContractVersion);
                        var pending = Assert.Single(poll.Subscriptions);
                        Assert.Equal((Atlas, "main", candidateHead, 7L, 6L),
                            (pending.ProjectId, pending.Branch, pending.PublishedHead, pending.DesiredGeneration, pending.ReportedGeneration));

                        using var wrongPin = new FederationNodeControlClient(new()
                        {
                            HubGatewayOrigin = GetAddress(app),
                            HubGatewayCertificateSha256 = new string('0', 64),
                        }, nodeConfiguration);
                        var failure = await Assert.ThrowsAsync<HttpRequestException>(
                            () => wrongPin.IssueControlGrantAsync(route, cancellationToken));
                        Assert.Equal(HttpRequestError.SecureConnectionError, failure.HttpRequestError);

                        await FederationLocalExecutionBindingTests.WithPhase5PollingNodeAsync(route, uploadConnection,
                             GetAddress(app), certificate.GetCertHashString(HashAlgorithmName.SHA256), secret, async requestSync =>
                            {
                                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                                Polling.PollState state;
                                try
                                {
                                    do
                                    {
                                        state = await pollingProbe.ReadAsync();
                                        if (state.ReceiptId != Guid.Empty)
                                            break;
                                        await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
                                    } while (true);
                                }
                                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                                {
                                    var work = Assert.Single((await enrollment.PollAsync(Atlas, "main", Node, Owner,
                                        cancellationToken)).Subscriptions);
                                    var local = await ReadHeadAsync(uploadConnection, "main", cancellationToken);
                                    Assert.Fail($"No worker receipt with native local head {local}: {DescribeHubWork(work)}");
                                    throw;
                                }
                                var row = Assert.Single(state.Rows, item => item.Key == Polling.Target);
                                Assert.Equal((5L, 7L, 7L, "A1"), (row.WorkerEpoch, row.DesiredGeneration,
                                    row.ReportedGeneration, row.AcceptedHead));
                                Assert.Equal(("A1", "A1"), (state.PublicRef, state.NodeHead));

                                var requestId = Guid.NewGuid();
                                var receipt = await requestSync(requestId);
                                Assert.Equal(8L, receipt.Generation);
                                Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
                                Assert.Equal(receipt, await requestSync(requestId));
                                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                                do
                                {
                                    state = await pollingProbe.ReadAsync();
                                    row = Assert.Single(state.Rows, item => item.Key == Polling.Target);
                                    if (row.ReportedGeneration == 8)
                                        break;
                                    await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
                                } while (true);
                                Assert.Equal((5L, 8L, 8L, "A1"), (row.WorkerEpoch, row.DesiredGeneration,
                                    row.ReportedGeneration, row.AcceptedHead));
                                Assert.Equal(("A1", "A1"), (state.PublicRef, state.NodeHead));
                            });
                    }
                    return;
                }

                var historyRecovery = verifyRestoreHistory
                    ? await RecoveryHistoryFixture.PrepareAsync(uploadConnection, directory.FullName, expectedHead,
                        candidateHead, alternativeHead, Polling.InitialEpoch, cancellationToken)
                    : null;
                var recoveryArchiveRoot = Path.Combine(directory.FullName, "automatic-recovery");
                var recoveryInspectionRoot = Path.Combine(directory.FullName, "recovery-inspection");
                using var recoveryInspection = historyRecovery is null ? null :
                    new LocalProjectDoltFixture(Directory.CreateDirectory(recoveryInspectionRoot).FullName);
                if (recoveryInspection is not null)
                    await recoveryInspection.PrepareAsync(cancellationToken, Atlas, schema: FederationProjectRoute.SeedRecoverySchema);

                await using var auditRecovery = reconcileRestoreAudit
                    ? await RecoveryAuditFixture.PrepareAsync(client, app.Services.GetRequiredService<FederationAuditLedger>(),
                        secret, directory.FullName, hubAuditFile, restoredAuditFile, uploadConnection, target.HubEpoch,
                        cancellationToken)
                    : null;
                WebApplication? reopened = null;
                HttpClient? restoredClient = null;
                FederationHubEnrollmentStore? restoredStore = null;
                var catalog = new MySqlConnectionStringBuilder(publicConnection) { Database = "project_restored" };
                IConfiguration CreateRestoredConfiguration(McpDatabaseProviderOptions restored) =>
                    new ConfigurationBuilder().AddConfiguration(configuration)
                        .AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["DataFolder"] = directory.FullName,
                            ["Mcp:Database:Provider"] = restored.ProviderName,
                            [$"Mcp:Database:{restored.ProviderKind}:ConnectionString"] = restored.ConnectionString,
                            ["Mcp:Federation:Enabled"] = "true",
                            ["Mcp:Federation:Role"] = "Hub",
                            ["Mcp:Federation:HubPublicRepositories:0:ProjectId"] = Atlas.ToString("D"),
                            ["Mcp:Federation:HubPublicRepositories:0:ConnectionName"] = "public",
                            ["Mcp:Federation:HubPublicRepositories:0:WireRepositoryPath"] = "atlas/public",
                            ["Mcp:Federation:HubPublicRepositories:0:PrivateRemoteGrpcOrigin"] = privateOrigin,
                            ["Mcp:Federation:HubPublicRepositories:0:PrivateRemoteObjectOrigin"] = privateOrigin,
                            ["Mcp:Federation:HubPublicRepositories:0:PrivateRemoteCredentialName"] = "owned",
                            ["ConnectionStrings:public"] = catalog.ConnectionString,
                        }).Build();
                pollingProbe.ConfigureRestore(
                    async snapshot =>
                    {
                        await app.StopAsync(cancellationToken);
                        await RunPublicationFixtureSqlAsync(publicConnection,
                            "CALL DOLT_BACKUP('restore', @url, 'project_restored')", cancellationToken, snapshot);
                        return catalog.ConnectionString;
                    },
                    async restored => Assert.Equal(0, await FederationRestoreEpochCommand.RunAsync(
                        CreateRestoredConfiguration(restored), null, cancellationToken)),
                    async restored =>
                    {
                        var restoredConfiguration = CreateRestoredConfiguration(restored);
                        var restoredRuntime = McpDatabaseConfigurationResolver.ResolveRuntimeOptions(restoredConfiguration, null);
                        restoredStore = new FederationHubEnrollmentStore(restoredRuntime.ProviderOptions, TimeProvider.System);
                        if (historyRecovery is not null)
                        {
                            hubOptions.HubRecoveryRepositories.Add(new()
                            {
                                ProjectId = Atlas,
                                WireRepositoryPath = "atlas/recovery",
                                PrivateRemoteGrpcOrigin = nativeRecovery?.Grpc ?? privateOrigin,
                                PrivateRemoteObjectOrigin = nativeRecovery?.Objects ?? objectOrigin,
                                PrivateRemoteCredentialName = nativeRecovery is null ? "owned" : "recovery-owned",
                                InspectionConnectionName = "recovery_inspection",
                                ArchiveRoot = recoveryArchiveRoot,
                            });
                            restoredConfiguration = new ConfigurationBuilder().AddConfiguration(restoredConfiguration)
                                .AddInMemoryCollection(new Dictionary<string, string?>
                                {
                                    ["ConnectionStrings:recovery_inspection"] = recoveryInspection!.ProjectConnection,
                                    ["Mcp:Federation:BackendCredentials:recovery-owned"] = nativeRecovery?.Credential,
                                }).Build();
                        }
                        reopened = await StartHubAsync(new(hubOptions, restoredConfiguration, restoredRuntime), restoredStore,
                            restoredConfiguration, reconcileRestoreAudit ? restoredAuditFile : null);
                        restoredClient = CreateClient(new Uri(GetAddress(reopened)), certificate);
                        return restoredClient;
                    });
                try
                {
                    await Polling.AssertScenarioAsync(scenario, pollingProbe);
                    (Guid Epoch, string PublicHead, string OriginHead, long Generation)? nativeHistory = null;
                    if (historyRecovery is not null)
                    {
                        Assert.NotNull(restoredClient);
                        Assert.NotNull(restoredStore);
                        if (recoveryBackend is null)
                            await historyRecovery.VerifyAsync(restoredClient, restoredStore, catalog.ConnectionString, secret,
                                alternativeSecret, recoveryArchiveRoot, cancellationToken);
                        else
                        {
                            try
                            {
                                var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                                nativeHistory = await historyRecovery.VerifyWorkerAsync(restoredStore, catalog.ConnectionString, native!.Remote,
                                    pin, secret, recoveryArchiveRoot, cancellationToken);
                                Assert.Equal(expectedHead, recoveryHeadAtFailure);
                                Assert.Equal(40L, recoveryGenerationAtFailure);
                                await native.MirrorPublicHeadAsync(catalog.ConnectionString, cancellationToken);

                                var incomingRoute = new FederationProjectRoute(Atlas, secondNode, secondOwner, directory.FullName,
                                    FederationProjectRoute.SeedRecoverySchema, "main", peer, "BB");
                                Assert.Equal(expectedHead, await ReadHeadAsync(peer, "main", cancellationToken));
                                var pending = await restoredStore.PollAsync(Atlas, "main", secondNode, secondOwner, cancellationToken);
                                var originalWork = Assert.Single(pending.Subscriptions);
                                Assert.Equal((candidateHead, 41L), (originalWork.PublishedHead, originalWork.DesiredGeneration));
                                var readRemote = native.Remote with { Endpoint = new Uri(native.Origin, "atlas/public") };
                                FederationSyncWork? latest = originalWork;
                                async Task<FederationSyncWork?> ReadPeerWorkAsync(CancellationToken token)
                                {
                                    var work = await restoredStore.PollAsync(Atlas, "main", secondNode, secondOwner, token);
                                    latest = work.Subscriptions.SingleOrDefault();
                                    return latest;
                                }

                                if (verifyRecoveryReview)
                                {
                                    await RunPublicationFixtureSqlAsync(peer,
                                        "UPDATE TodoItems SET Title='retained peer change' WHERE Id='T1'", cancellationToken);
                                    await RunPublicationFixtureSqlAsync(peer,
                                        "CALL DOLT_COMMIT('-Am', 'retained peer change')", cancellationToken);
                                    var competingHead = await ReadHeadAsync(peer, "main", cancellationToken);
                                    var review = await FederationLocalExecutionBindingTests.VerifyPhase6ReviewOriginAsync(
                                        incomingRoute, peer, readRemote, pin, alternativeSecret, async token =>
                                            (await ReadPeerWorkAsync(token))?.Outcome == "needs_review",
                                        advanceHub: null, () => DescribeHubWork(latest));
                                    Assert.Equal((expectedHead, competingHead, candidateHead),
                                        (review.BaseHead, review.LocalHead, review.IncomingHead));
                                    Assert.Equal(competingHead, await ReadHeadAsync(peer, "main", cancellationToken));
                                    Assert.Equal(candidateHead, await ReadHeadAsync(catalog.ConnectionString, "main", cancellationToken));
                                }
                                else
                                {
                                    await FederationLocalExecutionBindingTests.VerifyPhase6IncomingOriginAsync(incomingRoute, peer, readRemote,
                                        pin, alternativeSecret, candidateHead, async token => await ReadPeerWorkAsync(token) is null,
                                        () => DescribeHubWork(latest));
                                    Assert.Equal(candidateHead, await ReadHeadAsync(peer, "main", cancellationToken));
                                }
                            }
                            finally
                            {
                                TestContext.Current.TestOutputHelper?.WriteLine(DescribeHubWork(null));
                            }
                        }
                    }

                    if (auditRecovery is not null)
                    {
                        Assert.NotNull(reopened);
                        Assert.NotNull(restoredClient);
                        Assert.NotNull(restoredStore);
                        var auditEpoch = await restoredStore.GetCurrentHubEpochAsync(cancellationToken);
                        var audit = await auditRecovery.VerifyAsync(restoredClient,
                            reopened.Services.GetRequiredService<FederationAuditLedger>(), auditEpoch, cancellationToken);
                        if (nativeHistory is { } restoredHistory)
                            historyRecovery!.VerifyCombinedRestore(restoredHistory, auditEpoch, audit);
                    }
                }
                finally
                {
                    restoredClient?.Dispose();
                    if (reopened is not null)
                        await reopened.DisposeAsync();
                }
                return;
            }

            if (provisional)
            {
                var provisionalProbe = new ProvisionalPublicationProbe(client, secret, provider, target.HubEpoch, uploadConnection,
                    publicConnection, expectedHead, cancellationToken);
                await Control.AssertScenarioAsync(Control.ControlCase.UnreservedOfflineId, provisionalProbe);
                await provisionalProbe.ReserveAndPublishAsync(Control.HumanId);
                return;
            }

            if (mixedSchema)
            {
                var publicationRequest = new FederationPublicationRequest(Atlas, "main", RequestA,
                    candidateHead, expectedHead, target.HubEpoch);
                await VerifySenderReconciledSchemaAsync(() => CreateClient(new Uri(GetAddress(app)), certificate),
                    provider, publicConnection, dolt.ProjectConnection, alternativeHead, publicationRequest, secret,
                    publicationCase == "SenderReconciledSchema", cancellationToken);
                return;
            }

            if (publicationCase == "StructuralChange")
            {
                await RunPublicationFixtureSqlAsync(uploadConnection,
                    "ALTER TABLE TodoItemListItems ADD COLUMN UnexpectedSchemaValue INT NULL", cancellationToken);
                await RunPublicationFixtureSqlAsync(uploadConnection,
                    "CALL DOLT_COMMIT('-Am', 'changed project definition', '--author', 'Node <node@example.invalid>')", cancellationToken);
                var differentSchema = await ReadHeadAsync(uploadConnection, "main", cancellationToken);
                var writer = await IssueAsync(client, publishScope, secret, cancellationToken);
                using var rejected = await SubmitPublicationAsync(client, writer,
                    new(Atlas, "main", RequestA, differentSchema, expectedHead, target.HubEpoch), cancellationToken);
                Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
                var error = Assert.IsType<FederationEnrollmentError>(await rejected.Content.ReadFromJsonAsync(
                    FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken));
                Assert.Equal("incompatible_schema", error.Code);
                Assert.Equal(expectedHead, await ReadHeadAsync(publicConnection, "main", cancellationToken));
                return;
            }

            var reader = await IssueAsync(client, readScope, secret, cancellationToken);
            var publication = new FederationPublicationRequest(Atlas, "main", RequestA, candidateHead, expectedHead, target.HubEpoch);
            using var denied = await SubmitPublicationAsync(client, reader, publication, cancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(expectedHead, await ReadHeadAsync(publicConnection, "main", cancellationToken));

            WebApplication? restartedHub = null;
            var currentStore = enrollment;

            // 2026-12-16: FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit and TEST-MCP-229.
            // Rebuild host, repository and control-store instances over the retained durable data.
            async Task RestartHubAsync()
            {
                await app.StopAsync(cancellationToken);
                currentStore = new FederationHubEnrollmentStore(provider, TimeProvider.System);
                restartedHub = await StartHubAsync(new(hubOptions, configuration, runtime), currentStore, configuration);
            }

            try
            {
                using var probe = new NativePublicationProbe(
                    () => CreateClient(new Uri(GetAddress(restartedHub ?? app)), certificate),
                    () => currentStore, new(Atlas, target.HubEpoch, publicConnection, dolt.ProjectConnection, peer, expectedHead),
                    new(Node, ClientId, secret, uploadConnection, mergeA, candidateHead),
                    new(secondNode, "fed.node." + secondNode, alternativeSecret, alternative, mergeB, alternativeHead),
                    directory.FullName, cancellationToken, restartAfterLostAck ? RestartHubAsync : null);
                await probe.ReconnectAsync();
                await AssertAcceptanceAsync(Enum.Parse<PublicationCase>(publicationCase), probe);
                if (restartAfterLostAck)
                    Assert.NotNull(restartedHub);
            }
            finally
            {
                if (restartedHub is not null)
                    await restartedHub.DisposeAsync();
            }
            if (native is not null)
                Assert.Equal(candidateHead, await ReadHeadAsync(inspection, "main", cancellationToken));

            Assert.Equal(0L, Convert.ToInt64(await RunPublicationFixtureSqlAsync(publicConnection,
                "SELECT COUNT(*) FROM dolt_remotes WHERE name LIKE 'fed-publish-%'", cancellationToken),
                System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Checks the published exact merge and durable replay, or the unchanged public ref after a forged row.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229. Parent hashes and stored values are read through native SQL.</remarks>
    private static async Task VerifySenderReconciledSchemaAsync(Func<HttpClient> reconnect, McpDatabaseProviderOptions provider,
        string published, string working, string sourceHead, FederationPublicationRequest publication, string secret,
        bool shouldAccept, CancellationToken cancellationToken)
    {
        using var client = reconnect();
        var scope = $"fed.project.{Atlas:D}.publish";
        var writer = await IssueAsync(client, scope, secret, cancellationToken);
        using var reply = await SubmitPublicationAsync(client, writer, publication, cancellationToken);
        var freshStore = new FederationHubEnrollmentStore(provider, TimeProvider.System);
        var expectedPublic = shouldAccept ? publication.CandidateHead : publication.ExpectedPublishedHead;
        Assert.Equal("hub draft", await RunPublicationFixtureSqlAsync(working,
            "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
        Assert.Equal(expectedPublic, await ReadHeadAsync(published, "main", cancellationToken));
        if (!shouldAccept)
        {
            Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
            var error = Assert.IsType<FederationEnrollmentError>(await reply.Content.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken));
            Assert.Equal("incompatible_schema", error.Code);
            Assert.Null(await freshStore.ReadPublicationReceiptAsync(Node, publication, cancellationToken));
            Assert.Equal(47, Convert.ToInt32(await RunPublicationFixtureSqlAsync(published,
                "SELECT TargetValue FROM TodoItems WHERE Id='T1'", cancellationToken)));
            return;
        }

        var detail = reply.IsSuccessStatusCode ? "" : await reply.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(reply.StatusCode == HttpStatusCode.OK, $"Publication returned {reply.StatusCode}: {detail}");
        var receiptType = FederationPublicationJsonContext.Default.FederationHubPublicationReceipt;
        var receipt = Assert.IsType<FederationHubPublicationReceipt>(
            await reply.Content.ReadFromJsonAsync(receiptType, cancellationToken));
        Assert.Equal((publication.RequestId, publication.HubEpoch, publication.CandidateHead, 1L),
            (receipt.RequestId, receipt.HubEpoch, receipt.PublishedHead, receipt.PublishedGeneration));
        Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
        Assert.Equal(receipt, await freshStore.ReadPublicationReceiptAsync(Node, publication, cancellationToken));
        using var retryClient = reconnect();
        var retryToken = await IssueAsync(retryClient, scope, secret, cancellationToken);
        using var replay = await SubmitPublicationAsync(retryClient, retryToken, publication, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync(receiptType, cancellationToken));
        Assert.Equal(publication.CandidateHead, await ReadHeadAsync(published, "main", cancellationToken));
        var parents = await RunPublicationFixtureSqlAsync(published,
            "SELECT GROUP_CONCAT(parent_hash ORDER BY parent_index) FROM dolt_commit_ancestors " +
            "WHERE commit_hash = DOLT_HASHOF('HEAD')", cancellationToken);
        Assert.Equal(publication.ExpectedPublishedHead + "," + sourceHead, parents);
        Assert.Equal("public typed schema", await RunPublicationFixtureSqlAsync(published,
            "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
        Assert.Equal("second writer", await RunPublicationFixtureSqlAsync(published,
            "SELECT Note FROM TodoItems WHERE Id='T1'", cancellationToken));
        Assert.Equal(47, Convert.ToInt32(await RunPublicationFixtureSqlAsync(published,
            "SELECT TargetValue FROM TodoItems WHERE Id='T1'", cancellationToken)));
    }

    /// <summary>Observes the exact authenticated preparation and independently reads the physical and durable public refs.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/008/010 and TEST-MCP-226/229.</remarks>
    private sealed class NativePreparationProbe(HttpClient client, string firstWriter, string secondWriter,
        FederationHubEnrollmentStore enrollment, string published, FederationPublicationRequest competitor, string candidate,
        CancellationToken cancellationToken) : IPublicationPreparationProbe
    {
        public async Task<PreparationReply> PrepareAsync(Guid request, string head)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/publication/prepare")
            {
                Content = JsonContent.Create(new FederationPublicationProposal(competitor.ProjectId, competitor.Branch,
                    request, head == "A1" ? candidate : competitor.CandidateHead),
                    FederationPublicationJsonContext.Default.FederationPublicationProposal),
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", firstWriter);
            using var response = await client.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadFromJsonAsync(
                    FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken);
                return new((int)response.StatusCode, error?.Code, null, null);
            }

            var prepared = Assert.IsType<FederationPreparedPublication>(await response.Content.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationPreparedPublication, cancellationToken));
            Assert.Equal(1, prepared.ContractVersion);
            Assert.Null(prepared.Receipt);
            var command = Assert.IsType<FederationPublicationRequest>(prepared.Command);
            Assert.Equal((competitor.ProjectId, competitor.Branch, request, competitor.HubEpoch),
                (command.ProjectId, command.Branch, command.RequestId, command.HubEpoch));
            Assert.Equal(head == "A1" ? candidate : competitor.CandidateHead, command.CandidateHead);
            return new((int)response.StatusCode, null, Label(command.ExpectedPublishedHead), prepared.WirePath);
        }

        public async Task<(string Head, long Generation)> ReadPublishedAsync()
        {
            var actual = await ReadHeadAsync(published, competitor.Branch, cancellationToken);
            var target = await enrollment.ReadOrInitializeTargetAsync(competitor.ProjectId, competitor.Branch, actual,
                cancellationToken);
            Assert.Equal(actual, target.Head);
            return (Label(actual), target.Generation);
        }

        public async Task PublishCompetingCandidateAsync()
        {
            using var response = await SubmitPublicationAsync(client, secondWriter, competitor, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        private string Label(string hash) => hash == competitor.ExpectedPublishedHead ? "C0" :
            hash == competitor.CandidateHead ? "B1" : hash == candidate ? "A1" : hash;
    }

    /// <summary>Publishes two disjoint targets and rereads the blocked review's refs and subscription after each receipt.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-UnrelatedPublicationContinues;
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228. The ordinary worker already opened the review.</remarks>
    private static async Task VerifyUnrelatedPublicationAsync(HttpClient client, FederationHubEnrollmentStore enrollment,
        string publisher, string secret, string atlasPublic, string atlasLocal, string otherPublic,
        string blockedPublicHead, string blockedLocalHead, FederationPublicationRequest feature,
        FederationPublicationRequest other, CancellationToken cancellationToken)
    {
        foreach (var (publication, catalog) in new[] { (feature, atlasPublic), (other, otherPublic) })
        {
            var token = await IssueAsync(client, $"fed.project.{publication.ProjectId:D}.publish", secret, cancellationToken,
                publication.RequestId, "fed.node." + publisher, publication.ProjectId);
            using var response = await SubmitPublicationAsync(client, token, publication, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var durable = await enrollment.ReadPublicationReceiptAsync(publisher, publication, cancellationToken);
            Assert.NotNull(durable);
            Assert.Equal(publication.CandidateHead, await ReadHeadAsync(catalog, publication.Branch, cancellationToken));
            Assert.Equal(blockedPublicHead, await ReadHeadAsync(atlasPublic, "main", cancellationToken));
            Assert.Equal(blockedLocalHead, await ReadHeadAsync(atlasLocal, "main", cancellationToken));
            var held = Assert.Single((await enrollment.PollAsync(Atlas, "main", Node, Owner, cancellationToken)).Subscriptions);
            Assert.Equal("needs_review", held.Outcome);
            Assert.Equal(blockedPublicHead, held.PublishedHead);
            Assert.Null(held.AcceptedHead);
        }
    }

    /// <summary>Registers one distinct, loopback-only candidate owned by a fixture node and request.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005 and TEST-MCP-226.</remarks>
    private static FederationHubUploadRepositoryOptions UploadRepository(string node, Guid request,
        string catalog, string origin) => new()
        {
            ProjectId = Atlas, NodeId = node, RequestId = request, ConnectionName = catalog,
            WireRepositoryPath = "atlas/" + catalog, PrivateRemoteGrpcOrigin = origin, PrivateRemoteObjectOrigin = origin,
            PrivateRemoteCredentialName = "owned",
        };

    /// <summary>Restores the common base into a new catalog owned by the test.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories.</remarks>
    private static async Task<string> RestorePublicationFixtureAsync(string ownerConnection, string directory,
        string catalog, CancellationToken cancellationToken)
    {
        var source = new Uri(Path.Combine(directory, "remote-backup")).AbsoluteUri;
        await using var owner = new MySqlConnection(ownerConnection);
        await owner.OpenAsync(cancellationToken);
        await using var command = owner.CreateCommand();
        command.CommandText = "CALL DOLT_BACKUP('restore', @url, @catalog)";
        command.Parameters.AddWithValue("@url", source);
        command.Parameters.AddWithValue("@catalog", catalog);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return new MySqlConnectionStringBuilder(ownerConnection) { Database = catalog, Pooling = false }.ConnectionString;
    }

    /// <summary>Creates a third owned repository at the same base and advances only its candidate head.</summary>
    private static async Task<(string Public, string Candidate, string Base, string Head)> StageNativeCandidateAsync(
        string workingConnection, string directory, CancellationToken cancellationToken, bool makeCandidate)
    {
        var published = new MySqlConnectionStringBuilder(workingConnection) { Database = "project_remote", Pooling = false };
        var staged = new MySqlConnectionStringBuilder(workingConnection) { Database = "project_candidate", Pooling = false };
        var seedArchive = new Uri(Path.Combine(directory, "remote-backup")).AbsoluteUri;
        await RunPublicationFixtureSqlAsync(workingConnection, "CALL DOLT_BACKUP('restore', @url, 'project_candidate')",
            cancellationToken, seedArchive);
        var expected = await ReadHeadAsync(published.ConnectionString, "main", cancellationToken);
        await RunPublicationFixtureSqlAsync(workingConnection, "UPDATE TodoItems SET Title='hub draft' WHERE Id='T1'", cancellationToken);
        if (!makeCandidate)
            return (published.ConnectionString, staged.ConnectionString, expected, expected);

        await RunPublicationFixtureSqlAsync(staged.ConnectionString, "UPDATE TodoItems SET Title='node candidate' WHERE Id='T1'", cancellationToken);
        await RunPublicationFixtureSqlAsync(staged.ConnectionString,
            "CALL DOLT_COMMIT('-am', 'node candidate', '--author', 'Node <node@example.invalid>')", cancellationToken);
        var candidate = await ReadHeadAsync(staged.ConnectionString, "main", cancellationToken);
        Assert.NotEqual(expected, candidate);
        return (published.ConnectionString, staged.ConnectionString, expected, candidate);
    }

    /// <summary>Captures exact persisted Dolt content for an independently observed database process restart.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
    private sealed record DoltRestartSnapshot(FederationHistoryState State, string Title, string Ancestors, string Refs);

    /// <summary>Reads ordered ancestry and refs through newly opened native SQL connections.</summary>
    private static async Task<DoltRestartSnapshot[]> ReadDoltRestartSnapshotsAsync(
        IEnumerable<string> connections, CancellationToken token)
    {
        var results = new List<DoltRestartSnapshot>();
        foreach (var connectionString in connections)
        {
            await using var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync(token);
            var state = await FederationHistorySql.ReadStateAsync(connection, token);
            var title = Assert.Single(await ReadCellsAsync("SELECT Title FROM TodoItems WHERE Id='T1'"));
            var commits = await ReadCellsAsync("SELECT commit_hash FROM dolt_log ORDER BY commit_hash");
            Assert.Contains(state.Head, commits);
            var refs = await ReadCellsAsync("SELECT CONCAT(name, '=', hash) FROM dolt_branches ORDER BY name");
            results.Add(new(state, title, string.Join(",", commits), string.Join(",", refs)));

            async Task<string[]> ReadCellsAsync(string sql)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                await using var reader = await command.ExecuteReaderAsync(token);
                var cells = new List<string>();
                while (await reader.ReadAsync(token))
                    cells.Add(reader.GetString(0));
                return [.. cells];
            }
        }
        return [.. results];
    }

    /// <summary>Runs a fixed native query on a catalog owned by this test.</summary>
    private static async Task<object?> RunPublicationFixtureSqlAsync(string connectionString, string sql,
        CancellationToken cancellationToken, string? url = null)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (url is not null)
            command.Parameters.AddWithValue("@url", url);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>Submits a typed node request to the guarded publication endpoint.</summary>
    private static async Task<HttpResponseMessage> SubmitPublicationAsync(HttpClient client, string token,
        FederationPublicationRequest publication, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/publication/accept")
        {
            Content = JsonContent.Create(publication, FederationPublicationJsonContext.Default.FederationPublicationRequest),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>Transfers native objects between temporary test catalogs through a new detached file remote.</summary>
    private static async Task TransferPublicationFixtureAsync(string source, string receiver, string alias, bool merge,
        string directory, CancellationToken cancellationToken, string? beforeCommit = null)
    {
        var path = Directory.CreateDirectory(Path.Combine(directory, alias));
        var uri = new Uri(path.FullName).AbsoluteUri;
        await RunPublicationFixtureSqlAsync(source, $"CALL DOLT_REMOTE('add', '{alias}', @url)", cancellationToken, uri);
        try
        {
            await RunPublicationFixtureSqlAsync(source, $"CALL DOLT_PUSH('{alias}', 'main')", cancellationToken);
            await RunPublicationFixtureSqlAsync(receiver, $"CALL DOLT_REMOTE('add', '{alias}', @url)", cancellationToken, uri);
            try
            {
                await RunPublicationFixtureSqlAsync(receiver, $"CALL DOLT_FETCH('{alias}', 'main')", cancellationToken);
                var mergeCommand = merge
                    ? beforeCommit is null
                        ? $"CALL DOLT_MERGE('--no-ff', '-m', 'merge two node histories', '{alias}/main')"
                        : $"CALL DOLT_MERGE('--no-ff', '--no-commit', '{alias}/main')"
                    : $"CALL DOLT_MERGE('--ff-only', '{alias}/main')";
                await RunPublicationFixtureSqlAsync(receiver, mergeCommand, cancellationToken);
                if (beforeCommit is not null)
                {
                    await RunPublicationFixtureSqlAsync(receiver, beforeCommit, cancellationToken);
                    await RunPublicationFixtureSqlAsync(receiver, "CALL DOLT_COMMIT('-Am', 'fixture altered merge')",
                        cancellationToken);
                }
            }
            finally
            {
                await RunPublicationFixtureSqlAsync(receiver, $"CALL DOLT_REMOTE('remove', '{alias}')", CancellationToken.None);
            }
        }
        finally
        {
            await RunPublicationFixtureSqlAsync(source, $"CALL DOLT_REMOTE('remove', '{alias}')", CancellationToken.None);
        }
    }

    /// <summary>Identifies the common base, independent working catalog and clean receiving peer.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TEST-MCP-226.</remarks>
    private sealed record PublicationFixture(Guid Project, Guid Epoch, string Published, string Working, string Peer, string Base);

    /// <summary>Identifies one independent node, its retained candidate and a distinct isolated merge upload.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories, TEST-MCP-226.</remarks>
    private sealed record PublicationWriter(string Node, string ClientId, string Secret, string Candidate, string Merge, string Head);

    /// <summary>Binds the approved publication assertions to authenticated requests and independent native and control reads.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories,
    /// FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TR-MCP-FEDERATION-005/008 and TEST-MCP-226/229.
    /// 2026-12-16: TASK-FEDPH6-004, TEST-MCP-229. Reconnect through the replacement hub in recovery tests.</remarks>
    private sealed class NativePublicationProbe(Func<HttpClient> connect, Func<FederationHubEnrollmentStore> store,
        PublicationFixture fixture, PublicationWriter a, PublicationWriter b, string directory,
        CancellationToken cancellationToken, Func<Task>? restartHub) : IPublicationProbe, IDisposable
    {
        private HttpClient? _client;
        private string? _tokenA;
        private string? _tokenB;
        private string? _mergeHead;
        private string? _mergeParent;
        private PublicationWriter? _mergeWriter;
        private bool _checkedCancellation;

        /// <summary>Submits the pinned request as the writer that owns its isolated catalog.</summary>
        public async Task<AcceptReply> AcceptAsync(AcceptRequest request)
        {
            using var response = await SubmitPublicationAsync(_client!, Token(request.RequestId), Resolve(request), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var failure = await response.Content.ReadFromJsonAsync(
                    FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken);
                return new(request.RequestId, (int)response.StatusCode, failure?.Code, null, null, null, Guid.Empty);
            }

            var receipt = Assert.IsType<FederationHubPublicationReceipt>(
                await response.Content.ReadFromJsonAsync(FederationPublicationJsonContext.Default.FederationHubPublicationReceipt,
                    cancellationToken));
            return ProjectReceipt(receipt);
        }

        /// <summary>Starts both isolated writers with the same expected public ref.</summary>
        public async Task<IReadOnlyList<AcceptReply>> AcceptConcurrentlyAsync(AcceptRequest first, AcceptRequest second) =>
            await Task.WhenAll(AcceptAsync(first), AcceptAsync(second));

        /// <summary>Fetches the accepted public commit into a clean third catalog.</summary>
        public async Task AcceptOnPeerAsync(string candidate)
        {
            await TransferPublicationFixtureAsync(fixture.Published, fixture.Peer, "peer-copy", merge: false, directory, cancellationToken);
            Assert.Equal(NativeHead(candidate), await ReadHeadAsync(fixture.Peer, "main", cancellationToken));
        }

        /// <summary>Creates a native two-parent merge in the losing node's retained catalog and stages its exact head.</summary>
        public async Task MergeOnLosingNodeAsync(string current, string retainedCandidate, string mergeCandidate)
        {
            Assert.Equal("M1", mergeCandidate);
            _mergeWriter = retainedCandidate == "A1" ? a : b;
            _mergeParent = current;
            Assert.Equal(NativeHead(retainedCandidate), await ReadHeadAsync(_mergeWriter.Candidate, "main", cancellationToken));
            Assert.Equal(NativeHead(current), await ReadHeadAsync(fixture.Published, "main", cancellationToken));
            await TransferPublicationFixtureAsync(fixture.Published, _mergeWriter.Candidate, "winner-copy", merge: true, directory, cancellationToken);
            _mergeHead = await ReadHeadAsync(_mergeWriter.Candidate, "main", cancellationToken);
            await TransferPublicationFixtureAsync(_mergeWriter.Candidate, _mergeWriter.Merge, "merge-copy", merge: false, directory, cancellationToken);
            Assert.Equal("node candidate", await RunPublicationFixtureSqlAsync(_mergeWriter.Merge,
                "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
            Assert.Equal("second writer", await RunPublicationFixtureSqlAsync(_mergeWriter.Merge,
                "SELECT Note FROM TodoItems WHERE Id='T1'", cancellationToken));
        }

        /// <summary>Closes the first successful response without consuming its acknowledgement body.</summary>
        public async Task AcceptAndDropReplyAsync(AcceptRequest request)
        {
            using var response = await SubmitPublicationAsync(_client!, Token(request.RequestId), Resolve(request), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var failure = await response.Content.ReadFromJsonAsync(
                    FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken);
                Assert.Fail($"Guarded publication returned {(int)response.StatusCode} ({failure?.Code}).");
            }
        }

        /// <summary>Reopens TLS transport and obtains fresh independently scoped reference tokens for both writers.</summary>
        /// <remarks>2026-12-16: FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit and TEST-MCP-229.
        /// At the replay boundary, optionally stop the original hub and open a fresh host.</remarks>
        public async Task ReconnectAsync()
        {
            if (_client is not null)
            {
                _client.Dispose();
                if (restartHub is not null)
                    await restartHub();
            }
            _client = connect();
            var scope = $"fed.project.{fixture.Project:D}.publish";
            _tokenA = await IssueAsync(_client, scope, a.Secret, cancellationToken, clientId: a.ClientId);
            _tokenB = await IssueAsync(_client, scope, b.Secret, cancellationToken, clientId: b.ClientId);
        }

        /// <summary>Queries the exact durable receipt independently of the HTTP connection.</summary>
        public async Task<AcceptReply?> ReadReceiptAsync(Guid requestId)
        {
            var request = requestId == RequestA ? new AcceptRequest(RequestA, "C0", "A1") :
                requestId == RequestB ? new AcceptRequest(RequestB, "C0", "B1") :
                new AcceptRequest(MergeRequest, _mergeParent!, "M1");
            var publication = Resolve(request);
            var nodeId = Writer(requestId).Node;
            var receipt = await store().ReadPublicationReceiptAsync(nodeId, publication, cancellationToken);
            if (restartHub is not null && requestId == RequestA && receipt is not null)
            {
                var query = new FederationPublicationLookup(publication.ProjectId, publication.Branch, requestId, publication.CandidateHead);
                var confirmed = await LookupAsync(query, requestId);
                Assert.Equal(1, confirmed.ContractVersion);
                Assert.Equal(query.ProjectId, confirmed.ProjectId);
                Assert.Equal(nodeId, confirmed.NodeId);
                Assert.Equal(query.Branch, confirmed.Branch);
                Assert.Equal(query.RequestId, confirmed.RequestId);
                Assert.Equal(query.CandidateHead, confirmed.CandidateHead);
                Assert.Equal(receipt.HubEpoch, confirmed.HubEpoch);
                Assert.Equal(receipt, confirmed.Receipt);
                if (!_checkedCancellation)
                {
                    var intent = new FederationPublicationIntent(new(query.ProjectId, nodeId, query.Branch),
                        query.CandidateHead, query.RequestId, "native-publication-writer");
                    await VerifyRecoveredCancellationAsync(intent, receipt);
                    _checkedCancellation = true;
                }

                var absent = query with { RequestId = Guid.NewGuid() };
                var unconfirmed = await LookupAsync(absent, requestId);
                Assert.Equal(absent.RequestId, unconfirmed.RequestId);
                Assert.Equal(confirmed.HubEpoch, unconfirmed.HubEpoch);
                Assert.Null(unconfirmed.Receipt);
                Assert.Null(await store().ReadPreparedPublicationAsync(nodeId, absent.ProjectId, absent.Branch,
                    absent.RequestId, absent.CandidateHead, cancellationToken));
            }

            return receipt is null ? null : ProjectReceipt(receipt);
        }

        /// <summary>Closes the pending delivery using verified publication proof and reads it after a fresh node control scope.</summary>
        /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
        private async Task VerifyRecoveredCancellationAsync(FederationPublicationIntent intent, FederationHubPublicationReceipt receipt)
        {
            FederationPublicationCancellation cancellation;
            await using (var services = RecoveryHistoryFixture.CreateHistoryServices(directory))
            {
                await using (var scope = services.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<QBrainAi.Support.Mcp.Storage.McpDbContext>()
                        .Database.EnsureCreatedAsync(cancellationToken);
                var intents = services.GetRequiredService<FederationCommitIntentStore>();
                var gates = services.GetRequiredService<FederationBranchEditLeaseStore>();
                await using var gate = await gates.EnterAsync(intent.Scope, cancellationToken);
                await intents.RecordAsync(intent.Scope, intent.Head, intent.RequestId, intent.Actor, cancellationToken);
                Assert.False(await intents.IsAcknowledgedAsync(intent, cancellationToken));
                cancellation = await intents.CancelRemainingAsync(intent, receipt, intent.Actor, cancellationToken);
                Assert.Equal("cancelled_remaining_work", cancellation.Outcome);
                Assert.Equal(receipt.ReceiptId, cancellation.PublicationReceiptId);
            }

            await using var restarted = RecoveryHistoryFixture.CreateHistoryServices(directory);
            var restartedIntents = restarted.GetRequiredService<FederationCommitIntentStore>();
            Assert.True(await restartedIntents.IsAcknowledgedAsync(intent, cancellationToken));
            Assert.Equal(cancellation, await restartedIntents.ReadCancellationAsync(intent, receipt, cancellationToken));
            Assert.Null(await restartedIntents.ReadCancellationAsync(intent, receipt with { HubEpoch = Guid.NewGuid() }, cancellationToken));
            var restartedGates = restarted.GetRequiredService<FederationBranchEditLeaseStore>();
            await using var restartedGate = await restartedGates.EnterAsync(intent.Scope, cancellationToken);
            Assert.Equal(cancellation, await restartedIntents.CancelRemainingAsync(intent, receipt, intent.Actor, cancellationToken));
        }

        /// <summary>Checks the read-only authored publication status through the authenticated node endpoint.</summary>
        /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
        private async Task<FederationPublicationLookupResult> LookupAsync(FederationPublicationLookup query, Guid writerRequestId)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/publication/status")
            {
                Content = JsonContent.Create(query, FederationPublicationJsonContext.Default.FederationPublicationLookup),
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(writerRequestId));
            using var response = await _client!.SendAsync(message, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Assert.IsType<FederationPublicationLookupResult>(await response.Content.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationPublicationLookupResult, cancellationToken));
        }

        /// <summary>Reads authoritative refs, history and receipts directly from the owned stores.</summary>
        public async Task<PublicationState> ReadAsync()
        {
            var publicHead = await ReadHeadAsync(fixture.Published, "main", cancellationToken);
            var workingHead = await ReadHeadAsync(fixture.Working, "main", cancellationToken);
            var peerHead = await ReadHeadAsync(fixture.Peer, "main", cancellationToken);
            var title = Assert.IsType<string>(await RunPublicationFixtureSqlAsync(fixture.Working,
                "SELECT Title FROM TodoItems WHERE Id='T1'", cancellationToken));
            var receipts = new List<Guid>();
            var requestIds = _mergeWriter is null ? new[] { RequestA, RequestB } : new[] { RequestA, RequestB, MergeRequest };
            foreach (var requestId in requestIds)
            {
                if (await ReadReceiptAsync(requestId) is { ReceiptId: { } receiptId })
                    receipts.Add(receiptId);
            }

            var ancestors = new List<string>();
            await using var published = new MySqlConnection(fixture.Published);
            await published.OpenAsync(cancellationToken);
            await using var command = published.CreateCommand();
            command.CommandText = "SELECT commit_hash FROM dolt_log ORDER BY commit_hash";
            await using var rows = await command.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
                ancestors.Add(Label(rows.GetString(0)));

            var localA = await ReadHeadAsync(a.Candidate, "main", cancellationToken);
            var localB = await ReadHeadAsync(b.Candidate, "main", cancellationToken);
            return new(Label(publicHead), Label(workingHead), "title:" + title.Replace(' ', '-'), Label(peerHead), receipts,
                ancestors, [Label(localA), Label(localB)], ancestors.Count);
        }

        /// <summary>Releases the most recent TLS transport.</summary>
        public void Dispose() => _client?.Dispose();

        /// <summary>Preserves the shared test's input names while sending actual native hashes over the wire.</summary>
        private FederationPublicationRequest Resolve(AcceptRequest request) =>
            new(fixture.Project, "main", request.RequestId, NativeHead(request.Candidate), NativeHead(request.ExpectedHead), fixture.Epoch);

        /// <summary>Constructs the test observation from the actual receipt rather than from the submitted payload.</summary>
        private AcceptReply ProjectReceipt(FederationHubPublicationReceipt receipt) =>
            new(receipt.RequestId, 200, null, Label(receipt.PublishedHead), receipt.PublishedGeneration, receipt.ReceiptId, receipt.HubEpoch);

        /// <summary>Selects the original owner or the node that performed the native merge.</summary>
        private PublicationWriter Writer(Guid requestId) => requestId == RequestA ? a :
            requestId == RequestB ? b : _mergeWriter ?? throw new InvalidOperationException("No merge writer.");

        /// <summary>Returns the authenticated reference grant of the selected owner.</summary>
        private string Token(Guid requestId) => Writer(requestId) == a ? _tokenA! : _tokenB!;

        /// <summary>Resolves a contract fixture label to an independently observed native hash.</summary>
        private string NativeHead(string label) => label switch
        {
            "C0" => fixture.Base,
            "A1" => a.Head,
            "B1" => b.Head,
            "M1" when _mergeHead is { } merged => merged,
            _ => throw new InvalidOperationException($"Unknown native fixture label {label}."),
        };

        /// <summary>Projects only the known fixture commits and retains any other actual hash.</summary>
        private string Label(string head) => head == fixture.Base ? "C0" :
            head == a.Head ? "A1" : head == b.Head ? "B1" : head == _mergeHead ? "M1" : head;
    }

    /// <summary>Binds an offline provisional create and the hub's denial to the approved control-table assertions.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-OfflineHumanIdPublicationDenied,
    /// TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
    private sealed class ProvisionalPublicationProbe(HttpClient hub, string secret, McpDatabaseProviderOptions control,
        Guid epoch, string nodeConnection, string publicConnection, string baseHead, CancellationToken cancellationToken)
        : Control.IControlProbe
    {
        private string? _token;

        /// <summary>Creates the TODO through the ordinary offline app, then commits the actual native working state.</summary>
        public async Task CreateProvisionalTodoAsync(string humanId)
        {
            var id = await FederationLocalExecutionBindingTests.CreatePhase5ProvisionalTodoAsync(Atlas, Node, Owner,
                nodeConnection, humanId, cancellationToken);
            Assert.NotEqual(humanId, id);
            await RunPublicationFixtureSqlAsync(nodeConnection,
                "CALL DOLT_COMMIT('-Am', 'offline proposed TODO', '--author', 'Node <node@example.invalid>')", cancellationToken);
        }

        /// <summary>Establishes a new authenticated hub connection for the previously offline owner.</summary>
        public async Task RestoreConnectivityAsync() =>
            _token = await IssueAsync(hub, $"fed.project.{Atlas:D}.publish", secret, cancellationToken);

        /// <summary>Submits the exact provisional commit to the actual guarded HTTP endpoint.</summary>
        public async Task<Control.PublicationReply> PublishProvisionalAsync(string humanId)
        {
            var head = await ReadHeadAsync(nodeConnection, "main", cancellationToken);
            using var response = await SubmitPublicationAsync(hub, Assert.IsType<string>(_token),
                new(Atlas, "main", RequestA, head, baseHead, epoch), cancellationToken);
            var body = response.IsSuccessStatusCode ? null : await response.Content.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken);
            if (body?.Code == "incompatible_schema")
                Assert.Fail(await DescribeCandidateValidationAsync(head));
            return new((int)response.StatusCode, body?.Code);
        }

        /// <summary>Proves the same committed generated ID publishes after its exact human label is reserved.</summary>
        /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-OfflineHumanIdPublicationDenied, TEST-MCP-230.</remarks>
        internal async Task ReserveAndPublishAsync(string humanId)
        {
            var request = new FederationHumanIdReservationRequest(Guid.NewGuid(), Atlas, "Todo", humanId, Node);
            using var reserve = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/ids/reservations")
            {
                Content = JsonContent.Create(request, FederationHumanIdJsonContext.Default.FederationHumanIdReservationRequest),
            };
            reserve.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Assert.IsType<string>(_token));
            using var reservation = await hub.SendAsync(reserve, cancellationToken);
            Assert.Equal(HttpStatusCode.Created, reservation.StatusCode);
            var reserved = Assert.IsType<FederationHumanIdReservation>(await reservation.Content.ReadFromJsonAsync(
                FederationHumanIdJsonContext.Default.FederationHumanIdReservation, cancellationToken));
            Assert.Equal(request, reserved.Request);
            var head = await ReadHeadAsync(nodeConnection, "main", cancellationToken);
            using var accepted = await SubmitPublicationAsync(hub, _token!,
                new(Atlas, "main", RequestA, head, baseHead, epoch), cancellationToken);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var receipt = Assert.IsType<FederationHubPublicationReceipt>(await accepted.Content.ReadFromJsonAsync(
                FederationPublicationJsonContext.Default.FederationHubPublicationReceipt, cancellationToken));
            Assert.Equal((RequestA, head, 1L), (receipt.RequestId, receipt.PublishedHead, receipt.PublishedGeneration));
            Assert.Equal(head, await ReadHeadAsync(publicConnection, "main", cancellationToken));
        }

        /// <summary>Captures only schema and table names when a fixture is refused before the human-ID gate.</summary>
        /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-OfflineHumanIdPublicationDenied.</remarks>
        private async Task<string> DescribeCandidateValidationAsync(string head)
        {
            var constraints = await RunPublicationFixtureSqlAsync(nodeConnection,
                "CALL DOLT_VERIFY_CONSTRAINTS('--all', '--output-only')", cancellationToken);
            await using var native = new MySqlConnection(nodeConnection);
            await native.OpenAsync(cancellationToken);
            await using var command = native.CreateCommand();
            command.CommandText = """
                SELECT from_table_name, to_table_name, schema_change
                FROM DOLT_DIFF_SUMMARY(@base, @candidate)
                ORDER BY to_table_name
                """;
            command.Parameters.AddWithValue("@base", baseHead);
            command.Parameters.AddWithValue("@candidate", head);
            var tables = new List<string>();
            await using (var changed = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await changed.ReadAsync(cancellationToken))
                    tables.Add($"{changed.GetValue(0)}->{changed.GetValue(1)}={changed.GetValue(2)}");
            }
            command.CommandText = "SELECT * FROM DOLT_SCHEMA_DIFF(@base, @candidate)";
            var schemas = new List<string>();
            await using var definitions = await command.ExecuteReaderAsync(cancellationToken);
            while (await definitions.ReadAsync(cancellationToken))
            {
                for (var index = 0; index < definitions.FieldCount; index++)
                {
                    if (definitions.IsDBNull(index))
                        continue;
                    var value = definitions.GetValue(index).ToString() ?? string.Empty;
                    schemas.Add($"{definitions.GetName(index)}={value.Split('\n')[^1]}");
                }
            }
            return $"constraintCount={constraints}, changed tables {string.Join(", ", tables)}, schema options {string.Join(", ", schemas)}";
        }

        /// <summary>Reads the durable TODO, reservations and both heads without trusting the publication response.</summary>
        public async Task<Control.ControlState> ReadAsync()
        {
            var local = await ReadHeadAsync(nodeConnection, "main", cancellationToken);
            var published = await ReadHeadAsync(publicConnection, "main", cancellationToken);
            var count = await RunPublicationFixtureSqlAsync(publicConnection, "SELECT COUNT(*) FROM dolt_log", cancellationToken);
            await using var db = FederationHubControlDbContext.Open(control);
            var reservations = await db.Set<FederationHubHumanIdReservation>().AsNoTracking().ToArrayAsync(cancellationToken);
            await using var native = new MySqlConnection(nodeConnection);
            await native.OpenAsync(cancellationToken);
            await using var command = native.CreateCommand();
            command.CommandText = """
                SELECT todo.Id, label.Value, todo.Title
                FROM TodoItems todo
                JOIN TodoItemListItems label ON label.WorkspaceId = todo.WorkspaceId AND label.TodoId = todo.Id
                WHERE label.ListType = @kind
                """;
            command.Parameters.AddWithValue("@kind", TodoItemListItemEntity.FederationHumanIdListType);
            await using var rows = await command.ExecuteReaderAsync(cancellationToken);
            var todos = new List<Control.ProvisionalTodo>();
            while (await rows.ReadAsync(cancellationToken))
                todos.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2)));

            return new(local == baseHead ? "C0" : local, published == baseHead ? "C0" : published,
                Convert.ToInt32(count, System.Globalization.CultureInfo.InvariantCulture), [], [],
                reservations.Select(row => new Control.Reservation(Guid.Parse(row.ReservationId),
                    new(Guid.Parse(row.ProjectId), row.EntityKind, row.HumanId, row.NodeId, Guid.Parse(row.RequestId)))).ToArray(), todos);
        }

        Task Control.IControlProbe.RecordOfflineEditAsync(Control.AuditEvent audit) => throw new NotSupportedException();
        Task Control.IControlProbe.StoreAuditAndDropReceiptAsync(Control.AuditEvent audit) => throw new NotSupportedException();
        Task<Control.AuditReply?> Control.IControlProbe.ReadAuditReceiptAsync(Guid auditId) => throw new NotSupportedException();
        Task<Control.AuditReply> Control.IControlProbe.IngestAuditAsync(Control.AuditEvent audit) => throw new NotSupportedException();
        Task<Control.AuditBatchReply> Control.IControlProbe.IngestAuditBatchAsync(Control.AuditBatch batch) => throw new NotSupportedException();
        Task<IReadOnlyList<Control.ReservationReply>> Control.IControlProbe.ReserveConcurrentlyAsync(
            Control.ReservationRequest first, Control.ReservationRequest second) => throw new NotSupportedException();
        Task<Control.ReservationReply> Control.IControlProbe.ReserveAsync(Control.ReservationRequest request) => throw new NotSupportedException();
    }
}
