using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase5;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Binds the enrollment oracle to real control storage, with the original public-head fixture.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-001, FR-MCP-176 ac-DifferentHostPathsSameProject,
/// TR-MCP-FEDERATION-003/010, TEST-MCP-224. This verifies durable enrollment and replay.
/// The full network, clone and native remote binding requires the authenticated hub fixture.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationHubEnrollmentStorageTests
{
    /// <summary>Reads the initial enrollment, its exact retry, and the subscription through separate SQLite connections.</summary>
    [Fact]
    public async Task AuthorizedEnrollmentPersistsReceiptAndSubscription()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = "federation_enrollment_" + Guid.NewGuid().ToString("N"),
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
        }.ToString();
        await using var anchor = new SqliteConnection(connectionString);
        await anchor.OpenAsync(cancellationToken);
        var provider = McpDatabaseProviderFactory.CreateOptions("sqlite", connectionString);
        var encryption = new McpDatabaseEncryptionOptions(false, null, null, null, null, null, null);
        await FederationHubControlDbContext.EnsureReadyAsync(
            new McpDatabaseRuntimeOptions(provider, encryption), cancellationToken);

        var store = new FederationHubEnrollmentStore(provider, TimeProvider.System);
        await store.ProvisionAsync(Atlas, "node-a", "owner-a", "schema1", cancellationToken);

        var probe = new EnrollmentProbe(provider, store, cancellationToken);
        await AssertScenarioAsync(EnrollmentScenario.AuthorizedEnrollment, probe);
        Assert.Equal(1, probe.PublicReads);

        var reopened = new FederationHubEnrollmentStore(provider, TimeProvider.System);
        var initial = await store.ReadOrInitializeTargetAsync(Atlas, "feature/search", "C0", cancellationToken);
        var afterRestart = await reopened.ReadOrInitializeTargetAsync(Atlas, "feature/search", "C0", cancellationToken);
        Assert.Equal(initial, afterRestart);
        Assert.NotEqual(Guid.Empty, afterRestart.HubEpoch);
        var error = await Assert.ThrowsAsync<FederationHistoryException>(() =>
            reopened.ReadOrInitializeTargetAsync(Atlas, "feature/search", "unexpectedHead", cancellationToken));
        Assert.Equal("remote_unavailable", error.Code);
    }

    /// <summary>Calls the actual enrollment service and observes its committed data through a separate context.</summary>
    internal sealed class EnrollmentProbe(McpDatabaseProviderOptions provider, FederationHubEnrollmentStore store,
        CancellationToken cancellationToken, string expectedHead = "C0",
        Func<Guid, string, CancellationToken, Task<string>>? readPublicHead = null,
        Func<CancellationToken, Task<string>>? observePublicHead = null) : IEnrollmentProbe
    {
        /// <summary>Counts requests to the known public head boundary.</summary>
        internal int PublicReads { get; private set; }

        /// <inheritdoc />
        public async Task<EnrollmentResponse> EnrollAsync(EnrollmentRequest request)
        {
            var result = await store.EnrollAsync("node-a",
                new(request.RequestId, request.ProjectId, request.Node, request.Owner, request.Branch, request.SchemaVersion),
                ReadPublishedBranchAsync, cancellationToken);
            var recorded = result.Enrollment;
            return new(result.AlreadyEnrolled ? 200 : 201, null,
                new(recorded.RequestId, recorded.ProjectId, recorded.NodeId, recorded.OwnerSubjectId,
                    recorded.Branch, recorded.SchemaVersion), 0, []);
        }

        /// <inheritdoc />
        public async Task<EnrollmentState> ReadAsync()
        {
            await using var observation = FederationHubControlDbContext.Open(provider);
            var memberships = await observation.Set<FederationHubMembership>().AsNoTracking()
                .ToDictionaryAsync(row => row.Key, cancellationToken);
            var subscriptions = await observation.Set<FederationSyncSubscription>().AsNoTracking()
                .ToDictionaryAsync(row => row.Key, cancellationToken);
            var receipts = await observation.Set<FederationEnrollmentReceipt>().AsNoTracking().ToListAsync(cancellationToken);
            var enrolled = receipts.Select(receipt =>
            {
                var subscription = subscriptions[receipt.SubscriptionKey];
                var membership = memberships[subscription.MembershipKey];
                return new EnrollmentRequest(Guid.ParseExact(receipt.RequestId, "D"),
                    Guid.ParseExact(membership.ProjectId, "D"), membership.NodeId, membership.OwnerSubjectId,
                    subscription.Branch, membership.SchemaVersion);
            }).ToArray();
            var branches = subscriptions.Values.Select(row => memberships[row.MembershipKey].NodeId + "/" + row.Branch)
                .Order(StringComparer.Ordinal).ToArray();

            var hubEpoch = await observation.Set<FederationHubEpoch>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            foreach (var subscription in subscriptions.Values)
            {
                Assert.Equal(Assert.IsType<FederationHubEpoch>(hubEpoch).Value, subscription.HubEpoch);
                Assert.Equal(expectedHead, subscription.PublishedHead);
                Assert.Equal(0, subscription.PublishedGeneration);
                Assert.Equal(0, subscription.DesiredGeneration);
                Assert.Equal(0, subscription.NodeReportedGeneration);
                Assert.Null(subscription.NodeAcceptedHead);
            }

            var observedHead = observePublicHead is null ? expectedHead : await observePublicHead(cancellationToken);
            Assert.Equal(expectedHead, observedHead);
            return new([], "C0", enrolled, branches, 0);
        }

        /// <summary>Reads the approved public target and checks its exact scope and observed head.</summary>
        private async Task<FederationHubPublishedTarget> ReadPublishedBranchAsync(
            Guid projectId, string branch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal(Atlas, projectId);
            Assert.Equal("feature/search", branch);
            PublicReads++;
            var head = readPublicHead is null ? expectedHead : await readPublicHead(projectId, branch, token);
            Assert.Equal(expectedHead, head);
            return await store.ReadOrInitializeTargetAsync(projectId, branch, head, token);
        }

        /// <inheritdoc />
        public Task<EnrollmentResponse> CloneAsync(Guid project) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<EnrollmentResponse> FetchAsync(Guid project, bool native) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task RevokeNodeAsync(string node) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<EnrollmentResponse> PublishAsync(Guid project, string branch, string expectedHead, string candidate) =>
            throw new NotSupportedException();
    }
}
