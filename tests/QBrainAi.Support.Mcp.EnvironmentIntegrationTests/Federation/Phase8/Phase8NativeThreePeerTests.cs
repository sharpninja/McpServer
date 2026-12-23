using System.Text.Json;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;
using Merge = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase8.FederationThreePeerAcceptanceContract;
using DeliveryTrace = QBrainAi.Support.Mcp.Tests.Federation.Phase8.FirstShareDeliveryTraceContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Exercises ordinary node and hub publishers on three isolated Dolt processes.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175/178, TEST-MCP-223/226.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8OrdinaryPublisherTests(ITestOutputHelper output)
{
    /// <summary>Verifies a single ordinary publisher and the expected clean or dirty peer boundaries.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-SaveDoesNotPublish and ac-VersionCommitTriggersSync,
    /// FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TR-MCP-FEDERATION-002/005 and TEST-MCP-223/226.</remarks>
    [Fact]
    public async Task NodeAndHubPublishThroughOrdinaryWorkers()
    {
        var proof = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            var node = await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A', retainHubDraft: false);
            var hub = await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'H', retainHubDraft: false);
            var dirty = await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A', retainHubDraft: true);
            return new[] { node, hub, dirty };
        }, output);
        Assert.Equal(new[] { "node-b", "node-h" }, proof[0].Receivers.Select(receiver => receiver.Node));
        Assert.Equal(new[] { "node-a", "node-b" }, proof[1].Receivers.Select(receiver => receiver.Node));
        Assert.Equal("node-b", Assert.Single(proof[2].Receivers).Node);
        Assert.NotNull(proof[2].RetainedHubDraft);
        output.WriteLine(JsonSerializer.Serialize(proof));
    }

}

/// <summary>Exercises dirty deferral on the same Atlas fixture with an explicit disposition of the retained work.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008,
/// TEST-MCP-229 ac-Phase8DirtyReceiverPublishesAfterExplicitCommit.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8DirtyDraftTests(ITestOutputHelper output)
{
    /// <summary>Checks that incoming work waits and the owner's retained change survives the eventual merge.</summary>
    [Fact]
    public async Task DeferredDraftRequiresExplicitCommitBeforeMerging()
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            var observed = await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(
                ports, author: 'A', retainHubDraft: false, dirtyIncoming: true);
            return Assert.IsType<FederationIncomingOwnerApplyTests.Phase8DirtyEvidence>(observed.DirtyIncoming);
        }, output);
        Assert.True(result.Retained.Dirty);
        Assert.NotEqual(result.IncomingHead, result.ExplicitCommit);
        output.WriteLine(JsonSerializer.Serialize(result));
    }
}

/// <summary>Exercises worker recovery after a lost publication reply and a real node application restart.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, U09, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit,
/// TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8PublicationRestartTests
{
    /// <summary>Requires the ordinary restarted worker to acknowledge the original commit and receipt.</summary>
    [Fact]
    public Task LostAcceptanceReplyIsRecoveredByTheRestartedWorker() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true,
            ordinaryUpload: true, restartOrdinaryPublisher: true);
}

/// <summary>Exercises the worker process report boundary against the authenticated three-peer Atlas fixture.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix and TEST-MCP-229
/// ac-OldWorkerEpochCannotReportSuccess.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8WorkerReportRestartTests(ITestOutputHelper output)
{
    /// <summary>Checks that the ordinary replacement claims and reports while the retired worker's exact report is refused.</summary>
    [Fact]
    public async Task WorkerProcessRestartFencesTheExactDelayedReport()
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A',
                retainHubDraft: true, restartWorkerAtReport: true);
        }, output);
        var receiver = Assert.Single(result.Receivers);
        Assert.Equal("node-b", receiver.Node);
        Assert.Equal(result.Publication.PublishedHead, receiver.Head);
        Assert.NotNull(result.RetainedHubDraft);
    }
}

/// <summary>Exercises receiver application replacement during ordinary worker report delivery.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8ApplicationReportRestartTests(ITestOutputHelper output)
{
    /// <summary>Verifies the exact held report reaches the hub once after the receiving application is replaced.</summary>
    [Fact]
    public async Task ApplicationReplacementPreservesTheExactHeldReport()
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A',
                retainHubDraft: true, restartApplicationAtReport: true);
        }, output);
        var receiver = Assert.Single(result.Receivers);
        Assert.Equal("node-b", receiver.Node);
        Assert.Equal(result.Publication.PublishedHead, receiver.Head);
        Assert.NotNull(result.RetainedHubDraft);
    }
}

