using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using Conflict = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationConflictReviewContract;
using Merge = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

/// <summary>Binds the TODO merge policy oracle to independent native histories and owner apply.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SafeTodoMergeRules, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Checks independent edits merge and competing priority or completion metadata remain in private review.</summary>
    [Theory]
    [InlineData("T1.title+T1.description")]
    [InlineData("T1.priority")]
    [InlineData("T1.done")]
    public Task NativeTodoMergeFollowsTheApprovedCellPolicy(string field) =>
        Conflict.VerifySafeTodoMergeAsync(ObserveNativeTodoMergeAsync, field);

    /// <summary>Seeds the three contract scenarios, then samples the real live root and exact native disagreement.</summary>
    private static async Task<Conflict.TodoMergeObservation> ObserveNativeTodoMergeAsync(Conflict.TodoMergeInput input)
    {
        var token = TestContext.Current.CancellationToken;
        using var ownerCatalog = new DoltNativeMigrationProbe();
        using var incomingCatalog = new DoltNativeMigrationProbe();
        var root = Directory.CreateTempSubdirectory("qbrain-native-todo-policy-");
        try
        {
            var route = new FederationProjectRoute(Guid.NewGuid(), "BB", "owner-b", root.FullName,
                "phase3", input.Target.Branch, ownerCatalog.ConnectionString);
            await using (var schema = route.CreateUntrackedContext())
                await schema.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(token);

            await using var owner = new MySqlConnection(ownerCatalog.ConnectionString);
            await using var incoming = new MySqlConnection(incomingCatalog.ConnectionString);
            await owner.OpenAsync(token);
            await incoming.OpenAsync(token);
            await ScalarAsync(owner, """
                INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                VALUES ('atlas', 'T1', @title, 'Tasks', @priority, 0, 'standard', 0, 0)
                """, token, ("@title", input.BaseValues.Title), ("@priority", input.BaseValues.Priority));
            await ScalarAsync(owner, """
                INSERT INTO TodoItemListItems (Id, WorkspaceId, TodoId, ListType, Ordinal, Value)
                VALUES (1, 'atlas', 'T1', 'Description', 0, @description)
                """, token, ("@description", input.BaseValues.Description));
            var baseline = await CommitWriterAsync(owner, "common TODO", token);
            var seed = root.CreateSubdirectory("seed");
            await using (var transfer = new FederationDetachedRefTransfer(owner, seed, ownsSnapshot: false))
                await transfer.PushAsync(owner, route.Branch, token);
            await RestoreBaselineAsync(incoming, seed, route.Branch, baseline, token);

            var (ownerEdit, incomingEdit) = input.Fields switch
            {
                "T1.title+T1.description" => ("UPDATE TodoItems SET Title='A' WHERE Id='T1'",
                    "UPDATE TodoItemListItems SET Value='B' WHERE TodoId='T1' AND ListType='Description'"),
                "T1.priority" => ("UPDATE TodoItems SET Priority='medium' WHERE Id='T1'",
                    "UPDATE TodoItems SET Priority='high' WHERE Id='T1'"),
                "T1.done" => ("UPDATE TodoItems SET Done=1, CompletedDate='2026-12-10' WHERE Id='T1'",
                    "UPDATE TodoItems SET Done=1, CompletedDate='2026-12-11' WHERE Id='T1'"),
                _ => throw new ArgumentException("Unknown TODO merge case.", nameof(input)),
            };
            await ScalarAsync(owner, ownerEdit, token);
            var local = await CommitWriterAsync(owner, "B1", token);
            await ScalarAsync(incoming, incomingEdit, token);
            var remote = await CommitWriterAsync(incoming, "A1", token);
            var state = await FederationHistorySql.ReadStateAsync(owner, token);
            var ownerArchive = root.CreateSubdirectory("owner");
            await using (var transfer = new FederationDetachedRefTransfer(owner, ownerArchive, ownsSnapshot: false))
                await transfer.PushAsync(owner, route.Branch, token);

            var handoff = root.CreateSubdirectory("handoff");
            if (input.Fields == "T1.title+T1.description")
            {
                var (candidate, head) = await FederationIncomingCandidateBuilder.BuildAsync(route,
                    incomingCatalog.ConnectionString, ownerArchive, local, remote, handoff, token);
                var file = Path.Combine(root.FullName, "control.db");
                await using var serviceProvider = new ServiceCollection()
                    .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={file};Pooling=False"))
                    .BuildServiceProvider();
                var scopes = serviceProvider.GetRequiredService<IServiceScopeFactory>();
                await using (var context = scopes.CreateAsyncScope())
                    await context.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);

                var clock = TimeProvider.System;
                var apply = new FederationIncomingOwnerApply(new FederationBranchEditLeaseStore(scopes, clock, root.FullName), clock);
                var applied = await apply.TryAdvanceAsync(route, state, handoff, candidate, head, token);
                Assert.Equal(head, applied?.Head);
                Assert.Equal(head, (await FederationHistorySql.ReadStateAsync(owner, token)).Head);
                return new("accepted", "M1", await ReadNativeTodoValuesAsync(owner, token), []);
            }

            var rejection = await Assert.ThrowsAsync<FederationHistoryException>(() => FederationIncomingCandidateBuilder.BuildAsync(
                route, incomingCatalog.ConnectionString, ownerArchive, local, remote, handoff, token));
            Assert.Empty(handoff.EnumerateFileSystemInfos());
            var review = await FederationIncomingCandidateBuilder.ArchiveConflictAsync(route, incomingCatalog.ConnectionString,
                ownerArchive, local, remote, root.CreateSubdirectory("review"), token);
            var settings = new MySqlConnectionStringBuilder(incomingCatalog.ConnectionString);
            settings.Database += "/" + review.CandidateRef;
            await using var readReview = new MySqlConnection(settings.ConnectionString);
            await readReview.OpenAsync(token);
            var conflictingValues = input.Fields == "T1.done"
                ? "SELECT CONCAT(our_CompletedDate, '/', their_CompletedDate) FROM dolt_conflicts_TodoItems"
                : "SELECT CONCAT(our_Priority, '/', their_Priority) FROM dolt_conflicts_TodoItems";
            Assert.Equal(input.Fields == "T1.done" ? "2026-12-10/2026-12-11" : "medium/high",
                await ScalarAsync(readReview, conflictingValues, token));
            Assert.Equal(state, await FederationHistorySql.ReadStateAsync(owner, token));
            Assert.Equal(remote, (await FederationHistorySql.ReadStateAsync(incoming, token)).Head);
            return new(rejection.Code, "B1", await ReadNativeTodoValuesAsync(owner, token), [input.Fields]);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Reads live friendly fields directly from the branch through a native SQL reader.</summary>
    private static async Task<Merge.TodoValues> ReadNativeTodoValuesAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.Title, d.Value, t.Priority FROM TodoItems t
            JOIN TodoItemListItems d ON d.WorkspaceId=t.WorkspaceId AND d.TodoId=t.Id
            WHERE t.Id='T1' AND d.ListType='Description' AND d.Ordinal=0
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        return new(reader.GetString(0), reader.GetString(1), reader.GetString(2));
    }
}