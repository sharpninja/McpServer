using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;
using QBrainAi.Support.Mcp.Tests.Federation.Phase4;
using QBrainAi.Support.Mcp.Tests.Federation.Phase6;
using QBrainAi.Support.Mcp.Tests.Federation.Phase7;
using SchemaContract = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Shares the existing native host fixture with the Phase 4 commit contract.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, TEST-MCP-223/232/237.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Verifies branch publication evidence follows the authorized local commit and the retained hub observation.</summary>
    /// <remarks>2026-12-17: FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-002/010 and TEST-MCP-223/231.
    /// FR-MCP-188 ac-PluginEffectBoundary and TEST-MCP-236: a published local commit is not an incoming apply.</remarks>
    [Fact]
    public Task BranchStatusTracksPublicationEvidence() =>
        ExecuteCommitContractAsync(probe => Assert.IsType<NativeLocalExecutionProbe>(probe).VerifyBranchPublicationStatusAsync());

    /// <summary>Checks that authenticated status and inbox expose the same durable review through escalation.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-004, FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    [Fact]
    public Task BranchStatusAndInboxAgreeOnDurableReviewEscalation() =>
        ExecuteCommitContractAsync(probe => Assert.IsType<NativeLocalExecutionProbe>(probe).VerifyReviewEscalationAsync());

    /// <summary>Prepares a new native branch and binds the same assertions to the real service graph.</summary>
    internal static async Task ExecuteCommitContractAsync(Func<IFederationCommitProbe, Task> assertion)
    {
        const string subject = "agent-1";
        var clock = new LeaseClock();
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy", clock, subject,
            new LocalTokenIssuer(), settings: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Mcp:Federation:Projects:0:OwnerSubjectId"] = subject,
                ["Mcp:Federation:Projects:0:SchemaVersion"] = "phase3",
                ["Mcp:SessionLogSanitization:Rules:0:Id"] = "phase4-fixture",
                ["Mcp:SessionLogSanitization:Rules:0:Pattern"] = FederationCommitContract.SyntheticSecret,
            });
        await probe.PrepareAsync();
        await probe.PrepareCommitAssertionsAsync(clock);
        await assertion(probe);
    }

    /// <summary>Commits an ordinary authenticated node edit and waits for its independently persisted delivery receipt.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-178,
    /// TR-MCP-FEDERATION-002/005/008 and TEST-MCP-223/226/229.
    /// 2026-12-18: Bind the same publication assertions to an installed wrapper when a fixture is supplied.
    /// 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Observe the persisted intent during a publication outage.</remarks>
    internal static async Task<string> VerifyPhase5PublicationOriginAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, Guid requestId, Task preparationSeen,
        Task? missingReply, TaskCompletionSource? releaseOrdinaryReply, Task? polledAfterOrdinaryReply,
        (string Script, string Layout)? wrapper, Func<string, Task>? observeClosedNode = null,
        Func<FederationPublicationIntent, Task>? observeBeforePublication = null,
        Func<string, Task>? observeCredentialRefusal = null)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        var issuer = new LocalTokenIssuer($"fed.project.{route.ProjectId:D}.read fed.project.{route.ProjectId:D}.publish");
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: route.OwnerSubjectId,
            issuer: issuer, settings: settings, externalProject: connection, exposeWrapperFixture: wrapper.HasValue);
        await node.PrepareAsync();
        try
        {
            if (observeClosedNode is not null)
            {
                await node.SeedPhase8ProtectedStoresAsync();
                await node.VerifyPhase8ProtectedStoresAsync(secret, "before-command");
            }
            var committed = await node.CommitPhase5CandidateAsync(requestId, preparationSeen, missingReply, observeBeforePublication);
            if (observeClosedNode is not null)
            {
                await node.VerifyPhase8ProtectedStoresAsync(secret, "acceptance-reply-lost");
                await node.RestartPhase8PublisherAsync(requestId, committed, observeClosedNode);
                await node.VerifyPhase8ProtectedStoresAsync(secret, "after-retry");
                // 2026-12-21: TEST-MCP-232 ac-ReceiptsAndLogsContainNoCredentials.
                if (observeCredentialRefusal is not null)
                {
                    await observeCredentialRefusal(committed);
                    await node.VerifyPhase8ProtectedStoresAsync(secret, "after-refusal");
                }
            }
            else
                await node.VerifyPublishedOperationAsync(requestId, committed, issuer.Issue(route.OwnerSubjectId),
                    missingReply is not null, releaseOrdinaryReply, polledAfterOrdinaryReply, wrapper);
            return committed;
        }
        finally
        {
            releaseOrdinaryReply?.TrySetResult();
        }
    }

    /// <summary>Reopens the node application on its existing Dolt catalog around an uncommitted draft.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174 and FR-MCP-175 ac-SaveDoesNotPublish,
    /// TR-MCP-FEDERATION-002 and TEST-MCP-223. No hub transport is needed to observe local work.</remarks>
    internal static async Task VerifyPhase8DraftRestartAsync(FederationProjectRoute route, string connection,
        string baseline, Func<Task> save)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Mcp:Federation:Projects:0:ProjectId"] = route.ProjectId.ToString("D"),
            ["Mcp:Federation:Projects:0:OwnerSubjectId"] = route.OwnerSubjectId,
            ["Mcp:Federation:Projects:0:CreatorTag"] = route.CreatorTag,
            ["Mcp:Federation:Projects:0:SchemaVersion"] = route.SchemaVersion,
        };
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        await node.ObservePhase8DraftRestartAsync(baseline, save);
    }

    /// <summary>Restarts a node on its existing Dolt catalog and observes delivery of an authored intent.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart,
    /// FR-MCP-178, TR-MCP-FEDERATION-002/005 and TEST-MCP-223/226.
    /// TEST-MCP-225 ac-FeaturePublicationLeavesMainUnchanged: the node starts on its normal main route.
    /// 2026-12-22: ac-Phase8FirstFeatureShareThroughWorker records the failure snapshot before fixture teardown.</remarks>
    internal static async Task VerifyPhase8PublicationWorkerAsync(FederationProjectRoute route,
        string connection, FederationNativeCloneRemote remote, string pin, string secret, FederationPublicationIntent intent,
        bool firstShare = false, Func<Phase8PublicationFailure, CancellationToken, Task>? recordFailure = null,
        Action? workerVerified = null, Action? workerStopping = null,
        Func<Func<CancellationToken, Task<Phase8PublicationFailure>>, Task>? observeInterruption = null,
        Func<Phase8PublicationFailure, CancellationToken, Task>? recordRecovery = null)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        var tokens = new LocalTokenIssuer($"fed.project.{route.ProjectId:D}.read fed.project.{route.ProjectId:D}.publish");
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: tokens, settings: settings, externalProject: connection);
        try
        {
            await node.PrepareAsync();
            if (firstShare)
                await node.RequestPhase8FirstShareAsync(intent, tokens.Issue(route.OwnerSubjectId));
            if (observeInterruption is not null)
                await observeInterruption(cancellation => node.ReadPhase8PublicationStateAsync(intent, cancellation));
            await node.ObservePhase8PublicationAsync(intent, recordFailure, firstShare);
            if (recordRecovery is not null)
                await recordRecovery(await node.ReadPhase8PublicationStateAsync(intent, TestContext.Current.CancellationToken),
                    TestContext.Current.CancellationToken);
            workerVerified?.Invoke();
        }
        finally
        {
            workerStopping?.Invoke();
        }
    }

    /// <summary>Contains the exact authored intent and local refs read while the worker is still running.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal sealed record Phase8PublicationFailure(bool Pending, bool Acknowledged, string LocalHead, string LocalMainHead);

    /// <summary>Waits for an integration commit produced and delivered by the ordinary worker.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
    /// TR-MCP-FEDERATION-005 and TEST-MCP-226.</remarks>
    internal static async Task<FederationHubPublicationReceipt> VerifyPhase8MergeWorkerAsync(FederationProjectRoute route,
        string connection, FederationNativeCloneRemote remote, string pin, string secret,
        Func<CancellationToken, Task<FederationHubPublicationReceipt?>> readReceipt)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        return await node.ObservePhase8MergePublicationAsync(readReceipt);
    }

    /// <summary>Lets the normal polling worker restore an exact observation through pinned native transport.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. The fixture supplies
    /// the old observation and independently waits for the hub receipt. The worker performs all network operations.</remarks>
    internal static async Task VerifyPhase6RecoveryOriginAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, string knownHead, Guid oldEpoch,
        string unpublishedHead, Func<CancellationToken, Task<bool>> recovered)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        await node.ObservePhase6RecoveryAsync(knownHead, oldEpoch, unpublishedHead, recovered);
    }

    /// <summary>Starts an ordinary node host and observes both native owner convergence and the hub's accepted generation.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence and TEST-MCP-226.</remarks>
    internal static async Task VerifyPhase6IncomingOriginAsync(FederationProjectRoute route,
        string connection, FederationNativeCloneRemote remote, string pin, string secret, string expectedHead,
        Func<CancellationToken, Task<bool>> acknowledged, Func<string> readHubWork, Uri? controlOrigin = null,
        TimeSpan? controlRequestTimeout = null)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The isolated gateway fixture hands
        // native history and already-pinned identity/control to separate listeners.
        if (controlOrigin is not null)
            settings["Mcp:Federation:HubGatewayOrigin"] = controlOrigin.GetLeftPart(UriPartial.Authority);
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection, controlRequestTimeout: controlRequestTimeout);
        await node.PrepareAsync();
        await node.ObservePhase6IncomingAsync(expectedHead, acknowledged, readHubWork, route.Branch);
    }

    /// <summary>Hosts the ordinary poller through dirty deferral, explicit owner disposition, and clean recovery.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-DirtyBranchDefersApply,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal static async Task VerifyPhase6DirtyReceiveAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, string originalHead, string incomingHead,
        Func<CancellationToken, Task<bool>> deferred, Func<CancellationToken, Task> resolveDraft,
        Func<CancellationToken, Task<bool>> acknowledged, Func<string> readHubWork)
    {
        var clock = new LeaseClock();
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", clock, editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        await node.ObservePhase6DirtyReceiveAsync(clock, originalHead, incomingHead, deferred, resolveDraft, acknowledged, readHubWork);
    }

    /// <summary>Observes dirty deferral and lets the owner commit the retained draft through the authenticated endpoint.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-181 ac-DirtyBranchDefersApply,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal static async Task<(string DraftCommit, FederationHubPublicationReceipt Publication)> VerifyPhase8DirtyDraftCommitAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, string originalHead, string incomingHead,
        Func<CancellationToken, Task<bool>> deferred,
        Func<string, CancellationToken, Task<FederationHubPublicationReceipt?>> readReceipt)
    {
        var clock = new LeaseClock();
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", clock, editingSession: null,
            issuer: new LocalTokenIssuer($"fed.project.{route.ProjectId:D}.publish"), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        var draft = await node.ObserveDirtyDeferralAsync(clock, originalHead, incomingHead, deferred);
        var committed = await node.CommitDeferredPhase8DraftAsync(draft);
        var publication = await node.ObservePhase8MergePublicationAsync(token => readReceipt(committed, token));
        return (committed, publication);
    }

    /// <summary>Hosts the ordinary node and inspects the authenticated schema requirement after its refusal.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    internal static async Task VerifyPhase6RequiredSchemaAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, string originalHead, string incomingHead,
        string version, string releaseHead, Guid expectedEpoch, Func<CancellationToken, Task<bool>> refused,
        Func<Guid, CancellationToken, Task<FederationSyncOperationReceipt>> readDemand)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        await node.ObservePhase6RequiredSchemaAsync(originalHead, incomingHead, version, releaseHead, expectedEpoch, refused);
        await node.VerifyExplicitSchemaSyncConflictAsync(incomingHead, version, releaseHead, expectedEpoch, readDemand);
    }

    /// <summary>Observes a conflict opened by the ordinary node worker and its authenticated project route.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview, TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. Verify a stale resolution only when the case
    /// supplies an independent next hub publication.
    /// 2026-12-18: TEST-MCP-231 R2. With an installed wrapper fixture, check the exact stale review over loopback.</remarks>
    internal static async Task<FederationArchivedConflict> VerifyPhase6ReviewOriginAsync(FederationProjectRoute route,
        string connection, FederationNativeCloneRemote remote, string pin, string secret,
        Func<CancellationToken, Task<bool>> reviewReported, Func<CancellationToken, Task<string>>? advanceHub, Func<string> readHubWork,
        string? wrapperScript = null)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        var tokenIssuer = new LocalTokenIssuer($"fed.project.{route.ProjectId:D}.publish");
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: tokenIssuer, settings: settings, externalProject: connection,
            exposeWrapperFixture: !string.IsNullOrWhiteSpace(wrapperScript));
        await node.PrepareAsync();
        var archive = await node.ObservePhase6ReviewAsync(reviewReported, readHubWork);
        if (advanceHub is not null)
            await node.VerifyStalePhase6ReviewAsync(archive, advanceHub, wrapperScript, tokenIssuer.Issue(route.OwnerSubjectId));
        return archive;
    }

    /// <summary>Uses the ordinary worker, retained conflict preview and authorized resolution on a native node.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-180 ac-SameCellConflictNeedsReview and
    /// ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal static async Task<(Guid ReviewId, Guid ArchiveReceiptId, FederationHubPublicationReceipt Publication)> VerifyPhase8ReviewedMergeAsync(
        FederationProjectRoute route, string connection, FederationNativeCloneRemote remote, string pin, string secret,
        Func<CancellationToken, Task<bool>> reviewReported, Func<string> readHubWork,
        string baseline, string localHead, string incomingHead, (string Base, string Local, string Incoming) titles,
        Guid requestId, Func<CancellationToken, Task> verifyUnchanged,
        Func<CancellationToken, Task<FederationHubPublicationReceipt?>> readReceipt)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer($"fed.project.{route.ProjectId:D}.publish"), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        var archive = await node.ObservePhase6ReviewAsync(reviewReported, readHubWork, "Requirements");
        await node.ResolvePhase8ReviewAsync(archive, baseline, localHead, incomingHead, titles, requestId, verifyUnchanged);
        var publication = await node.ObservePhase8MergePublicationAsync(readReceipt);
        return (archive.Id, Assert.IsType<Guid>(archive.HubReceiptId), publication);
    }

    /// <summary>Configures the actual worker with local enrollment and pinned native transport.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, TEST-MCP-226; shared by the publication and incoming host bindings.</remarks>
    private static Dictionary<string, string?> NativeWorkerSettings(FederationProjectRoute route,
        FederationNativeCloneRemote remote, string pin, string secret)
    {
        var project = route.ProjectId.ToString("D");
        var prefix = $"Mcp:Federation:InitialClone:{project}";
        var settings = NativeProjectSettings(route);
        settings["Mcp:Federation:HubGatewayOrigin"] = remote.Endpoint.GetLeftPart(UriPartial.Authority);
        settings["Mcp:Federation:HubGatewayCertificateSha256"] = pin;
        settings[$"Mcp:Federation:NodeCredentials:{route.NodeId}"] = secret;
        settings[$"{prefix}:ExecutablePath"] = remote.ExecutablePath;
        settings[$"{prefix}:ExecutableSha256"] = remote.ExecutableSha256;
        settings[$"{prefix}:TransportPolicyPath"] = remote.TransportPolicyPath;
        return settings;
    }

    /// <summary>Preserves the fixture peer's enrolled project identity when starting a new local host.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    private static Dictionary<string, string?> NativeProjectSettings(FederationProjectRoute route) => new(StringComparer.Ordinal)
    {
        ["Mcp:Federation:Projects:0:ProjectId"] = route.ProjectId.ToString("D"),
        ["Mcp:Federation:Projects:0:OwnerSubjectId"] = route.OwnerSubjectId,
        ["Mcp:Federation:Projects:0:CreatorTag"] = route.CreatorTag,
        ["Mcp:Federation:Projects:0:SchemaVersion"] = route.SchemaVersion,
    };

    /// <summary>Starts the normal node worker and exercises the exact owner-only binary completion through durable storage.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. No binary or deployment is replaced in the fixture.</remarks>
    internal static async Task VerifyPhase6OperatorSchemaCatchUpAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, string release, Guid epoch,
        Func<CancellationToken, Task> verifyUnchanged, Func<CancellationToken, Task<bool>> merged)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        var clock = new LeaseClock();
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", clock, editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        await node.ObservePhase6OperatorSchemaCatchUpAsync(clock, release, epoch, verifyUnchanged, merged);
    }

    /// <summary>Captures only stable codes emitted by the production polling worker during a binding failure.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TEST-MCP-226/229. Credentials and transport exceptions are excluded.</remarks>
    private sealed class PublicationWorkerDiagnostics : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _codes = new();

        public ILogger CreateLogger(string categoryName) => categoryName == typeof(FederationNodePollingWorker).FullName
            ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (state is not IReadOnlyList<KeyValuePair<string, object?>> fields)
                return;
            var code = fields.FirstOrDefault(field => field.Key == "Code").Value as string;
            if (code is { Length: > 0 and <= 64 } && code.All(character => char.IsAsciiLetterLower(character) || character == '_'))
                _codes.Enqueue($"{eventId.Name}={code}");
        }

        internal string Read() => string.Join(", ", _codes.Distinct(StringComparer.Ordinal));

        public void Dispose()
        {
        }
    }

    /// <summary>Observes native roots and durable control rows independently of the products' route responses.</summary>
    /// <remarks>2026-12-08: TR-MCP-FEDERATION-002/011/016 and TEST-MCP-223/232/237.</remarks>
    private sealed partial class NativeLocalExecutionProbe : IFederationCommitProbe
    {
        private readonly Dictionary<string, string> _commitRoots = new(StringComparer.Ordinal);
        private string _commitBase = "";
        private string? _committed;
        private bool _promotedFixture;
        private LeaseClock? _commitClock;

        private LocalProjectDoltFixture CommitNative => Assert.IsType<LocalProjectDoltFixture>(_dolt);
        private CancellationToken CommitToken => TestContext.Current.CancellationToken;
        private FederationLocalHistoryService CommitHistory => Host.Services.GetRequiredService<FederationLocalHistoryService>();

        /// <summary>Checks unbegun, foreign, and uncompleted requests before observing both exact schema adoptions.</summary>
        /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and TEST-MCP-234.</remarks>
        internal async Task ObservePhase6OperatorSchemaCatchUpAsync(LeaseClock clock, string release, Guid epoch,
            Func<CancellationToken, Task> verifyUnchanged, Func<CancellationToken, Task<bool>> merged)
        {
            const string feature = "feature/unpublished";
            var featureRoute = Route.ForBranch(feature);
            var original = (await CommitHistory.StatusAsync(featureRoute, CommitToken)).Local;
            await Assert.ThrowsAsync<DoltIncompatibleSchemaException>(() =>
                WriteFeatureAsync(feature, writeNote: true));
            Assert.Equal(original, (await CommitHistory.StatusAsync(featureRoute, CommitToken)).Local);
            await WriteFeatureAsync(feature, writeNote: false);
            var dirty = (await CommitHistory.StatusAsync(featureRoute, CommitToken)).Local;
            Assert.Equal(original.Head, dirty.Head);
            Assert.True(dirty.Dirty);

            var maintenance = Host.Services.GetRequiredService<FederationMaintenanceReadiness>();
            var inventory = await maintenance.ReadInventoryAsync(Route, CommitToken);
            await using var artifact = File.OpenRead(Environment.ProcessPath!);
            var sha = Convert.ToHexString(await SHA256.HashDataAsync(artifact, CommitToken));
            var request = new FederationMaintenanceRequest(Route.ProjectId, Guid.NewGuid(), Guid.NewGuid(), "binary",
                inventory.BinaryVersion, "2", release, inventory.Fingerprint, sha, epoch);
            var refusal = await maintenance.AttestAsync(Route, request, Route.OwnerSubjectId, CommitToken);
            Assert.Equal("maintenance_not_ready", refusal.Code);
            Assert.Equal(feature, refusal.BlockedBranch);
            Assert.Equal(dirty, (await CommitHistory.StatusAsync(featureRoute, CommitToken)).Local);

            // The disposable owner explicitly disposes this separately checked draft before binary preflight.
            await using (var database = featureRoute.CreateUntrackedContext())
                await database.Database.ExecuteSqlRawAsync("CALL DOLT_RESET('--hard','HEAD')", CommitToken);
            clock.Advance();
            inventory = await maintenance.ReadInventoryAsync(Route, CommitToken);
            request = request with { RequestId = Guid.NewGuid(), InventoryFingerprint = inventory.Fingerprint };

            Assert.NotNull((await maintenance.AttestAsync(Route, request, Route.OwnerSubjectId, CommitToken)).Attestation);
            Assert.Equal("maintenance_not_ready",
                (await maintenance.CompleteBinaryAsync(Route, request, Route.OwnerSubjectId, CommitToken)).Code);
            await verifyUnchanged(CommitToken);
            Assert.NotNull((await maintenance.BeginAsync(Route, request, Route.OwnerSubjectId, CommitToken)).Attestation);
            Assert.Equal("maintenance_not_ready",
                (await maintenance.CompleteBinaryAsync(Route, request, "other-owner", CommitToken)).Code);
            await verifyUnchanged(CommitToken);

            var completion = await maintenance.CompleteBinaryAsync(Route, request, Route.OwnerSubjectId, CommitToken);
            Assert.NotNull(completion.Attestation);
            var replay = await maintenance.CompleteBinaryAsync(Route, request, Route.OwnerSubjectId, CommitToken);
            Assert.Equal(completion.Attestation.Request, replay.Attestation?.Request);
            Assert.Equal(completion.Attestation.Inventory.Fingerprint, replay.Attestation?.Inventory.Fingerprint);
            Assert.True(Host.Services.GetRequiredService<FederationNodeControlClient>().HasIncomingTransport(Route.ProjectId));
            var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                while (!await merged(deadline.Token))
                    await Task.Delay(100, deadline.Token);
            }
            catch (OperationCanceledException) when (!CommitToken.IsCancellationRequested)
            {
                var main = (await CommitHistory.StatusAsync(Route, CommitToken)).Local.Head;
                var localFeature = (await CommitHistory.StatusAsync(featureRoute, CommitToken)).Local.Head;
                Assert.Fail($"Schema {release} was not adopted by both branches. Main: {main}. Feature: {localFeature}. Worker: {diagnostics.Read()}");
            }

            var caughtUp = (await CommitHistory.StatusAsync(featureRoute, CommitToken)).Local;
            Assert.NotEqual(original.Head, caughtUp.Head);
            await WriteFeatureAsync(feature, writeNote: true);
            var after = (await CommitHistory.StatusAsync(featureRoute, CommitToken)).Local;
            Assert.Equal(caughtUp.Head, after.Head);
            Assert.True(after.Dirty);
            await using var reader = featureRoute.CreateUntrackedContext();
            var note = await reader.TodoItems.Where(row => row.Id == FederationLocalExecutionContract.TodoId)
                .Select(row => row.Note).SingleAsync(CommitToken);
            Assert.Equal("needs S1", note);
        }

        /// <summary>Writes exactly one tracked property through the real feature branch edit and schema guards.</summary>
        /// <remarks>2026-12-16: FR-MCP-186 ac-FeatureBranchSchemaCatchUp and TEST-MCP-234.</remarks>
        private async Task WriteFeatureAsync(string branch, bool writeNote)
        {
            await using var admission = OpenProjectScope(branch: branch);
            var unbound = admission.ServiceProvider.GetRequiredService<McpDbContext>();
            var lease = await Leases.RequestAsync(unbound, Route.OwnerSubjectId, TimeSpan.FromMinutes(1), null, CommitToken);
            await using var scope = OpenProjectScope(new FederationBranchEditToken(Route.OwnerSubjectId, lease.Fence), branch);
            var database = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var stub = new TodoItemEntity
            {
                WorkspaceId = database.CurrentWorkspaceId,
                Id = FederationLocalExecutionContract.TodoId,
                Title = "Feature write probe",
                Section = "Test",
                Priority = "Normal"
            };
            var tracked = database.TodoItems.Attach(stub);
            if (writeNote)
            {
                tracked.Property(row => row.Note).CurrentValue = "needs S1";
                tracked.Property(row => row.Note).IsModified = true;
            }
            else
            {
                tracked.Property(row => row.Title).CurrentValue = "compatible protected draft";
                tracked.Property(row => row.Title).IsModified = true;
            }

            await database.SaveChangesAsync(CommitToken);
        }

        /// <summary>Seeds retained history and observes exact publication without driving the native upload.</summary>
        /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. Ownership and the unpublished
        /// descendant remain local after the normal worker recovers a previously accepted commit.</remarks>
        internal async Task ObservePhase6RecoveryAsync(string knownHead, Guid oldEpoch, string unpublishedHead,
            Func<CancellationToken, Task<bool>> recovered)
        {
            Assert.True(Host.Services.GetRequiredService<FederationNodeControlClient>().HasPublicationTransport(Route.ProjectId));
            var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            await CommitHistory.ObservePublishedHeadAsync(Route, knownHead, oldEpoch, CommitToken);
            var before = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            Assert.Equal(unpublishedHead, before.Head);
            Assert.False(before.Dirty);
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                while (!await recovered(deadline.Token))
                    await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            }
            catch (OperationCanceledException) when (!CommitToken.IsCancellationRequested)
            {
                Assert.Fail($"The worker did not restore {knownHead}: {await DescribeWorkerAsync(diagnostics, static () => "no receipt")}");
            }

            Assert.Equal(before, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);
        }

        /// <summary>Checks that replacing the node application preserves its draft fingerprint and emits no intent.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-SaveDoesNotPublish, TEST-MCP-223.</remarks>
        internal async Task ObservePhase8DraftRestartAsync(string baseline, Func<Task> save)
        {
            var before = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            Assert.Equal(baseline, before.Head);
            Assert.False(before.Dirty);

            await save();
            var draft = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            Assert.Equal(baseline, draft.Head);
            Assert.True(draft.Dirty);
            await CloseApplicationAsync();
            await OpenApplicationAsync();

            Assert.Equal(draft, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);
            Assert.Empty(await CommitHistory.RecoverPublicationIntentsAsync(Route, CommitToken));
        }

        /// <summary>Waits for the normal background worker and independently checks the native owner state.</summary>
        /// <remarks>2026-12-13: TASK-FEDPH6-001, TEST-MCP-226.</remarks>
        internal async Task ObservePhase6IncomingAsync(string expectedHead, Func<CancellationToken, Task<bool>> acknowledged,
            Func<string> readHubWork, string? branch = null)
        {
            var selected = branch is null ? Route : Route.ForBranch(branch);
            Assert.True(Host.Services.GetRequiredService<FederationNodeControlClient>().HasIncomingTransport(selected.ProjectId));
            Assert.Null(await Leases.ReadAsync(selected.Scope, CommitToken));
            var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                while (!await acknowledged(deadline.Token))
                    await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);

                await using var database = selected.CreateUntrackedContext();
                await database.Database.OpenConnectionAsync(deadline.Token);
                var state = await FederationHistorySql.ReadStateAsync((MySqlConnection)database.Database.GetDbConnection(), deadline.Token);
                Assert.Equal(expectedHead, state.Head);
                Assert.False(state.Dirty);
            }
            catch (OperationCanceledException) when (!CommitToken.IsCancellationRequested)
            {
                Assert.Fail($"Hub did not record {expectedHead}. {await DescribeWorkerAsync(diagnostics, readHubWork)}");
            }
        }

        /// <summary>Reads the typed status, durable inbox and native branch around a real worker's dirty deferral.</summary>
        /// <remarks>2026-12-13: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
        internal async Task ObservePhase6DirtyReceiveAsync(LeaseClock testClock, string originalHead, string incomingHead,
            Func<CancellationToken, Task<bool>> deferred, Func<CancellationToken, Task> resolveDraft,
            Func<CancellationToken, Task<bool>> acknowledged, Func<string> readHubWork)
        {
            await ObserveDirtyDeferralAsync(testClock, originalHead, incomingHead, deferred);
            await resolveDraft(CommitToken);
            await ObservePhase6IncomingAsync(incomingHead, acknowledged, readHubWork);
            var inbox = Host.Services.GetRequiredService<FederationReviewControlStore>();
            Assert.False(await inbox.HasWaitingTargetAsync(Route.Scope, incomingHead, CommitToken));
        }

        /// <summary>Verifies the worker's scoped waiting notice and the retained native working set before disposition.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-181 ac-DirtyBranchDefersApply, TEST-MCP-229.</remarks>
        internal async Task<FederationHistoryState> ObserveDirtyDeferralAsync(LeaseClock testClock, string originalHead,
            string incomingHead, Func<CancellationToken, Task<bool>> deferred)
        {
            var before = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            Assert.True(before.Dirty);
            Assert.Equal(originalHead, before.Head);

            var inbox = Host.Services.GetRequiredService<FederationReviewControlStore>();
            var cadence = Host.Services.GetRequiredService<FederationNodePollCadence>();
            cadence.Wake();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(120));
            while (!await deferred(deadline.Token))
                await Task.Delay(100, deadline.Token);

            Assert.True(await inbox.HasWaitingTargetAsync(Route.Scope, incomingHead, CommitToken));
            var initial = Assert.Single(await inbox.ReadInboxAsync(Route.Scope, CommitToken));
            Assert.Equal("waiting_local_work", initial.Severity);

            testClock.Set(initial.ObservedAt.AddMinutes(15));
            cadence.Wake();
            using var request = CommitHttpRequest(HttpMethod.Get, "status?branch=main");
            using var response = await Client.SendAsync(request, CommitToken);
            var status = await RequireCommitSuccessAsync(response);
            Assert.Equal(originalHead, status.GetProperty("localHead").GetString());
            Assert.Equal(incomingHead, status.GetProperty("incomingTarget").GetString());
            Assert.True(status.GetProperty("dirty").GetBoolean());
            Assert.Equal(900, status.GetProperty("waitingLocalWorkAgeSeconds").GetInt32());
            Assert.Equal("warning", status.GetProperty("waitingLocalWorkSeverity").GetString());

            while (!(await inbox.ReadInboxAsync(Route.Scope, deadline.Token)).Any(item => item.Severity == "warning"))
                await Task.Delay(100, deadline.Token);
            var notice = Assert.Single(await inbox.ReadInboxAsync(Route.Scope, CommitToken), item => item.Severity == "warning");
            Assert.Equal(initial.Id, notice.Id);
            Assert.Equal(testClock.GetUtcNow(), notice.ObservedAt);
            Assert.Equal(before, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);

            return before;
        }

        /// <summary>Commits the same retained working set under the owner's lease and releases the fence.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-181 ac-DirtyBranchDefersApply and FR-MCP-189
        /// ac-PluginEditingOwnership, TR-MCP-FEDERATION-008/016 and TEST-MCP-229/237.</remarks>
        internal async Task<string> CommitDeferredPhase8DraftAsync(FederationHistoryState draft)
        {
            var lease = await RequestTransportEditLeaseAsync(Route.OwnerSubjectId, Route.OwnerSubjectId, Guid.NewGuid());
            _editToken = new(lease.SessionId, lease.LeaseFence);
            var preview = await CommitHistory.PreviewAsync(Route, CommitToken);
            Assert.Equal((draft.Head, draft.WorkingSet), (preview.Head, preview.WorkingSet));
            var requestId = Guid.NewGuid();
            using var commitRequest = CommitHttpRequest(HttpMethod.Post, "branches/main/commits");
            commitRequest.Content = JsonContent.Create(new FederationLocalCommitRequest(requestId, preview.Head,
                preview.WorkingSet, lease.LeaseFence, Route.OwnerSubjectId, "Commit retained Phase 8 draft"));
            using var commitResponse = await Client.SendAsync(commitRequest, CommitToken);
            Assert.Equal(HttpStatusCode.Created, commitResponse.StatusCode);
            var body = await RequireCommitSuccessAsync(commitResponse);
            var head = Assert.IsType<string>(body.GetProperty("commitHash").GetString());
            Assert.NotEqual(draft.Head, head);
            var intent = await CommitHistory.ReadPublicationIntentAsync(Route, requestId, CommitToken);
            Assert.Equal((head, Route.OwnerSubjectId, false), (intent.Head, intent.Actor, intent.IncomingIntegration));

            await ReleaseTransportEditLeaseAsync(Route.OwnerSubjectId, lease.ToBranchSession(), Guid.NewGuid());
            _editToken = null;
            return head;
        }

        /// <summary>Reads the durable refusal through authenticated status and compares native state before and after polling.</summary>
        /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
        internal async Task ObservePhase6RequiredSchemaAsync(string originalHead, string incomingHead, string version,
            string releaseHead, Guid expectedEpoch, Func<CancellationToken, Task<bool>> refused)
        {
            var before = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            Assert.False(before.Dirty);
            Assert.Equal(originalHead, before.Head);

            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(120));
            while (!await refused(deadline.Token))
                await Task.Delay(100, deadline.Token);

            using var request = CommitHttpRequest(HttpMethod.Get, "status?branch=main");
            using var response = await Client.SendAsync(request, CommitToken);
            var status = await RequireCommitSuccessAsync(response);
            Assert.Equal(originalHead, status.GetProperty("localHead").GetString());
            Assert.Equal(incomingHead, status.GetProperty("incomingTarget").GetString());
            Assert.Equal(version, status.GetProperty("requiredSchemaVersion").GetString());
            Assert.Equal(releaseHead, status.GetProperty("requiredSchemaCommit").GetString());
            Assert.Equal(expectedEpoch, status.GetProperty("hubEpoch").GetGuid());
            Assert.Equal(before, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);
        }

        /// <summary>Reads the refusal of an explicit demand through its real HTTP operation and independent hub receipt.</summary>
        /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
        /// TR-MCP-FEDERATION-008/010 and TEST-MCP-229. Replaying the same request cannot create another generation.</remarks>
        internal async Task VerifyExplicitSchemaSyncConflictAsync(string target, string version, string releaseHead,
            Guid expectedEpoch, Func<Guid, CancellationToken, Task<FederationSyncOperationReceipt>> readDemand)
        {
            var before = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            var requestId = Guid.NewGuid();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(120));
            var token = deadline.Token;
            FederationSyncOperationReceipt? demand = null;
            while (true)
            {
                using var request = CommitHttpRequest(HttpMethod.Post, "branches/main/sync");
                request.Content = JsonContent.Create(new { requestId });
                using var response = await Client.SendAsync(request, token);
                Assert.Contains(response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
                var body = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Equal(1, body.GetProperty("contractVersion").GetInt32());
                Assert.Equal(Route.ProjectId, body.GetProperty("projectId").GetGuid());
                Assert.Equal(Route.Branch, body.GetProperty("branch").GetString());
                demand ??= await readDemand(requestId, token);
                var generation = Assert.IsType<long>(demand.ObservedGeneration);
                if (response.StatusCode == HttpStatusCode.Conflict)
                {
                    var details = body.GetProperty("details");
                    SchemaContract.VerifySyncConflict(
                        new(409, "incompatible_schema", requestId, demand.ReceiptId, expectedEpoch, generation, target, version, releaseHead),
                        new((int)response.StatusCode, body.GetProperty("code").GetString()!, body.GetProperty("requestId").GetGuid(),
                            details.GetProperty("receiptId").GetGuid(), details.GetProperty("hubEpoch").GetGuid(),
                            details.GetProperty("desiredGeneration").GetInt64(), details.GetProperty("incomingTarget").GetString()!,
                            details.GetProperty("requiredSchemaVersion").GetString()!, details.GetProperty("requiredSchemaCommit").GetString()!));
                    break;
                }

                Assert.Equal(requestId, body.GetProperty("requestId").GetGuid());
                Assert.Equal(demand.ReceiptId, body.GetProperty("receiptId").GetGuid());
                Assert.Equal(generation, body.GetProperty("desiredGeneration").GetInt64());
                await Task.Delay(100, token);
            }

            var owner = Assert.IsType<LocalTokenIssuer>(issuer).Issue(Route.OwnerSubjectId);
            await using var mcp = await OpenMcpClientAsync(false, true, null, token, owner);
            var replay = await CallAsync(mcp, "federation_sync_request", new
            {
                workspacePath = _workspace, projectId = Route.ProjectId, branch = Route.Branch, requestId,
            });
            Assert.Equal(Route.ProjectId, replay.GetProperty("projectId").GetGuid());
            Assert.Equal(Route.Branch, replay.GetProperty("branch").GetString());
            var replayDetails = replay.GetProperty("details");
            SchemaContract.VerifySyncConflict(
                new(409, "incompatible_schema", requestId, demand.ReceiptId, expectedEpoch, demand.ObservedGeneration!.Value,
                    target, version, releaseHead),
                new(409, replay.GetProperty("code").GetString()!, replay.GetProperty("requestId").GetGuid(),
                    replayDetails.GetProperty("receiptId").GetGuid(), replayDetails.GetProperty("hubEpoch").GetGuid(),
                    replayDetails.GetProperty("desiredGeneration").GetInt64(), replayDetails.GetProperty("incomingTarget").GetString()!,
                    replayDetails.GetProperty("requiredSchemaVersion").GetString()!, replayDetails.GetProperty("requiredSchemaCommit").GetString()!));
            Assert.Equal(before, (await CommitHistory.StatusAsync(Route, token)).Local);
            Assert.Equal(demand, await readDemand(requestId, token));
        }

        /// <summary>Checks the user-visible review and independently reads the persisted node archive and hub receipt.</summary>
        /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and TEST-MCP-228.
        /// <para>2026-12-18: FR-MCP-180 ac-SameCellConflictNeedsReview and TEST-MCP-228. On Legion 2, allow the four
        /// authenticated archive pushes to complete while observing the same durable review receipt.</para>
        /// <para>2026-12-20: TASK-FEDPH8-001, FR-MCP-180 ac-SameCellConflictNeedsReview and TEST-MCP-228.
        /// Retain the worker task when the test host shuts down so diagnostics preserve the failure.</para></remarks>
        internal async Task<FederationArchivedConflict> ObservePhase6ReviewAsync(Func<CancellationToken, Task<bool>> reviewReported,
            Func<string> readHubWork, string expectedTable = "TodoItems")
        {
            Assert.Null(await Leases.ReadAsync(Route.Scope, CommitToken));
            var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            var workerTask = Host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
                .OfType<FederationNodePollingWorker>().Single().ExecuteTask;
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromMinutes(4));
            try
            {
                while (!await reviewReported(deadline.Token))
                {
                    if (workerTask is { IsCompleted: true })
                        Assert.Fail($"The ordinary worker stopped before reporting needs_review. {await DescribeWorkerAsync(diagnostics, readHubWork, workerTask)}");
                    await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
                }
            }
            catch (OperationCanceledException) when (!CommitToken.IsCancellationRequested)
            {
                Assert.Fail($"The ordinary worker did not report needs_review. {await DescribeWorkerAsync(diagnostics, readHubWork, workerTask)}");
            }

            using var request = CommitHttpRequest(HttpMethod.Get, "conflicts?branch=main");
            using var response = await Client.SendAsync(request, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            var item = Assert.Single(body.GetProperty("items").EnumerateArray());
            var store = Host.Services.GetRequiredService<FederationReviewControlStore>();
            var archive = await store.GetArchiveAsync(Route.Scope, item.GetProperty("reviewId").GetGuid(), CommitToken);
            Assert.NotNull(archive.HubReceiptId);
            Assert.Equal(archive.LocalHead, item.GetProperty("localHead").GetString());
            Assert.Equal(archive.IncomingHead, item.GetProperty("incomingHead").GetString());
            Assert.Equal(archive.CandidateRef, item.GetProperty("candidateRef").GetString());
            var row = Assert.Single(item.GetProperty("conflictingRows").EnumerateArray());
            Assert.Equal(expectedTable, row.GetProperty("table").GetString(), ignoreCase: true);
            return archive;
        }

        /// <summary>Verifies the exact conflict alternatives and resolves the fresh preview with its owning lease.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-180 ac-SameCellConflictNeedsReview and
        /// ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
        internal async Task ResolvePhase8ReviewAsync(FederationArchivedConflict archive, string baseline,
            string localHead, string incomingHead, (string Base, string Local, string Incoming) titles, Guid requestId,
            Func<CancellationToken, Task> verifyUnchanged)
        {
            var status = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            Assert.Equal((localHead, false), (status.Head, status.Dirty));
            var path = $"conflicts/{archive.Id:D}";
            using var previewRequest = CommitHttpRequest(HttpMethod.Get, $"{path}/preview?branch=main");
            using var previewResponse = await Client.SendAsync(previewRequest, CommitToken);
            var preview = await RequireCommitSuccessAsync(previewResponse);
            var review = preview.GetProperty("review");
            Assert.Equal((Route.ProjectId, Route.Branch, archive.Id),
                (review.GetProperty("projectId").GetGuid(), review.GetProperty("branch").GetString(), review.GetProperty("reviewId").GetGuid()));
            Assert.Equal(baseline, Assert.Single(review.GetProperty("baseHeads").EnumerateArray()).GetString());
            Assert.Equal((localHead, incomingHead),
                (review.GetProperty("localHead").GetString(), review.GetProperty("incomingHead").GetString()));
            var cell = Assert.Single(review.GetProperty("conflictingCells").EnumerateArray());
            var expectedKey = new Dictionary<string, string>
            {
                ["WorkspaceId"] = Route.ProjectId.ToString("D"),
                ["Kind"] = "fr",
                ["Id"] = "FR-ATLAS-001",
            };
            FederationConflictReviewContract.VerifyWireCell(cell, "Requirements", expectedKey, "Priority",
                new(false, titles.Base), new(false, titles.Local), new(false, titles.Incoming));

            var lease = await RequestLeaseAsync(Route.OwnerSubjectId);
            _editToken = new(lease.OwnerSessionId, lease.Fence);
            using var staleRequest = CommitHttpRequest(HttpMethod.Post, $"{path}/resolve?branch=main");
            staleRequest.Content = JsonContent.Create(new FederationReviewResolveRequest(Guid.NewGuid(),
                baseline, incomingHead, "keep_local"));
            using var staleResponse = await Client.SendAsync(staleRequest, CommitToken);
            Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);
            using var stale = JsonDocument.Parse(await staleResponse.Content.ReadAsStringAsync(CommitToken));
            Assert.Equal("stale_review", stale.RootElement.GetProperty("code").GetString());
            Assert.Equal(status, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);

            var store = Host.Services.GetRequiredService<FederationReviewControlStore>();
            Assert.Null(Assert.Single(await store.ReadReviewsAsync(Route.Scope, archive.Id, CommitToken)).Resolution);
            await verifyUnchanged(CommitToken);
            using var resolution = CommitHttpRequest(HttpMethod.Post, $"{path}/resolve?branch=main");
            resolution.Content = JsonContent.Create(new FederationReviewResolveRequest(requestId, localHead, incomingHead, "keep_local"));
            using var response = await Client.SendAsync(resolution, CommitToken);
            var result = await RequireCommitSuccessAsync(response);
            var commitHash = result.GetProperty("commitHash").GetString();
            var recorded = Assert.IsType<FederationReviewResolutionReceipt>(
                Assert.Single(await store.ReadReviewsAsync(Route.Scope, archive.Id, CommitToken)).Resolution);
            Assert.Equal(new(requestId, localHead, incomingHead, "keep_local", Route.OwnerSubjectId, commitHash!), recorded);
        }

        /// <summary>Reads exact local and independent hub state when an ordinary worker test exceeds its deadline.</summary>
        /// <remarks>2026-12-13: TASK-FEDPH6-001/002, TEST-MCP-226/228. Only safe state and stable codes are logged.
        /// <para>2026-12-20: TASK-FEDPH8-001, FR-MCP-180 ac-SameCellConflictNeedsReview and TEST-MCP-228.
        /// Report disposed host or timed-out readback without masking the failed review observation.</para></remarks>
        private async Task<string> DescribeWorkerAsync(PublicationWorkerDiagnostics diagnostics, Func<string> readHubWork, Task? workerTask = null)
        {
            try
            {
                workerTask ??= Host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
                    .OfType<FederationNodePollingWorker>().SingleOrDefault()?.ExecuteTask;
                using var readback = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
                readback.CancelAfter(TimeSpan.FromSeconds(5));
                await using var database = Route.CreateUntrackedContext();
                await database.Database.OpenConnectionAsync(readback.Token);
                var state = await FederationHistorySql.ReadStateAsync((MySqlConnection)database.Database.GetDbConnection(), readback.Token);
                var observations = Host.Services.GetRequiredService<FederationPublishedObservationStore>();
                var observed = await observations.ReadAsync(Route.Scope, readback.Token);
                var lease = await Leases.ReadAsync(Route.Scope, readback.Token);
                return $"Local head={state.Head}, dirty={state.Dirty}, lease expiry={lease?.ExpiresUtc:O}, observed head={observed?.Head}, {DescribeTask()}";
            }
            catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException or MySqlException)
            {
                return $"Local readback unavailable ({error.GetType().Name}), {DescribeTask()}";
            }

            string DescribeTask()
            {
                var fault = workerTask?.Exception?.GetBaseException();
                var frames = fault is null ? [] : new System.Diagnostics.StackTrace(fault).GetFrames()
                    .Select(frame => frame.GetMethod())
                    .Where(method => method?.DeclaringType?.Namespace?.StartsWith("QBrainAi.", StringComparison.Ordinal) == true)
                    .Take(8)
                    .Select(method => $"{method!.DeclaringType!.Name}.{method.Name}")
                    .ToArray();
                return $"worker state={workerTask?.Status}, failure type={fault?.GetType().Name ?? "none"}, frames={string.Join(", ", frames)}, local outcomes={diagnostics.Read()}, hub={readHubWork()}";
            }
        }

        /// <summary>Previews the exact review, advances the authoritative hub ref and calls the actual resolution endpoint.</summary>
        /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.
        /// 2026-12-18: FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-231 R2. Preserve the REST refusal and compare the installed wrapper.</remarks>
        internal async Task VerifyStalePhase6ReviewAsync(FederationArchivedConflict archive, Func<CancellationToken, Task<string>> advanceHub,
            string? wrapperScript, string bearer)
        {
            var path = $"conflicts/{archive.Id:D}";
            using var previewRequest = CommitHttpRequest(HttpMethod.Get, $"{path}/preview?branch=main");
            using var previewResponse = await Client.SendAsync(previewRequest, CommitToken);
            var preview = await RequireCommitSuccessAsync(previewResponse);
            var reviewed = preview.GetProperty("review");
            Assert.Equal(archive.LocalHead, reviewed.GetProperty("localHead").GetString());
            Assert.Equal(archive.IncomingHead, reviewed.GetProperty("incomingHead").GetString());

            var lease = await RequestLeaseAsync(Route.OwnerSubjectId);
            _editToken = new(lease.OwnerSessionId, lease.Fence);
            var incoming = await advanceHub(CommitToken);
            Assert.NotEqual(archive.IncomingHead, incoming);
            var status = await CommitHistory.StatusAsync(Route, CommitToken);
            Assert.Equal(archive.LocalHead, status.Local.Head);

            using var request = CommitHttpRequest(HttpMethod.Post, $"{path}/resolve?branch=main");
            request.Content = JsonContent.Create(new FederationReviewResolveRequest(Guid.NewGuid(),
                archive.LocalHead, archive.IncomingHead, "keep_local"));
            using var response = await Client.SendAsync(request, CommitToken);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(CommitToken));
            Assert.Equal("stale_review", body.RootElement.GetProperty("code").GetString());
            if (!string.IsNullOrWhiteSpace(wrapperScript))
            {
                var session = new QBrainAi.Client.Models.FederationBranchSession(Route.ProjectId, Route.Branch,
                    lease.OwnerSessionId, lease.Fence);
                var resolution = new QBrainAi.Client.Models.FederationProjectReviewResolution(Guid.NewGuid(),
                    archive.LocalHead, archive.IncomingHead, "keep_local");
                var control = Host.Services.GetRequiredService<FederationNodeControlClient>();
                Assert.Equal(incoming, await control.ReadReviewIncomingHeadAsync(Route, CommitToken));
                await WriteInstalledWrapperMarkerAsync();
                var home = await WriteInstalledWrapperSessionAsync("review-parity", bearer);
                var arguments = JsonSerializer.Serialize(new { session, reviewId = archive.Id, resolution }, JsonSerializerOptions.Web);
                foreach (var layout in InstalledDiagnosticWrapper.SelectLayouts())
                {
                    var source = HistoryParitySource(layout);
                    var typed = CreateHistoryParityClient(bearer, source);
                    var beforeAudit = await ReadHistoryParityAuditAsync();
                    var rejected = await Assert.ThrowsAsync<QBrainAi.Client.McpConflictException>(() =>
                        typed.ResolveProjectReviewAsync(session, archive.Id, resolution, CommitToken));
                    Assert.Equal("stale_review", rejected.ErrorCode);
                    Assert.Equal(409, rejected.StatusCode);
                    Assert.Equal(incoming, await control.ReadReviewIncomingHeadAsync(Route, CommitToken));
                    var typedAudit = await ReadNewHistoryParityAuditAsync(beforeAudit, source, resolution.RequestId, archive.Id);
                    beforeAudit = await ReadHistoryParityAuditAsync();
                    var observed = await RunInstalledWrapperProbeAsync(wrapperScript, home, "-Cache", Path.Combine(home, "cache-" + layout),
                        "-Layout", layout, "-Operation", "Review", "-TypedArguments", arguments);
                    Assert.Equal("error", observed.GetProperty("type").GetString());
                    Assert.Equal(rejected.ErrorCode, observed.GetProperty("code").GetString());
                    Assert.Equal(rejected.StatusCode, observed.GetProperty("httpStatus").GetInt32());
                    Assert.Equal(status.Local, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);
                    Assert.Equal(incoming, await control.ReadReviewIncomingHeadAsync(Route, CommitToken));
                    var wrapperAudit = await ReadNewHistoryParityAuditAsync(beforeAudit, source, resolution.RequestId, archive.Id);
                    Assert.Equal(typedAudit, wrapperAudit);
                    TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
                    {
                        fixture = "R2",
                        layout,
                        agent = wrapperAudit.Agent,
                        actor = wrapperAudit.Actor,
                        reviewId = archive.Id,
                        resolution.RequestId,
                        status = rejected.StatusCode,
                        code = rejected.ErrorCode,
                        localUnchanged = true,
                    }));
                }
            }
            Assert.Equal(status.Local, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);
            var stored = await Host.Services.GetRequiredService<FederationReviewControlStore>()
                .ReadReviewsAsync(Route.Scope, archive.Id, CommitToken);
            Assert.Null(Assert.Single(stored).Resolution);
        }

        /// <summary>Uses the typed signed-in endpoint to authorize an exact authored feature before the worker delivers it.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
        internal async Task RequestPhase8FirstShareAsync(FederationPublicationIntent intent, string bearer)
        {
            var client = new QBrainAi.Client.FederationClient(Client, new QBrainAi.Client.QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = Route.LocalPath,
                BearerToken = bearer,
            });
            var lease = await client.RequestEditLeaseAsync(intent.Scope.ProjectId, intent.Scope.Branch,
                "phase8-feature-share", Guid.NewGuid(), CommitToken);
            var session = lease.ToBranchSession();
            try
            {
                var admission = await client.ShareAuthoredPublicationAsync(session, intent.RequestId, intent.Head, CommitToken);
                Assert.Equal((intent.Scope.ProjectId, intent.Scope.Branch, intent.RequestId, intent.Head),
                    (admission.ProjectId, admission.Branch, admission.RequestId, admission.ExpectedHead));
                var store = Host.Services.GetRequiredService<FederationCommitIntentStore>();
                Assert.Equal(lease.LeaseFence, await store.ReadFirstShareFenceAsync(intent, CommitToken));
            }
            finally
            {
                await client.ReleaseEditLeaseAsync(session, Guid.NewGuid(), CommitToken);
            }
        }

        /// <summary>Waits for an independently persisted acknowledgement of the existing local commit.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart and TEST-MCP-223.</remarks>
        internal Task ObservePhase8PublicationAsync(FederationPublicationIntent intent) =>
            ObservePhase8PublicationAsync(intent, recordFailure: null);

        /// <summary>Reads the exact authored intent and local refs independently of the worker's response.</summary>
        /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
        internal async Task<Phase8PublicationFailure> ReadPhase8PublicationStateAsync(FederationPublicationIntent intent,
            CancellationToken cancellation)
        {
            var branch = Route.ForBranch(intent.Scope.Branch);
            var actual = await CommitHistory.ReadPublicationIntentAsync(branch, intent.RequestId, cancellation);
            Assert.Equal((intent.Scope, intent.RequestId, intent.Head, intent.Actor),
                (actual.Scope, actual.RequestId, actual.Head, actual.Actor));
            var store = Host.Services.GetRequiredService<FederationCommitIntentStore>();
            var acknowledged = await store.IsAcknowledgedAsync(intent, cancellation);
            var local = await CommitHistory.StatusAsync(branch, cancellation);
            var main = await CommitHistory.StatusAsync(Route.ForBranch("main"), cancellation);
            return new(!acknowledged, acknowledged, local.Local.Head, main.Local.Head);
        }

        /// <summary>Reads the pending intent and exact local refs before reporting an observation timeout.</summary>
        /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
        internal async Task ObservePhase8PublicationAsync(FederationPublicationIntent intent,
            Func<Phase8PublicationFailure, CancellationToken, Task>? recordFailure, bool firstShare = false)
        {
            var branchRoute = Route.ForBranch(intent.Scope.Branch);
            Assert.Equal(branchRoute.Scope, intent.Scope);
            Assert.True(Host.Services.GetRequiredService<FederationNodeControlClient>().HasPublicationTransport(Route.ProjectId));
            var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            var store = Host.Services.GetRequiredService<FederationCommitIntentStore>();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                while (!await store.IsAcknowledgedAsync(intent, deadline.Token))
                    await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
            }
            catch (OperationCanceledException) when (!CommitToken.IsCancellationRequested)
            {
                if (recordFailure is not null)
                {
                    using var readback = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
                    readback.CancelAfter(TimeSpan.FromSeconds(10));
                    try
                    {
                        var observed = await CommitHistory.ReadPublicationIntentAsync(branchRoute, intent.RequestId, readback.Token);
                        // 2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.
                        // Ordinary continuation has branch membership and uses the durable intent without a first-share fence.
                        var admitted = !firstShare || await store.ReadFirstShareFenceAsync(intent, readback.Token) is not null;
                        var local = await CommitHistory.StatusAsync(branchRoute, readback.Token);
                        var main = await CommitHistory.StatusAsync(Route.ForBranch("main"), readback.Token);
                        var acknowledged = await store.IsAcknowledgedAsync(intent, readback.Token);
                        var pending = (observed.Scope, observed.RequestId, observed.Head, observed.Actor) ==
                            (intent.Scope, intent.RequestId, intent.Head, intent.Actor) &&
                            admitted && !acknowledged;
                        await recordFailure(new(pending, acknowledged, local.Local.Head, main.Local.Head), readback.Token);
                    }
                    catch (Exception exception)
                    {
                        TestContext.Current.TestOutputHelper?.WriteLine(
                            $"First-share failure readback unavailable for {intent.RequestId:D} ({exception.GetType().Name}).");
                    }
                }
                Assert.Fail($"The worker did not acknowledge the existing Atlas intent. Worker outcomes: {diagnostics.Read()}");
            }
            Assert.Equal(intent.Head, (await CommitHistory.StatusAsync(branchRoute, CommitToken)).Local.Head);
        }

        /// <summary>Verifies the new merge ref and node acknowledgment against the independent hub receipt.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence, TEST-MCP-226.</remarks>
        internal async Task<FederationHubPublicationReceipt> ObservePhase8MergePublicationAsync(
            Func<CancellationToken, Task<FederationHubPublicationReceipt?>> readReceipt)
        {
            var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            var worker = Host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
                .OfType<FederationNodePollingWorker>().SingleOrDefault()?.ExecuteTask;
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            var intents = Host.Services.GetRequiredService<FederationCommitIntentStore>();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            var receiptObserved = false;
            try
            {
                while (true)
                {
                    var receipt = await readReceipt(deadline.Token);
                    if (receipt is not null)
                    {
                        receiptObserved = true;
                        var intent = await CommitHistory.ReadPublicationIntentAsync(Route, receipt.RequestId, deadline.Token);
                        Assert.Equal(receipt.PublishedHead, intent.Head);
                        Assert.True(intent.IncomingIntegration);
                        if (await intents.IsAcknowledgedAsync(intent, deadline.Token))
                        {
                            var state = (await CommitHistory.StatusAsync(Route, deadline.Token)).Local;
                            Assert.Equal(receipt.PublishedHead, state.Head);
                            Assert.False(state.Dirty);
                            return receipt;
                        }
                    }
                    await Task.Delay(100, deadline.Token);
                }
            }
            catch (OperationCanceledException) when (!CommitToken.IsCancellationRequested)
            {
                var evidence = await DescribeWorkerAsync(diagnostics,
                    () => receiptObserved ? "receipt observed" : "no matching receipt", worker);
                throw new InvalidOperationException($"The integration worker did not acknowledge its merge. {evidence}");
            }
        }

        /// <summary>Uses the normal commit endpoint and observes its worker acknowledgement without driving transport from the fixture.</summary>
        /// <remarks>2026-12-11: TASK-FEDPH5-003, TEST-MCP-226/229.
        /// 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Read back the untouched pending intent before reconnect.</remarks>
        internal async Task<string> CommitPhase5CandidateAsync(Guid requestId, Task preparationSeen, Task? droppedReply,
            Func<FederationPublicationIntent, Task>? observeBeforePublication)
        {
            Assert.True(Host.Services.GetRequiredService<FederationNodeControlClient>().HasPublicationTransport(Route.ProjectId));
            var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            var commit = await CommitPhase5CandidateLocallyAsync(requestId);
            var intent = new FederationPublicationIntent(Route.Scope, commit, requestId, Route.OwnerSubjectId);
            var store = Host.Services.GetRequiredService<FederationCommitIntentStore>();

            try
            {
                await preparationSeen.WaitAsync(TimeSpan.FromSeconds(15), CommitToken);
            }
            catch (TimeoutException)
            {
                Assert.Fail($"The worker did not initiate publication after the commit. Worker outcomes: {diagnostics.Read()}");
            }

            if (observeBeforePublication is not null)
            {
                Assert.False(await store.IsAcknowledgedAsync(intent, CommitToken));
                Assert.Equal(commit, (await CommitHistory.StatusAsync(Route, CommitToken)).Local.Head);
                Assert.Contains(intent, await CommitHistory.RecoverPublicationIntentsAsync(Route, CommitToken));
                await observeBeforePublication(intent);
            }

            if (droppedReply is not null)
            {
                try
                {
                    await droppedReply.WaitAsync(TimeSpan.FromSeconds(90), CommitToken);
                }
                catch (TimeoutException)
                {
                    // 2026-12-21: TEST-MCP-232 ac-ReceiptsAndLogsContainNoCredentials.
                    Assert.Fail($"The hub did not confirm acceptance before reply loss. Worker outcomes: {diagnostics.Read()}");
                }
                Assert.False(await store.IsAcknowledgedAsync(intent, CommitToken));
                Assert.Equal(commit, (await CommitHistory.StatusAsync(Route, CommitToken)).Local.Head);
                return commit;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                while (!await store.IsAcknowledgedAsync(intent, deadline.Token))
                    await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
            }
            catch (OperationCanceledException) when (!CommitToken.IsCancellationRequested)
            {
                var pending = (await CommitHistory.RecoverPublicationIntentsAsync(Route, CommitToken)).Count;
                Assert.Fail($"No publication acknowledgement. Pending commits: {pending}. Worker outcomes: {diagnostics.Read()}");
            }
            Assert.Equal(commit, (await CommitHistory.StatusAsync(Route, CommitToken)).Local.Head);
            var edit = new LocalEdit(Route.NodeId, Route.ProjectId, Route.Branch, Route.OwnerSubjectId, "T1", "node candidate");
            Assert.Equal(edit.Title, await ReadTitleAsync(edit));
            return commit;
        }

        /// <summary>Commits an authenticated node edit without waiting on a publication worker.</summary>
        /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The application restart fixture runs its
        /// ordinary publication worker separately from the process that accepts this local edit and commit.</remarks>
        internal async Task<string> CommitPhase5CandidateLocallyAsync(Guid requestId)
        {
            var edit = new LocalEdit(Route.NodeId, Route.ProjectId, Route.Branch, Route.OwnerSubjectId, "T1", "node candidate");
            Assert.Equal(200, await EditAsync(edit));
            var preview = await CommitHistory.PreviewAsync(Route, CommitToken);
            var token = Assert.IsType<FederationBranchEditToken>(_editToken);
            using var request = CommitHttpRequest(HttpMethod.Post, "branches/main/commits");
            request.Content = JsonContent.Create(new FederationLocalCommitRequest(requestId, preview.Head, preview.WorkingSet,
                token.Fence, Route.OwnerSubjectId, "Publish owned node candidate"));
            using var response = await Client.SendAsync(request, CommitToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var payload = await RequireCommitSuccessAsync(response);
            var commit = payload.GetProperty("commitHash").GetString()!;
            Assert.NotEqual(preview.Head, commit);
            return commit;
        }

        /// <summary>Reopens the same durable node stores and lets its ordinary worker recover a lost reply.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, U09, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
        /// TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
        internal async Task RestartPhase8PublisherAsync(Guid requestId, string head, Func<string, Task> observeClosedNode)
        {
            var intent = await CommitHistory.ReadPublicationIntentAsync(Route, requestId, CommitToken);
            Assert.Equal(head, intent.Head);
            var before = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            var historyCount = await CountCommitsAsync();
            var edit = new LocalEdit(Route.NodeId, Route.ProjectId, Route.Branch, Route.OwnerSubjectId, "T1", "node candidate");
            Assert.Equal(edit.Title, await ReadTitleAsync(edit));

            await CloseApplicationAsync();
            await observeClosedNode(head);
            await OpenApplicationAsync();
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            await ObservePhase8PublicationAsync(intent);

            Assert.Equal(before, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);
            Assert.Equal(historyCount, await CountCommitsAsync());
            Assert.Equal(edit.Title, await ReadTitleAsync(edit));

            async Task<long> CountCommitsAsync()
            {
                await using var database = Route.CreateUntrackedContext();
                await database.Database.OpenConnectionAsync(CommitToken);
                await using var command = database.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM dolt_log";
                return Convert.ToInt64(await command.ExecuteScalarAsync(CommitToken), CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Uses the plugin's typed REPL commands to read, resume and cancel the same confirmed native publication.</summary>
        /// <remarks>2026-12-17: FR-MCP-181 ac-PluginRecoveryControls, TR-MCP-FEDERATION-008 and TEST-MCP-229.
        /// The hub fixture independently checks its public head and publication generation after all calls return.
        /// 2026-12-18: Cancel while the native reply is held, then wait for the next poll before verifying the same receipt.
        /// An installed wrapper can drive the same commands using a private, signed-in project fixture.</remarks>
        internal async Task VerifyPublishedOperationAsync(Guid requestId, string publishedHead, string bearer, bool expectPending,
            TaskCompletionSource? releaseOrdinaryReply, Task? polledAfterOrdinaryReply, (string Script, string Layout)? wrapper)
        {
            var before = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            string? home = null;
            if (wrapper.HasValue)
            {
                await WriteInstalledWrapperMarkerAsync();
                home = await WriteInstalledWrapperSessionAsync("publication", bearer);
            }

            var client = new QBrainAi.Client.QBrainAiClient(Client, new QBrainAi.Client.QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = Route.LocalPath,
                BearerToken = bearer,
            });
            var repl = new QBrainAi.Repl.Core.GenericClientPassthrough(client);
            var arguments = new Dictionary<string, object?>
            {
                ["projectId"] = Route.ProjectId.ToString("D"),
                ["branch"] = Route.Branch,
                ["requestId"] = requestId.ToString("D"),
            };
            var status = await InvokeAsync(nameof(QBrainAi.Client.FederationClient.GetAuthoredPublicationStatusAsync));
            Assert.Equal((Route.ProjectId, Route.Branch, requestId, publishedHead, "published"),
                (status.ProjectId, status.Branch, status.RequestId, status.PublishedHead, status.Outcome));
            Assert.NotNull(status.ReceiptId);
            Assert.Null(status.CancellationReceiptId);
            var intent = new FederationPublicationIntent(Route.Scope, publishedHead, requestId, Route.OwnerSubjectId);
            var store = Host.Services.GetRequiredService<FederationCommitIntentStore>();
            var pending = !await store.IsAcknowledgedAsync(intent, CommitToken);
            Assert.Equal(expectPending, pending);
            if (releaseOrdinaryReply is not null)
            {
                var pendingCancellation = await InvokeAsync(nameof(QBrainAi.Client.FederationClient.CancelAuthoredPublicationAsync));
                releaseOrdinaryReply.TrySetResult();
                Assert.NotNull(polledAfterOrdinaryReply);
                await polledAfterOrdinaryReply.WaitAsync(TimeSpan.FromSeconds(90), CommitToken);
                var afterLateReply = await InvokeAsync(nameof(QBrainAi.Client.FederationClient.GetAuthoredPublicationStatusAsync));
                FederationPendingDeliveryContract.AssertCancellation(status, pending, pendingCancellation, afterLateReply);
                Assert.Equal(pendingCancellation, await InvokeAsync(nameof(QBrainAi.Client.FederationClient.CancelAuthoredPublicationAsync)));
                Assert.True(await store.IsAcknowledgedAsync(intent, CommitToken));
                Assert.Equal(before, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);
                RecordWrapperEvidence("held-original-reply", pendingCancellation);
                return;
            }

            Assert.Equal(status, await InvokeAsync(nameof(QBrainAi.Client.FederationClient.ResumeAuthoredPublicationAsync)));
            Assert.True(await store.IsAcknowledgedAsync(intent, CommitToken));

            var cancellation = await InvokeAsync(nameof(QBrainAi.Client.FederationClient.CancelAuthoredPublicationAsync));
            Assert.Equal("no_remaining_work", cancellation.CancellationOutcome);
            Assert.NotNull(cancellation.CancellationReceiptId);
            Assert.Equal(status, cancellation with { CancellationOutcome = null, CancellationReceiptId = null });
            Assert.Equal(cancellation, await InvokeAsync(nameof(QBrainAi.Client.FederationClient.GetAuthoredPublicationStatusAsync)));
            Assert.Equal(cancellation, await InvokeAsync(nameof(QBrainAi.Client.FederationClient.CancelAuthoredPublicationAsync)));
            Assert.Equal(before, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);

            RecordWrapperEvidence("lost-original-reply", cancellation);

            async Task<QBrainAi.Client.Models.FederationAuthoredPublicationStatus> InvokeAsync(string operation)
            {
                if (wrapper is { } installed && home is not null)
                {
                    var result = await RunInstalledWrapperProbeAsync(installed.Script, home, "-Layout", installed.Layout,
                        "-Operation", operation, "-Branch", Route.Branch, "-RequestId", requestId.ToString("D"));
                    return Assert.IsType<QBrainAi.Client.Models.FederationAuthoredPublicationStatus>(
                        result.Deserialize<QBrainAi.Client.Models.FederationAuthoredPublicationStatus>(JsonSerializerOptions.Web));
                }

                return Assert.IsType<QBrainAi.Client.Models.FederationAuthoredPublicationStatus>(
                    await repl.InvokeAsync("federation", operation, arguments, CommitToken));
            }

            void RecordWrapperEvidence(string scenario, QBrainAi.Client.Models.FederationAuthoredPublicationStatus result)
            {
                if (wrapper is { } installed)
                    TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
                    {
                        installed.Layout,
                        scenario,
                        result.ProjectId,
                        result.Branch,
                        result.RequestId,
                        result.PublishedHead,
                        result.ReceiptId,
                        result.CancellationOutcome,
                        result.CancellationReceiptId,
                        LegacyOutboundInvocations,
                    }));
            }
        }

        /// <summary>Checks offline, locally authored, published, and restored observations without dispatching publication.</summary>
        /// <remarks>2026-12-17: FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-223/231.
        /// FR-MCP-188 ac-PluginEffectBoundary and TEST-MCP-236: a published local commit is not an incoming apply.</remarks>
        internal async Task VerifyBranchPublicationStatusAsync()
        {
            var baseline = CommitNative.ReadNativeHeads();
            var epoch = Guid.NewGuid();
            await AssertStatusAsync(expected: null, baseline.Local, baseline.Remote, dirty: false);

            await CommitHistory.ObservePublishedHeadAsync(Route, baseline.Remote, epoch, CommitToken);
            await SaveAsync("Local publication witness");
            await AssertStatusAsync("published", baseline.Local, baseline.Remote, dirty: true);

            var preview = await PreviewAsync();
            Assert.Equal(200, preview.Status);
            var reply = await CommitAsync(FederationCommitContract.RequestId, preview.Head!, preview.WorkingSet!, 4);
            Assert.Equal(new CommitContractReply(201, "committed_locally", "A1"), reply);
            var committed = CommitNative.ReadNativeHeads();
            Assert.NotEqual(baseline.Local, committed.Local);
            Assert.Equal(baseline.Remote, committed.Remote);
            var working = CommitNative.ReadWorkingRoot();
            await AssertStatusAsync("committed_locally", committed.Local, baseline.Remote, dirty: false);

            await CommitHistory.ObservePublishedHeadAsync(Route, committed.Local, epoch, CommitToken);
            await AssertStatusAsync("published", committed.Local, committed.Local, dirty: false);

            await CommitHistory.ObservePublishedHeadAsync(Route, baseline.Remote, Guid.NewGuid(), CommitToken);
            await AssertStatusAsync("committed_locally", committed.Local, baseline.Remote, dirty: false);
            Assert.Equal(committed, CommitNative.ReadNativeHeads());
            Assert.Equal(working, CommitNative.ReadWorkingRoot());

            async Task AssertStatusAsync(string? expected, string local, string published, bool dirty)
            {
                var status = await ReadTransportEditingStatusAsync(Route.OwnerSubjectId);
                Assert.Equal(local, status.GetProperty("localHead").GetString());
                Assert.Equal(published, status.GetProperty("publishedHead").GetString());
                Assert.Equal(dirty, status.GetProperty("dirty").GetBoolean());
                Assert.Equal(expected, status.TryGetProperty("publicationState", out var state) ? state.GetString() : null);
                Assert.False(status.TryGetProperty("syncOutcome", out var receipt) && receipt.ValueKind != JsonValueKind.Null);
                Assert.False(status.TryGetProperty("dataReceivedHead", out var received) && received.ValueKind != JsonValueKind.Null);
                Assert.False(status.TryGetProperty("externalOperationsExecuted", out var operations) &&
                    operations.ValueKind != JsonValueKind.Null);
            }
        }

        /// <summary>Reads both native server endpoints through owner authentication while escalating one unresolved review.</summary>
        /// <remarks>2026-12-17: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
        internal async Task VerifyReviewEscalationAsync()
        {
            var clock = Assert.IsType<LeaseClock>(_commitClock);
            var opened = clock.GetUtcNow();
            var store = Host.Services.GetRequiredService<FederationReviewControlStore>();
            var reviewId = Guid.NewGuid();
            var before = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            await store.RecordAsync(Route.Scope, new FederationArchivedConflict(reviewId, before.Head,
                new('b', 32), new('c', 32), $"review/{reviewId:D}/candidate", new('d', 32)), CommitToken);

            await AssertReviewAsync(899, "needs_review", [0]);
            await AssertReviewAsync(900, "warning", [0, 900]);
            await AssertReviewAsync(86_400, "critical", [0, 900, 86_400]);
            await AssertReviewAsync(89_999, "critical", [0, 900, 86_400]);
            await AssertReviewAsync(90_000, "critical", [0, 900, 86_400, 90_000]);
            Assert.Equal(before, (await CommitHistory.StatusAsync(Route, CommitToken)).Local);

            async Task AssertReviewAsync(int age, string severity, int[] noticeAges)
            {
                clock.Set(opened.AddSeconds(age));
                await store.ObserveProjectAsync(Route, CommitToken);

                var status = await ReadTransportEditingStatusAsync(Route.OwnerSubjectId);
                Assert.Equal(1, status.GetProperty("reviewCount").GetInt32());
                var review = Assert.Single(status.GetProperty("reviews").EnumerateArray());
                Assert.Equal(reviewId, review.GetProperty("reviewId").GetGuid());
                Assert.Equal(age, review.GetProperty("ageSeconds").GetInt32());
                Assert.Equal(severity, review.GetProperty("severity").GetString());

                using var request = CommitHttpRequest(HttpMethod.Get, "conflicts/inbox?branch=main");
                using var response = await Client.SendAsync(request, CommitToken);
                var inbox = await RequireCommitSuccessAsync(response);
                Assert.Equal(Route.ProjectId, inbox.GetProperty("projectId").GetGuid());
                Assert.Equal(Route.Branch, inbox.GetProperty("branch").GetString());
                var notices = inbox.GetProperty("items").EnumerateArray().ToArray();
                Assert.Equal(noticeAges, notices.Select(notice => notice.GetProperty("ageSeconds").GetInt32()));
                Assert.All(notices, notice => Assert.Equal(reviewId, notice.GetProperty("id").GetGuid()));
                Assert.Equal(severity, notices[^1].GetProperty("severity").GetString());
            }
        }

        /// <summary>Establishes the literal fence and persists an independently observed public baseline.</summary>
        internal async Task PrepareCommitAssertionsAsync(LeaseClock leaseClock)
        {
            _commitClock = leaseClock;
            (_commitBase, var remote) = CommitNative.ReadNativeHeads();
            Assert.Equal(_commitBase, remote);
            await CommitHistory.ObservePublishedHeadAsync(Route, remote, CommitToken);
            for (var fence = 2; fence <= 4; fence++)
            {
                leaseClock.Advance();
                var lease = await RequestLeaseAsync(Route.OwnerSubjectId);
                Assert.Equal(fence, lease.Fence);
                _editToken = new FederationBranchEditToken(lease.OwnerSessionId, lease.Fence);
            }
        }

        /// <inheritdoc />
        public async Task SaveAsync(string value)
        {
            using var request = CreateRequest(HttpMethod.Put, "T1", subject: Route.OwnerSubjectId);
            request.Content = JsonContent.Create(new { title = value });
            using var response = await Client.SendAsync(request, CommitToken);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(CommitToken));
            RecordWorkingRoot();
        }

        /// <inheritdoc />
        public async Task PromoteSnapshotAsync(string value)
        {
            await using var project = OpenAuthoredObserver("main");
            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { title = value }));
            var payloadHash = Convert.ToHexString(SHA256.HashData(payload));
            await project.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO PromotedSessionSnapshots (WorkspaceId, OriginNodeId, SourceType, SessionId, `Rows`, PayloadHash, Payload)
                VALUES ({project.CurrentWorkspaceId}, 'LG', 'Codex', 'S1', 1, {payloadHash}, {payload})
                """, CommitToken);
            _promotedFixture = true;
            RecordWorkingRoot();
        }

        /// <inheritdoc />
        public async Task<CommitContractStatus> StatusAsync()
        {
            using var request = CommitHttpRequest(HttpMethod.Get, "status");
            using var response = await Client.SendAsync(request, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            Assert.NotEqual(default, body.GetProperty("observedUtc").GetDateTimeOffset());
            return new(body.GetProperty("branch").GetString()!, LabelHead(body.GetProperty("localHead").GetString()!),
                LabelHead(body.GetProperty("publishedHead").GetString()!), LabelRoot(body.GetProperty("workingSet").GetString()!),
                body.GetProperty("dirty").GetBoolean());
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<CommitContractChange>> DiffAsync(string from, string to)
        {
            using var request = CommitHttpRequest(HttpMethod.Get, $"diff?from={ResolveHead(from)}&to={ResolveRoot(to)}");
            using var response = await Client.SendAsync(request, CommitToken);
            return ReadTitleChanges(await RequireCommitSuccessAsync(response));
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> HistoryAsync()
        {
            using var request = CommitHttpRequest(HttpMethod.Get, "history");
            using var response = await Client.SendAsync(request, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            var hashes = body.GetProperty("commits").EnumerateArray()
                .Select(commit => commit.GetProperty("hash").GetString()!).ToArray();
            var baselineIndex = Array.IndexOf(hashes, _commitBase);
            Assert.True(baselineIndex >= 0);
            return hashes.Take(baselineIndex + 1).Select(LabelHead).ToArray();
        }

        /// <inheritdoc />
        public async Task<CommitContractPreview> PreviewAsync()
        {
            using var request = CommitHttpRequest(HttpMethod.Get, "commit-preview");
            using var response = await Client.SendAsync(request, CommitToken);
            var diagnostic = await response.Content.ReadAsStringAsync(CommitToken);
            using var json = JsonDocument.Parse(diagnostic);
            var body = json.RootElement;
            return response.IsSuccessStatusCode
                ? new((int)response.StatusCode, null, LabelHead(body.GetProperty("head").GetString()!),
                    LabelRoot(body.GetProperty("workingSet").GetString()!), ReadTitleChanges(body), diagnostic)
                : new((int)response.StatusCode, body.GetProperty("code").GetString(), null, null, [], diagnostic);
        }

        /// <inheritdoc />
        public async Task<CommitContractReply> CommitAsync(Guid requestId, string expectedHead, string expectedWorkingSet, long fence)
        {
            using var response = await SendCommitAsync(requestId, expectedHead, expectedWorkingSet, fence);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(CommitToken);
            return response.IsSuccessStatusCode
                ? new((int)response.StatusCode, body.GetProperty("publicationState").GetString()!,
                    LabelHead(body.GetProperty("commitHash").GetString()!))
                : new((int)response.StatusCode, body.GetProperty("code").GetString()!, null);
        }

        /// <inheritdoc />
        public async Task CommitThenLoseReplyAsync(Guid requestId, string expectedHead, string expectedWorkingSet, long fence)
        {
            using var discarded = await SendCommitAsync(requestId, expectedHead, expectedWorkingSet, fence);
            Assert.NotEqual(_commitBase, CommitNative.ReadNativeHeads().Local);
        }

        /// <inheritdoc />
        Task IFederationCommitProbe.RestartAsync() => RestartAsync("LG");

        /// <inheritdoc />
        public Task<string> PollAsync(string desiredHead)
        {
            Assert.Equal("A1", desiredHead);
            var candidate = CommitNative.CreateIncomingCandidate();
            Assert.NotEqual(_commitBase, candidate);
            Assert.IsType<LeaseClock>(_commitClock).Advance();
            return CommitHistory.AssessIncomingAsync(Route, candidate, CommitToken);
        }

        /// <inheritdoc />
        public async Task<CommitContractState> ReadAsync()
        {
            var (local, remote) = CommitNative.ReadNativeHeads();
            await using var connection = new MySqlConnection(CommitNative.ProjectConnection);
            await connection.OpenAsync(CommitToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT DOLT_HASHOF_DB('HEAD') <> DOLT_HASHOF_DB('WORKING') OR DOLT_HASHOF_DB('HEAD') <> DOLT_HASHOF_DB('STAGED')";
            var dirty = Convert.ToBoolean(await command.ExecuteScalarAsync(CommitToken), CultureInfo.InvariantCulture);
            command.CommandText = _promotedFixture
                ? "SELECT Payload FROM PromotedSessionSnapshots WHERE SessionId='S1'"
                : "SELECT Title FROM TodoItems WHERE Id='T1'";
            var value = await command.ExecuteScalarAsync(CommitToken);
            var branchValue = _promotedFixture
                ? JsonSerializer.Deserialize<JsonElement>(Assert.IsType<byte[]>(value)).GetProperty("title").GetString()!
                : Assert.IsType<string>(value);

            command.CommandText = """
                SELECT log.commit_hash, ancestor.parent_hash, log.committer, log.message
                FROM dolt_log AS log
                LEFT JOIN dolt_commit_ancestors AS ancestor
                  ON log.commit_hash = ancestor.commit_hash AND ancestor.parent_index = 0
                """;
            var authored = new List<CommitContractEntry>();
            await using (var entries = await command.ExecuteReaderAsync(CommitToken))
            {
                const string marker = "\n\nMCP-Federation: ";
                while (await entries.ReadAsync(CommitToken))
                {
                    var hash = entries.GetString(0);
                    if (string.Equals(hash, _commitBase, StringComparison.Ordinal))
                        continue;
                    var message = entries.GetString(3);
                    var offset = message.LastIndexOf(marker, StringComparison.Ordinal);
                    if (offset < 0)
                        continue;

                    using var metadata = JsonDocument.Parse(message[(offset + marker.Length)..]);
                    authored.Add(new(LabelHead(hash), LabelHead(entries.GetString(1)),
                        metadata.RootElement.GetProperty("RequestId").GetGuid(), entries.GetString(2)));
                }
            }

            await using var scope = Host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var audit = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters().ToArrayAsync(CommitToken);
            var intents = audit.Where(row => row.SourceType == "FederationCommitIntent" && row.Action == "publication_pending")
                .Select(row =>
                {
                    Assert.Equal(Route.ProjectId.ToString("D"), row.WorkspaceId);
                    Assert.Equal(Route.Branch, row.EntityKey);
                    Assert.Equal(Route.OwnerSubjectId, row.Actor);
                    Assert.Equal(FederationCommitContract.RequestId.ToString("D"), row.RequestId);
                    return LabelHead(Assert.IsType<string>(row.FederationOperationId));
                }).ToArray();
            var diagnostics = audit.SelectMany(row => new[]
            {
                row.CurrentSnapshotJson, row.PreviousSnapshotJson, row.DiffJson, row.MetadataJson,
            }).OfType<string>().ToArray();

            return new(dirty, LabelHead(local), LabelHead(remote), LabelRoot(CommitNative.ReadWorkingRoot()),
                branchValue, authored, intents, diagnostics);
        }

        /// <summary>Submits an exact request and records the native head independently of its wire body.</summary>
        private async Task<HttpResponseMessage> SendCommitAsync(Guid id, string head, string root, long fence)
        {
            using var request = CommitHttpRequest(HttpMethod.Post, "branches/main/commits");
            request.Content = JsonContent.Create(new FederationLocalCommitRequest(
                id, ResolveHead(head), ResolveRoot(root), fence, Route.OwnerSubjectId, "Review fixture draft"));
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CommitToken);
            if (response.IsSuccessStatusCode)
                _committed ??= CommitNative.ReadNativeHeads().Local;

            return response;
        }

        /// <summary>Uses the existing workspace key and bearer claims for the normal product routes.</summary>
        private HttpRequestMessage CommitHttpRequest(HttpMethod method, string route)
        {
            var request = CreateRequest(method, "", subject: Route.OwnerSubjectId);
            request.RequestUri = new Uri($"/qbrainai/federation/projects/{Route.ProjectId:D}/{route}", UriKind.Relative);
            return request;
        }

        /// <summary>Requires success while keeping failure diagnostics available to the test runner.</summary>
        private async Task<JsonElement> RequireCommitSuccessAsync(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync(CommitToken);
            Assert.True(response.IsSuccessStatusCode, body);
            return JsonSerializer.Deserialize<JsonElement>(body);
        }

        /// <summary>Reads the actual TODO row's changed fields from the preview or diff response.</summary>
        private static CommitContractChange[] ReadTitleChanges(JsonElement body) =>
            body.GetProperty("changes").EnumerateArray().Where(item => item.GetProperty("table").GetString() == "TodoItems")
                .Select(item => item.GetProperty("after"))
                .Select(after => new CommitContractChange(after.GetProperty("Id").GetString()!,
                    "title", after.GetProperty("Title").GetString()!)).ToArray();

        /// <summary>Labels a new working root only after readback from a fresh native connection.</summary>
        private void RecordWorkingRoot() =>
            _commitRoots.Add("W" + (_commitRoots.Count + 1).ToString(CultureInfo.InvariantCulture), CommitNative.ReadWorkingRoot());

        private string LabelRoot(string hash) => _commitRoots.FirstOrDefault(entry => entry.Value == hash).Key ?? hash;
        private string ResolveRoot(string label) => _commitRoots.GetValueOrDefault(label, label);
        private string ResolveHead(string label) => label == "C0" ? _commitBase : label;
        private string LabelHead(string hash) => hash == _commitBase ? "C0" : hash == _committed ? "A1" : hash;
    }
}