/// <summary>Exercises independent native history gateway replacement during ordinary worker report delivery.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8GatewayReportRestartTests(ITestOutputHelper output)
{
    /// <summary>Verifies each report claim outcome after restarting the native gateway on its original listener.</summary>
    /// <param name="supersede">Whether the original receiving worker is terminated before the gateway is restarted.</param>
    /// <remarks>2026-12-22: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Bind distinct original executions for both claim outcomes.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GatewayRestartAtReportReplaysCurrentAndRejectsSupersededClaim(bool supersede)
    {
        if (Environment.GetEnvironmentVariable(Phase8GatewayProcess.ChildMode) is { } ready)
        {
            if (!supersede)
                await Phase8GatewayProcess.ServeAsync(ready);
            return;
        }

        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A',
                retainHubDraft: true, restartGatewayAtReport: true, supersedeGatewayReport: supersede);
        }, output);
        var receiver = Assert.Single(result.Receivers);
        Assert.Equal("node-b", receiver.Node);
        Assert.Equal(result.Publication.PublishedHead, receiver.Head);
        Assert.NotNull(result.RetainedHubDraft);
    }
}

/// <summary>Exercises IdentityServer replacement while the ordinary receiver's exact report is pending.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8IdentityReportRestartTests(ITestOutputHelper output)
{
    /// <summary>Requires the retained report to reconcile to one receipt after the replacement issuer becomes available.</summary>
    [Fact]
    public async Task IdentityServerRestartAtReportPreservesTheExactReceipt()
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A',
                retainHubDraft: true, restartIssuerAtReport: true);
        }, output);
        var receiver = Assert.Single(result.Receivers);
        Assert.Equal("node-b", receiver.Node);
        Assert.Equal(result.Publication.PublishedHead, receiver.Head);
        Assert.NotNull(result.RetainedHubDraft);
    }
}

/// <summary>Exercises control-store replacement while a committed receiver report is pending.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8ControlStoreReportRestartTests(ITestOutputHelper output)
{
    /// <summary>Requires one durable report after the ordinary worker reconnects to the recovered control store.</summary>
    [Fact]
    public async Task ControlStoreRestartAtReportPreservesTheAcceptedGeneration()
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A',
                retainHubDraft: true, restartControlAtReport: true);
        }, output);
        var receiver = Assert.Single(result.Receivers);
        Assert.Equal("node-b", receiver.Node);
        Assert.Equal(result.Publication.PublishedHead, receiver.Head);
        Assert.NotNull(result.RetainedHubDraft);
    }
}

/// <summary>Exercises audit-ledger replacement during a held ordinary worker report.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8AuditStoreReportRestartTests(ITestOutputHelper output)
{
    /// <summary>Verifies report reconciliation and retained audit delivery after the owned store returns.</summary>
    [Fact]
    public async Task AuditStoreRestartAtReportPreservesTheAcceptedGeneration()
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A',
                retainHubDraft: true, restartAuditAtReport: true);
        }, output);
        var receiver = Assert.Single(result.Receivers);
        Assert.Equal("node-b", receiver.Node);
        Assert.Equal(result.Publication.PublishedHead, receiver.Head);
        Assert.NotNull(result.RetainedHubDraft);
    }
}

/// <summary>Exercises an isolated publication and native-history outage against the authenticated gateway.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, FR-MCP-186, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8PublicationHistoryPartitionTests
{
    /// <summary>Verifies the exact local intent remains pending until the ordinary worker can reach the restored gateway.</summary>
    [Fact]
    public Task WorkerRecoversExactPublicationAfterHistoryPathReturns() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true,
            ordinaryUpload: true, partitionPublicationHistory: true);
}

/// <summary>Exercises the ordinary publisher while the production gateway process is replaced.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8GatewayPublicationRestartTests
{
    /// <summary>Identifies the restart after the local commit and before hub preparation.</summary>
    internal const string CommitBoundaryCase = "GatewayProcessCommit";

    /// <summary>Identifies the restart after hub publication has committed and its reply was interrupted.</summary>
    internal const string PublicationBoundaryCase = "GatewayProcessPublication";

    /// <summary>Requires the ordinary worker to deliver the pending exact intent through the replacement gateway.</summary>
    [Fact]
    public Task GatewayRestartAfterLocalCommitPublishesTheExistingIntent() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(CommitBoundaryCase, nativeUpload: true, ordinaryUpload: true);

    /// <summary>Requires the ordinary worker to recover the original durable receipt from the hub.</summary>
    [Fact]
    public Task GatewayRestartAfterPublicationRecoversTheSameReceipt() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(PublicationBoundaryCase, nativeUpload: true, ordinaryUpload: true);
}

