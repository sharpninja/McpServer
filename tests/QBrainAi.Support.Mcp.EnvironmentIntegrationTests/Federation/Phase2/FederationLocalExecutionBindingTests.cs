using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Net.Http.Json;
using System.Text.Json;
using QBrainAi.TransactionSecurity.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using QBrainAi.Client;
using FederationBranchLeaseReceipt = QBrainAi.Client.Models.FederationBranchLeaseReceipt;
using FederationBranchTakeoverPreview = QBrainAi.Client.Models.FederationBranchTakeoverPreview;
using QBrainAi.Repl.Core;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;
using YamlDotNet.RepresentationModel;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Runs the mock-proven Phase 2 routing assertions through the ordinary HTTP host and native Dolt.</summary>
/// <remarks>2026-12-06: FR-MCP-174 ac-NodeWorksWithHubUnavailable, ac-HubUsesSameLocalExecution,
/// ac-OfflineLocalReadAfterWrite; FR-MCP-176 ac-DifferentHostPathsSameProject; TEST-MCP-222/224.
/// </remarks>
[Trait("Category", "Integration")]
[Collection(SqlServerLocalDbCollection.Name)]
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Proves the enrolled owner can edit with a locally validated bearer token while another subject is denied.</summary>
    /// <remarks>2026-12-06: FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
    [Fact]
    public async Task OfflineProjectAuthorizationStillApplies()
    {
        var issuer = new LocalTokenIssuer();
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy", issuer: issuer);
        await node.PrepareAsync();
        await FederationLocalExecutionContract.AssertOfflineAuthorizationAsync(node);
        // 2026-12-17: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004, TR-MCP-FEDERATION-010 and TEST-MCP-231/232.
        var ct = TestContext.Current.CancellationToken;
        var record = Assert.Single(await node.AuditLedger.ReadAsync(FederationLocalExecutionContract.Atlas, "LG", ct));
        var pending = await node.ReadTransportEditingStatusAsync(FederationLocalExecutionContract.AuthorizedOwner);
        Assert.Equal(1, pending.GetProperty("auditPendingCount").GetInt32());

        await node.AuditLedger.AcknowledgeAsync(record,
            new FederationAuditReceipt(record.OriginNodeId, record.RecordId, record.PayloadHash), ct);
        var acknowledged = await node.ReadTransportEditingStatusAsync(FederationLocalExecutionContract.AuthorizedOwner);
        Assert.Equal(0, acknowledged.GetProperty("auditPendingCount").GetInt32());
        Assert.Equal(pending.GetProperty("localHead").GetString(), acknowledged.GetProperty("localHead").GetString());
    }

    /// <summary>Compares independently authored local and observed public histories through the branch status route.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    [Fact]
    public async Task BranchStatusCountsOnlyKnownDivergence()
    {
        var actor = FederationLocalExecutionContract.AuthorizedOwner;
        var ct = TestContext.Current.CancellationToken;
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy", issuer: new LocalTokenIssuer());
        await node.PrepareAsync();
        var (initial, local, side) = node.CreateDivergentStatusHistory();
        var workingRoot = node.WorkingRoot;

        var unavailable = await node.ReadTransportEditingStatusAsync(actor);
        AssertCounts(unavailable, null, null);
        Assert.False(unavailable.TryGetProperty("connectivity", out var connectivity) && connectivity.ValueKind != JsonValueKind.Null);
        Assert.False(unavailable.TryGetProperty("workerEpoch", out var workerEpoch) && workerEpoch.ValueKind != JsonValueKind.Null);
        await AssertObservationAsync(new string('v', 32), null, null);
        await AssertObservationAsync(initial, 2, 0);
        await AssertObservationAsync(side, 2, 1);
        await AssertObservationAsync(local, 0, 0);
        Assert.Equal(workingRoot, node.WorkingRoot);

        async Task AssertObservationAsync(string published, int? ahead, int? behind)
        {
            await node.RecordStatusObservationAsync(published, ct);
            var status = await node.ReadTransportEditingStatusAsync(actor);
            Assert.Equal(local, status.GetProperty("localHead").GetString());
            Assert.Equal(published, status.GetProperty("publishedHead").GetString());
            Assert.False(status.GetProperty("dirty").GetBoolean());
            AssertCounts(status, ahead, behind);
        }

        static void AssertCounts(JsonElement status, int? ahead, int? behind)
        {
            Assert.Equal(ahead, ReadCount(status, "ahead"));
            Assert.Equal(behind, ReadCount(status, "behind"));
        }

        static int? ReadCount(JsonElement status, string field) =>
            status.TryGetProperty(field, out var value) && value.ValueKind != JsonValueKind.Null
                ? value.GetInt32()
                : null;
    }

    /// <summary>Exercises the same local working-copy contract from the node and hub roles.</summary>
    [Theory]
    [InlineData("LG", "LocalProxy", false)]
    [InlineData("HUB", "Hub", false)]
    [InlineData("LG", "LocalProxy", true)]
    public async Task EditRunsOnLocalDolt(string node, string role, bool restart)
    {
        await using var probe = new NativeLocalExecutionProbe(node, role);
        await probe.PrepareAsync();
        await FederationLocalExecutionContract.AssertLocalEditAsync(probe, node, restart);
    }

    /// <summary>Checks one shared identity with separate Windows and Linux path bindings and no fallback.</summary>
    [Fact]
    public async Task ResolvesEnrollmentByHostPath()
    {
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await FederationLocalExecutionContract.AssertEnrollmentAsync(probe);
    }

    /// <summary>Preserves legacy DirectProxy routing when explicitly configured on its own workspace.</summary>
    [Fact]
    public async Task ExplicitDirectProxyStillForwards()
    {
        await using var probe = new NativeLocalExecutionProbe("LEGACY", "DirectProxy");
        await probe.PrepareAsync();
        await FederationLocalExecutionContract.AssertExplicitDirectProxyAsync(probe);
    }

    /// <summary>Proves independent creator counters and durable allocation across Dolt branch changes and app restarts.</summary>
    [Fact]
    public async Task NodeTaggedIdsSurviveRevertAndRestart()
    {
        await using var la = new NativeLocalExecutionProbe("LA", "LocalProxy");
        await using var lg = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await la.PrepareAsync();
        await lg.PrepareAsync();

        Assert.Equal("EXEC-TODO-LA-001", await la.CreateProvisionalTodoAsync("first-la", "Los Angeles first"));
        Assert.Equal("EXEC-TODO-LG-001", await lg.CreateProvisionalTodoAsync("first-lg", "Legion first"));
        Assert.Equal("EXEC-TODO-LA-001", await la.CreateProvisionalTodoAsync("first-la", "Los Angeles first"));
        await la.RevertAndSelectIdentityBranchAsync();
        Assert.Equal("EXEC-TODO-LA-002", await la.CreateProvisionalTodoAsync("second-la", "Los Angeles second"));
        await la.RestartAsync("LA");
        Assert.Equal("EXEC-TODO-LA-002", await la.CreateProvisionalTodoAsync("second-la", "Los Angeles second"));
        Assert.Equal("EXEC-TODO-LA-003", await la.CreateProvisionalTodoAsync("third-la", "Los Angeles third"));
    }

    /// <summary>Resolves a retained legacy ID through the normal TODO read after an app and database restart.</summary>
    [Fact]
    public async Task LegacyTodoAliasSurvivesRestart()
    {
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await node.PrepareAsync();
        const string legacyId = "IMPL-UNITGREEN-001";
        const string title = "Earlier TODO reference";
        var canonicalId = await node.CreateProvisionalTodoAsync("import-existing", title);
        var cancellationToken = TestContext.Current.CancellationToken;
        var store = node.IdentityStore;
        await store.AddAliasAsync(FederationLocalExecutionContract.Atlas, "legacy-origin", "EXEC-TODO",
            legacyId, canonicalId, cancellationToken);

        await node.RestartAsync("LG");
        Assert.Equal(title, await node.ReadTitleAsync(new LocalEdit("LG", FederationLocalExecutionContract.Atlas, "main", FederationLocalExecutionContract.AuthorizedOwner, legacyId, title)));
        Assert.Equal(title, await node.ReadTitleAsync(new LocalEdit("LG", FederationLocalExecutionContract.Atlas, "main", FederationLocalExecutionContract.AuthorizedOwner, canonicalId, title)));
    }

    /// <summary>Proves operational canaries remain in control while a full backup/restore of the project omits them.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    [Fact]
    public async Task CloneOmitsSecretsAndOperationalState()
    {
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await node.PrepareAsync();
        var (control, current, committed, tables) = await node.ObserveCloneAsync();
        Assert.Contains("fixture-control-only", control);
        Assert.Contains("F:/Fixture/Atlas", control);
        Assert.Contains(FederationLocalExecutionContract.TodoId, current);
        Assert.Contains(FederationLocalExecutionContract.TodoId, committed);
        Assert.Contains("C0", committed);
        Assert.Equal(24, tables.Length);
        var classified = await node.ReadProjectTableClassificationAsync();
        Assert.Equal(classified.Order(StringComparer.Ordinal), tables.Order(StringComparer.Ordinal));
        foreach (var canary in control)
        {
            Assert.All(current, value => Assert.DoesNotContain(canary, value, StringComparison.Ordinal));
            Assert.All(committed, value => Assert.DoesNotContain(canary, value, StringComparison.Ordinal));
        }
    }

    /// <summary>Runs the mock-proven ownership scenarios with the real branch journal and durable control lease.</summary>
    /// <remarks>2026-12-06: FR-MCP-189 ac-CommitCannotCaptureOtherAgentDraft, ac-ExpiredLeaseFenced,
    /// ac-LeaseLostDuringWriteRejected; TR-MCP-FEDERATION-016; TEST-MCP-237.
    /// 2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-RealHostAcceptanceMatrix.
    /// Emit the U12 receipt only after the real refusal and draft preservation assertions pass.</remarks>
    [Theory]
    [InlineData("other-owner-commit")]
    [InlineData("stale-fence")]
    [InlineData("admitted-before-expiry")]
    public async Task NativeBranchAdmissionMatchesContract(string scenario)
    {
        var clock = new LeaseClock();
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy", clock, editingSession: null);
        await node.PrepareAsync();
        node.SeedBranchDraft();
        var probe = new NativeBranchLeaseProbe(node, clock);
        await probe.PrepareAsync();
        try
        {
            await BranchEditLeaseContract.AssertScenarioAsync(scenario, probe);
            if (scenario == "other-owner-commit")
                TestContext.Current.TestOutputHelper?.WriteLine(
                    "Phase8 workflow ownership v2: other-owner-commit-refused; original-draft-preserved");
        }
        finally
        {
            await probe.ReleasePendingWorkAsync();
        }
    }

    /// <summary>Exercises Phase 7 lease issuance through HTTP and durable subject enforcement after restart.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.
    /// Reuses the Phase 2 native fixture to observe the branch and control stores independently.</remarks>
    [Fact]
    public async Task AuthenticatedEditLeaseRetainsOwnerAcrossRestart()
    {
        var issuer = new LocalTokenIssuer();
        var clock = new LeaseClock();
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy", clock, editingSession: null, issuer: issuer);
        await node.PrepareAsync();
        node.SeedBranchDraft();
        var before = node.WorkingRoot;
        const string session = "phase7-editor";
        var actor = FederationLocalExecutionContract.AuthorizedOwner;
        var requestId = Guid.NewGuid();
        var receipt = await node.RequestTransportEditLeaseAsync(actor, session, requestId);
        Assert.Equal(requestId, receipt.RequestId);
        Assert.Equal(node.Route.ProjectId, receipt.ProjectId);
        Assert.Equal(node.Route.Branch, receipt.Branch);
        Assert.Equal(session, receipt.SessionId);
        Assert.Equal(1, receipt.LeaseFence);
        var ct = TestContext.Current.CancellationToken;

        await node.RestartAsync("LG");
        var lease = Assert.IsType<FederationBranchEditLease>(await node.Leases.ReadAsync(node.Route.Scope, ct));
        Assert.Equal(actor, lease.OwnerSubjectId);
        Assert.Equal(receipt.LeaseFence, lease.Fence);
        Assert.Equal(before, lease.WorkingSetFingerprint);
        Assert.Equal(receipt.LeaseFence, (await node.RequestTransportEditLeaseAsync(actor, session, requestId)).LeaseFence);
        var active = await node.ReadTransportEditingStatusAsync(actor);
        Assert.True(active.GetProperty("editingLeaseActive").GetBoolean());
        Assert.Equal(actor, active.GetProperty("editingOwnerSubjectId").GetString());
        Assert.Equal(lease.ExpiresUtc, active.GetProperty("editingLeaseExpiresUtc").GetDateTimeOffset());
        Assert.False(active.TryGetProperty("sessionId", out _));
        Assert.False(active.TryGetProperty("leaseFence", out _));

        var wrongSubject = new FederationBranchEditToken(session, lease.Fence) { SubjectId = "different-editor" };
        var refusal = await Assert.ThrowsAsync<FederationBranchEditException>(async () =>
        {
            await using var gate = await node.Leases.AdmitAsync(node.Route.Scope, wrongSubject, ct);
        });
        Assert.Equal("branch_busy", refusal.Code);
        var ownToken = new FederationBranchEditToken(session, lease.Fence) { SubjectId = actor };
        await using (var owned = await node.Leases.AdmitAsync(node.Route.Scope, ownToken, ct))
        {
            Assert.Equal(before, node.WorkingRoot);
        }
        clock.Set(lease.ExpiresUtc);
        var expired = await node.ReadTransportEditingStatusAsync(actor);
        Assert.False(expired.GetProperty("editingLeaseActive").GetBoolean());
        Assert.Equal(JsonValueKind.Null, expired.GetProperty("editingOwnerSubjectId").ValueKind);
        Assert.Equal(JsonValueKind.Null, expired.GetProperty("editingLeaseExpiresUtc").ValueKind);
        Assert.Equal(lease, await node.Leases.ReadAsync(node.Route.Scope, ct));
        var renewed = await node.RequestTransportEditLeaseAsync(actor, session, Guid.NewGuid());
        var releaseRequest = Guid.NewGuid();
        var release = await node.ReleaseTransportEditLeaseAsync(actor, renewed.ToBranchSession(), releaseRequest);
        Assert.Equal(renewed.LeaseFence, release.ReleasedFence);
        Assert.Equal(session, release.SessionId);
        Assert.Equal(releaseRequest, release.RequestId);
        Assert.Equal(clock.GetUtcNow(), release.ReleasedUtc);
        Assert.False((await node.ReadTransportEditingStatusAsync(actor)).GetProperty("editingLeaseActive").GetBoolean());
        var invalidated = await Assert.ThrowsAsync<FederationBranchEditException>(async () =>
        {
            await using var gate = await node.Leases.AdmitAsync(node.Route.Scope,
                new FederationBranchEditToken(session, renewed.LeaseFence) { SubjectId = actor }, ct);
        });
        Assert.Equal("lease_lost", invalidated.Code);
        var blocked = await node.SendTransportEditLeaseRequestAsync(actor, "unrelated-session", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, blocked.Status);
        Assert.Equal("branch_busy", blocked.Body.GetProperty("code").GetString());
        var subsequent = await node.RequestTransportEditLeaseAsync(actor, session, Guid.NewGuid());
        Assert.True(subsequent.LeaseFence > release.ReleasedFence);
        Assert.Equal(release, await node.ReleaseTransportEditLeaseAsync(actor, renewed.ToBranchSession(), releaseRequest));
        Assert.Equal(subsequent.LeaseFence, (await node.Leases.ReadAsync(node.Route.Scope, ct))!.Fence);
        Assert.Equal(before, node.WorkingRoot);
    }

    /// <summary>Allows another session to acquire a clean branch only after its owner explicitly releases it.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [Fact]
    public async Task ReleasedCleanBranchCanAcquireNextOwner()
    {
        var issuer = new LocalTokenIssuer();
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy", editingSession: null, issuer: issuer);
        await node.PrepareAsync();
        var actor = FederationLocalExecutionContract.AuthorizedOwner;
        var root = node.WorkingRoot;
        var first = await node.RequestTransportEditLeaseAsync(actor, "first-session", Guid.NewGuid());
        var nextRequest = Guid.NewGuid();
        var busy = await node.SendTransportEditLeaseRequestAsync(actor, "next-session", nextRequest);
        Assert.Equal(HttpStatusCode.Conflict, busy.Status);
        Assert.Equal("branch_busy", busy.Body.GetProperty("code").GetString());
        await node.ReleaseTransportEditLeaseAsync(actor, first.ToBranchSession(), Guid.NewGuid());
        var next = await node.RequestTransportEditLeaseAsync(actor, "next-session", nextRequest);
        Assert.True(next.LeaseFence > first.LeaseFence);
        Assert.Equal("next-session", next.SessionId);
        Assert.Equal(root, node.WorkingRoot);
    }

    /// <summary>Checks reviewed takeover authorization, stale review refusal, exact replay and preserved draft state.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.
    /// 2026-12-17: Binds the wrapper's typed preview and takeover to the authenticated native host.</remarks>
    [Fact]
    public async Task ReviewedTakeoverPreservesDraftAndRejectsStaleReview()
    {
        var issuer = new LocalTokenIssuer();
        var clock = new LeaseClock();
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy", clock, editingSession: null, issuer: issuer);
        await node.PrepareAsync();
        node.SeedBranchDraft();
        var root = node.WorkingRoot;
        var actor = FederationLocalExecutionContract.AuthorizedOwner;
        var lease = await node.RequestTransportEditLeaseAsync(actor, "incumbent", Guid.NewGuid());
        var denied = await node.SendTakeoverAsync(actor, null, admin: false);
        Assert.Equal(HttpStatusCode.Forbidden, denied.Status);
        Assert.False(denied.Body.TryGetProperty("expectedFence", out _));

        var ct = TestContext.Current.CancellationToken;
        var repl = node.CreateOperatorRepl(actor);
        var preview = Assert.IsType<FederationBranchTakeoverPreview>(await repl.InvokeAsync(
            "federation", nameof(FederationClient.PreviewEditTakeoverAsync), new()
            {
                ["projectId"] = node.Route.ProjectId.ToString("D"),
                ["branch"] = node.Route.Branch,
            }, ct));
        Assert.Equal((node.Route.ProjectId, node.Route.Branch), (preview.ProjectId, preview.Branch));
        var request = new FederationBranchTakeoverRequest(Guid.NewGuid(), "successor", preview.ExpectedFence,
            preview.ExpectedHead, preview.ExpectedWorkingSet, preview.ExpectedStagedRoot);
        Assert.Equal(root, request.ExpectedWorkingSet);
        Assert.Equal(lease.LeaseFence, request.ExpectedFence);
        var busy = await node.SendTakeoverAsync(actor, request, admin: true);
        Assert.Equal(HttpStatusCode.Conflict, busy.Status);
        Assert.Equal("branch_busy", busy.Body.GetProperty("code").GetString());
        clock.Set(lease.ExpiresUtc);

        var deniedWrite = await node.SendTakeoverAsync(actor, request, admin: false);
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.Status);
        var stale = await node.SendTakeoverAsync(actor, request with { ExpectedStagedRoot = new string('0', 32) }, admin: true);
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Equal("working_set_changed", stale.Body.GetProperty("code").GetString());
        Assert.Equal(lease.LeaseFence, (await node.Leases.ReadAsync(node.Route.Scope, TestContext.Current.CancellationToken))!.Fence);

        var arguments = new Dictionary<string, object?>
        {
            ["review"] = new Dictionary<object, object?>
            {
                ["contractVersion"] = preview.ContractVersion,
                ["projectId"] = preview.ProjectId.ToString("D"),
                ["branch"] = preview.Branch,
                ["expectedFence"] = preview.ExpectedFence,
                ["expectedHead"] = preview.ExpectedHead,
                ["expectedWorkingSet"] = preview.ExpectedWorkingSet,
                ["expectedStagedRoot"] = preview.ExpectedStagedRoot,
            },
            ["sessionId"] = request.SessionId,
            ["requestId"] = request.RequestId.ToString("D"),
        };
        var accepted = Assert.IsType<FederationBranchLeaseReceipt>(await repl.InvokeAsync(
            "federation", nameof(FederationClient.TakeoverEditLeaseAsync), arguments, ct));
        Assert.Equal(lease.LeaseFence + 1, accepted.LeaseFence);
        Assert.Equal("successor", accepted.SessionId);
        Assert.Equal(request.RequestId, accepted.RequestId);
        await node.RestartAsync("LG");
        var replay = await node.SendTakeoverAsync(actor, request, admin: true);
        Assert.Equal(HttpStatusCode.OK, replay.Status);
        Assert.Equal(accepted, replay.Body.Deserialize<FederationBranchLeaseReceipt>(JsonSerializerOptions.Web));
        var reused = await node.SendTakeoverAsync(actor, request with { SessionId = "different-session" }, admin: true);
        Assert.Equal(HttpStatusCode.Conflict, reused.Status);
        Assert.Equal("request_id_conflict", reused.Body.GetProperty("code").GetString());
        var after = await node.ReadTransportEditingStatusAsync(actor);
        Assert.Equal(request.ExpectedHead, after.GetProperty("localHead").GetString());
        Assert.Equal(root, node.WorkingRoot);
    }

    /// <summary>Verifies ordinary heartbeat, automatic audit, and session writes do not dirty the project.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch;
    /// TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    [Fact]
    public async Task BackgroundWritersDoNotDirtyVersionedBranch()
    {
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await node.PrepareAsync();
        var root = node.WorkingRoot;
        var lease = Assert.IsType<FederationBranchEditLease>(await node.Leases.ReadAsync(node.Route.Scope, TestContext.Current.CancellationToken));
        await node.RunBackgroundWritersAsync();
        await node.RestartAsync("LG");
        await node.VerifyBackgroundWritersAsync();
        Assert.Equal(lease, await node.Leases.ReadAsync(node.Route.Scope, TestContext.Current.CancellationToken));
        Assert.Equal(root, node.WorkingRoot);
        var heads = await node.ObserveAsync("LG");
        Assert.Equal("C0", heads.LocalHead);
        Assert.Equal("C0", heads.RemoteHead);
    }


    /// <summary>Appends and reopens an exact second-agent session action while the first agent retains the edit lease.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-009, FR-MCP-184 ac-SecondAgentLoggingNeedsNoLease,
    /// TR-MCP-FEDERATION-011 and TEST-MCP-232. Reads the distinct action and its own control-store audit.</remarks>
    [Fact]
    public async Task SecondAgentActionPersistsWithoutAcquiringBranchLease()
    {
        const string sessionId = "Codex-20261207T110000Z-phase2-agent2";
        const string requestId = "req-20261207T110001Z-phase2-agent2";
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await node.PrepareAsync();
        var before = await node.ReadSessionActionBranchStateAsync();
        await node.AppendSecondAgentActionAsync(sessionId, requestId);
        var afterWrite = await node.ReadSessionActionBranchStateAsync();
        await node.RestartAsync("LG");
        var (actions, audit) = await node.ReadSecondAgentActionAsync(sessionId, requestId);
        FederationLocalEvidenceContract.AssertSecondAgentAction(new SessionActionEvidence(
            sessionId, actions, audit, before, afterWrite, await node.ReadSessionActionBranchStateAsync()));
    }

    /// <summary>Repairs a failed projection and verifies the local operational diagnostics.</summary>
    /// <remarks>2026-12-07: TASK-FEDPH2-010, TR-MCP-TODO-006, FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch.
    /// Uses a real filesystem failure, existing HTTP routes, and independent control and Dolt reads.</remarks>
    [Fact]
    public async Task EnrolledProjectionFailureAndRepairReadBackControlMetadata()
    {
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await node.PrepareAsync();
        await node.VerifyProjectionFailureAndRepairAsync();
    }

    /// <summary>Captures one ordinary offline TODO edit and delivers that immutable event to a separate hub ledger.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004,
    /// TR-MCP-FEDERATION-011, TEST-MCP-232. The authenticated network endpoint is Phase 5.</remarks>
    [Fact]
    public async Task OfflineTodoAuditReachesRealHubLedger()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var hubDirectory = Directory.CreateTempSubdirectory("phase2-hub-ledger-");
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy");
        try
        {
            await node.PrepareAsync();
            await using var hubProvider = await OpenHubLedgerAsync(hubDirectory.FullName, cancellationToken);
            var hub = hubProvider.GetRequiredService<FederationAuditLedger>();
            var probe = new RealLedgerAuditProbe(node, hub);
            await FederationDataBoundaryContract.AssertGeneratedAuditAsync(probe);
            Assert.Equal(0, await probe.TryDeliverAsync());
            Assert.Equal(1, probe.Requests);
            await using var reopened = await OpenHubLedgerAsync(hubDirectory.FullName, cancellationToken);
            var fullRecord = Assert.Single(await node.AuditLedger.ReadAsync(FederationLocalExecutionContract.Atlas, "LG", cancellationToken));
            Assert.Equal(fullRecord, Assert.Single(await reopened.GetRequiredService<FederationAuditLedger>()
                .ReadAsync(FederationLocalExecutionContract.Atlas, "LG", cancellationToken)));
        }
        finally
        {
            hubDirectory.Delete(recursive: true);
        }
    }

    /// <summary>Proves actual local audit delivery after reconnect via the issued, TLS-protected hub credential.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004, TEST-MCP-232.
    /// 2026-12-21: TASK-FEDPH8-002/003, TEST-MCP-234 ac-RealHostAcceptanceMatrix. Allow the running
    /// worker to encounter independent gateway route outages and recover without rebuilding the host.</remarks>
    internal static async Task VerifyPhase5AuditOriginAsync(Guid project, string nodeId, string owner, string hubOrigin,
        string pin, string secret, FederationAuditLedger hub, CancellationToken cancellationToken,
        Func<FederationProjectRoute, FederationAuditRecord, CancellationToken, Task>? observeAndRestorePath = null,
        bool auditDeliveryContinues = false)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Mcp:Federation:Projects:0:ProjectId"] = project.ToString("D"),
            ["Mcp:Federation:Projects:0:OwnerSubjectId"] = owner,
            ["Mcp:Federation:Projects:0:CreatorTag"] = "LG",
        };
        if (observeAndRestorePath is not null)
            ConfigureHub();
        await using var node = new NativeLocalExecutionProbe(nodeId, "LocalProxy", settings: settings);
        await node.PrepareAsync();
        var before = await node.ObserveAsync(nodeId);
        var edit = new LocalEdit(nodeId, project, "main", owner, FederationLocalExecutionContract.TodoId, "offline draft");
        Assert.Equal(200, await node.EditAsync(edit));
        Assert.Equal("offline draft", await node.ReadTitleAsync(edit));
        var offline = Assert.Single(await node.AuditLedger.ReadAsync(project, nodeId, cancellationToken));
        if (!auditDeliveryContinues)
        {
            Assert.Equal(offline, Assert.Single(await node.AuditLedger.ReadOutboxAsync(project, nodeId, cancellationToken)));
            Assert.Empty(await hub.ReadAsync(project, nodeId, cancellationToken));
        }
        Assert.Equal((edit.Id, "TODO title changed"), (offline.EntityId, offline.Payload));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(observeAndRestorePath is null ? 20 : 90));
        if (observeAndRestorePath is null)
        {
            ConfigureHub();
            await node.RestartAsync(nodeId);
        }
        else
        {
            await observeAndRestorePath(node.Route, offline, deadline.Token);
        }
        while ((await node.AuditLedger.ReadOutboxAsync(project, nodeId, deadline.Token)).Count > 0)
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);

        Assert.Equal(offline, Assert.Single(await node.AuditLedger.ReadAsync(project, nodeId, cancellationToken)));
        Assert.Equal(offline, Assert.Single(await hub.ReadAsync(project, nodeId, cancellationToken)));
        Assert.Equal("offline draft", await node.ReadTitleAsync(edit));
        var after = await node.ObserveAsync(nodeId);
        Assert.Equal((before.LocalHead, before.RemoteHead), (after.LocalHead, after.RemoteHead));

        void ConfigureHub()
        {
            settings["Mcp:Federation:HubGatewayOrigin"] = hubOrigin;
            settings["Mcp:Federation:HubGatewayCertificateSha256"] = pin;
            settings[$"Mcp:Federation:NodeCredentials:{nodeId}"] = secret;
        }
    }


    /// <summary>Creates an offline provisional TODO through the real local HTTP app using an already owned Dolt catalog.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-OfflineHumanIdPublicationDenied,
    /// TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
    internal static async Task<string> CreatePhase5ProvisionalTodoAsync(Guid project, string nodeId, string owner,
        string connection, string label, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Mcp:Federation:Projects:0:ProjectId"] = project.ToString("D"),
            ["Mcp:Federation:Projects:0:OwnerSubjectId"] = owner,
            ["Mcp:Federation:Projects:0:CreatorTag"] = "AA",
            ["Mcp:Federation:Projects:0:SchemaVersion"] = FederationProjectRoute.SeedRecoverySchema,
        };
        await using var node = new NativeLocalExecutionProbe(nodeId, "LocalProxy", settings: settings, externalProject: connection);
        await node.PrepareAsync();
        return await node.CreateProvisionalTodoAsync("phase5-human-id", "Offline TODO", label);
    }

    /// <summary>Starts the ordinary node host with its pinned control connection and an owned native catalog.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 and FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess, TEST-MCP-227/229.
    /// 2026-12-15: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, FR-MCP-181 ac-DirtyBranchDefersApply,
    /// TEST-MCP-227/229. A read-only polling fixture does not create an edit lease. The active-owner gate has its own native test.</remarks>
    internal static async Task WithPhase5PollingNodeAsync(FederationProjectRoute route, string nativeConnection,
        string hubOrigin, string pin, string secret, Func<Func<Guid, Task<(long Generation, Guid ReceiptId)>>, Task> verify)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Mcp:Federation:Projects:0:ProjectId"] = route.ProjectId.ToString("D"),
            ["Mcp:Federation:Projects:0:OwnerSubjectId"] = route.OwnerSubjectId,
            ["Mcp:Federation:Projects:0:CreatorTag"] = "AA",
            ["Mcp:Federation:Projects:0:SchemaVersion"] = route.SchemaVersion,
            ["Mcp:Federation:HubGatewayOrigin"] = hubOrigin,
            ["Mcp:Federation:HubGatewayCertificateSha256"] = pin,
            [$"Mcp:Federation:NodeCredentials:{route.NodeId}"] = secret,
        };
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: nativeConnection);
        await node.PrepareAsync();
        await verify(async requestId =>
        {
            var receipt = await node.RequestImmediateSyncAsync(route, requestId);
            Assert.Equal(receipt, await node.ReplayImmediateSyncMcpAsync(requestId));
            return receipt;
        });
    }

    /// <summary>Provisions the same append-only storage schema in a separate disposable hub control database.</summary>
    private static async Task<ServiceProvider> OpenHubLedgerAsync(string directory, CancellationToken cancellationToken)
    {
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "hub-control.db"),
            Pooling = false,
        };
        var provider = new ServiceCollection()
            .AddDbContext<McpDbContext>(options => options.UseSqlite(connection.ConnectionString))
            .AddSingleton<FederationAuditLedger>()
            .BuildServiceProvider();
        try
        {
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await db.Database.EnsureCreatedAsync(cancellationToken);
            return provider;
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs the shared audit contract through the real application and two permanent test ledgers.</summary>
    private sealed class RealLedgerAuditProbe(NativeLocalExecutionProbe origin, FederationAuditLedger hub) : IFederationAuditProbe
    {
        private readonly ControlledAuditLink _transport = new(hub);
        private static Guid Project => FederationLocalExecutionContract.Atlas;
        private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

        /// <summary>Gets the count of delivery attempts made over the controlled link.</summary>
        internal int Requests => _transport.Requests;

        /// <inheritdoc />
        public void SetConnectivity(bool isOnline) => _transport.IsAvailable = isOnline;

        /// <inheritdoc />
        public async Task RecordOfflineEditAsync(string todo, string title)
        {
            Assert.False(_transport.IsAvailable);
            var edit = new LocalEdit("LG", Project, "main", FederationLocalExecutionContract.AuthorizedOwner, todo, title);
            Assert.Equal(200, await origin.EditAsync(edit));
            Assert.Equal(title, await origin.ReadTitleAsync(edit));
        }

        /// <inheritdoc />
        public Task ReopenOriginAsync() => origin.RestartAsync("LG");

        /// <inheritdoc />
        public Task<int> TryDeliverAsync() => origin.AuditDispatcher.DispatchAsync(origin.Route, _transport, Cancellation);

        /// <inheritdoc />
        public async Task<AuditReadback> ReadAuditAsync()
        {
            var originRecords = await origin.AuditLedger.ReadAsync(Project, "LG", Cancellation);
            var hubRecords = await hub.ReadAsync(Project, "LG", Cancellation);
            var refs = await origin.ObserveAsync("LG");
            return new AuditReadback(originRecords.Select(Observe).ToArray(), hubRecords.Select(Observe).ToArray(),
                refs.LocalHead, refs.RemoteHead);
        }

        /// <summary>Checks the full ledger fields that are outside the common fixture's payload projection.</summary>
        private static AuditEntry Observe(FederationAuditRecord entry)
        {
            Assert.Equal(Project, entry.ProjectId);
            Assert.Equal(nameof(TodoItemEntity), entry.EntityKind);
            Assert.Equal(1L, entry.OriginSequence);
            Assert.Equal("update", entry.Action);
            Assert.Equal(1, entry.PayloadVersion);
            Assert.Equal(FederationAuditRecord.HashPayload("TODO title changed"), entry.PayloadHash);
            return new AuditEntry(entry.OriginNodeId, entry.RecordId, "Atlas", entry.EntityId, entry.Payload);
        }
    }

    /// <summary>Controls connectivity while delegating receipt generation to the actual hub ledger.</summary>
    private sealed class ControlledAuditLink(FederationAuditLedger hub) : IFederationAuditTransport
    {
        /// <inheritdoc />
        public bool IsAvailable { get; set; }

        /// <summary>Counts real delivery attempts made through the link.</summary>
        public int Requests { get; private set; }

        /// <inheritdoc />
        public Task<FederationAuditReceipt> DeliverAsync(FederationAuditRecord record, CancellationToken cancellationToken)
        {
            Assert.True(IsAvailable);
            Requests++;
            return hub.ReceiveAsync(record, cancellationToken);
        }
    }

    /// <summary>Backs the same case interface with a real app, control catalog, and separately observed Dolt state.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-001, TEST-MCP-223/232/237. Allows the native commit fixture to select a subject and promoted-session schema.
    /// 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Child process fixtures reopen the parent-owned workspace.</remarks>
    private sealed partial class NativeLocalExecutionProbe(
        string node, string role, LeaseClock? clock = null, string? editingSession = "fixture-author",
        LocalTokenIssuer? issuer = null, ObservedEffectDependencies? effects = null,
        IReadOnlyDictionary<string, string?>? settings = null, string? externalProject = null, bool exposeWrapperFixture = false,
        string? existingWorkspace = null, TimeSpan? controlRequestTimeout = null) : ILocalExecutionProbe, IAsyncDisposable
    {
        private readonly string _workspace = existingWorkspace ?? Directory.CreateTempSubdirectory("phase2-local-").FullName;
        private readonly bool _ownsWorkspace = existingWorkspace is null;
        private readonly bool _directProxy = string.Equals(role, "DirectProxy", StringComparison.Ordinal);
        private readonly UpstreamObservation _upstream = new(string.Equals(role, "DirectProxy", StringComparison.Ordinal));
        private LocalProjectDoltFixture? _dolt;
        private WebApplicationFactory<McpApiEntryPoint>? _host;
        private HttpClient? _client;
        private string _branch = "main";
        private FederationBranchEditToken? _editToken;
        /// <summary>Uses the actual SQLite migration chain for a fixture shared with the stdio startup.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-OfflineLocalReadAfterWrite.</remarks>
        private bool _migratedControl;

        /// <summary>Starts the disposable project database and the real, normally configured HTTP application.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-011. The independent stdio process expects an initialized control store.</remarks>
        internal async Task PrepareAsync(bool migratedControl = false)
        {
            _migratedControl = migratedControl;
            if (!_directProxy && externalProject is null)
            {
                _dolt = new LocalProjectDoltFixture(_workspace);
                var configuredProject = Guid.TryParse(settings?.GetValueOrDefault("Mcp:Federation:Projects:0:ProjectId"),
                    out var projectId) ? projectId : (Guid?)null;
                await _dolt.PrepareAsync(TestContext.Current.CancellationToken, configuredProject,
                    schema: settings?.GetValueOrDefault("Mcp:Federation:Projects:0:SchemaVersion") ?? "phase1");
            }

            await OpenApplicationAsync();
        }

        /// <inheritdoc />
        public Task<ProjectEnrollment?> FindEnrollmentAsync(string requestedNode, string path)
        {
            var enrolled = new LocalFederationProjectOptions
            {
                ProjectId = FederationLocalExecutionContract.Atlas,
                NodeId = requestedNode,
                OwnerSubjectId = FederationLocalExecutionContract.AuthorizedOwner,
                LocalPath = string.Equals(requestedNode, "LG", StringComparison.Ordinal)
                    ? FederationLocalExecutionContract.WindowsPath
                    : FederationLocalExecutionContract.LinuxPath,
                SchemaVersion = "phase1",
                ConnectionName = "ProjectDolt",
            };
            var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:ProjectDolt"] = "Server=127.0.0.1;Database=fixture;User ID=root",
            }).Build();
            var catalog = new FederationProjectCatalog(new FederationOptions { Projects = [enrolled] },
                settings, WorkspacePathNormalizer.Process);

            var found = catalog.Find(path);
            return Task.FromResult(found is null ? null :
                new ProjectEnrollment(found.ProjectId, found.NodeId, found.LocalPath, "dolt"));
        }

        /// <inheritdoc />
        public async Task<int> EditAsync(LocalEdit request)
        {
            using var message = CreateRequest(HttpMethod.Put, request.Id, subject: request.Actor);
            message.Content = JsonContent.Create(new { title = request.Title });
            using var response = await Client.SendAsync(message, TestContext.Current.CancellationToken);
            return (int)response.StatusCode;
        }

        /// <summary>Submits a caller's explicit lease to the actual HTTP TODO endpoint.</summary>
        internal async Task<LeaseReply> EditWithLeaseAsync(string actor, long fence, string title)
        {
            using var message = CreateRequest(HttpMethod.Put, FederationLocalExecutionContract.TodoId,
                new FederationBranchEditToken(actor, fence));
            message.Content = JsonContent.Create(new { title });
            using var response = await Client.SendAsync(message, TestContext.Current.CancellationToken);
            if (response.IsSuccessStatusCode)
                return new LeaseReply((int)response.StatusCode, null);

            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            return new LeaseReply((int)response.StatusCode, body.RootElement.GetProperty("error").GetString());
        }

        /// <inheritdoc />
        public async Task<string> ReadTitleAsync(LocalEdit request)
        {
            using var message = CreateRequest(HttpMethod.Get, request.Id, subject: request.Actor);
            using var response = await Client.SendAsync(message, TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<TodoTitle>(TestContext.Current.CancellationToken);
            return Assert.IsType<TodoTitle>(payload).Title;
        }

        /// <inheritdoc />
        public async Task RestartAsync(string requestedNode)
        {
            Assert.Equal(node, requestedNode);
            await CloseApplicationAsync();
            await Assert.IsType<LocalProjectDoltFixture>(_dolt).RestartAsync(TestContext.Current.CancellationToken);
            await OpenApplicationAsync();
        }

        /// <inheritdoc />
        public async Task<LocalExecutionObservation> ObserveAsync(string requestedNode)
        {
            Assert.Equal(node, requestedNode);
            await using var scope = Host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            Assert.Empty(await db.TodoItems.IgnoreQueryFilters().ToArrayAsync(TestContext.Current.CancellationToken));
            var publications = await db.FederationOutbox.CountAsync(TestContext.Current.CancellationToken);
            var heads = _dolt?.ReadHeads() ?? (FederationLocalExecutionContract.InitialHead, FederationLocalExecutionContract.InitialHead);
            return new LocalExecutionObservation(heads.Item1, heads.Item2, _upstream.Count, publications);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            try
            {
                await CloseApplicationAsync();
            }
            finally
            {
                _dolt?.Dispose();
                if (_ownsWorkspace)
                    Directory.Delete(_workspace, recursive: true);
            }
        }

        /// <summary>Opens the production allocation and alias store on the disposable host control database.</summary>
        internal FederationIdentityStore IdentityStore => Host.Services.GetRequiredService<FederationIdentityStore>();

        /// <summary>Creates an enrolled TODO through the ordinary HTTP route with a generated or requested human ID.</summary>
        /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-OfflineHumanIdPublicationDenied.</remarks>
        internal async Task<string> CreateProvisionalTodoAsync(string requestId, string title, string? requestedHumanId = null)
        {
            using var message = CreateRequest(HttpMethod.Post, string.Empty);
            message.RequestUri = new Uri("/qbrainai/todo", UriKind.Relative);
            message.Content = JsonContent.Create(new { id = requestedHumanId ?? string.Empty, title, section = "Implementation", priority = "Medium", idempotencyKey = requestId });
            using var response = await Client.SendAsync(message, TestContext.Current.CancellationToken);
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.True(response.StatusCode == HttpStatusCode.Created,
                $"Expected a successful TODO create, received {response.StatusCode}: {body}");
            using var document = JsonDocument.Parse(body);
            return Assert.IsType<string>(document.RootElement.GetProperty("item").GetProperty("id").GetString());
        }

        /// <summary>Resets the owned Dolt working set, then reopens the app on a new project branch.</summary>
        internal async Task RevertAndSelectIdentityBranchAsync()
        {
            await CloseApplicationAsync();
            Assert.IsType<LocalProjectDoltFixture>(_dolt).RevertAndCreateIdentityBranch();
            _branch = "feature/identity";
            await OpenApplicationAsync();
        }

        /// <summary>Gets the real independent project working-set fingerprint.</summary>
        internal string WorkingRoot => Assert.IsType<LocalProjectDoltFixture>(_dolt).ReadWorkingRoot();

        /// <summary>Invokes production operational services in the enrolled host.</summary>
        internal async Task RunBackgroundWritersAsync()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var topology = Host.Services.GetRequiredService<IFederationTopologyService>();
            await topology.HeartbeatAsync("fixture-peer", new QBrainAi.Support.Mcp.Services.FederationHeartbeatRequest
            {
                Status = "online",
            }, cancellationToken);

            await using var scope = Host.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceContext>().WorkspacePath = _workspace;
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionLogService>();
            Assert.True(await sessions.OpenSessionAsync("Codex", "Codex-20261206T210000Z-phase2-capture", cancellationToken: cancellationToken));
            await sessions.UpsertTurnAsync("Codex", "Codex-20261206T210000Z-phase2-capture", new QBrainAi.Support.Mcp.Models.UnifiedRequestEntryDto
            {
                RequestId = "req-20261206T210000Z-phase2-automatic-capture",
                Timestamp = DateTimeOffset.UtcNow.ToString("O"),
                QueryText = "Automatic capture during a project checkout",
                Status = "in_progress",
                PlanFile = SessionLogTurnContextValidator.NoneSentinel,
                TodoId = SessionLogTurnContextValidator.NoneSentinel,
            }, cancellationToken);
        }

        /// <summary>Reads the background writes from the relaunched host's permanent control store.</summary>
        internal async Task VerifyBackgroundWritersAsync()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            await using var scope = Host.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            Assert.Null(context.ProjectRoute);
            Assert.True(await context.FederationProxies.AsNoTracking().AnyAsync(
                proxy => proxy.ProxyId == "fixture-peer" && proxy.LastHeartbeatUtc != null, cancellationToken));
            Assert.True(await context.SessionLogs.IgnoreQueryFilters().AsNoTracking().AnyAsync(
                session => session.SessionId == "Codex-20261206T210000Z-phase2-capture", cancellationToken));
            Assert.True(await context.DataAuditLogs.IgnoreQueryFilters().AsNoTracking().AnyAsync(
                entry => entry.EntityKind == nameof(SessionLogEntity), cancellationToken));
        }


        /// <summary>Reads the exact native working root and permanent edit lease without modifying either.</summary>
        internal async Task<SessionActionBranchState> ReadSessionActionBranchStateAsync()
        {
            var lease = Assert.IsType<FederationBranchEditLease>(
                await Leases.ReadAsync(Route.Scope, TestContext.Current.CancellationToken));
            return new SessionActionBranchState(lease.OwnerSessionId, JsonSerializer.Serialize(lease), WorkingRoot);
        }

        /// <summary>Appends a distinct local action through the production operational session-log service.</summary>
        internal async Task AppendSecondAgentActionAsync(string sessionId, string requestId)
        {
            var ct = TestContext.Current.CancellationToken;
            await using var scope = Host.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceContext>().WorkspacePath = _workspace;
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionLogService>();
            Assert.True(await sessions.OpenSessionAsync("Codex", sessionId, cancellationToken: ct));
            await sessions.UpsertTurnAsync("Codex", sessionId, new QBrainAi.Support.Mcp.Models.UnifiedRequestEntryDto
            {
                RequestId = requestId,
                Timestamp = DateTimeOffset.UtcNow.ToString("O"),
                QueryText = "Record a phase-two operational action",
                Status = "in_progress",
                PlanFile = SessionLogTurnContextValidator.NoneSentinel,
                TodoId = SessionLogTurnContextValidator.NoneSentinel,
            }, ct);
            await sessions.UpsertTurnAsync("Codex", sessionId, new QBrainAi.Support.Mcp.Models.UnifiedRequestEntryDto
            {
                RequestId = requestId,
                Status = "in_progress",
                Actions = [new()
                {
                    Order = 1,
                    Type = "design_decision",
                    Status = "completed",
                    Description = FederationLocalEvidenceContract.ActionDescription,
                }],
            }, ct);
        }

        /// <summary>Resolves the authored action and its own audit by the independently persisted turn identifier.</summary>
        internal async Task<(string[] Actions, string[] Audit)> ReadSecondAgentActionAsync(string sessionId, string requestId)
        {
            var ct = TestContext.Current.CancellationToken;
            await using var scope = Host.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceContext>().WorkspacePath = _workspace;
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionLogService>();
            var session = Assert.IsType<QBrainAi.Support.Mcp.Models.UnifiedSessionLogDto>(
                await sessions.GetAsync("Codex", sessionId, ct));
            var turn = Assert.Single(session.Turns!, item => item.RequestId == requestId);
            var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            Assert.Null(control.ProjectRoute);
            var turnId = await control.SessionLogTurns.IgnoreQueryFilters().Where(item =>
                item.RequestId == requestId && item.SessionLog!.SessionId == sessionId).Select(item => item.Id).SingleAsync(ct);
            var rows = await control.DataAuditLogs.IgnoreQueryFilters().AsNoTracking()
                .Where(item => item.EntityKind == nameof(SessionLogActionEntity) && item.Action == "create")
                .ToArrayAsync(ct);
            var audit = new List<string>();
            foreach (var row in rows)
            {
                using var payload = JsonDocument.Parse(Assert.IsType<string>(row.CurrentSnapshotJson));
                if (payload.RootElement.GetProperty(nameof(SessionLogActionEntity.SessionLogTurnId)).GetInt64() == turnId)
                    audit.Add(Assert.IsType<string>(payload.RootElement.GetProperty(nameof(SessionLogActionEntity.Description)).GetString()));
            }

            return (turn.Actions!.Select(action => action.Description!).ToArray(), audit.ToArray());
        }

        /// <summary>Compares the existing status and repair routes against independent control and branch reads.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-010, TR-MCP-TODO-006, FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch.</remarks>
        internal async Task VerifyProjectionFailureAndRepairAsync()
        {
            var ct = TestContext.Current.CancellationToken;
            var path = Path.Combine(_workspace, "docs", "Project", "TODO.yaml");
            var edit = new LocalEdit(node, Route.ProjectId, Route.Branch, FederationLocalExecutionContract.AuthorizedOwner,
                FederationLocalExecutionContract.TodoId, "local");
            Directory.CreateDirectory(path);
            Assert.Equal((int)HttpStatusCode.InternalServerError, await EditAsync(edit));
            var authoritativeTitle = await ReadTitleAsync(edit);
            using var statusRequest = CreateRequest(HttpMethod.Get, string.Empty);
            statusRequest.RequestUri = new Uri("/qbrainai/todo/projection/status", UriKind.Relative);
            using var statusResponse = await Client.SendAsync(statusRequest, ct);
            statusResponse.EnsureSuccessStatusCode();
            var failed = Assert.IsType<TodoProjectionStatusResult>(
                await statusResponse.Content.ReadFromJsonAsync<TodoProjectionStatusResult>(ct));
            Assert.Equal(path, failed.ProjectionTargetPath);
            var failedMetadata = await ReadProjectionMetadataAsync(ct);
            var database = Assert.IsType<LocalProjectDoltFixture>(_dolt);
            var beforeHeads = database.ReadHeads();
            var before = new BranchProjectionState(beforeHeads.Local, beforeHeads.Remote, WorkingRoot);
            var beforeAudit = await AuditLedger.ReadAsync(Route.ProjectId, node, ct);
            Assert.Single(beforeAudit);

            Directory.Delete(path);
            using var repairRequest = CreateRequest(HttpMethod.Post, string.Empty);
            repairRequest.RequestUri = new Uri("/qbrainai/todo/projection/repair", UriKind.Relative);
            using var repairResponse = await Client.SendAsync(repairRequest, ct);
            repairResponse.EnsureSuccessStatusCode();
            var repair = Assert.IsType<TodoProjectionRepairResult>(
                await repairResponse.Content.ReadFromJsonAsync<TodoProjectionRepairResult>(ct));
            Assert.True(repair.Success);
            var completedMetadata = await ReadProjectionMetadataAsync(ct);
            Assert.Null(completedMetadata.LastProjectionFailureMessage);
            Assert.Null(completedMetadata.LastProjectionFailureUtc);
            var afterHeads = database.ReadHeads();
            var after = new BranchProjectionState(afterHeads.Local, afterHeads.Remote, WorkingRoot);
            var afterAudit = await AuditLedger.ReadAsync(Route.ProjectId, node, ct);
            var projectedTitle = ReadProjectedTitle(await File.ReadAllTextAsync(path, ct), edit.Id);
            FederationLocalEvidenceContract.AssertProjectionRepair(new ProjectionRepairEvidence(
                ObserveProjection(failed), ObserveProjection(repair.Status), authoritativeTitle, projectedTitle,
                Assert.IsType<string>(failedMetadata.LastProjectionFailureMessage), failedMetadata.LastProjectionFailureUtc,
                completedMetadata.LastProjectedToYamlUtc, before, after, beforeAudit.Count, afterAudit.Count));
        }

        /// <summary>Reads the machine-local metadata through a fresh control context.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-010, TR-MCP-TODO-006.</remarks>
        private async Task<TodoDocumentMetadataEntity> ReadProjectionMetadataAsync(CancellationToken cancellationToken)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            Assert.Null(control.ProjectRoute);
            control.OverrideWorkspaceId(Route.LocalPath);
            return await control.TodoDocumentMetadata.AsNoTracking().SingleAsync(cancellationToken);
        }

        /// <summary>Reads the exact projected item's title independently of the application.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-010, TR-MCP-TODO-006.</remarks>
        private static string ReadProjectedTitle(string contents, string id)
        {
            using var reader = new StringReader(contents);
            var yaml = new YamlStream();
            yaml.Load(reader);
            var document = Assert.Single(yaml.Documents);
            var target = Assert.Single(document.RootNode.AllNodes.OfType<YamlMappingNode>(), element =>
                element.Children.TryGetValue(new YamlScalarNode("id"), out var value) && value is YamlScalarNode scalar &&
                string.Equals(scalar.Value, id, StringComparison.Ordinal));
            return Assert.IsType<string>(Assert.IsType<YamlScalarNode>(target.Children[new YamlScalarNode("title")]).Value);
        }

        /// <summary>Maps the response to the shared mock and native evidence shape.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-010, TR-MCP-TODO-006.</remarks>
        private static ProjectionEvidence ObserveProjection(TodoProjectionStatusResult status) => new(
            status.AuthoritativeDataSource, status.RepairRequired, status.ProjectionConsistent,
            status.LastProjectionFailure, status.LastProjectionFailureUtc, status.LastProjectedToYamlUtc);

        /// <summary>Reads both schema and contents from the independently reopened cloned Dolt catalog.</summary>
        internal async Task<(string[] Control, string[] Current, string[] Committed, string[] Tables)> ObserveCloneAsync()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            await using var scope = Host.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            context.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = "F:/Fixture/Atlas",
                WorkspacePath = "F:/Fixture/Atlas",
                Name = "fixture-control-only",
            });
            await context.SaveChangesAsync(cancellationToken);
            var saved = await context.Workspaces.AsNoTracking().IgnoreQueryFilters()
                .SingleAsync(row => row.WorkspaceId == "F:/Fixture/Atlas", cancellationToken);
            var tokens = Host.Services.GetRequiredService<WorkspaceTokenService>();
            var fixtureToken = tokens.GenerateToken("F:/Fixture/Atlas");
            var (current, committed, tables) = Assert.IsType<LocalProjectDoltFixture>(_dolt).ReadClone();
            return ([saved.Name, saved.WorkspacePath, fixtureToken], current, committed, tables);
        }

        /// <summary>Resolves expected table names from the independently accepted table classification.</summary>
        internal async Task<string[]> ReadProjectTableClassificationAsync()
        {
            await using var scope = Host.Services.CreateAsyncScope();
            var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await using var resource = typeof(FederationLocalExecutionBindingTests).Assembly
                .GetManifestResourceStream("Federation.Phase0.proposed-storage-classification.json");
            using var classification = await JsonDocument.ParseAsync(Assert.IsAssignableFrom<Stream>(resource),
                cancellationToken: TestContext.Current.CancellationToken);
            var names = classification.RootElement.GetProperty("entities").EnumerateArray()
                .Where(entry => entry.GetProperty("destination").GetString() == "ProjectVersioned")
                .Select(entry => entry.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal);
            return control.Model.GetEntityTypes().Where(entity => names.Contains(entity.ClrType.Name))
                .Select(entity => Assert.IsType<string>(entity.GetTableName())).ToArray();
        }

        /// <summary>Gets the lease store bound to the native host's unversioned database.</summary>
        internal FederationBranchEditLeaseStore Leases => Host.Services.GetRequiredService<FederationBranchEditLeaseStore>();

        /// <summary>Seeds an uncommitted draft whose ownership will be tested independently of the journal.</summary>
        internal void SeedBranchDraft() => Assert.IsType<LocalProjectDoltFixture>(_dolt).SeedBranchDraft();

        /// <summary>Requests an editing lease with the production service and native branch.</summary>
        internal async Task<FederationBranchEditLease> RequestLeaseAsync(string session, string? reviewedRoot = null)
        {
            await using var scope = OpenProjectScope();
            return await Leases.RequestAsync(scope.ServiceProvider.GetRequiredService<McpDbContext>(),
                session, TimeSpan.FromMinutes(1), reviewedRoot, TestContext.Current.CancellationToken);
        }

        /// <summary>Requests an edit lease through the actual authenticated Phase 7 API.</summary>
        /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
        internal async Task<QBrainAi.Client.Models.FederationBranchLeaseReceipt> RequestTransportEditLeaseAsync(
            string actor, string session, Guid requestId)
        {
            var (status, body) = await SendTransportEditLeaseRequestAsync(actor, session, requestId);
            Assert.Equal(HttpStatusCode.OK, status);
            return Assert.IsType<QBrainAi.Client.Models.FederationBranchLeaseReceipt>(
                body.Deserialize<QBrainAi.Client.Models.FederationBranchLeaseReceipt>(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }

        /// <summary>Captures the authenticated lease request's exact status and receipt or refusal.</summary>
        internal async Task<(HttpStatusCode Status, JsonElement Body)> SendTransportEditLeaseRequestAsync(
            string actor, string session, Guid requestId)
        {
            var ct = TestContext.Current.CancellationToken;
            using var request = CreateRequest(HttpMethod.Post, string.Empty, subject: actor);
            request.RequestUri = new Uri(
                $"/qbrainai/federation/projects/{Route.ProjectId:D}/branches/{Uri.EscapeDataString(Route.Branch)}/edit-lease",
                UriKind.Relative);
            request.Content = JsonContent.Create(new { requestId, sessionId = session });
            using var response = await Client.SendAsync(request, ct);
            return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(ct));
        }

        /// <summary>Releases an exact branch edit fence through the production HTTP authorization and control ledger.</summary>
        /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
        internal async Task<QBrainAi.Client.Models.FederationBranchLeaseReleaseReceipt> ReleaseTransportEditLeaseAsync(
            string actor, QBrainAi.Client.Models.FederationBranchSession session, Guid requestId)
        {
            var ct = TestContext.Current.CancellationToken;
            var token = new FederationBranchEditToken(session.SessionId, session.LeaseFence);
            using var request = CreateRequest(HttpMethod.Post, string.Empty, token, actor);
            request.RequestUri = new Uri(
                $"/qbrainai/federation/projects/{session.ProjectId:D}/branches/{Uri.EscapeDataString(session.Branch)}/edit-lease/release",
                UriKind.Relative);
            request.Content = JsonContent.Create(new { requestId });
            using var response = await Client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Assert.IsType<QBrainAi.Client.Models.FederationBranchLeaseReleaseReceipt>(
                await response.Content.ReadFromJsonAsync<QBrainAi.Client.Models.FederationBranchLeaseReleaseReceipt>(ct));
        }

        /// <summary>Reads the REST status envelope independently of the typed client projection.</summary>
        /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
        internal async Task<JsonElement> ReadTransportEditingStatusAsync(string actor)
        {
            var ct = TestContext.Current.CancellationToken;
            using var request = CreateRequest(HttpMethod.Get, string.Empty, subject: actor);
            request.RequestUri = new Uri(
                $"/qbrainai/federation/projects/{Route.ProjectId:D}/status?branch={Uri.EscapeDataString(Route.Branch)}",
                UriKind.Relative);
            using var response = await Client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }

        /// <summary>Opens the same typed command surface used by plugin wrappers with disposable operator authentication.</summary>
        /// <remarks>2026-12-17: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
        internal GenericClientPassthrough CreateOperatorRepl(string actor)
        {
            using var request = CreateRequest(HttpMethod.Get, string.Empty, subject: actor);
            var client = new QBrainAiClient(Client, new QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = request.Headers.GetValues("X-Workspace-Path").Single(),
                BearerToken = issuer!.Issue(actor, admin: true),
            });
            return new GenericClientPassthrough(client);
        }

        /// <summary>Exercises takeover against the authenticated HTTP host with the requested operator role.</summary>
        /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
        internal async Task<(HttpStatusCode Status, JsonElement Body)> SendTakeoverAsync(
            string actor, FederationBranchTakeoverRequest? body, bool admin)
        {
            var ct = TestContext.Current.CancellationToken;
            using var request = CreateRequest(body is null ? HttpMethod.Get : HttpMethod.Post, string.Empty, subject: actor);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", issuer!.Issue(actor, admin));
            request.RequestUri = new Uri(
                $"/qbrainai/federation/projects/{Route.ProjectId:D}/branches/{Uri.EscapeDataString(Route.Branch)}/edit-lease/takeover",
                UriKind.Relative);
            if (body is not null)
                request.Content = JsonContent.Create(body);
            using var response = await Client.SendAsync(request, ct);
            return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(ct));
        }

        /// <summary>Saves a tracked Dolt edit through the production journal, with an optional transaction observation point.</summary>
        internal async Task WriteTrackedAsync(FederationBranchEditToken token, string title, Action? admitted = null)
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            await using var scope = OpenProjectScope(token);
            var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var row = await db.TodoItems.SingleAsync(item => item.Id == FederationLocalExecutionContract.TodoId, cancellationToken);
            row.Title = title;
            if (admitted is not null)
                db.SavingChanges += (_, _) => admitted();

            await db.SaveChangesAsync(cancellationToken);
        }

        /// <summary>Creates a detached domain scope for an exact native branch and edit token.</summary>
        private AsyncServiceScope OpenProjectScope(FederationBranchEditToken? token = null, string? branch = null)
        {
            var scope = Host.Services.CreateAsyncScope();
            var workspace = scope.ServiceProvider.GetRequiredService<WorkspaceContext>();
            workspace.BindProject(branch is null ? Route : Route.ForBranch(branch));
            workspace.ProjectEditToken = token;
            workspace.ProjectActor = token?.SessionId;
            return scope;
        }

        /// <summary>Gets the exact route enrolled in the production application.</summary>
        internal FederationProjectRoute Route => Assert.IsType<FederationProjectRoute>(
            Host.Services.GetRequiredService<FederationProjectCatalog>().Find(_workspace));

        /// <summary>Resolves the host's real QuadBrain transaction coordinator.</summary>
        internal ITurnTransactionCoordinator Coordinator => Host.Services.GetRequiredService<ITurnTransactionCoordinator>();

        /// <summary>Creates a path for an independent hub ledger owned by the fixture.</summary>
        internal string CreateHubLedgerPath() => Directory.CreateDirectory(Path.Combine(_workspace, "independent-hub")).FullName;

        /// <summary>Uses the ordinary authenticated federation control route and verifies durable heartbeat state.</summary>
        internal async Task<HttpStatusCode> SendControlHeartbeatAsync()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            using var request = CreateRequest(HttpMethod.Post, string.Empty);
            request.RequestUri = new Uri("/qbrainai/federation/proxies/phase2-effect-probe/heartbeat", UriKind.Relative);
            request.Content = JsonContent.Create(new { status = "online" });
            using var response = await Client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                await using var scope = Host.Services.CreateAsyncScope();
                var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
                Assert.True(await control.FederationProxies.AsNoTracking().AnyAsync(
                    peer => peer.ProxyId == "phase2-effect-probe" && peer.LastHeartbeatUtc != null,
                    cancellationToken));
            }

            return response.StatusCode;
        }

        /// <summary>Creates a two-commit local history and a one-commit side branch in the owned Dolt fixture.</summary>
        internal (string Initial, string Local, string Side) CreateDivergentStatusHistory() =>
            Assert.IsType<LocalProjectDoltFixture>(_dolt).CreateDivergentStatusHistory();

        /// <summary>Records a public-head observation without contacting a hub or altering local history.</summary>
        internal Task RecordStatusObservationAsync(string head, CancellationToken cancellationToken) =>
            Host.Services.GetRequiredService<FederationLocalHistoryService>()
                .ObservePublishedHeadAsync(Route, head, cancellationToken);

        /// <summary>Gets the production ledger from the currently running origin application.</summary>
        internal FederationAuditLedger AuditLedger => Host.Services.GetRequiredService<FederationAuditLedger>();

        /// <summary>Gets the production dispatcher backed by the permanent local ledger.</summary>
        internal FederationAuditDispatcher AuditDispatcher => Host.Services.GetRequiredService<FederationAuditDispatcher>();

        /// <summary>Reads outbound attempts made through the legacy shared operation transport.</summary>
        /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 and TEST-MCP-236.</remarks>
        internal int LegacyOutboundInvocations => _upstream.Count;

        /// <summary>Calls the ordinary node API as the owner of this exact branch.</summary>
        /// <remarks>2026-12-11: TASK-FEDPH5-004, TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
        internal async Task<(long Generation, Guid ReceiptId)> RequestImmediateSyncAsync(FederationProjectRoute route, Guid requestId)
        {
            var ct = TestContext.Current.CancellationToken;
            using var message = CreateRequest(HttpMethod.Post, string.Empty, subject: route.OwnerSubjectId);
            message.RequestUri = new Uri(
                $"/qbrainai/federation/projects/{route.ProjectId:D}/branches/{Uri.EscapeDataString(route.Branch)}/sync",
                UriKind.Relative);
            message.Content = JsonContent.Create(new { requestId });
            using var response = await Client.SendAsync(message, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var receipt = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(requestId, receipt.GetProperty("requestId").GetGuid());
            return (receipt.GetProperty("desiredGeneration").GetInt64(), receipt.GetProperty("receiptId").GetGuid());
        }

        /// <summary>Replays the same demand through the real MCP session and checks its scope.</summary>
        /// <remarks>2026-12-16: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest and FR-MCP-183 ac-EveryPluginUsesSameContract,
        /// TR-MCP-FEDERATION-006/010 and TEST-MCP-227/231.</remarks>
        internal async Task<(long Generation, Guid ReceiptId)> ReplayImmediateSyncMcpAsync(Guid requestId)
        {
            var ct = TestContext.Current.CancellationToken;
            var owner = Assert.IsType<LocalTokenIssuer>(issuer).Issue(Route.OwnerSubjectId);
            await using var client = await OpenMcpClientAsync(false, true, null, ct, owner);
            var receipt = await CallAsync(client, "federation_sync_request", new
            {
                workspacePath = _workspace, projectId = Route.ProjectId, branch = Route.Branch, requestId,
            });
            Assert.Equal(1, receipt.GetProperty("contractVersion").GetInt32());
            Assert.Equal(Route.ProjectId, receipt.GetProperty("projectId").GetGuid());
            Assert.Equal(Route.Branch, receipt.GetProperty("branch").GetString());
            Assert.Equal(requestId, receipt.GetProperty("requestId").GetGuid());
            return (receipt.GetProperty("desiredGeneration").GetInt64(), receipt.GetProperty("receiptId").GetGuid());
        }

        /// <summary>Returns the currently running fixture application.</summary>
        private WebApplicationFactory<McpApiEntryPoint> Host =>
            _host ?? throw new InvalidOperationException("Start the fixture before using it.");

        /// <summary>Returns the request client bound to this app instance.</summary>
        private HttpClient Client => _client ?? throw new InvalidOperationException("Start the fixture before using it.");

        /// <summary>Uses the local host's generated full workspace key over the ordinary API route.</summary>
        private HttpRequestMessage CreateRequest(HttpMethod method, string id, FederationBranchEditToken? edit = null, string? subject = null)
        {
            var message = new HttpRequestMessage(method, $"/qbrainai/todo/{Uri.EscapeDataString(id)}");
            message.Headers.Add("X-Workspace-Path", WorkspacePathNormalizer.Process.Normalize(_workspace));
            var tokens = Host.Services.GetRequiredService<WorkspaceTokenService>();
            var localKey = tokens.GetToken(_workspace) ?? tokens.GenerateToken(_workspace);
            message.Headers.Add("X-Api-Key", localKey);
            if (issuer is not null && subject is not null)
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", issuer.Issue(subject));
            var token = edit ?? _editToken;
            if (token is not null)
            {
                message.Headers.Add(FederationBranchEditToken.SessionHeader, token.SessionId);
                message.Headers.Add(FederationBranchEditToken.FenceHeader, token.Fence.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return message;
        }

        /// <summary>Starts the ordinary host with a distinct durable SQLite control store and named Dolt connection.</summary>
        /// <remarks>2026-12-07: TASK-FEDPH2-011. Share a migrated control catalog with the native stdio child.</remarks>
        private async Task OpenApplicationAsync()
        {
            var projectConnection = externalProject ?? _dolt?.ProjectConnection;
            _host = new LocalProjectHost(_workspace, node, role, _branch, projectConnection, _upstream, clock, issuer, effects,
                settings, exposeWrapperFixture, controlRequestTimeout);
            // 2026-12-18: TEST-MCP-236. Only explicitly selected installed wrapper fixtures need a real loopback socket.
            if (exposeWrapperFixture)
                _host.UseKestrel(kestrel => kestrel.Listen(System.Net.IPAddress.Loopback, 0));
            _host.ClientOptions.AllowAutoRedirect = false;
            _client = _host.CreateClient();
            await using var scope = _host.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var cancellation = TestContext.Current.CancellationToken;
            if (_migratedControl)
                await database.Database.MigrateAsync(cancellation);
            else
                await database.Database.EnsureCreatedAsync(cancellation);
            var path = WorkspacePathNormalizer.Process.Normalize(_workspace);
            if (await database.Workspaces.FindAsync([path], cancellation) is null)
            {
                database.Workspaces.Add(new WorkspaceEntity
                {
                    WorkspaceId = path,
                    WorkspacePath = path,
                    IsPrimary = true,
                    Name = "Phase 2 test project",
                });
                await database.SaveChangesAsync(cancellation);
            }

            if (editingSession is not null && projectConnection is not null)
            {
                var lease = await RequestLeaseAsync(editingSession);
                _editToken = new FederationBranchEditToken(lease.OwnerSessionId, lease.Fence);
            }
        }

        /// <summary>Disposes the application and HTTP client before reopening native stores.</summary>
        private async Task CloseApplicationAsync()
        {
            _client?.Dispose();
            _client = null;
            if (_host is not null)
            {
                await _host.DisposeAsync();
                _host = null;
            }
        }
    }

    /// <summary>Uses production service registration, workspace auth, middleware, and TODO handlers.</summary>
    private sealed class LocalProjectHost(
        string workspace, string node, string role, string branch, string? dolt, UpstreamObservation upstream,
        LeaseClock? clock, LocalTokenIssuer? issuer, ObservedEffectDependencies? effects,
        IReadOnlyDictionary<string, string?>? additionalSettings, bool exposeWrapperFixture, TimeSpan? controlRequestTimeout)
        : WebApplicationFactory<McpApiEntryPoint>
    {
        /// <inheritdoc />
        protected override IHost CreateHost(IHostBuilder builder)
        {
            var control = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(workspace, "control.db"),
                Pooling = false,
            };
            var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [HostDefaults.EnvironmentKey] = "Test",
                [HostDefaults.ContentRootKey] = workspace,
                ["DataFolder"] = workspace,
                ["Mcp:RepoRoot"] = workspace,
                ["Mcp:DataDirectory"] = workspace,
                ["Mcp:UseInMemoryDatabaseForTests"] = "false",
                ["Mcp:Database:Provider"] = "sqlite",
                ["Mcp:Database:Role"] = "control",
                ["Mcp:Database:Sqlite:ConnectionString"] = control.ConnectionString,
                ["Mcp:GraphRag:Enabled"] = "false",
                ["Mcp:Federation:Enabled"] = "true",
                ["Mcp:Federation:Role"] = role,
                ["Mcp:Federation:HubBaseUrl"] = "http://unavailable.invalid",
                ["Mcp:Port"] = "0",
            };

            if (effects is not null)
                settings["Mcp:TurnTransactions:Enabled"] = "true";

            if (issuer is not null)
            {
                settings["Mcp:Auth:Authority"] = LocalTokenIssuer.Authority;
                settings["Mcp:Auth:Audience"] = LocalTokenIssuer.Audience;
            }

            if (dolt is not null)
            {
                settings["ConnectionStrings:ProjectDolt"] = dolt;
                settings["Mcp:Federation:Projects:0:ProjectId"] = FederationLocalExecutionContract.Atlas.ToString("D");
                settings["Mcp:Federation:Projects:0:NodeId"] = node;
                settings["Mcp:Federation:Projects:0:OwnerSubjectId"] = FederationLocalExecutionContract.AuthorizedOwner;
                settings["Mcp:Federation:Projects:0:SchemaVersion"] = "phase2";
                settings["Mcp:Federation:Projects:0:Branch"] = branch;
                settings["Mcp:Federation:Projects:0:LocalPath"] = workspace;
                settings["Mcp:Federation:Projects:0:ConnectionName"] = "ProjectDolt";
            }
            else
            {
                settings["Mcp:Federation:DefaultTarget"] = "legacy";
                settings["Mcp:Federation:Targets:0:Name"] = "legacy";
                settings["Mcp:Federation:Targets:0:BaseUrl"] = "http://legacy.invalid";
            }

            if (additionalSettings is not null)
            {
                foreach (var (key, value) in additionalSettings)
                    settings[key] = value;
            }

            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(settings));
            return base.CreateHost(builder);
        }

        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient(FederationProxyService.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => new UpstreamHandler(upstream, exposeWrapperFixture));
                // 2026-12-22: TEST-MCP-234 ac-RealHostAcceptanceMatrix. A deliberate gateway outage can exceed
                // the ordinary control request budget while witnesses are collected. The isolated receiver owns that wait.
                if (controlRequestTimeout is { } timeout)
                {
                    services.AddSingleton(provider =>
                    {
                        var configuration = provider.GetRequiredService<IConfiguration>();
                        var federation = configuration.GetRequiredSection(FederationOptions.SectionName).Get<FederationOptions>()
                            ?? throw new InvalidOperationException("The gateway report fixture requires federation options.");
                        return new FederationNodeControlClient(federation, configuration, timeout);
                    });
                }

                if (clock is not null)
                    services.AddSingleton<TimeProvider>(clock);
                if (issuer is not null)
                    services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, issuer.Configure);
                if (effects is not null)
                {
                    services.AddSingleton<IKeyServerManifestService>(effects);
                    services.AddSingleton<IFederationOperationApplyService>(effects);
                    services.AddSingleton<IGitHubCliService>(effects.GitHub);
                }
            });
        }
    }

    /// <summary>Issues signed local tokens for the actual bearer handler without a network identity dependency.</summary>
    private sealed class LocalTokenIssuer(string? scope = null)
    {
        internal const string Authority = "https://disconnected-identity.invalid";
        internal const string Audience = "mcp-server-api";

        private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));

        /// <summary>Configures locally retained discovery data for the actual JWT validator.</summary>
        internal void Configure(JwtBearerOptions options)
        {
            var configuration = new OpenIdConnectConfiguration { Issuer = Authority };
            configuration.SigningKeys.Add(_key);
            options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
        }

        /// <summary>Signs an expiring claim set for the supplied fixture user.</summary>
        internal string Issue(string subject, bool admin = false, bool includeScope = true)
        {
            var claims = new List<Claim> { new("sub", subject) };
            if (includeScope && scope is not null)
                claims.Add(new("scope", scope));
            if (admin)
                claims.Add(new("realm_roles", "admin"));
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Authority,
                Audience = Audience,
                Subject = new ClaimsIdentity(claims),
                Expires = DateTime.UtcNow.AddMinutes(10),
                SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256),
            });
        }
    }

    /// <summary>Provides a deterministic expiry clock without replacing the native database or service.</summary>
    private sealed class LeaseClock : TimeProvider
    {
        private long _ticks = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc).Ticks;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        /// <summary>Moves beyond the fixture's one-minute lease duration.</summary>
        internal void Advance() => Interlocked.Add(ref _ticks, TimeSpan.FromMinutes(2).Ticks);

        /// <summary>Positions the host clock at the exact independently supplied branch observation instant.</summary>
        /// <remarks>2026-12-08: FR-MCP-183 ac-StaleBranchReportedNotDeleted and TEST-MCP-231.</remarks>
        internal void Set(DateTimeOffset time) => Interlocked.Exchange(ref _ticks, time.UtcTicks);
    }

    /// <summary>Binds the shared contract to real SQLite receipts, Dolt mutations and independently observed branch state.</summary>
    private sealed class NativeBranchLeaseProbe(NativeLocalExecutionProbe node, LeaseClock clock) : IBranchEditLeaseProbe
    {
        private readonly TaskCompletionSource _admitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? _write;
        private Task<FederationBranchEditLease>? _takeover;

        private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

        /// <summary>Issues fences one through four through the production service.</summary>
        internal async Task PrepareAsync()
        {
            for (var expected = 1; expected <= 4; expected++)
            {
                var lease = await node.RequestLeaseAsync("agent1");
                Assert.Equal(expected, lease.Fence);
                if (expected < 4)
                    clock.Advance();
            }
        }

        /// <inheritdoc />
        public async Task<BranchReadback> ReadAsync()
        {
            var route = node.Route;
            var lease = Assert.IsType<FederationBranchEditLease>(await node.Leases.ReadAsync(route.Scope, CancellationToken));
            var title = await node.ReadTitleAsync(new LocalEdit("LG", route.ProjectId, route.Branch, lease.OwnerSessionId,
                FederationLocalExecutionContract.TodoId, ""));
            var heads = await node.ObserveAsync("LG");
            var writes = await node.AuditLedger.ReadAsync(route.ProjectId, "LG", CancellationToken);
            return new BranchReadback(lease.OwnerSessionId, lease.Fence, heads.LocalHead, title, writes.Count);
        }

        /// <inheritdoc />
        public async Task<LeaseReply> CommitAsync(string actor, long fence, string expectedHead)
        {
            Assert.Equal(expectedHead, (await node.ObserveAsync("LG")).LocalHead);
            try
            {
                await using var gate = await node.Leases.AdmitAsync(node.Route.Scope,
                    new FederationBranchEditToken(actor, fence), CancellationToken);
                return new LeaseReply(200, null);
            }
            catch (FederationBranchEditException exception)
            {
                return new LeaseReply(409, exception.Code);
            }
        }

        /// <inheritdoc />
        public async Task AdmitHeldWriteAsync(string actor, long fence, string value)
        {
            var cancellationToken = CancellationToken;
            _write = Task.Run(() => node.WriteTrackedAsync(new FederationBranchEditToken(actor, fence), value, () =>
            {
                _admitted.TrySetResult();
                _resume.Task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
            }), cancellationToken);
            await await Task.WhenAny(_admitted.Task, _write).WaitAsync(cancellationToken);
        }

        /// <inheritdoc />
        public void AdvancePastExpiry() => clock.Advance();

        /// <inheritdoc />
        public async Task<bool> RequestAuthorizedTakeoverAsync(string actor)
        {
            var expectedRoot = node.WorkingRoot;
            _takeover = node.RequestLeaseAsync(actor, expectedRoot);
            if (_write is null)
            {
                Assert.Equal(actor, (await _takeover).OwnerSessionId);
                return true;
            }

            // The async call reaches the file-gate contention before returning its incomplete task.
            return _takeover.IsCompleted;
        }

        /// <inheritdoc />
        public async Task ReleaseAndObserveTakeoverAsync()
        {
            _resume.TrySetResult();
            await Assert.IsAssignableFrom<Task>(_write).WaitAsync(CancellationToken);
            var takeover = Assert.IsAssignableFrom<Task<FederationBranchEditLease>>(_takeover);
            var refusal = await Assert.ThrowsAsync<FederationBranchEditException>(() => takeover);
            Assert.Equal("working_set_changed", refusal.Code);
            var reviewed = await node.RequestLeaseAsync("agent2", node.WorkingRoot);
            Assert.Equal(5L, reviewed.Fence);
        }

        /// <inheritdoc />
        public async Task<LeaseReply> EditAsync(string actor, long fence, string value)
        {
            return await node.EditWithLeaseAsync(actor, fence, value);
        }

        /// <summary>Releases the test pause even when a contract assertion fails.</summary>
        internal async Task ReleasePendingWorkAsync()
        {
            _resume.TrySetResult();
            if (_write is not null)
                await _write.WaitAsync(CancellationToken);
        }
    }

    /// <summary>Counts requests at the transport boundary, including failed attempts to the disconnected hub.</summary>
    private sealed class UpstreamObservation(bool responds)
    {
        private int _attempts;

        internal int Count => Volatile.Read(ref _attempts);

        internal HttpResponseMessage Send()
        {
            Interlocked.Increment(ref _attempts);
            if (!responds)
                throw new HttpRequestException("The test hub is disconnected.");
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    /// <summary>Observes only the upstream client while the rest of the request runs against the real host.</summary>
    private sealed class UpstreamHandler(UpstreamObservation observation, bool allowFixtureHealth) : HttpMessageHandler
    {
        /// <summary>Answers only the isolated host liveness check independently of legacy business calls.</summary>
        /// <remarks>2026-12-18: TEST-MCP-236 ac-PluginEffectBoundary. Keeps real marker nonce checks active while
        /// preserving the refusal and call counter for every legacy business request in the installed-wrapper fixture.</remarks>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (allowFixtureHealth && request.Method == HttpMethod.Get &&
                request.RequestUri is { Host: "unavailable.invalid", AbsolutePath: "/health" })
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

            return Task.FromResult(observation.Send());
        }
    }

    /// <summary>Title returned by the ordinary TODO GET.</summary>
    private sealed record TodoTitle(string Title);
}
