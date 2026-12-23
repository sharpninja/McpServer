using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;
using Feature = QBrainAi.Support.Mcp.Tests.Federation.Phase8.FederationThreePeerAcceptanceContract;
using DeliveryTrace = QBrainAi.Support.Mcp.Tests.Federation.Phase8.FirstShareDeliveryTraceContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Publishes a three-writer progression through the guarded hub and receives its public refs.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence and
    /// ac-ConcurrentPublishPreservesBothHistories, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    /// TR-MCP-FEDERATION-005/013 and TEST-MCP-226/234. Admit automatic upload slots for the two worker-authored merges.</remarks>
    private static async Task<(string First, string Last, Phase8PublicationEvidence Proof, (string A, string B, string H) Authored)>
        PublishPhase8ConvergenceAsync(
        FederationBranchEditLeaseStore leases, IServiceScopeFactory control,
        FederationProjectRoute aRoute, FederationProjectRoute bRoute,
        FederationProjectRoute hRoute, MySqlConnection a, MySqlConnection b, MySqlConnection h, DirectoryInfo directory,
        DirectoryInfo seed, string baseline, Contract.ThreeWriterInput input, uint stagingPort, CancellationToken token)
    {
        using var sharedDb = new DoltNativeMigrationProbe(stagingPort);
        using var aUpload = new DoltNativeMigrationProbe(stagingPort);
        await using var shared = new MySqlConnection(sharedDb.ConnectionString);
        await using var firstUpload = new MySqlConnection(aUpload.ConnectionString);
        await shared.OpenAsync(token);
        await firstUpload.OpenAsync(token);
        await RestoreBaselineAsync(shared, seed, hRoute.Branch, baseline, token);
        await RestoreBaselineAsync(firstUpload, seed, aRoute.Branch, baseline, token);

        return await FederationHubIdentityBindingTests.WithPhase8PublicationHubAsync(hRoute.ProjectId, baseline,
            sharedDb.ConnectionString, aUpload.ConnectionString,
            directory, async hub =>
            {
                Assert.Equal(new[] { aRoute.NodeId, bRoute.NodeId, hRoute.NodeId }, hub.Subscriptions.Select(item => item.Node));
                Assert.Equal(new[] { aRoute.OwnerSubjectId, bRoute.OwnerSubjectId, hRoute.OwnerSubjectId },
                    hub.Subscriptions.Select(item => item.Owner));
                var baselineA = directory.CreateSubdirectory("baseline-a");
                var baselineB = directory.CreateSubdirectory("baseline-b");
                var existing = new FederationProjectRoute(bRoute.ProjectId, bRoute.NodeId, bRoute.OwnerSubjectId,
                    directory.CreateSubdirectory("nonempty-existing-b").FullName, bRoute.SchemaVersion, bRoute.Branch,
                    b.ConnectionString, bRoute.CreatorTag);
                var inventory = await MigrationJoinNativePlanningTests.VerifyPhase8ExistingSourceAsync(existing,
                    () => hub.RefuseNonemptyCloneAsync(existing), token);
                var cloneA = await hub.CloneBaselineAsync(aRoute, baselineA);
                var cloneB = await hub.CloneBaselineAsync(bRoute, baselineB);
                await RestoreBaselineAsync(a, baselineA, aRoute.Branch, baseline, token);
                await RestoreBaselineAsync(b, baselineB, bRoute.Branch, baseline, token);
                Assert.Equal(baseline, (await FederationHistorySql.ReadStateAsync(h, token)).Head);
                Assert.Equal("T1.title", input.First.Field);
                Assert.Equal("T1.description", input.Second.Field);
                Assert.Equal("T2.priority", input.Hub.Field);
                var a1 = await CommitPhase8DraftAsync(aRoute, baseline, input.First.Head, hub.PublicationRequest('A'),
                    () => ScalarAsync(a, "UPDATE TodoItems SET Title=@value WHERE Id='T1'", token, ("@value", input.First.Value)),
                    shared, leases, control, token);
                var b1 = await CommitPhase8DraftAsync(bRoute, baseline, input.Second.Head, Guid.NewGuid(),
                    () => ScalarAsync(b, "UPDATE TodoItemListItems SET Value=@value WHERE Id=1", token, ("@value", input.Second.Value)),
                    shared, leases, control, token);
                var h1 = await CommitPhase8DraftAsync(hRoute, baseline, input.Hub.Head, Guid.NewGuid(),
                    () => ScalarAsync(h, "UPDATE TodoItems SET Priority=@value WHERE Id='T2'", token, ("@value", input.Hub.Value)),
                    shared, leases, control, token);
                var authored = (a1, b1, h1);
                var first = await hub.PublishFirstWithWorkerAsync(aRoute, a.ConnectionString, a1);
                var stale = await hub.RejectStaleAsync('B', baseline, b1, a1);
                Assert.Equal(b1, (await FederationHistorySql.ReadStateAsync(b, token)).Head);

                var second = await hub.MergeAndPublishAsync(bRoute, b.ConnectionString, b1, first);
                var last = await hub.MergeAndPublishAsync(hRoute, h.ConnectionString, h1, second);
                var m1 = second.PublishedHead;
                var m2 = last.PublishedHead;

                Assert.Equal(first.PublishedGeneration + 1, second.PublishedGeneration);
                Assert.Equal(second.PublishedGeneration + 1, last.PublishedGeneration);
                var received = await hub.ReceiveConvergenceAsync(last, (aRoute, a.ConnectionString), (bRoute, b.ConnectionString));
                return (m1, m2,
                    new Phase8PublicationEvidence(hRoute.ProjectId, stale, [first, second, last], hub.Subscriptions,
                        [cloneA, cloneB], received, hRoute.CreatorTag, new(inventory.Manifest, inventory.Fingerprint, inventory.Refusal)), authored);
            }, token, automaticMerges: true);
    }

    /// <summary>Observes an ordinary single publisher and its authorized readers on the three native peers.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-SaveDoesNotPublish and ac-VersionCommitTriggersSync,
    /// FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TR-MCP-FEDERATION-002/005 and TEST-MCP-223/226.
    /// 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Reopen the independent readback after Dolt replacement.</remarks>
    internal static async Task<Phase8SinglePublisherEvidence> ObserveSinglePublisherAsync(
        IReadOnlyDictionary<char, uint> ports, char author, bool retainHubDraft, bool reviewConflict = false,
        bool dirtyIncoming = false, bool partition = false, bool firstFeaturePublication = false,
        bool restartWorkerAtReport = false, Func<Task>? restartDoltAtReport = null,
        bool restartApplicationAtReport = false, bool restartGatewayAtReport = false, bool restartIssuerAtReport = false,
        bool restartControlAtReport = false, bool restartAuditAtReport = false,
        bool? interruptFirstShareAfterAcceptance = null, bool? interruptContinuationAfterAcceptance = null, bool supersedeGatewayReport = false)
    {
        const string initialTitle = "Shared baseline";
        const string authoredTitle = "Explicitly published";
        const string hubDraftTitle = "Hub's unpublished draft";
        const string readTitle = "SELECT Title FROM TodoItems WHERE WorkspaceId='atlas' AND Id='T1'";
        var continuationRequest = Guid.NewGuid();
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("qbrain-fed-single-publisher-");
        try
        {
            var project = Guid.NewGuid();
            var controlPath = Path.Combine(directory.FullName, "single-publisher.db");
            await using var services = new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={controlPath};Pooling=False"))
                .AddSingleton<FederationNodePollCadence>()
                .BuildServiceProvider();
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
            var control = services.GetRequiredService<IServiceScopeFactory>();
            var leases = new FederationBranchEditLeaseStore(control, TimeProvider.System, directory.FullName);

            using var aDatabase = new DoltNativeMigrationProbe(ports['A']);
            using var bDatabase = new DoltNativeMigrationProbe(ports['B']);
            using var hDatabase = new DoltNativeMigrationProbe(ports['H']);
            using var publicDatabase = new DoltNativeMigrationProbe(ports['H']);
            using var upload = new DoltNativeMigrationProbe(ports['H']);
            await using var a = new MySqlConnection(aDatabase.ConnectionString);
            await using var b = new MySqlConnection(bDatabase.ConnectionString);
            await using var h = new MySqlConnection(hDatabase.ConnectionString);
            await using var shared = new MySqlConnection(publicDatabase.ConnectionString);
            var peers = new[] { (Label: 'A', Database: a), (Label: 'B', Database: b), (Label: 'H', Database: h) };
            var routes = new Dictionary<char, FederationProjectRoute>();
            var tags = new Dictionary<char, string> { ['A'] = "LG", ['B'] = "PB", ['H'] = "LA" };
            foreach (var (label, database) in peers)
            {
                var name = char.ToLowerInvariant(label);
                routes.Add(label, new(project, "node-" + name, "owner-" + name,
                    directory.CreateSubdirectory("workspace-" + name).FullName, FederationProjectRoute.SeedRecoverySchema,
                    "main", database.ConnectionString, tags[label]));
                await database.OpenAsync(token);
            }
            await shared.OpenAsync(token);

            await using (var schema = routes['H'].CreateUntrackedContext())
                await schema.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(token);
            await ScalarAsync(h, """
                INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                VALUES ('atlas', 'T1', @title, 'Tasks', 'medium', 0, 'standard', 0, 0)
                """, token, ("@title", initialTitle));
            if (partition)
            {
                await using var projectSchema = routes['H'].CreateUntrackedContext();
                await ScalarAsync(h, """
                    INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                    VALUES (@workspace, 'OFFLINE-A', 'Baseline A', 'Tasks', 'medium', 0, 'standard', 0, 1),
                        (@workspace, 'OFFLINE-B', 'Baseline B', 'Tasks', 'medium', 0, 'standard', 0, 2),
                        (@workspace, 'OFFLINE-H', 'Baseline H', 'Tasks', 'medium', 0, 'standard', 0, 3)
                    """, token, ("@workspace", projectSchema.CurrentWorkspaceId));
            }
            if (reviewConflict)
            {
                Assert.Equal('A', author);
                Assert.False(retainHubDraft);
                // Seed the disposable C0 snapshot before any audited project write.
                const string created = "2026-12-20T00:00:00Z";
                await ScalarAsync(h, """
                    INSERT INTO Requirements
                        (WorkspaceId, Kind, Id, Title, Body, Priority, Status, ScopeStartLayerKey, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (@project, 'fr', 'FR-ATLAS-001', 'Fixture priority', 'Shared requirement for federation review.',
                        'medium', 'pending', 'layer-1', @created, @created)
                    """, token, ("@project", project.ToString("D")), ("@created", created));
            }
            var baseline = await CommitWriterAsync(h, "C0", token);
            var seed = directory.CreateSubdirectory("seed");
            await using (var transfer = new FederationDetachedRefTransfer(h, seed, ownsSnapshot: false))
                await transfer.PushAsync(h, "main", token);
            await RestoreBaselineAsync(shared, seed, "main", baseline, token);
            await using (var inspection = new MySqlConnection(upload.ConnectionString))
            {
                await inspection.OpenAsync(token);
                await RestoreBaselineAsync(inspection, seed, "main", baseline, token);
            }

            return await FederationHubIdentityBindingTests.WithPhase8PublicationHubAsync(project, baseline,
                publicDatabase.ConnectionString, upload.ConnectionString,
                directory, async hub =>
                {
                    foreach (var (label, database) in peers.Where(peer => peer.Label != 'H'))
                    {
                        var archive = directory.CreateSubdirectory("baseline-" + label);
                        await hub.CloneBaselineAsync(routes[label], archive);
                        await RestoreBaselineAsync(database, archive, "main", baseline, token);
                    }

                    if (firstFeaturePublication)
                    {
                        var (feature, interruption) = await ObserveFirstFeaturePublicationAsync(hub, routes['A'], a, b, h, shared,
                            leases, control, baseline, token, interruptFirstShareAfterAcceptance is not null);
                        if (interruption is not null)
                            return new Phase8SinglePublisherEvidence(project, routes['A'].NodeId, baseline, feature, [], null,
                                FirstShareInterruption: interruption);

                        var (workflow, continuation) = await ObserveFeatureContinuationAsync(hub, routes, a, b, h, shared,
                            leases, control, baseline, feature, continuationRequest, interruptContinuationAfterAcceptance, token);
                        return new Phase8SinglePublisherEvidence(project, routes['A'].NodeId, baseline, feature, [], null,
                            FeatureWorkflow: workflow, ContinuationInterruption: continuation);
                    }

                    if (partition)
                    {
                        var evidence = await ObservePartitionAsync(hub, routes, a, b, h, baseline, token);
                        return new Phase8SinglePublisherEvidence(project, routes['H'].NodeId, baseline,
                            evidence.HubPublication, [evidence.HubReceive], null, Partition: evidence);
                    }

                    if (reviewConflict)
                    {
                        var reviewed = await ReviewPriorityConflictAsync(hub, routes, a, b, h, shared, leases, control, baseline, token);
                        return new Phase8SinglePublisherEvidence(project, routes['A'].NodeId, baseline,
                            reviewed.FirstPublication, reviewed.Receivers, null, reviewed);
                    }

                    if (dirtyIncoming)
                    {
                        Assert.Equal('A', author);
                        Assert.False(retainHubDraft);
                        var dirty = await ObserveDirtyDraftAsync(hub, routes, a, b, h, shared, leases, control, baseline, token);
                        return new Phase8SinglePublisherEvidence(project, routes['A'].NodeId, baseline,
                            dirty.FirstPublication, [], null, DirtyIncoming: dirty);
                    }

                    FederationHistoryState? hubDraft = null;
                    if (retainHubDraft)
                    {
                        Assert.Equal('A', author);
                        await SaveTitleAsync(h, hubDraftTitle);
                        hubDraft = await FederationHistorySql.ReadStateAsync(h, token);
                        Assert.Equal(baseline, hubDraft.Head);
                        Assert.True(hubDraft.Dirty);
                    }

                    var writer = Assert.Single(peers, peer => peer.Label == author).Database;
                    var writerRoute = routes[author];
                    var receivers = peers.Where(peer => peer.Label != author && (!retainHubDraft || peer.Label != 'H')).ToArray();
                    var head = await CommitPhase8DraftAsync(writerRoute, baseline, author + "1", hub.PublicationRequest(author),
                        async () =>
                        {
                            await FederationLocalExecutionBindingTests.VerifyPhase8DraftRestartAsync(writerRoute,
                                writer.ConnectionString, baseline, () => SaveTitleAsync(writer, authoredTitle));
                            Assert.Equal(authoredTitle, await ScalarAsync(writer, readTitle, token));
                            foreach (var (_, receiver) in receivers)
                            {
                                Assert.Equal(baseline, (await FederationHistorySql.ReadStateAsync(receiver, token)).Head);
                                Assert.Equal(initialTitle, await ScalarAsync(receiver, readTitle, token));
                            }
                        }, shared, leases, control, token);
                    var publication = await hub.PublishFirstWithWorkerAsync(writerRoute, writer.ConnectionString, head);
                    var acknowledged = await hub.ReceiveConvergenceAsync(publication,
                        receivers.Select(peer => (routes[peer.Label], peer.Database.ConnectionString)).ToArray());
                    foreach (var (_, receiver) in receivers)
                        Assert.Equal(authoredTitle, await ScalarAsync(receiver, readTitle, token));
                    if (hubDraft is not null)
                    {
                        Assert.Equal(hubDraft, await FederationHistorySql.ReadStateAsync(h, token));
                        Assert.Equal(hubDraftTitle, await ScalarAsync(h, readTitle, token));
                    }
                    return new Phase8SinglePublisherEvidence(project, writerRoute.NodeId, baseline, publication, acknowledged, hubDraft);
                }, token, primary: author, automaticMerges: dirtyIncoming || partition || firstFeaturePublication,
                retainReviews: reviewConflict, restartWorkerAtReport: restartWorkerAtReport,
                restartApplicationAtReport: restartApplicationAtReport, restartGatewayAtReport: restartGatewayAtReport,
                restartIssuerAtReport: restartIssuerAtReport,
                supersedeGatewayReport: supersedeGatewayReport,
                restartControlAtReport: restartControlAtReport,
                restartAuditAtReport: restartAuditAtReport,
                interruptFirstShareAfterAcceptance: interruptFirstShareAfterAcceptance,
                interruptContinuation: interruptContinuationAfterAcceptance is { } after ? (continuationRequest, after) : null,
                restartDoltAtReport: restartDoltAtReport is null ? null : async () =>
                {
                    await b.CloseAsync();
                    await restartDoltAtReport();
                    await b.OpenAsync(token);
                });
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        Task SaveTitleAsync(MySqlConnection database, string title) =>
            ScalarAsync(database, "UPDATE TodoItems SET Title=@title WHERE WorkspaceId='atlas' AND Id='T1'", token, ("@title", title));
    }

    /// <summary>Publishes the first locally authored feature commit while preserving all main refs.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged,
    /// TR-MCP-FEDERATION-004 and TEST-MCP-225. Starts with only main enrolled on the hub.
    /// 2026-12-21: ac-Phase8FirstFeatureShareThroughWorker. Independently samples each ref when the fixture holds a reply.</remarks>
    private static async Task<(FederationHubPublicationReceipt Publication, Phase8FirstShareEvidence? Interruption)>
        ObserveFirstFeaturePublicationAsync(
            FederationHubIdentityBindingTests.Phase8PublicationHub hub, FederationProjectRoute author,
            MySqlConnection a, MySqlConnection b, MySqlConnection h, MySqlConnection shared,
            FederationBranchEditLeaseStore leases, IServiceScopeFactory control, string baseline, CancellationToken token,
            bool interrupt)
    {
        const string branch = "feature/search";
        const string readFeature = "SELECT hash FROM dolt_branches WHERE name=@feature";
        Assert.Null(await ScalarAsync(shared, readFeature, token, ("@feature", branch)));
        var clock = TimeProvider.System;
        var sanitizer = new SessionLogSanitizer(Microsoft.Extensions.Options.Options.Create(new SessionLogSanitizationOptions()));
        var history = new FederationLocalHistoryService(leases, new FederationCommitIntentStore(control, clock),
            new FederationPublishedObservationStore(control, clock), sanitizer.SanitizeString, () => true, clock);
        var branches = new FederationBranchLifecycleService(leases, new FederationBranchSelection(), history);
        Assert.Equal(baseline, await branches.CreateAsync(author, new(Guid.NewGuid(), "main", baseline, branch), token));

        var feature = author.ForBranch(branch);
        await using var editor = feature.CreateUntrackedContext();
        await editor.Database.OpenConnectionAsync(token);
        var connection = Assert.IsType<MySqlConnection>(editor.Database.GetDbConnection());
        var requestId = hub.PublicationRequest('A');
        var f1 = await CommitPhase8DraftAsync(feature, baseline, "F1", requestId,
            () => ScalarAsync(connection, "UPDATE TodoItems SET Title='Search feature' WHERE Id='T1'", token),
            shared, leases, control, token);
        Assert.Equal(f1, Assert.IsType<string>(await ScalarAsync(a, readFeature, token, ("@feature", branch))));

        try
        {
            await hub.AssertUnsharedFeatureDeniedAsync(feature, requestId, f1);
            Assert.Null(await ScalarAsync(shared, readFeature, token, ("@feature", branch)));
            Assert.Equal(f1, await ScalarAsync(a, readFeature, token, ("@feature", branch)));
            TestContext.Current.TestOutputHelper?.WriteLine(
                "Unshared feature refused with no prepared publication or public ref. Local F1 is intact.");
            if (interrupt)
            {
                var (receipt, observed) = await hub.PublishFirstWithInterruptionAsync(feature, a.ConnectionString, f1, ReadRefsAsync);
                return (receipt, new(requestId, f1, observed));
            }

            var publication = await hub.PublishFirstWithWorkerAsync(feature, a.ConnectionString, f1, firstShare: true);
            Assert.Equal(f1, Assert.IsType<string>(await ScalarAsync(shared, readFeature, token, ("@feature", branch))));
            return (publication, null);
        }
        finally
        {
            foreach (var peer in new[] { a, b, h, shared })
                Assert.Equal(baseline, (await FederationHistorySql.ReadStateAsync(peer, token)).Head);
        }

        async Task<Feature.FirstFeatureShareReadback> ReadRefsAsync(FederationHubPublicationReceipt? receipt, int receiptCount)
        {
            var local = Assert.IsType<string>(await ScalarAsync(a, readFeature, token, ("@feature", branch)));
            var published = (string?)await ScalarAsync(shared, readFeature, token, ("@feature", branch));
            var heads = new List<string>();
            foreach (var peer in new[] { a, b, h, shared })
                heads.Add((await FederationHistorySql.ReadStateAsync(peer, token)).Head);
            return new(local, published, heads.ToArray(), receipt?.RequestId, receipt?.ReceiptId, receiptCount);
        }
    }

    /// <summary>Continues the public feature from a second peer and deliberately incorporates it through the authorized merge.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001 U08, FR-MCP-177, TR-MCP-FEDERATION-004,
    /// TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge. Reuses the mock-validated workflow readbacks.</remarks>
    private static async Task<(Feature.FeatureWorkflowReadback Workflow, Phase8ContinuationEvidence? Interruption)>
        ObserveFeatureContinuationAsync(
        FederationHubIdentityBindingTests.Phase8PublicationHub hub, IReadOnlyDictionary<char, FederationProjectRoute> routes,
        MySqlConnection a, MySqlConnection b, MySqlConnection h, MySqlConnection shared,
        FederationBranchEditLeaseStore leases, IServiceScopeFactory control, string baseline,
        FederationHubPublicationReceipt first, Guid secondRequest, bool? interruptAfterAcceptance, CancellationToken token)
    {
        const string branch = "feature/search";
        var bFeature = routes['B'].ForBranch(branch);
        var hFeature = routes['H'].ForBranch(branch);
        var clock = TimeProvider.System;
        var sanitize = new SessionLogSanitizer(Microsoft.Extensions.Options.Options.Create(new SessionLogSanitizationOptions()));
        var history = new FederationLocalHistoryService(leases, new FederationCommitIntentStore(control, clock),
            new FederationPublishedObservationStore(control, clock), sanitize.SanitizeString, () => true, clock);
        var branches = new FederationBranchLifecycleService(leases, new FederationBranchSelection(), history);
        foreach (var peer in new[] { routes['B'], routes['H'] })
        {
            Assert.Equal(baseline, await branches.CreateAsync(peer, new(Guid.NewGuid(), "main", baseline, branch), token));
            await hub.SubscribeFeatureAsync(peer.ForBranch(branch));
        }

        await hub.ReceiveConvergenceAsync(first, (bFeature, b.ConnectionString));
        var selection = await FederationLocalExecutionBindingTests.SelectPhase8FeatureAsync(routes['B'], b.ConnectionString, branch);
        Assert.Equal(first.PublishedHead, selection.Head);
        await using var bContext = bFeature.CreateUntrackedContext();
        await bContext.Database.OpenConnectionAsync(token);
        var featureConnection = Assert.IsType<MySqlConnection>(bContext.Database.GetDbConnection());
        await using var sharedFeature = new MySqlConnection(new MySqlConnectionStringBuilder(shared.ConnectionString)
        {
            Database = shared.Database + "/" + branch,
        }.ConnectionString);
        await sharedFeature.OpenAsync(token);

        var f2 = await CommitPhase8DraftAsync(bFeature, selection.Head, "F2", secondRequest,
            () => ScalarAsync(featureConnection, "UPDATE TodoItems SET Priority='high' WHERE WorkspaceId='atlas' AND Id='T1'", token),
            sharedFeature, leases, control, token);
        // 2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.
        Phase8ContinuationEvidence? interruption = null;
        FederationHubPublicationReceipt second;
        if (interruptAfterAcceptance.HasValue)
        {
            var observed = await hub.PublishInterruptedContinuationAsync(bFeature, b.ConnectionString, secondRequest, f2,
                first.PublishedHead, first.PublishedGeneration + 1, ReadContinuationMainHeadsAsync);
            second = observed.Receipt;
            interruption = new(secondRequest, first.PublishedHead, f2, observed.Interrupted, observed.Recovered);
        }
        else
        {
            second = await hub.PublishContinuationAsync(bFeature, b.ConnectionString, secondRequest, f2,
                first.PublishedHead, first.PublishedGeneration + 1, (baseline, ReadContinuationMainHeadsAsync));
        }

        async Task<string[]> ReadContinuationMainHeadsAsync(CancellationToken cancellation)
        {
            var heads = new List<string>();
            foreach (var peer in new[] { a, b, h, shared })
                heads.Add((await FederationHistorySql.ReadStateAsync(peer, cancellation)).Head);
            return heads.ToArray();
        }
        await hub.ReceiveConvergenceAsync(second, (hFeature, h.ConnectionString));
        var reviewedHead = Assert.IsType<string>(await ScalarAsync(h,
            "SELECT hash FROM dolt_branches WHERE name=@feature", token, ("@feature", branch)));
        var peerConnections = new[] { a, b, h };
        var before = await ReadMainHeadsAsync();
        var publicBefore = (await FederationHistorySql.ReadStateAsync(shared, token)).Head;
        Assert.All(before, head => Assert.Equal(baseline, head));
        Assert.Equal(baseline, publicBefore);

        var merged = await FederationLocalExecutionBindingTests.MergePhase8FeatureAsync(routes['H'], h.ConnectionString,
            branch, baseline, first.PublishedHead, reviewedHead, async () =>
            {
                Assert.Equal(before, await ReadMainHeadsAsync());
                Assert.Equal(publicBefore, (await FederationHistorySql.ReadStateAsync(shared, token)).Head);
                await hub.AssertPublicHeadAsync(branch, f2);
            });
        var mergeReceipt = await hub.PublishContinuationAsync(routes['H'], h.ConnectionString, merged.Request, merged.Head,
            baseline, nextGeneration: 1);
        await hub.ReceiveConvergenceAsync(mergeReceipt, (routes['A'], a.ConnectionString), (routes['B'], b.ConnectionString));
        var parents = Assert.IsType<string>(await ScalarAsync(h,
            "SELECT GROUP_CONCAT(parent_hash ORDER BY parent_index) FROM dolt_commit_ancestors WHERE commit_hash=@head",
            token, ("@head", merged.Head))).Split(',');
        var ancestor = Assert.IsType<string>(await ScalarAsync(h,
            "SELECT commit_hash FROM dolt_log WHERE commit_hash=@head", token, ("@head", first.PublishedHead)));
        var after = await ReadMainHeadsAsync();
        var publicAfter = (await FederationHistorySql.ReadStateAsync(shared, token)).Head;
        var names = new[] { "FED-ATLAS-A", "FED-ATLAS-B", "FED-ATLAS-H" };
        var peerReadbacks = names.Select((name, index) => new Feature.FeaturePeerReadback(name, before[index], after[index])).ToArray();
        return (new(baseline, first.PublishedHead, f2, merged.Head, first.PublishedHead, second.PublishedHead, publicBefore,
            publicAfter, parents, [ancestor], peerReadbacks, selection.EditBranch, selection.OtherBranch,
            reviewedHead, selection.Head, merged.RefusalStatus, merged.RefusalCode), interruption);

        async Task<string[]> ReadMainHeadsAsync()
        {
            var heads = new string[peerConnections.Length];
            for (var index = 0; index < peerConnections.Length; index++)
                heads[index] = (await FederationHistorySql.ReadStateAsync(peerConnections[index], token)).Head;
            return heads;
        }
    }

    /// <summary>Publishes different priorities for one requirement, retains the conflict, and verifies the reviewed convergence.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-180 ac-SameCellConflictNeedsReview and
    /// ac-StaleReviewRejected, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    private static async Task<Phase8ConflictEvidence> ReviewPriorityConflictAsync(
        FederationHubIdentityBindingTests.Phase8PublicationHub hub, Dictionary<char, FederationProjectRoute> routes,
        MySqlConnection a, MySqlConnection b, MySqlConnection h, MySqlConnection shared,
        FederationBranchEditLeaseStore leases, IServiceScopeFactory control, string baseline, CancellationToken token)
    {
        const string predicate = " WHERE WorkspaceId=@project AND Kind='fr' AND Id='FR-ATLAS-001'";
        var project = routes['A'].ProjectId.ToString("D");
        Task EditAsync(MySqlConnection connection, string priority) =>
            ScalarAsync(connection, "UPDATE Requirements SET Priority=@priority" + predicate, token,
                ("@project", project), ("@priority", priority));

        var a1 = await CommitPhase8DraftAsync(routes['A'], baseline, "A1", hub.PublicationRequest('A'),
            () => EditAsync(a, "high"), shared, leases, control, token);
        var b1 = await CommitPhase8DraftAsync(routes['B'], baseline, "B1", Guid.NewGuid(),
            () => EditAsync(b, "low"), shared, leases, control, token);
        var first = await hub.PublishFirstWithWorkerAsync(routes['A'], a.ConnectionString, a1);
        await hub.ReceiveConvergenceAsync(first, (routes['H'], h.ConnectionString));
        Assert.Equal(a1, (await FederationHistorySql.ReadStateAsync(h, token)).Head);
        var reviewed = await hub.ReviewAndPublishAsync(routes['B'], b.ConnectionString, b1, first, ("medium", "low", "high"));
        var m1 = reviewed.Publication.PublishedHead;
        var labels = new Dictionary<string, string>(StringComparer.Ordinal) { [a1] = "A1", [b1] = "B1" };
        var parents = (await ReadParentsAsync(b, m1, labels, token)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "A1", "B1" }, parents);
        var receivers = await hub.ReceiveConvergenceAsync(reviewed.Publication,
            (routes['A'], a.ConnectionString), (routes['H'], h.ConnectionString));
        foreach (var peer in new[] { a, b, h })
        {
            Assert.Equal(m1, (await FederationHistorySql.ReadStateAsync(peer, token)).Head);
            Assert.Equal("low", await ScalarAsync(peer, "SELECT Priority FROM Requirements" + predicate, token, ("@project", project)));
        }

        return new(a1, b1, first, reviewed.ReviewId, reviewed.ArchiveReceiptId, reviewed.Publication, parents, receivers);
    }

    /// <summary>Records both authored heads, the retained conflict and the actual reviewed merge.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-180 and TEST-MCP-228.</remarks>
    internal sealed record Phase8ConflictEvidence(string FirstHead, string LocalHead, FederationHubPublicationReceipt FirstPublication,
        Guid ReviewId, Guid ArchiveReceiptId, FederationHubPublicationReceipt ReviewedPublication, string[] Parents,
        FederationHubIdentityBindingTests.Phase8ReceivedGeneration[] Receivers);

    /// <summary>Shows that a real incoming fetch preserves the draft until the owner explicitly commits it.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    private static async Task<Phase8DirtyEvidence> ObserveDirtyDraftAsync(
        FederationHubIdentityBindingTests.Phase8PublicationHub hub, Dictionary<char, FederationProjectRoute> routes,
        MySqlConnection a, MySqlConnection b, MySqlConnection h, MySqlConnection shared,
        FederationBranchEditLeaseStore leases, IServiceScopeFactory control, string baseline, CancellationToken token)
    {
        await ScalarAsync(b, "UPDATE TodoItems SET Priority='high' WHERE Id='T1'", token);
        var original = await FederationHistorySql.ReadStateAsync(b, token);
        Assert.Equal((baseline, true), (original.Head, original.Dirty));
        var a1 = await CommitPhase8DraftAsync(routes['A'], baseline, "A1", hub.PublicationRequest('A'),
            () => ScalarAsync(a, "UPDATE TodoItems SET Title='Incoming title' WHERE Id='T1'", token), shared, leases, control, token);
        var first = await hub.PublishFirstWithWorkerAsync(routes['A'], a.ConnectionString, a1);
        Assert.Equal(original, await FederationHistorySql.ReadStateAsync(b, token));
        var merged = await hub.CommitAndMergeWaitingDraftAsync(routes['B'], b.ConnectionString, first);
        var head = merged.Publication.PublishedHead;
        var labels = new Dictionary<string, string>(StringComparer.Ordinal) { [a1] = "A1", [merged.DraftCommit] = "B1" };
        Assert.Equal(new[] { "A1", "B1" }, (await ReadParentsAsync(b, head, labels, token)).Order(StringComparer.Ordinal));
        await hub.ReceiveConvergenceAsync(merged.Publication, (routes['A'], a.ConnectionString), (routes['H'], h.ConnectionString));
        foreach (var peer in new[] { a, b, h })
        {
            Assert.Equal(head, (await FederationHistorySql.ReadStateAsync(peer, token)).Head);
            Assert.Equal("Incoming title", await ScalarAsync(peer, "SELECT Title FROM TodoItems WHERE Id='T1'", token));
            Assert.Equal("high", await ScalarAsync(peer, "SELECT Priority FROM TodoItems WHERE Id='T1'", token));
        }
        return new(original, a1, merged.DraftCommit, first, merged.Publication);
    }

    /// <summary>Records the retained draft and its explicitly created and merged subsequent heads.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-181 ac-DirtyBranchDefersApply and TEST-MCP-229.</remarks>
    internal sealed record Phase8DirtyEvidence(FederationHistoryState Retained, string IncomingHead, string ExplicitCommit,
        FederationHubPublicationReceipt FirstPublication, FederationHubPublicationReceipt MergePublication);

    /// <summary>Verifies ordinary local commits during the simultaneous partition and the ordered automatic recovery.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174/175/178/179/181/185 and TEST-MCP-222/223/226/227/229/233.
    /// The network restores A before B while H keeps its local gateway throughout.</remarks>
    private static async Task<Phase8PartitionEvidence> ObservePartitionAsync(
        FederationHubIdentityBindingTests.Phase8PublicationHub hub,
        IReadOnlyDictionary<char, FederationProjectRoute> routes, MySqlConnection a, MySqlConnection b,
        MySqlConnection h, string baseline, CancellationToken token)
    {
        await using var aLink = hub.DisconnectPeer();
        await using var bLink = hub.DisconnectPeer();
        using var disconnectCheck = CancellationTokenSource.CreateLinkedTokenSource(token);
        disconnectCheck.CancelAfter(TimeSpan.FromSeconds(30));

        return await hub.WithPartitionPeerAsync(routes['A'], a.ConnectionString, aLink, aPeer =>
            hub.WithPartitionPeerAsync(routes['B'], b.ConnectionString, bLink, async bPeer =>
            {
                await Task.WhenAll(aLink.WaitForRefusalAsync(disconnectCheck.Token), bLink.WaitForRefusalAsync(disconnectCheck.Token));
                var a1 = await aPeer.Commit("OFFLINE-A", "Applied on A", baseline, Guid.NewGuid());
                var b1 = await bPeer.Commit("OFFLINE-B", "Applied on B", baseline, Guid.NewGuid());
                await aPeer.VerifyPending(a1);
                await bPeer.VerifyPending(b1);
                await hub.AssertPublicHeadAsync(routes['H'].Branch, baseline);

                var h1 = await hub.WithPartitionPeerAsync(routes['H'], h.ConnectionString, null, async hPeer =>
                {
                    var intent = await hPeer.Commit("OFFLINE-H", "Applied on H", baseline, hub.PublicationRequest('H'));
                    await hPeer.WaitForPublication(intent);
                    return await hub.ReadFirstPublicationAsync(routes['H'], intent);
                });
                await aPeer.VerifyPending(a1);
                await bPeer.VerifyPending(b1);

                var m1 = await hub.RestorePeerAsync(routes['A'], a1.Head, h1, aLink, aPeer);
                await bPeer.VerifyPending(b1);
                var m2 = await hub.RestorePeerAsync(routes['B'], b1.Head, m1, bLink, bPeer);
                var hReceipt = Assert.Single(await hub.ReceiveConvergenceAsync(m2, (routes['H'], h.ConnectionString)));
                var aReceipt = await hub.WaitForAcknowledgmentAsync(routes['A'], m2);
                var labels = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [a1.Head] = "A1",
                    [b1.Head] = "B1",
                    [h1.PublishedHead] = "H1",
                    [m1.PublishedHead] = "M1",
                };
                var firstParents = await ReadParentsAsync(a, m1.PublishedHead, labels, token);
                var secondParents = await ReadParentsAsync(b, m2.PublishedHead, labels, token);
                Assert.Equal(new[] { "A1", "H1" }, firstParents.Order(StringComparer.Ordinal));
                Assert.Equal(new[] { "B1", "M1" }, secondParents.Order(StringComparer.Ordinal));

                foreach (var connection in new[] { a, b, h })
                {
                    Assert.Equal(m2.PublishedHead, (await FederationHistorySql.ReadStateAsync(connection, token)).Head);
                    await using var database = routes['H'].CreateUntrackedContext();
                    var rows = await ScalarAsync(connection,
                        "SELECT GROUP_CONCAT(Title ORDER BY Id) FROM TodoItems WHERE WorkspaceId=@workspace AND Id IN ('OFFLINE-A', 'OFFLINE-B', 'OFFLINE-H')",
                        token, ("@workspace", database.CurrentWorkspaceId));
                    Assert.Equal("Applied on A,Applied on B,Applied on H", rows);
                }

                return new Phase8PartitionEvidence(a1.Head, b1.Head, h1, m1, m2, aReceipt, hReceipt);
            }));
    }

    /// <summary>Records native authored heads, ordered hub publications, and live receiving-worker acknowledgments.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174/178/179, TEST-MCP-222/226/227.</remarks>
    internal sealed record Phase8PartitionEvidence(string A1, string B1, FederationHubPublicationReceipt HubPublication,
        FederationHubPublicationReceipt FirstMerge, FederationHubPublicationReceipt SecondMerge,
        FederationHubIdentityBindingTests.Phase8ReceivedGeneration PeerAReceive,
        FederationHubIdentityBindingTests.Phase8ReceivedGeneration HubReceive);

    /// <summary>Records the ordinary publisher, clean receivers, and any unchanged hub draft.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 and FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TEST-MCP-223/226.</remarks>
    internal sealed record Phase8SinglePublisherEvidence(Guid Project, string Publisher, string Baseline,
        FederationHubPublicationReceipt Publication, FederationHubIdentityBindingTests.Phase8ReceivedGeneration[] Receivers,
        FederationHistoryState? RetainedHubDraft, Phase8ConflictEvidence? ReviewedConflict = null,
        Phase8DirtyEvidence? DirtyIncoming = null, Phase8PartitionEvidence? Partition = null,
        Feature.FeatureWorkflowReadback? FeatureWorkflow = null, Phase8FirstShareEvidence? FirstShareInterruption = null,
        Phase8ContinuationEvidence? ContinuationInterruption = null);

    /// <summary>Pairs the exact B publication with independently observed interrupted and recovered state.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    internal sealed record Phase8ContinuationEvidence(Guid Request, string PreviousFeature, string Candidate,
        DeliveryTrace.ContinuationRecoveryState Interrupted, DeliveryTrace.ContinuationRecoveryState Recovered);

    /// <summary>Pairs the fixture-authored request and F1 with observations from the native worker and hub.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal sealed record Phase8FirstShareEvidence(Guid AuthoredRequest, string AuthoredHead,
        Feature.FirstFeatureShareInterruptionReadback Readback);

    /// <summary>Distinguishes a durable local draft, a reviewed commit and the unchanged public branch.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-SaveDoesNotPublish and ac-VersionCommitTriggersSync,
    /// FR-MCP-189, TR-MCP-FEDERATION-002/016 and TEST-MCP-223/237. The caller drives the later publication.</remarks>
    private static async Task<string> CommitPhase8DraftAsync(FederationProjectRoute route, string baseline,
        string message, Guid requestId, Func<Task> saveDraft, MySqlConnection shared, FederationBranchEditLeaseStore leases,
        IServiceScopeFactory control, CancellationToken token)
    {
        var clock = TimeProvider.System;
        var sanitizer = new SessionLogSanitizer(Microsoft.Extensions.Options.Options.Create(new SessionLogSanitizationOptions()));
        var history = new FederationLocalHistoryService(leases, new FederationCommitIntentStore(control, clock),
            new FederationPublishedObservationStore(control, clock), sanitizer.SanitizeString, () => true, clock);
        await using var context = route.CreateUntrackedContext();
        var lease = await leases.RequestOwnedAsync(context, route.OwnerSubjectId, route.OwnerSubjectId, TimeSpan.FromMinutes(2), token);
        var edit = new FederationBranchEditToken(route.OwnerSubjectId, lease.Fence) { SubjectId = route.OwnerSubjectId };
        try
        {
            await using var scope = control.CreateAsyncScope();
            var durable = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var pending = durable.DataAuditLogs.AsNoTracking().IgnoreQueryFilters().Where(row =>
                row.SourceType == "FederationCommitIntent" && row.WorkspaceId == route.ProjectId.ToString("D") &&
                row.EntityKey == route.Branch && row.CorrelationId == route.NodeId);
            var cadence = scope.ServiceProvider.GetRequiredService<FederationNodePollCadence>();

            await saveDraft();
            var draft = (await history.StatusAsync(route, token)).Local;
            Assert.Equal(baseline, draft.Head);
            Assert.True(draft.Dirty);
            Assert.False(await pending.AnyAsync(token));
            Assert.False(await cadence.WaitAsync(TimeSpan.FromMilliseconds(30), token));
            Assert.Equal(baseline, (await FederationHistorySql.ReadStateAsync(shared, token)).Head);

            var preview = await history.PreviewAsync(route, token);
            Assert.Equal((draft.Head, draft.WorkingSet), (preview.Head, preview.WorkingSet));
            var commit = await history.CommitAsync(route, edit, route.OwnerSubjectId,
                new(requestId, preview.Head, preview.WorkingSet, lease.Fence, route.OwnerSubjectId, message), token);
            Assert.False(commit.AlreadyApplied);
            Assert.True(await cadence.WaitAsync(TimeSpan.FromSeconds(3), token));
            var row = await pending.SingleAsync(token);
            Assert.Equal((requestId.ToString("D"), commit.CommitHash, "publication_pending"),
                (row.RequestId, row.FederationOperationId, row.Action));
            var intent = Assert.Single(await history.RecoverPublicationIntentsAsync(route, token));
            Assert.Equal((requestId, commit.CommitHash), (intent.RequestId, intent.Head));
            Assert.Equal(baseline, (await FederationHistorySql.ReadStateAsync(shared, token)).Head);
            return commit.CommitHash;
        }
        finally
        {
            await leases.ReleaseOwnedAsync(route.Scope, edit, Guid.NewGuid(), CancellationToken.None);
        }
    }

    /// <summary>Retains the Atlas project, refused stale request and each qualifying native receipt in order.</summary>
    internal sealed record Phase8PublicationEvidence(Guid Project, Guid RefusedRequest, FederationHubPublicationReceipt[] Receipts,
        IReadOnlyList<FederationHubIdentityBindingTests.Phase8Subscription> Subscriptions,
        IReadOnlyList<FederationHubIdentityBindingTests.Phase8ClonedBaseline> Clones,
        IReadOnlyList<FederationHubIdentityBindingTests.Phase8ReceivedGeneration> Receivers, string? HubTag,
        Phase8ExistingSource ExistingSource);

    /// <summary>Records the verified migration inventory and unchanged legacy database after clone refusal.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-176/187 and TEST-MCP-224/235.</remarks>
    internal sealed record Phase8ExistingSource(string Manifest, string Fingerprint, string Refusal);
}
