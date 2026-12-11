using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationPollingContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Binds the approved polling cases to HTTPS, durable subscriptions and distinct native project catalogs.</summary>
    /// <remarks>
    /// 2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-PollReadDoesNotAcknowledge/ac-AckOldGenerationPreservesNewRequest/
    /// ac-MissedNotificationReconciles and FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess, TEST-MCP-227/229.
    /// 2026-12-11: FR-MCP-181 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008, TEST-MCP-229.
    /// Observe the restored generation, epoch and protected ref in the replacement control catalog.
    /// </remarks>
    private sealed class NativePollingProbe(HttpClient client, string token, FederationHubEnrollmentStore store,
        FederationHubRecovery recovery, Phase5ControlDatabaseFixture control, string published, string node, string staging,
        string directory, string baseHead, string firstHead, CancellationToken cancellationToken) : IPollingProbe, IDemandProbe
    {
        private string? _secondHead;
        private HttpClient _client = client;
        private string _published = published;
        private McpDatabaseProviderOptions _activeProvider = control.Provider;
        private string? _backupProject;
        private Func<string, Task<string>>? _restoreProject;
        private Func<McpDatabaseProviderOptions, Task>? _rotateEpoch;
        private Func<McpDatabaseProviderOptions, Task<HttpClient>>? _reopenHub;

        /// <summary>Seeds real subscription records at the selected contract's initial generation and fence.</summary>
        internal async Task PrepareAsync(PollingCase scenario)
        {
            await RunPublicationFixtureSqlAsync(_published, "CALL DOLT_BRANCH('feature/search')", cancellationToken);
            await store.EnrollAsync(Node, new(Guid.NewGuid(), Target.Project, Node, Owner, Other.Branch, FederationProjectRoute.SeedRecoverySchema),
                (_, _, ct) => store.ReadOrInitializeTargetAsync(Target.Project, Other.Branch, baseHead, ct), cancellationToken);
            if (scenario == PollingCase.Restore)
            {
                await SeedGenerationAsync(40, 40, baseHead);
                await CaptureOlderBackupAsync();
                await TransferPublicationFixtureAsync(node, _published, "poll-first", merge: false, directory, cancellationToken);
                await SeedGenerationAsync(90, 90, firstHead);
                return;
            }

            var reconcile = scenario == PollingCase.Reconciliation;
            var generation = reconcile ? 6L : 7L;
            var head = reconcile ? baseHead : firstHead;
            await SeedGenerationAsync(generation, 6, head);

            if (reconcile)
            {
                var preparation = new FederationPublicationRequest(Target.Project, Target.Branch, Guid.NewGuid(),
                    firstHead, baseHead, InitialEpoch);
                await store.PreparePublicationAsync(Node, preparation, new(InitialEpoch, baseHead, generation), cancellationToken);
            }
            await TransferPublicationFixtureAsync(node, _published, "poll-first", merge: false, directory, cancellationToken);
            Assert.Equal(firstHead, await ReadHeadAsync(_published, Target.Branch, cancellationToken));
        }

        /// <summary>Persists the mock contract's initial counters independently from the app's control endpoints.</summary>
        private async Task SeedGenerationAsync(long generation, long reported, string head)
        {
            await using var db = FederationHubControlDbContext.Open(_activeProvider);
            var epoch = Assert.Single(await db.Set<FederationHubEpoch>().ToArrayAsync(cancellationToken));
            epoch.Value = InitialEpoch.ToString("D");
            var branches = await db.Set<FederationHubPublishedBranch>().ToArrayAsync(cancellationToken);
            var main = Assert.Single(branches, row => row.Branch == Target.Branch);
            main.Head = head;
            main.Generation = generation;
            var rows = await db.Set<FederationSyncSubscription>().ToArrayAsync(cancellationToken);
            foreach (var row in rows)
            {
                row.HubEpoch = epoch.Value;
                row.WorkerEpoch = 4;
                row.PublishedHead = row.Branch == Target.Branch ? head : baseHead;
                row.PublishedGeneration = row.Branch == Target.Branch ? generation : 0;
                row.DesiredGeneration = row.PublishedGeneration;
                row.NodeReportedGeneration = row.Branch == Target.Branch ? reported : row.PublishedGeneration;
                row.NodeAcceptedHead = row.Branch == Target.Branch && generation == reported ? head : baseHead;
                row.Outcome = "accepted";
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        /// <summary>Captures the older control state and Dolt backup before the hub advances to generation ninety.</summary>
        private async Task CaptureOlderBackupAsync()
        {
            await control.CaptureAsync(cancellationToken);
            _backupProject = new Uri(Path.Combine(directory, "older-project")).AbsoluteUri;
            var result = await RunPublicationFixtureSqlAsync(_published,
                "CALL DOLT_BACKUP('sync-url', @url)", cancellationToken, _backupProject);
            Assert.Equal(0, Convert.ToInt32(result, CultureInfo.InvariantCulture));
        }

        /// <summary>Polls the HTTP route with a currently issued control grant.</summary>
        public async Task<PollReply> PollAsync(SubscriptionKey key)
        {
            using var response = await SendAsync("poll", JsonContent.Create(
                new FederationSyncPollRequest(key.Project, key.Branch), FederationSyncJsonContext.Default.FederationSyncPollRequest));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = Assert.IsType<FederationSyncPoll>(await response.Content.ReadFromJsonAsync(
                FederationSyncJsonContext.Default.FederationSyncPoll, cancellationToken));
            var work = Assert.Single(body.Subscriptions);
            Assert.Equal((key.Project, key.Branch), (work.ProjectId, work.Branch));
            return new((int)response.StatusCode, work.DesiredGeneration, body.HubEpoch, Label(work.PublishedHead));
        }

        /// <summary>Requests immediate synchronization through the authenticated HTTPS control endpoint.</summary>
        /// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
        public async Task<DemandReply> RequestAsync(Demand command)
        {
            var request = new FederationSyncCommand(command.Key.Project, command.Key.Branch, command.HubEpoch, command.RequestId);
            using var response = await SendCommandAsync("request", request);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var error = Assert.IsType<FederationEnrollmentError>(await response.Content.ReadFromJsonAsync(
                    FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken));
                Assert.Equal((command.RequestId, command.Key.Project, command.Key.Branch),
                    (error.RequestId.GetValueOrDefault(), error.ProjectId.GetValueOrDefault(), error.Branch));
                return new((int)response.StatusCode, error.Code);
            }

            var receipt = Assert.IsType<FederationSyncOperationReceipt>(await response.Content.ReadFromJsonAsync(
                FederationSyncJsonContext.Default.FederationSyncOperationReceipt, cancellationToken));
            Assert.Equal((command.RequestId, command.HubEpoch, "requested"), (receipt.RequestId, receipt.HubEpoch, receipt.Outcome));
            await using var observer = FederationHubControlDbContext.Open(_activeProvider);
            var durable = await observer.Set<FederationSyncOperation>().AsNoTracking()
                .SingleAsync(row => row.ReceiptId == receipt.ReceiptId.ToString("D"), cancellationToken);
            Assert.Equal((request.RequestId.ToString("D"), request.HubEpoch.ToString("D"), receipt.ObservedGeneration, "requested"),
                (durable.RequestId, durable.HubEpoch, durable.Generation, durable.Outcome));
            return new((int)response.StatusCode, null, receipt.ObservedGeneration.GetValueOrDefault(), receipt.ReceiptId);
        }

        /// <summary>Reports the observed generation and its exact native head using the selected worker fence.</summary>
        public async Task<ReportReply> ReportAsync(Report report)
        {
            var request = new FederationSyncCommand(report.Key.Project, report.Key.Branch, report.HubEpoch,
                report.RequestId, report.WorkerEpoch, report.ObservedGeneration, ResolveHead(report.AcceptedHead, baseHead, firstHead), "accepted");
            using var response = await SendCommandAsync("report", request);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var receipt = Assert.IsType<FederationSyncOperationReceipt>(await response.Content.ReadFromJsonAsync(
                    FederationSyncJsonContext.Default.FederationSyncOperationReceipt, cancellationToken));
                Assert.Equal((request.RequestId, request.HubEpoch, request.WorkerEpoch, request.ObservedGeneration, request.AcceptedHead),
                    (receipt.RequestId, receipt.HubEpoch, (long?)receipt.WorkerEpoch, receipt.ObservedGeneration, receipt.AcceptedHead));
                return new((int)response.StatusCode, null, receipt.ReceiptId);
            }

            var failure = Assert.IsType<FederationEnrollmentError>(await response.Content.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken));
            Assert.Equal((request.RequestId, request.ProjectId, request.Branch),
                (failure.RequestId.GetValueOrDefault(), failure.ProjectId.GetValueOrDefault(), failure.Branch));
            return new((int)response.StatusCode, failure.Code);
        }

        /// <summary>Publishes the second native commit at the precise point a generation-seven report was delayed.</summary>
        public async Task AdvanceExpectedAsync(SubscriptionKey key, long generation, string head)
        {
            Assert.Equal((8L, "B1"), (generation, head));
            await TransferPublicationFixtureAsync(_published, staging, "poll-to-staging", merge: false, directory, cancellationToken);
            await RunPublicationFixtureSqlAsync(staging, "UPDATE TodoItems SET Note='poll generation eight' WHERE Id='T1'",
                cancellationToken);
            await RunPublicationFixtureSqlAsync(staging,
                "CALL DOLT_COMMIT('-am','second poll generation','--author','Fixture <fixture@example.invalid>')", cancellationToken);
            _secondHead = await ReadHeadAsync(staging, key.Branch, cancellationToken);
            var request = new FederationPublicationRequest(key.Project, key.Branch, Guid.NewGuid(), _secondHead, firstHead, InitialEpoch);
            await store.PreparePublicationAsync(Node, request, new(InitialEpoch, firstHead, generation - 1), cancellationToken);
            await TransferPublicationFixtureAsync(staging, _published, "poll-from-staging", merge: false, directory, cancellationToken);
            await recovery.ReconcileAsync(key.Project, key.Branch, cancellationToken);
        }

        /// <summary>Reconciles an actual native head already advanced beyond the stale control row.</summary>
        public Task ReconcileAsync(SubscriptionKey key) => recovery.ReconcileAsync(key.Project, key.Branch, cancellationToken);

        /// <summary>Claims a new worker fence before the old worker reports.</summary>
        public async Task StartNextWorkerAsync(SubscriptionKey key)
        {
            var request = new FederationSyncCommand(key.Project, key.Branch, InitialEpoch, Guid.NewGuid());
            using var accepted = await SendCommandAsync("claim", request);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var receipt = Assert.IsType<FederationSyncOperationReceipt>(await accepted.Content.ReadFromJsonAsync(
                FederationSyncJsonContext.Default.FederationSyncOperationReceipt, cancellationToken));
            Assert.Equal(5, receipt.WorkerEpoch);
            using var replay = await SendCommandAsync("claim", request);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync(
                FederationSyncJsonContext.Default.FederationSyncOperationReceipt, cancellationToken));
        }

        /// <summary>Observes the physical refs and persisted rows without using endpoint responses.</summary>
        public async Task<PollState> ReadAsync()
        {
            await using var db = FederationHubControlDbContext.Open(_activeProvider);
            var owners = db.Set<FederationHubMembership>().Where(row => row.NodeId == Node).Select(row => row.Key);
            var rows = await db.Set<FederationSyncSubscription>().AsNoTracking()
                .Where(row => owners.Contains(row.MembershipKey)).OrderBy(row => row.Branch)
                .ToArrayAsync(cancellationToken);
            var snapshots = rows.Select(row => new Subscription(new(Target.Project, Node, row.Branch), Guid.Parse(row.HubEpoch),
                row.WorkerEpoch, row.DesiredGeneration, row.NodeReportedGeneration, Label(row.PublishedHead),
                row.NodeAcceptedHead is null ? "" : Label(row.NodeAcceptedHead))).ToArray();
            var target = Assert.Single(rows, row => row.Branch == Target.Branch);
            var report = await db.Set<FederationSyncOperation>().AsNoTracking()
                .Where(row => row.SubscriptionKey == target.Key && row.HubEpoch == target.HubEpoch &&
                    row.Outcome == "accepted" && row.Generation == target.NodeReportedGeneration)
                .Select(row => row.ReceiptId).SingleOrDefaultAsync(cancellationToken);
            var publicHead = await ReadHeadAsync(_published, Target.Branch, cancellationToken);
            var localHead = await ReadHeadAsync(node, Target.Branch, cancellationToken);
            var commits = await RunPublicationFixtureSqlAsync(_published, "SELECT COUNT(*) FROM dolt_log", cancellationToken);
            return new(snapshots, Label(publicHead), Label(localHead), report is null ? Guid.Empty : Guid.Parse(report),
                Convert.ToInt32(commits, CultureInfo.InvariantCulture));
        }

        /// <summary>Connects the restore case to the offline maintenance entry point and a fresh HTTPS listener.</summary>
        internal void ConfigureRestore(Func<string, Task<string>> restoreProject,
            Func<McpDatabaseProviderOptions, Task> rotateEpoch, Func<McpDatabaseProviderOptions, Task<HttpClient>> reopenHub)
        {
            _restoreProject = restoreProject;
            _rotateEpoch = rotateEpoch;
            _reopenHub = reopenHub;
        }

        /// <summary>Closes ingress, restores both old stores, and invokes the production epoch rotation.</summary>
        public async Task RestoreOlderHubAsync()
        {
            _published = await Assert.IsType<Func<string, Task<string>>>(_restoreProject)(Assert.IsType<string>(_backupProject));
            _activeProvider = await control.RestoreAsync(cancellationToken);
            await Assert.IsType<Func<McpDatabaseProviderOptions, Task>>(_rotateEpoch)(_activeProvider);
        }

        /// <summary>Opens a fresh listener over the restored catalog for the delayed request.</summary>
        public async Task ReopenHubAsync() =>
            _client = await Assert.IsType<Func<McpDatabaseProviderOptions, Task<HttpClient>>>(_reopenHub)(_activeProvider);

        /// <summary>Translates contract fixture names to real native hashes observed from the owned catalogs.</summary>
        private string ResolveHead(string label, string initial, string first) => label switch
        {
            "C0" => initial,
            "A1" => first,
            "B1" when _secondHead is not null => _secondHead,
            _ => throw new InvalidOperationException($"Unknown polling fixture head {label}."),
        };

        /// <summary>Projects only the known fixture commits and preserves any other actual hash.</summary>
        private string Label(string hash) => hash == baseHead ? "C0" : hash == firstHead ? "A1" : hash == _secondHead ? "B1" : hash;

        /// <summary>Submits a claim or report using the typed production protocol.</summary>
        private Task<HttpResponseMessage> SendCommandAsync(string route, FederationSyncCommand request) =>
            SendAsync(route, JsonContent.Create(request, FederationSyncJsonContext.Default.FederationSyncCommand));

        /// <summary>Uses the ordinary authenticated HTTP route without persisting credentials.</summary>
        private async Task<HttpResponseMessage> SendAsync(string route, HttpContent content)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/control/" + route) { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await _client.SendAsync(request, cancellationToken);
        }
    }
}
