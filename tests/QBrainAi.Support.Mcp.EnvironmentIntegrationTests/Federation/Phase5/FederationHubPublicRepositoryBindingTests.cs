using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Binds the approved enrollment oracle to the native public repository and Dolt control catalog.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-001, FR-MCP-176 ac-DifferentHostPathsSameProject,
/// FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TR-MCP-FEDERATION-003/005, TEST-MCP-224/226.
/// The SQL listener and three catalogs are scoped to the disposable integration fixture.
/// 2026-12-11: TR-MCP-NUKE-019 AC-7: Declare the provider-specific cases as integration tests for ownership discovery.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationProviders")]
public sealed class FederationHubPublicRepositoryBindingTests
{
    /// <summary>Verifies that the distinct public ref, durable target and exact enrollment survive an idempotent replay.</summary>
    [Fact]
    public async Task SeparatePublicBranchCreatesDurableDoltSubscription()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var control = new DoltNativeMigrationProbe();
        using var workingCopy = new DoltNativeMigrationProbe();
        using var publicRepository = new DoltNativeMigrationProbe();

        var provider = McpDatabaseProviderFactory.CreateOptions("dolt", control.ConnectionString);
        var encryption = new McpDatabaseEncryptionOptions(false, null, null, null, null, null, null);
        var runtime = new McpDatabaseRuntimeOptions(provider, encryption);
        await FederationHubControlDbContext.EnsureReadyAsync(runtime, cancellationToken);

        await ExecuteAsync(workingCopy.ConnectionString, "CREATE TABLE WorkingDraft (Id INT PRIMARY KEY)", cancellationToken);
        await ExecuteAsync(publicRepository.ConnectionString, "CALL DOLT_BRANCH('feature/search')", cancellationToken);
        var originalHead = await ObserveHeadAsync(publicRepository.ConnectionString, cancellationToken);

