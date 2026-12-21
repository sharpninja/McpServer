using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Runs the retained three-writer assertions against native commits, isolated candidates and real owner gates.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
    /// TR-MCP-FEDERATION-005 and TEST-MCP-226. The native SQL stage uses disposable test catalogs.</remarks>
    [Fact]
    public Task ThreeWritersConvergeOnBothValidatedMerges() =>
        Contract.VerifyThreeWriterConvergenceAsync(ObserveConvergenceAsync);

    /// <summary>Builds the exact retained fixture and projects independently observed native values and ancestry.</summary>
    private static async Task<Contract.ThreeWriterObservation> ObserveConvergenceAsync(Contract.ThreeWriterInput input)
    {
        using var aDatabase = new DoltNativeMigrationProbe();
        using var bDatabase = new DoltNativeMigrationProbe();
        using var hDatabase = new DoltNativeMigrationProbe();
        return (await ObserveConvergenceOnPeersAsync(input, aDatabase.ConnectionString, bDatabase.ConnectionString,
            hDatabase.ConnectionString)).Observation;
    }

    /// <summary>Runs the three-writer scenario over the supplied disposable peer catalogs.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
    /// FR-MCP-186 ac-RealHostAcceptanceMatrix, TR-MCP-FEDERATION-005/013, TEST-MCP-226/234.
    /// Report the native commit hashes alongside the contract labels.</remarks>
    internal static async Task<(Contract.ThreeWriterObservation Observation, IReadOnlyDictionary<string, string> Hashes,
        Phase8PublicationEvidence? Publication)>
        ObserveConvergenceOnPeersAsync(Contract.ThreeWriterInput input, string aConnection, string bConnection,
            string hConnection, bool exercisePublication = false)
    {
        var token = TestContext.Current.CancellationToken;
        var stagingPort = new MySqlConnectionStringBuilder(hConnection).Port;
        var directory = Directory.CreateTempSubdirectory("qbrain-fed-three-writers-");
        try
        {
            var controlPath = Path.Combine(directory.FullName, "three-writers.db");
            await using var services = new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={controlPath};Pooling=False"))
                .AddSingleton<FederationNodePollCadence>()
                .BuildServiceProvider();
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
            var gates = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, directory.FullName);
            var ownerApply = new FederationIncomingOwnerApply(gates, TimeProvider.System);
            var project = Guid.NewGuid();
            var schemaVersion = exercisePublication ? FederationProjectRoute.SeedRecoverySchema : "phase3";
            var aRoute = new FederationProjectRoute(project, exercisePublication ? "node-a" : "AA", "owner-a",
                directory.CreateSubdirectory("workspace-a").FullName, schemaVersion, input.Target.Branch, aConnection, exercisePublication ? "LG" : "AA");
            var bRoute = new FederationProjectRoute(project, exercisePublication ? "node-b" : "BB", "owner-b",
                directory.CreateSubdirectory("workspace-b").FullName, schemaVersion, input.Target.Branch, bConnection, exercisePublication ? "PB" : "BB");
            var hRoute = new FederationProjectRoute(project, exercisePublication ? "node-h" : "HH", "owner-h",
                directory.CreateSubdirectory("workspace-h").FullName, schemaVersion, input.Target.Branch, hConnection, exercisePublication ? "LA" : "HH");

            await using var a = new MySqlConnection(aConnection);
            await using var b = new MySqlConnection(bConnection);
            await using var h = new MySqlConnection(hConnection);
            await a.OpenAsync(token);
            await b.OpenAsync(token);
            await h.OpenAsync(token);
            var seedWriter = exercisePublication ? h : a;
            var seedRoute = exercisePublication ? hRoute : aRoute;
            var empty = await FederationHistorySql.ReadStateAsync(seedWriter, token);
            await using (var schema = seedRoute.CreateUntrackedContext())
                await schema.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(token);
            await ScalarAsync(seedWriter, """
                INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                VALUES ('atlas', 'T1', @title, 'Tasks', 'medium', 0, 'standard', 0, 0),
                    ('atlas', 'T2', 'Second', 'Tasks', @priority, 0, 'standard', 0, 1)
                """, token, ("@title", input.BaselineValues.Title), ("@priority", input.BaselineValues.Priority));
            await ScalarAsync(seedWriter, """
                INSERT INTO TodoItemListItems (Id, WorkspaceId, TodoId, ListType, Ordinal, Value)
                VALUES (1, 'atlas', 'T1', 'Description', 0, @description)
                """, token, ("@description", input.BaselineValues.Description));
            var c0 = await CommitWriterAsync(seedWriter, input.Baseline, token);
            var seed = directory.CreateSubdirectory("seed");
            await using (var transfer = new FederationDetachedRefTransfer(seedWriter, seed, ownsSnapshot: false))
                await transfer.PushAsync(seedWriter, input.Target.Branch, token);

            (string A, string B, string H) authored;
            (string First, string Last, Phase8PublicationEvidence? Proof) convergence;
            if (exercisePublication)
            {
                var outcome = await PublishPhase8ConvergenceAsync(gates,
                    services.GetRequiredService<IServiceScopeFactory>(), aRoute, bRoute, hRoute, a, b, h,
                    directory, seed, c0, input, stagingPort, token);
                authored = outcome.Authored;
                convergence = (outcome.First, outcome.Last, outcome.Proof);
            }
            else
            {
                await RestoreBaselineAsync(b, seed, input.Target.Branch, c0, token);
                await RestoreBaselineAsync(h, seed, input.Target.Branch, c0, token);
                authored = await AuthorThreeWritersAsync(input, a, b, h, token);
                var firstMerge = await ApplyPeerAsync(ownerApply, bRoute, b, a, directory.CreateSubdirectory("first"),
                    token, stagingPort: stagingPort);
                var lastMerge = await ApplyPeerAsync(ownerApply, hRoute, h, b, directory.CreateSubdirectory("second"),
                    token, stagingPort: stagingPort);
                Assert.Equal(lastMerge, await ApplyPeerAsync(ownerApply, aRoute, a, h, directory.CreateSubdirectory("to-a"),
                    token, stagingPort: stagingPort));
                Assert.Equal(lastMerge, await ApplyPeerAsync(ownerApply, bRoute, b, h, directory.CreateSubdirectory("to-b"),
                    token, stagingPort: stagingPort));
                convergence = (firstMerge, lastMerge, null);
            }

            var (a1, b1, h1) = authored;
            var (m1, m2, publication) = convergence;

            var labels = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [c0] = input.Baseline, [a1] = input.First.Head, [b1] = input.Second.Head,
                [h1] = input.Hub.Head, [m1] = "M1", [m2] = "M2",
            };
            var first = new Contract.MergeCommit(labels[m1], await ReadParentsAsync(b, m1, labels, token));
            var second = new Contract.MergeCommit(labels[m2], await ReadParentsAsync(h, m2, labels, token));
            return (new(first, second,
            [
                await ReadPeerAsync("A", a, empty.Head, labels, token),
                await ReadPeerAsync("B", b, empty.Head, labels, token),
                await ReadPeerAsync("H", h, empty.Head, labels, token),
            ]), labels.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal), publication);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Commits each peer's assigned change independently of the other two peers.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
    /// TR-MCP-FEDERATION-005 and TEST-MCP-226.</remarks>
    private static async Task<(string A, string B, string H)> AuthorThreeWritersAsync(Contract.ThreeWriterInput input,
        MySqlConnection a, MySqlConnection b, MySqlConnection h, CancellationToken token)
    {
        Assert.Equal("T1.title", input.First.Field);
        Assert.Equal("T1.description", input.Second.Field);
        Assert.Equal("T2.priority", input.Hub.Field);
        await ScalarAsync(a, "UPDATE TodoItems SET Title=@value WHERE Id='T1'", token, ("@value", input.First.Value));
        await ScalarAsync(b, "UPDATE TodoItemListItems SET Value=@value WHERE Id=1", token, ("@value", input.Second.Value));
        await ScalarAsync(h, "UPDATE TodoItems SET Priority=@value WHERE Id='T2'", token, ("@value", input.Hub.Value));
        return (await CommitWriterAsync(a, input.First.Head, token), await CommitWriterAsync(b, input.Second.Head, token),
            await CommitWriterAsync(h, input.Hub.Head, token));
    }

    /// <summary>Creates a descendant from one peer's actual committed ref and hands it to the destination's owner gate.</summary>
    private static async Task<string> ApplyPeerAsync(FederationIncomingOwnerApply apply, FederationProjectRoute route,
        MySqlConnection owner, MySqlConnection peer, DirectoryInfo directory, CancellationToken token,
        Guid epoch = default, FederationSchemaRelease? release = null, uint? stagingPort = null)
    {
        var candidate = await StagePeerAsync(route, owner, peer, directory, token, epoch, release, stagingPort);
        return Assert.IsType<FederationHistoryState>(await apply.TryAdvanceAsync(route, candidate.Captured,
            candidate.Archive, candidate.Branch, candidate.Head, token)).Head;
    }

    /// <summary>Captures the exact local and incoming pins and materializes their verified detached candidate.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TEST-MCP-229.
    /// A caller can advance the native target separately to exercise the normal owner's revalidation.</remarks>
    private static async Task<(FederationHistoryState Captured, DirectoryInfo Archive, string Branch, string Head)>
        StagePeerAsync(FederationProjectRoute route, MySqlConnection owner, MySqlConnection peer,
            DirectoryInfo directory, CancellationToken token, Guid epoch = default, FederationSchemaRelease? release = null,
            uint? stagingPort = null)
    {
        using var isolated = stagingPort is { } port ? new DoltNativeMigrationProbe(port) : new DoltNativeMigrationProbe();
        await using var stage = new MySqlConnection(isolated.ConnectionString);
        await stage.OpenAsync(token);
        var captured = await FederationHistorySql.ReadStateAsync(owner, token);
        var incoming = await FederationHistorySql.ReadStateAsync(peer, token);
        var seed = directory.CreateSubdirectory("peer");
        await using (var transfer = new FederationDetachedRefTransfer(stage, seed, ownsSnapshot: false))
            await transfer.PushAsync(peer, route.Branch, token);
        await RestoreBaselineAsync(stage, seed, route.Branch, incoming.Head, token);
        var archive = directory.CreateSubdirectory("owner");
        await using (var transfer = new FederationDetachedRefTransfer(owner, archive, ownsSnapshot: false))
            await transfer.PushAsync(owner, route.Branch, token);
        var output = directory.CreateSubdirectory("output");
        var (branch, head) = await FederationIncomingCandidateBuilder.BuildAsync(route, isolated.ConnectionString,
            archive, captured.Head, incoming.Head, output, token, epoch, release);
        return (captured, output, branch, head);
    }

    /// <summary>Copies an exact native commit into a disposable fixture catalog and establishes its working ref.</summary>
    private static async Task RestoreBaselineAsync(MySqlConnection destination, DirectoryInfo archive, string branch, string head,
        CancellationToken token)
    {
        await using var transfer = new FederationDetachedRefTransfer(destination, archive, ownsSnapshot: false);
        await transfer.FetchAsync(branch, head, token);
        await ScalarAsync(destination, "CALL DOLT_RESET('--hard', @head)", token, ("@head", head));
    }

    /// <summary>Records one independently authored fixture edit and reads the native commit identity.</summary>
    private static async Task<string> CommitWriterAsync(MySqlConnection writer, string message, CancellationToken token)
    {
        await ScalarAsync(writer, "CALL DOLT_COMMIT('-Am', @message)", token, ("@message", message));
        return (await FederationHistorySql.ReadStateAsync(writer, token)).Head;
    }

    /// <summary>Reads the native parent list for the exact commit used by the retained fixture.</summary>
    private static async Task<IReadOnlyList<string>> ReadParentsAsync(MySqlConnection connection, string head,
        IReadOnlyDictionary<string, string> labels, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@head";
        command.Parameters.AddWithValue("@head", head);
        await using var rows = await command.ExecuteReaderAsync(token);
        var parents = new List<string>();
        while (await rows.ReadAsync(token))
            parents.Add(labels[rows.GetString(0)]);
        return parents;
    }

    /// <summary>Observes the real native clean merge rejected by shared TODO validation, beside separate owner and public refs.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-180 ac-CleanMergeCanFailDomainValidation and TEST-MCP-228.</remarks>
    private static async Task<Contract.DependencyObservation> ObserveRejectedMergeAsync(Contract.DependencyInput input,
        FederationProjectRoute route, MySqlConnection owner, MySqlConnection incoming, string isolatedConnection,
        FederationHistoryState ownerState, FederationHistoryState incomingState, DirectoryInfo ownerArchive,
        DirectoryInfo outputArchive, CancellationToken token)
    {
        Assert.Equal(input.Target.Branch, route.Branch);
        using var publicDatabase = new DoltNativeMigrationProbe();
        await using var publicBranch = new MySqlConnection(publicDatabase.ConnectionString);
        await publicBranch.OpenAsync(token);
        await RestoreBaselineAsync(publicBranch, ownerArchive, route.Branch, ownerState.Head, token);
        var before = await FederationHistorySql.ReadStateAsync(owner, token);
        var failure = await Assert.ThrowsAsync<FederationHistoryException>(() =>
            FederationIncomingCandidateBuilder.BuildAsync(route, isolatedConnection, ownerArchive, ownerState.Head,
                incomingState.Head, outputArchive, token));

        var branch = Assert.IsType<string>(await ScalarAsync(incoming,
            "SELECT name FROM dolt_branches WHERE name LIKE 'integration/incoming-%'", token));
        var settings = new MySqlConnectionStringBuilder(isolatedConnection) { Pooling = false };
        settings.Database += "/" + branch;
        await using var candidate = new MySqlConnection(settings.ConnectionString);
        await candidate.OpenAsync(token);
        var conflicts = new List<string>();
        var edges = new List<Contract.DependencyEdge>();
        await using (var command = candidate.CreateCommand())
        {
            command.CommandText = "SELECT `table` FROM dolt_conflicts";
            await using (var rows = await command.ExecuteReaderAsync(token))
            {
                while (await rows.ReadAsync(token))
                    conflicts.Add(rows.GetString(0));
            }

            command.CommandText = "SELECT TodoId, Value FROM TodoItemListItems WHERE ListType='DependsOn'";
            await using var dependencies = await command.ExecuteReaderAsync(token);
            while (await dependencies.ReadAsync(token))
                edges.Add(new(dependencies.GetString(0), dependencies.GetString(1)));
        }

        var final = await FederationHistorySql.ReadStateAsync(owner, token);
        var actualPublic = await FederationHistorySql.ReadStateAsync(publicBranch, token);
        var count = await ScalarAsync(owner, "SELECT COUNT(*) FROM DOLT_LOG(@range)", token,
            ("@range", before.Head + ".." + final.Head));
        var expectedOwner = ownerState.Head;
        return new(conflicts, edges, failure.Code, before.Head == expectedOwner ? input.LocalHead : before.Head,
            final.Head == expectedOwner ? input.LocalHead : final.Head,
            actualPublic.Head == expectedOwner ? input.LocalHead : actualPublic.Head,
            Convert.ToInt32(count, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Reads the peer's domain state and every committed ancestor since creation of the fixture baseline.</summary>
    private static async Task<Contract.PeerHead> ReadPeerAsync(string node, MySqlConnection connection, string empty,
        IReadOnlyDictionary<string, string> labels, CancellationToken token)
    {
        var state = await FederationHistorySql.ReadStateAsync(connection, token);
        var title = Assert.IsType<string>(await ScalarAsync(connection, "SELECT Title FROM TodoItems WHERE Id='T1'", token));
        var description = Assert.IsType<string>(await ScalarAsync(connection, "SELECT Value FROM TodoItemListItems WHERE Id=1", token));
        var priority = Assert.IsType<string>(await ScalarAsync(connection, "SELECT Priority FROM TodoItems WHERE Id='T2'", token));
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT commit_hash FROM DOLT_LOG(@range) WHERE commit_hash<>@head";
        command.Parameters.AddWithValue("@range", empty + ".." + state.Head);
        command.Parameters.AddWithValue("@head", state.Head);
        await using var rows = await command.ExecuteReaderAsync(token);
        var ancestors = new List<string>();
        while (await rows.ReadAsync(token))
            ancestors.Add(labels[rows.GetString(0)]);
        return new(node, labels[state.Head], new(title, description, priority), ancestors);
    }
}