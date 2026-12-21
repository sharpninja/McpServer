using System.Security.Claims;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Services;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Exercises the real first-share journal with independent observations of the native ref.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
public sealed class FederationFirstShareJournalTests
{
    /// <summary>Verifies retry before the ref move and recovery after a ref move without acknowledgement.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplaysTheExactPreparedPublication(bool referenceMovedBeforeInterruption)
    {
        var ct = TestContext.Current.CancellationToken;
        var project = Guid.Parse("20000000-0000-0000-0000-000000000001");
        var requestId = Guid.Parse("20000000-0000-0000-0000-000000000002");
        const string node = "writer-a";
        const string owner = "owner-a";
        const string feature = "feature/search";
        const string baseline = "00000000000000000000000000000000";
        const string candidate = "11111111111111111111111111111111";
        var connectionString = $"Data Source=share-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        await using var anchor = new SqliteConnection(connectionString);
        await anchor.OpenAsync(ct);
        var provider = new McpDatabaseProviderOptions(McpDatabaseProviderKind.Sqlite, "sqlite", connectionString,
            typeof(FederationHubControlDbContext).Assembly.GetName().Name!);
        await using (var schema = FederationHubControlDbContext.Open(provider))
            await schema.Database.EnsureCreatedAsync(ct);

        var store = new FederationHubEnrollmentStore(provider, TimeProvider.System);
        await store.ProvisionAsync(project, node, owner, "s0", ct);
        var main = await store.ReadOrInitializeTargetAsync(project, "main", baseline, ct);
        await store.EnrollAsync(node, new FederationHubEnrollmentRequest(
            Guid.Parse("20000000-0000-0000-0000-000000000003"), project, node, owner, "main", "s0"),
            (_, _, _) => Task.FromResult(main), ct);
        Assert.Null(await store.ReadPreparedPublicationAsync(node, project, feature, requestId, candidate, ct));

        var request = await store.ReserveFirstShareAsync(project, feature, node, requestId, candidate, baseline, ct);
        Assert.Equal(new FederationPublicationRequest(project, feature, requestId, candidate, baseline, main.HubEpoch), request);
        Assert.True(await store.HasFirstShareReservationAsync(node, request, ct));

        // Check the production selector permission while the only enrolled branch is main.
        using var backend = new FederationNativeRemoteCatalog.Backend(project, "atlas/private-fixture", new Uri("https://private.example.test"),
            "https://private.example.test", "fixture-credential", new(project, node, requestId)) { Recovery = request };
        var scope = $"fed.project.{project:D}.publish";
        FederationAuthenticatedNode Grant(string subject, string scopes, Guid uploadRequest) =>
            new(node, subject, new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("scope", scopes),
                new Claim(FederationUploadTokenRequestValidator.Claim, FederationUploadTokenRequestValidator.Binding(project, uploadRequest)),
            ], "fixture")));
        var approvedScope = $"{scope} fed.project.{project:D}.control";
        var approved = Grant(owner, approvedScope, requestId);
        await Assert.ThrowsAsync<FederationHistoryException>(() =>
            FederationNativeRemoteCatalog.EnsurePermissionAsync(backend, approved, store, publish: true, ct));
        backend.MarkRecoveryReady();
        foreach (var wrong in new[]
        {
            Grant(owner, scope, requestId), Grant("owner-b", approvedScope, requestId),
            Grant(owner, approvedScope, Guid.Parse("20000000-0000-0000-0000-000000000004")),
        })
        {
            var denied = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                FederationNativeRemoteCatalog.EnsurePermissionAsync(backend, wrong, store, publish: true, ct));
            Assert.Equal("unauthorized_project", denied.Code);
        }
        await FederationNativeRemoteCatalog.EnsurePermissionAsync(backend, approved, store, publish: true, ct);
        Assert.False(await store.HasBranchMembershipAsync(project, feature, node, owner, ct));
        Assert.Null(await store.ReadPublicationReceiptAsync(node, request, ct));
        var reservation = new FederationHubPublishedTarget(main.HubEpoch, baseline,
            FederationHubEnrollmentStore.UnpublishedFirstShareGeneration);
        var staged = await Assert.ThrowsAsync<FederationHistoryException>(() =>
            store.ReadOrInitializeTargetAsync(project, feature, candidate, ct));
        Assert.Equal("remote_unavailable", staged.Code);

        // The native repo is the boundary under test control. A retry opens the real journal
        // again and uses its recorded request, regardless of where the transport stopped.
        if (referenceMovedBeforeInterruption)
            await store.PreparePublicationAsync(node, request, reservation, ct);
        string? observedFeature = referenceMovedBeforeInterruption ? candidate : null;

        var reopened = new FederationHubEnrollmentStore(provider, TimeProvider.System);
        Assert.Equal(request, await reopened.ReadPreparedPublicationAsync(node, project, feature, requestId, candidate, ct));
        Assert.Null(await reopened.ReadPublicationReceiptAsync(node, request, ct));
        Assert.False(await reopened.HasBranchMembershipAsync(project, feature, node, owner, ct));
        if (observedFeature is null)
        {
            Assert.Equal(request, await reopened.ReserveFirstShareAsync(project, feature, node, requestId, candidate, baseline, ct));
            await reopened.PreparePublicationAsync(node, request, reservation, ct);
            observedFeature = candidate;
        }

        var featureTarget = await reopened.ReadOrInitializeTargetAsync(project, feature, observedFeature, ct);
        Assert.Equal(new FederationHubPublishedTarget(main.HubEpoch, candidate, 1), featureTarget);
        var receipt = Assert.IsType<FederationHubPublicationReceipt>(await reopened.ReadPublicationReceiptAsync(node, request, ct));
        Assert.Equal((requestId, main.HubEpoch, candidate, 1L),
            (receipt.RequestId, receipt.HubEpoch, receipt.PublishedHead, receipt.PublishedGeneration));
        Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
        Assert.True(await reopened.HasBranchMembershipAsync(project, feature, node, owner, ct));
        Assert.Equal(main, await reopened.ReadOrInitializeTargetAsync(project, "main", baseline, ct));
        Assert.Equal(featureTarget, await reopened.ReadOrInitializeTargetAsync(project, feature, candidate, ct));
        Assert.Equal(receipt, await reopened.ReadPublicationReceiptAsync(node, request, ct));
        await using var readback = FederationHubControlDbContext.Open(provider);
        Assert.Equal(1, await readback.Set<FederationHubPublication>().CountAsync(ct));
    }
}