/// <summary>Exercises ordinary federation publication across replacement of the real IdentityServer issuer.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8IdentityPublicationRestartTests
{
    /// <summary>Identifies the fault when a committed intent is still awaiting publication.</summary>
    internal const string CommitBoundaryCase = "IdentityProcessCommit";

    /// <summary>Identifies the fault after durable acceptance and before the worker receives its reply.</summary>
    internal const string PublicationBoundaryCase = "IdentityProcessPublication";

    /// <summary>Requires the existing intent to publish after the replacement issuer makes fresh grants available.</summary>
    [Fact]
    public Task IdentityServerRestartAfterLocalCommitPublishesTheExistingIntent() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(CommitBoundaryCase, nativeUpload: true, ordinaryUpload: true);

    /// <summary>Requires the original receipt after a failed reply and replacement of the issuer.</summary>
    [Fact]
    public Task IdentityServerRestartAfterPublicationRecoversTheSameReceipt() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(PublicationBoundaryCase, nativeUpload: true, ordinaryUpload: true);
}

/// <summary>Exercises ordinary publication across replacement of the isolated hub control store.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8ControlStorePublicationRestartTests
{
    /// <summary>Identifies the fault after local commit and before hub preparation.</summary>
    internal const string CommitBoundaryCase = "ControlStoreProcessCommit";

    /// <summary>Identifies the fault after durable acceptance and before the worker receives its reply.</summary>
    internal const string PublicationBoundaryCase = "ControlStoreProcessPublication";

    /// <summary>Requires the original intent to publish once the same durable control store returns.</summary>
    [Fact]
    public Task ControlStoreRestartAfterLocalCommitPublishesTheExistingIntent() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(CommitBoundaryCase, nativeUpload: true, ordinaryUpload: true);

    /// <summary>Requires retry to recover the original durable publication receipt.</summary>
    [Fact]
    public Task ControlStoreRestartAfterPublicationRecoversTheSameReceipt() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(PublicationBoundaryCase, nativeUpload: true, ordinaryUpload: true);
}

/// <summary>Exercises ordinary publication across replacement of an independently hosted audit ledger.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8AuditStorePublicationRestartTests
{
    /// <summary>Identifies a committed local intent awaiting hub publication.</summary>
    internal const string CommitBoundaryCase = "AuditStoreProcessCommit";

    /// <summary>Identifies the boundary after acceptance while the worker awaits its reply.</summary>
    internal const string PublicationBoundaryCase = "AuditStoreProcessPublication";

    /// <summary>Verifies the existing intent and pending audit record survive the audit outage.</summary>
    [Fact]
    public Task AuditStoreRestartAfterLocalCommitPublishesTheExistingIntent() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(CommitBoundaryCase, nativeUpload: true, ordinaryUpload: true);

    /// <summary>Verifies retries preserve the publication and audit receipts after restart.</summary>
    [Fact]
    public Task AuditStoreRestartAfterPublicationRecoversTheSameReceipt() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(PublicationBoundaryCase, nativeUpload: true, ordinaryUpload: true);
}