        var options = new FederationOptions
        {
            Enabled = true,
            Role = FederationRole.Hub,
            Projects = [new() { ConnectionName = "working" }],
            HubPublicRepositories = [new() { ProjectId = Atlas, ConnectionName = "public" }],
            HubMemberships = [new()
            {
                ProjectId = Atlas,
                NodeId = "node-a",
                OwnerSubjectId = "owner-a",
                SchemaVersion = "schema1",
            }],
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:working"] = workingCopy.ConnectionString,
            ["ConnectionStrings:public"] = publicRepository.ConnectionString,
        }).Build();
        var stores = new FederationHubPublicRepositories(options, configuration, runtime);
        var enrollment = new FederationHubEnrollmentStore(provider, TimeProvider.System);
        await stores.ProvisionMembershipsAsync(enrollment, cancellationToken);

        var probe = new FederationHubEnrollmentStorageTests.EnrollmentProbe(provider, enrollment, cancellationToken,
            originalHead, stores.ReadHeadAsync, token => ObserveHeadAsync(publicRepository.ConnectionString, token));
        await AssertScenarioAsync(EnrollmentScenario.AuthorizedEnrollment, probe);
        Assert.Equal(1, probe.PublicReads);
        Assert.Equal(originalHead, await ObserveHeadAsync(publicRepository.ConnectionString, cancellationToken));
        Assert.Equal(1L, Convert.ToInt64(await ExecuteAsync(workingCopy.ConnectionString,
            "SELECT COUNT(*) FROM dolt_status WHERE table_name = 'WorkingDraft'", cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Repairs a native ref move and returns exactly one receipt after reopening the control store.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-179 ac-MissedNotificationReconciles,
    /// FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TR-MCP-FEDERATION-005/006/008, TEST-MCP-226/227/229.</remarks>
    [Fact]
    public async Task NativeRefMoveRecoversOnePublicationReceipt()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var control = new DoltNativeMigrationProbe();
        using var publicRepository = new DoltNativeMigrationProbe();
        var provider = McpDatabaseProviderFactory.CreateOptions("dolt", control.ConnectionString);
        var runtime = new McpDatabaseRuntimeOptions(provider, new(false, null, null, null, null, null, null));
        await FederationHubControlDbContext.EnsureReadyAsync(runtime, cancellationToken);
        var store = new FederationHubEnrollmentStore(provider, TimeProvider.System);

        const string publicBranch = "main";
        const string node = "node-a";
        const string owner = "owner-a";
        await ExecuteAsync(publicRepository.ConnectionString, "CALL DOLT_BRANCH('candidate')", cancellationToken);
        var expectedHead = Assert.IsType<string>(await ExecuteAsync(publicRepository.ConnectionString,
            "SELECT DOLT_HASHOF('HEAD')", cancellationToken));
        var candidate = new MySqlConnectionStringBuilder(publicRepository.ConnectionString) { Pooling = false };
        candidate.Database += "/candidate";
        await ExecuteAsync(candidate.ConnectionString, "CREATE TABLE CandidateWitness (Id INT PRIMARY KEY)", cancellationToken);
        await ExecuteAsync(candidate.ConnectionString, "CALL DOLT_COMMIT('-Am', 'candidate')", cancellationToken);
        var candidateHead = Assert.IsType<string>(await ExecuteAsync(candidate.ConnectionString, "SELECT DOLT_HASHOF('HEAD')", cancellationToken));

        await store.ProvisionAsync(Atlas, node, owner, "schema1", cancellationToken);
        await store.EnrollAsync(node, new(EnrollmentRequestId, Atlas, node, owner, publicBranch, "schema1"),
            (_, _, token) => store.ReadOrInitializeTargetAsync(Atlas, publicBranch, expectedHead, token), cancellationToken);
        var target = await store.ReadOrInitializeTargetAsync(Atlas, publicBranch, expectedHead, cancellationToken);
        Assert.Equal(0, target.Generation);
        // 2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.
        Assert.Equal(new FederationJoinBase(Atlas, publicBranch, target.HubEpoch, expectedHead, expectedHead),
            await store.ReadJoinBaseAsync(Atlas, node, owner, cancellationToken));
        var foreign = await Assert.ThrowsAsync<FederationHistoryException>(() =>
            store.ReadJoinBaseAsync(Atlas, node, "foreign-owner", cancellationToken));
        Assert.Equal("unauthorized_project", foreign.Code);
        var request = new FederationPublicationRequest(Atlas, publicBranch, Guid.NewGuid(),
            candidateHead, expectedHead, target.HubEpoch);
        await store.PreparePublicationAsync(node, request, target, cancellationToken);
        Assert.Null(await store.ReadPublicationReceiptAsync(node, request, cancellationToken));
        Assert.Equal(expectedHead, await ExecuteAsync(publicRepository.ConnectionString, "SELECT DOLT_HASHOF('HEAD')", cancellationToken));

        await ExecuteAsync(publicRepository.ConnectionString, "CALL DOLT_MERGE('--ff-only', 'candidate')", cancellationToken);
        var observed = Assert.IsType<string>(await ExecuteAsync(publicRepository.ConnectionString,
            "SELECT DOLT_HASHOF('HEAD')", cancellationToken));
        Assert.Equal(candidateHead, observed);

        var reopened = new FederationHubEnrollmentStore(provider, TimeProvider.System);
        var repaired = await reopened.ReadOrInitializeTargetAsync(Atlas, publicBranch, observed, cancellationToken);
        Assert.Equal(new FederationHubPublishedTarget(target.HubEpoch, candidateHead, 1), repaired);
        Assert.Equal(new FederationJoinBase(Atlas, publicBranch, target.HubEpoch, expectedHead, candidateHead),
            await reopened.ReadJoinBaseAsync(Atlas, node, owner, cancellationToken));
        var receipt = Assert.IsType<FederationHubPublicationReceipt>(
            await reopened.ReadPublicationReceiptAsync(node, request, cancellationToken));
        Assert.Equal(request.RequestId, receipt.RequestId);
        Assert.Equal(candidateHead, receipt.PublishedHead);
        Assert.Equal(1, receipt.PublishedGeneration);
        Assert.Equal(receipt, await store.ReadPublicationReceiptAsync(node, request, cancellationToken));
        Assert.Equal(repaired, await store.ReadOrInitializeTargetAsync(Atlas, publicBranch, observed, cancellationToken));

        var rejected = await Assert.ThrowsAsync<FederationHistoryException>(() =>
            store.ReadPublicationReceiptAsync(node, request with { CandidateHead = expectedHead }, cancellationToken));
        Assert.Equal("request_id_conflict", rejected.Code);
        await using var observation = FederationHubControlDbContext.Open(provider);
        var subscription = await observation.Set<FederationSyncSubscription>().AsNoTracking().SingleAsync(cancellationToken);
        Assert.Equal(candidateHead, subscription.PublishedHead);
        Assert.Equal(1, subscription.PublishedGeneration);
        Assert.Equal(1, subscription.DesiredGeneration);
        Assert.Equal(0, subscription.NodeReportedGeneration);
        Assert.Equal(1, await observation.Set<FederationHubPublication>().CountAsync(cancellationToken));
    }

    /// <summary>Transfers committed staging history through a detached file remote using only native Dolt procedures.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote/ac-ConcurrentPublishPreservesBothHistories,
    /// TR-MCP-FEDERATION-005, TEST-MCP-226. The source and target catalogs remain independently SQL served.</remarks>
    [Fact]
    public async Task NativeDetachedHandoffKeepsThePublicHeadUntilFastForward()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var publicRepository = new DoltNativeMigrationProbe();
        using var stagingRepository = new DoltNativeMigrationProbe();
        using var localWorking = new DoltNativeMigrationProbe();
        var handoff = Directory.CreateTempSubdirectory("federation-hub-handoff-");
        try
        {
            await ExecuteAsync(publicRepository.ConnectionString, "CREATE TABLE Witness (Id INT PRIMARY KEY, Value VARCHAR(30))", cancellationToken);
            await ExecuteAsync(publicRepository.ConnectionString, "INSERT INTO Witness VALUES (1, 'initial')", cancellationToken);
            await ExecuteAsync(publicRepository.ConnectionString, "CALL DOLT_COMMIT('-Am', 'base')", cancellationToken);
            var initial = Assert.IsType<string>(await ExecuteAsync(publicRepository.ConnectionString,
                "SELECT DOLT_HASHOF('HEAD')", cancellationToken));
            var remote = new Uri(handoff.FullName).AbsoluteUri;
            await ExecuteAsync(publicRepository.ConnectionString, "CALL DOLT_REMOTE('add', 'handoff', @remote)", cancellationToken, remote);
            await ExecuteAsync(publicRepository.ConnectionString, "CALL DOLT_PUSH('handoff', 'main')", cancellationToken);
            await ExecuteAsync(stagingRepository.ConnectionString, "CALL DOLT_REMOTE('add', 'handoff', @remote)", cancellationToken, remote);
            await ExecuteAsync(stagingRepository.ConnectionString, "CALL DOLT_FETCH('handoff', 'main')", cancellationToken);
            await ExecuteAsync(stagingRepository.ConnectionString, "CALL DOLT_BRANCH('candidate', 'handoff/main')", cancellationToken);
            var candidate = new MySqlConnectionStringBuilder(stagingRepository.ConnectionString) { Pooling = false };
            candidate.Database += "/candidate";
            await ExecuteAsync(candidate.ConnectionString, "UPDATE Witness SET Value='candidate' WHERE Id=1", cancellationToken);
            await ExecuteAsync(candidate.ConnectionString, "CALL DOLT_COMMIT('-am', 'candidate')", cancellationToken);
            var expected = Assert.IsType<string>(await ExecuteAsync(candidate.ConnectionString,
                "SELECT DOLT_HASHOF('HEAD')", cancellationToken));
            await ExecuteAsync(localWorking.ConnectionString, "CREATE TABLE UntouchedDraft (Id INT PRIMARY KEY)", cancellationToken);
            var before = Assert.IsType<string>(await ExecuteAsync(localWorking.ConnectionString,
                "SELECT DOLT_HASHOF_DB('WORKING')", cancellationToken));

            await ExecuteAsync(candidate.ConnectionString, "CALL DOLT_PUSH('handoff', 'candidate:main')", cancellationToken);
            await ExecuteAsync(publicRepository.ConnectionString, "CALL DOLT_FETCH('handoff', 'main')", cancellationToken);
            Assert.Equal(initial, await ExecuteAsync(publicRepository.ConnectionString, "SELECT DOLT_HASHOF('HEAD')", cancellationToken));
            Assert.Equal(expected, await ExecuteAsync(publicRepository.ConnectionString, "SELECT DOLT_HASHOF('handoff/main')", cancellationToken));
            Assert.Equal("initial", await ExecuteAsync(publicRepository.ConnectionString, "SELECT Value FROM Witness WHERE Id=1", cancellationToken));
            await ExecuteAsync(publicRepository.ConnectionString, "CALL DOLT_MERGE('--ff-only', 'handoff/main')", cancellationToken);
            Assert.Equal(expected, await ExecuteAsync(publicRepository.ConnectionString, "SELECT DOLT_HASHOF('HEAD')", cancellationToken));
            Assert.Equal("candidate", await ExecuteAsync(publicRepository.ConnectionString, "SELECT Value FROM Witness WHERE Id=1", cancellationToken));
            Assert.Equal(before, await ExecuteAsync(localWorking.ConnectionString, "SELECT DOLT_HASHOF_DB('WORKING')", cancellationToken));
        }
        finally
        {
            handoff.Delete(recursive: true);
        }
    }

    /// <summary>Reads the committed ref independently of the production catalog for the same branch.</summary>
    private static async Task<string> ObserveHeadAsync(string connection, CancellationToken cancellationToken) =>
        Assert.IsType<string>(await ExecuteAsync(connection, "SELECT DOLT_HASHOF('feature/search')", cancellationToken));

    /// <summary>Runs a fixed SQL statement on a connection belonging to the disposable fixture.</summary>
    private static async Task<object?> ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken,
        string? remote = null)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (remote is not null)
            command.Parameters.AddWithValue("@remote", remote);
        return await command.ExecuteScalarAsync(cancellationToken);
    }
}