/// <summary>Exercises owned Dolt process replacement around authenticated publication.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix and TEST-MCP-229.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8DoltPublicationRestartTests
{
    /// <summary>Names the restart after the local commit and before hub preparation.</summary>
    internal const string CommitBoundaryCase = "DoltProcessCommit";

    /// <summary>Names the restart after acceptance with the reply interrupted.</summary>
    internal const string PublicationBoundaryCase = "DoltProcessPublication";

    /// <summary>Requires the original durable intent to publish after replacing Dolt.</summary>
    [Fact]
    public Task DoltRestartAfterLocalCommitPublishesTheExistingIntent() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(CommitBoundaryCase, nativeUpload: true, ordinaryUpload: true);

    /// <summary>Requires recovery of the original durable receipt after replacing Dolt.</summary>
    [Fact]
    public Task DoltRestartAfterPublicationRecoversTheSameReceipt() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(PublicationBoundaryCase, nativeUpload: true, ordinaryUpload: true);

    /// <summary>Replaces only the receiver's Dolt process while its exact authenticated report is held.</summary>
    [Fact]
    public async Task DoltRestartAtReportPreservesThePendingReport()
    {
        var token = TestContext.Current.CancellationToken;
        var work = Directory.CreateTempSubdirectory("phase8-dolt-report-");
        try
        {
            using var h = new LocalProjectDoltFixture(work.CreateSubdirectory("FED-ATLAS-H").FullName);
            using var a = new LocalProjectDoltFixture(work.CreateSubdirectory("FED-ATLAS-A").FullName);
            using var b = new LocalProjectDoltFixture(work.CreateSubdirectory("FED-ATLAS-B").FullName);
            await h.StartEmptyAsync(token);
            await a.StartEmptyAsync(token);
            await b.StartEmptyAsync(token);
            var ports = new Dictionary<char, uint> { ['H'] = h.Port, ['A'] = a.Port, ['B'] = b.Port };
            Assert.Equal(3, ports.Values.Distinct().Count());

            var witness = work.CreateSubdirectory("unrelated-project").FullName;
            var unrelated = DoltFixtureSqliteWitness.Seed(witness);
            var result = await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(ports, author: 'A',
                retainHubDraft: true, restartDoltAtReport: async () =>
                {
                    var processes = await b.RestartOnOriginalPortAsync(token);
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Dolt report process {processes.OriginalPid} stopped at {processes.Stopped:O}; " +
                        $"replacement {processes.ReplacementPid} ready on original endpoint at {processes.Ready:O}.");
                });
            var receiver = Assert.Single(result.Receivers);
            Assert.Equal("node-b", receiver.Node);
            Assert.Equal(result.Publication.PublishedHead, receiver.Head);
            Assert.NotNull(result.RetainedHubDraft);
            Assert.Equal(unrelated, DoltFixtureSqliteWitness.Snapshot(witness));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }
}

/// <summary>Exercises initial publication of an independently created feature ref on enrolled peers.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, U08, FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged,
/// TR-MCP-FEDERATION-004 and TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker and
/// ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8FeaturePublicationTests(ITestOutputHelper output)
{
    /// <summary>Verifies first share, second-writer continuation, stale review refusal, and deliberate main convergence.</summary>
    [Fact]
    public async Task SharedFeatureContinuationAndDeliberateMergePreserveMainUntilReview()
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(
                ports, author: 'A', retainHubDraft: false, firstFeaturePublication: true);
        }, output);

        Assert.NotEqual(result.Baseline, result.Publication.PublishedHead);
        var workflow = Assert.IsType<Contract.FeatureWorkflowReadback>(result.FeatureWorkflow);
        Contract.AssertFeatureWorkflow(workflow);
        output.WriteLine(JsonSerializer.Serialize(result.Publication));
        output.WriteLine(JsonSerializer.Serialize(workflow));
    }

    /// <summary>Proves the enrolled B worker recovers the same continued feature across each interruption.</summary>
    /// <remarks>2026-12-22: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedFeatureContinuationRetriesTheSameIntentAcrossNativeInterruptions(bool accepted)
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(
                ports, author: 'A', retainHubDraft: false, firstFeaturePublication: true,
                interruptContinuationAfterAcceptance: accepted);
        }, output);

        var proof = Assert.IsType<FederationIncomingOwnerApplyTests.Phase8ContinuationEvidence>(result.ContinuationInterruption);
        DeliveryTrace.AssertContinuationRecovery(proof.Request, proof.PreviousFeature, proof.Candidate, result.Baseline,
            accepted, proof.Interrupted, proof.Recovered);
        output.WriteLine(JsonSerializer.Serialize(proof));
    }

    /// <summary>Checks both native interruption boundaries with the assertions used by the unit pre-test.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstFeatureShareRetainsItsSingleReceiptAcrossNativeInterruptions(bool acceptedBeforeInterruption)
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            return await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(
                ports, author: 'A', retainHubDraft: false, firstFeaturePublication: true,
                interruptFirstShareAfterAcceptance: acceptedBeforeInterruption);
        }, output);

        var observed = Assert.IsType<FederationIncomingOwnerApplyTests.Phase8FirstShareEvidence>(result.FirstShareInterruption);
        Contract.AssertFirstFeatureShareInterruption(result.Baseline, observed.AuthoredHead, observed.AuthoredRequest,
            $"atlas/recovery-{observed.AuthoredRequest:N}", observed.Readback, acceptedBeforeInterruption);
        output.WriteLine(JsonSerializer.Serialize(observed));
    }
}

/// <summary>Exercises same-field review and three-writer convergence on three isolated Dolt processes.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178/180/186, TR-MCP-FEDERATION-005/007/013,
/// TEST-MCP-226/228/234.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8NativeThreePeerTests(ITestOutputHelper output)
{
    /// <summary>Proves the approved same-field conflict and authorized resolution through all three native peers.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-180 ac-SameCellConflictNeedsReview and
    /// ac-StaleReviewRejected, TR-MCP-FEDERATION-007, TEST-MCP-228 ac-Phase8CompositeKeyConflictReview
    /// and ac-Phase8ReviewedMergeConverges.</remarks>
    [Fact]
    public async Task ConflictingRequirementPrioritiesRequireFreshReview()
    {
        var result = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            var observed = await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(
                ports, author: 'A', retainHubDraft: false, reviewConflict: true);
            return Assert.IsType<FederationIncomingOwnerApplyTests.Phase8ConflictEvidence>(observed.ReviewedConflict);
        }, output);
        Assert.Equal(new[] { "node-a", "node-h" }, result.Receivers.Select(receiver => receiver.Node));
        output.WriteLine(JsonSerializer.Serialize(result));
    }

    /// <summary>Asserts independent writers, both merge parents, and equal project values after convergence.</summary>
    [Fact]
    public async Task ThreeWritersConvergeOnSeparateNukePeers()
    {
        var proof = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            using var a = new DoltNativeMigrationProbe((uint)Assert.Single(peers, peer => peer.Name == "FED-ATLAS-A").Port);
            using var b = new DoltNativeMigrationProbe((uint)Assert.Single(peers, peer => peer.Name == "FED-ATLAS-B").Port);
            using var h = new DoltNativeMigrationProbe((uint)Assert.Single(peers, peer => peer.Name == "FED-ATLAS-H").Port);
            (Merge.ThreeWriterObservation Observation, IReadOnlyDictionary<string, string> Hashes,
                FederationIncomingOwnerApplyTests.Phase8PublicationEvidence? Publication) evidence = default;
            await Merge.VerifyThreeWriterConvergenceAsync(async input =>
            {
                evidence = await FederationIncomingOwnerApplyTests.ObserveConvergenceOnPeersAsync(
                    input, a.ConnectionString, b.ConnectionString, h.ConnectionString, exercisePublication: true);
                return evidence.Observation;
            });
            return evidence;
        }, output);

        var result = proof.Observation;
        var readbacks = result.Peers.Select(peer => new Contract.PeerReadback(
            "FED-ATLAS-" + peer.Node, peer.Head,
            peer.Ancestors.Where(commit => commit is not ("C0" or "M1")).ToArray(),
            peer.Values.Title, peer.Values.Description, peer.Values.Priority)).ToArray();
        Contract.AssertConvergedPeers(result.First.Parents.ToArray(), result.Second.Parents.ToArray(), readbacks);
        Assert.NotNull(proof.Publication);
        Assert.Equal(new[] { proof.Hashes["A1"], proof.Hashes["M1"], proof.Hashes["M2"] },
            proof.Publication.Receipts.Select(receipt => receipt.PublishedHead));
        Assert.Equal(new[] { "node-a", "node-b", "node-h" }, proof.Publication.Subscriptions.Select(entry => entry.Node));
        Assert.Equal(new[] { "owner-a", "owner-b", "owner-h" }, proof.Publication.Subscriptions.Select(entry => entry.Owner));
        Assert.All(proof.Publication.Subscriptions, entry =>
        {
            Assert.Equal(proof.Hashes["C0"], entry.Head);
            Assert.Equal(proof.Publication.Receipts[0].HubEpoch, entry.Epoch);
        });
        Assert.Equal(3, proof.Publication.Subscriptions.Select(entry => entry.RequestId).Distinct().Count());
        Assert.Equal(new[] { "node-a", "node-b" }, proof.Publication.Clones.Select(entry => entry.Node));
        Assert.Equal(new[] { "LG", "PB" }, proof.Publication.Clones.Select(entry => entry.CreatorTag));
        Assert.Equal("LA", proof.Publication.HubTag);
        Assert.Equal("target_not_empty", proof.Publication.ExistingSource.Refusal);
        Assert.Matches("^[0-9a-fA-F]{64}$", proof.Publication.ExistingSource.Manifest);
        Assert.Matches("^[0-9a-fA-F]{64}$", proof.Publication.ExistingSource.Fingerprint);
        Assert.NotEqual(proof.Publication.Clones[0].LocalPath, proof.Publication.Clones[1].LocalPath);
        Assert.All(proof.Publication.Clones, entry =>
        {
            Assert.Equal(proof.Hashes["C0"], entry.Head);
            Assert.Equal("target_not_empty", entry.Refusal);
        });
        output.WriteLine(JsonSerializer.Serialize(proof.Hashes));
        output.WriteLine(JsonSerializer.Serialize(proof.Publication));
    }
}
