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

/// <summary>Exercises the owner-side apply boundary with the real branch fence and disposable Dolt history.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
/// TR-MCP-FEDERATION-016 and TEST-MCP-237. The complete worker scenario has separate contract coverage.</remarks>
/// <remarks>2026-12-16: TASK-FEDPH6-006, FR-MCP-180 ac-SameCellConflictNeedsReview,
/// FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-007, TR-MCP-FEDERATION-008,
/// TEST-MCP-228 and TEST-MCP-229. Serialize catalog creation and removal with other native Dolt tests
/// so readers of the shared fixture do not observe transient catalog state.</remarks>
[Collection(DoltNativeCatalogCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Category", "FederationProviders")]
public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Exports a two-parent clean merge, while a dependency cycle never reaches the detached handoff.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
    /// FR-MCP-180 ac-CleanMergeCanFailDomainValidation and TEST-MCP-226/228.</remarks>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NativeCandidateChecksTheCombinedDependencyGraph(bool cycle, bool descendant)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var ownerDatabase = new DoltNativeMigrationProbe();
        using var incomingDatabase = new DoltNativeMigrationProbe();
        var root = Directory.CreateTempSubdirectory("qbrain-fed-incoming-");
        try
        {
            var route = new FederationProjectRoute(Guid.NewGuid(), "AA", "owner-a", root.FullName,
                "phase3", "main", ownerDatabase.ConnectionString);
            await using (var schema = route.CreateUntrackedContext())
            {
                await schema.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(cancellationToken);
                const string seedTodos = """
                    INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                    VALUES ('workspace', 'T1', 'First', 'Tasks', 'medium', 0, 'standard', 0, 0),
                        ('workspace', 'T2', 'Second', 'Tasks', 'medium', 0, 'standard', 0, 1)
                    """;
                await schema.Database.ExecuteSqlRawAsync(seedTodos, cancellationToken);
            }

            await using var owner = new MySqlConnection(ownerDatabase.ConnectionString);
            await using var incoming = new MySqlConnection(incomingDatabase.ConnectionString);
            await owner.OpenAsync(cancellationToken);
            await incoming.OpenAsync(cancellationToken);
            await ScalarAsync(owner, "CALL DOLT_COMMIT('-Am', 'common TODOs')", cancellationToken);
            var baseline = await FederationHistorySql.ReadStateAsync(owner, cancellationToken);
            await using (var transfer = new FederationDetachedRefTransfer(incoming, root.CreateSubdirectory("seed"), ownsSnapshot: false))
            {
                await transfer.PushAsync(owner, "main", cancellationToken);
                await transfer.FetchAsync("main", baseline.Head, cancellationToken);
                await ScalarAsync(incoming, "CALL DOLT_RESET('--hard', @head)", cancellationToken, ("@head", baseline.Head));
            }

            await ScalarAsync(owner,
                "INSERT INTO TodoItemListItems (Id, WorkspaceId, TodoId, ListType, Ordinal, Value) VALUES (1, 'workspace', 'T1', 'DependsOn', 0, 'T2')",
                cancellationToken);
            var original = new FederationCommitTrailer(route.ProjectId, route.NodeId, route.Branch, Guid.NewGuid(),
                baseline.Head, new string('0', 64));
            await ScalarAsync(owner, "CALL DOLT_COMMIT('-Am', @message, '--author', 'Owner <federation@project.invalid>')",
                cancellationToken, ("@message", original.AppendTo("owner adds dependency")));
            // A newer native ref can descend from the valid owner head and still introduce a graph violation.
            if (descendant)
            {
                var latest = await FederationHistorySql.ReadStateAsync(owner, cancellationToken);
                var descendantSeed = root.CreateSubdirectory("descendant-seed");
                await using var transfer = new FederationDetachedRefTransfer(owner, descendantSeed, ownsSnapshot: false);
                await transfer.PushAsync(owner, "main", cancellationToken);
                await RestoreBaselineAsync(incoming, descendantSeed, "main", latest.Head, cancellationToken);
            }

            var incomingEdit = cycle
                ? "INSERT INTO TodoItemListItems (Id, WorkspaceId, TodoId, ListType, Ordinal, Value) VALUES (2, 'workspace', 'T2', 'DependsOn', 0, 'T1')"
                : "UPDATE TodoItems SET Title='Independent edit' WHERE Id='T2'";
            await ScalarAsync(incoming, incomingEdit, cancellationToken);
            await ScalarAsync(incoming, "CALL DOLT_COMMIT('-Am', 'incoming edit')", cancellationToken);
            var ownerState = await FederationHistorySql.ReadStateAsync(owner, cancellationToken);
            var incomingState = await FederationHistorySql.ReadStateAsync(incoming, cancellationToken);
            var ownerArchive = root.CreateSubdirectory("owner-archive");
            var outputArchive = root.CreateSubdirectory("handoff");
            await using (var transfer = new FederationDetachedRefTransfer(owner, ownerArchive, ownsSnapshot: false))
                await transfer.PushAsync(owner, "main", cancellationToken);

            if (cycle)
            {
                await QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract.VerifyDependencyCycleAsync(
                    input => ObserveRejectedMergeAsync(input, route, owner, incoming, incomingDatabase.ConnectionString,
                        ownerState, incomingState, ownerArchive, outputArchive, cancellationToken));
                Assert.Empty(outputArchive.EnumerateFileSystemInfos());
                var reviewArchive = root.CreateSubdirectory("dependency-review");
                var archived = await FederationIncomingCandidateBuilder.ArchiveConflictAsync(route, incomingDatabase.ConnectionString,
                    ownerArchive, ownerState.Head, incomingState.Head, reviewArchive, cancellationToken);
                Assert.Equal("dependency_cycle", archived.ValidationError);

                // 2026-12-15: FR-MCP-180 ac-CleanMergeCanFailDomainValidation, TEST-MCP-228.
                // Reopen the unversioned store and verify the durable rejection is bound to the exact input heads.
                var controlPath = Path.Combine(root.FullName, "domain-review-control.db");
                await using var services = new ServiceCollection()
                    .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={controlPath};Pooling=False"))
                    .BuildServiceProvider();
                var scopes = services.GetRequiredService<IServiceScopeFactory>();
                await using (var scope = scopes.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(cancellationToken);
                var reviewStore = new FederationReviewControlStore(scopes, TimeProvider.System);
                await reviewStore.RecordPendingAsync(route.Scope, archived, reviewArchive, cancellationToken);
                var reopened = new FederationReviewControlStore(scopes, TimeProvider.System);
                var persisted = await reopened.FindPendingAsync(route.Scope, ownerState.Head, incomingState.Head, cancellationToken);
                Assert.NotNull(persisted);
                Assert.Equal(archived, persisted.Review);
                Assert.Equal(reviewArchive.FullName, persisted.ArchivePath);
                Assert.Null(await reopened.FindPendingAsync(route.Scope, incomingState.Head, ownerState.Head, cancellationToken));

                Assert.Equal((descendant ? ownerState.Head : baseline.Head, ownerState.Head, incomingState.Head),
                    (archived.BaseHead, archived.LocalHead, archived.IncomingHead));

                using var readerDatabase = new DoltNativeMigrationProbe();
                await using var reader = new MySqlConnection(readerDatabase.ConnectionString);
                await reader.OpenAsync(cancellationToken);
                await using var review = new FederationDetachedRefTransfer(reader, reviewArchive, ownsSnapshot: false);
                await review.FetchAsync(archived.CandidateRef, archived.CandidateHead, cancellationToken);
                Assert.Equal(2L, await ScalarAsync(reader,
                    "SELECT COUNT(*) FROM TodoItemListItems AS OF @head WHERE ListType='DependsOn'",
                    cancellationToken, ("@head", archived.CandidateHead)));
                Assert.Equal(ownerState, await FederationHistorySql.ReadStateAsync(owner, cancellationToken));
            }
            else
            {
                var (branch, head) = await FederationIncomingCandidateBuilder.BuildAsync(route, incomingDatabase.ConnectionString,
                    ownerArchive, ownerState.Head, incomingState.Head, outputArchive, cancellationToken);
                Assert.NotEqual(ownerState.Head, head);
                Assert.NotEqual(incomingState.Head, head);
                await using var output = new FederationDetachedRefTransfer(owner, outputArchive, ownsSnapshot: false);
                await output.FetchAsync(branch, head, cancellationToken);
                Assert.Equal(2L, await ScalarAsync(owner,
                    "SELECT COUNT(*) FROM dolt_commit_ancestors WHERE commit_hash=@head AND parent_hash IN (@owner, @incoming)",
                    cancellationToken, ("@head", head), ("@owner", ownerState.Head), ("@incoming", incomingState.Head)));
                Assert.Equal("Independent edit", await ScalarAsync(owner,
                    "SELECT Title FROM TodoItems AS OF @head WHERE Id='T2'", cancellationToken, ("@head", head)));
                Assert.Equal("T2", await ScalarAsync(owner,
                    "SELECT Value FROM TodoItemListItems AS OF @head WHERE TodoId='T1'", cancellationToken, ("@head", head)));
                Assert.Equal(ownerState, await FederationHistorySql.ReadStateAsync(owner, cancellationToken));
                await VerifyRecoveredMergeAsync(route, ownerState, outputArchive, branch, head, original.RequestId, cancellationToken);
            }

            Assert.Equal(incomingState, await FederationHistorySql.ReadStateAsync(incoming, cancellationToken));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Proves the owner promotes the detached merge and recovers its publication before the diverged parent.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, TEST-MCP-226. The original parent is recorded without synthesizing a publication receipt.</remarks>
    private static async Task VerifyRecoveredMergeAsync(FederationProjectRoute route, FederationHistoryState ownerState,
        DirectoryInfo archive, string branch, string head, Guid originalRequest, CancellationToken cancellationToken)
    {
        var controlPath = Path.Combine(route.LocalPath, "publication-control.db");
        await using var services = new ServiceCollection()
            .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={controlPath};Pooling=False"))
            .BuildServiceProvider();
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(cancellationToken);

        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var clock = TimeProvider.System;
        var gates = new FederationBranchEditLeaseStore(scopes, clock, route.LocalPath);
        var apply = new FederationIncomingOwnerApply(gates, clock);
        var applied = await apply.TryAdvanceAsync(route, ownerState, archive, branch, head, cancellationToken);
        Assert.Equal(head, applied?.Head);

        var store = new FederationCommitIntentStore(scopes, clock);
        var history = new FederationLocalHistoryService(gates, store, new FederationPublishedObservationStore(scopes, clock),
            value => value, () => true, clock);
        var pending = Assert.Single(await history.RecoverPublicationIntentsAsync(route, cancellationToken));
        Assert.True(pending.IncomingIntegration);
        Assert.Equal(head, pending.Head);
        await using var read = services.CreateAsyncScope();
        var database = read.ServiceProvider.GetRequiredService<McpDbContext>();
        var parentEvents = await database.DataAuditLogs.IgnoreQueryFilters()
            .Where(entry => entry.RequestId == originalRequest.ToString()).ToListAsync(cancellationToken);
        Assert.Equal("publication_pending", Assert.Single(parentEvents).Action);
    }

    /// <summary>Promotes the exact staged commit when clean and refuses to overwrite work admitted while it waits.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExactCandidatePromotionRespectsTheOwnerFence(bool interveningDraft) =>
        interveningDraft
            ? Contract.VerifyAdmittedEditAsync(async input => Assert.IsType<Contract.AdmittedEditObservation>(await ObserveOwnerFenceAsync(input)))
            : ObserveOwnerFenceAsync(null);

    /// <summary>Captures the real fence wait and the independently read owner roots before and after release.</summary>
    private static async Task<Contract.AdmittedEditObservation?> ObserveOwnerFenceAsync(Contract.AdmittedEditInput? input)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var ownerDatabase = new DoltNativeMigrationProbe();
        using var stageDatabase = new DoltNativeMigrationProbe();
        var root = Directory.CreateTempSubdirectory("qbrain-fed-owner-");
        try
        {
            var controlPath = Path.Combine(root.FullName, "control.db");
            await using var services = new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={controlPath};Pooling=False"))
                .BuildServiceProvider();
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(cancellationToken);

            var gates = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, root.FullName);
            var route = new FederationProjectRoute(Guid.NewGuid(), "AA", "owner-a", root.FullName,
                "schema1", "main", ownerDatabase.ConnectionString);
            await using var owner = new MySqlConnection(ownerDatabase.ConnectionString);
            await owner.OpenAsync(cancellationToken);
            await ScalarAsync(owner, "CREATE TABLE Witness (Id INT PRIMARY KEY, Value VARCHAR(30))", cancellationToken);
            await ScalarAsync(owner, "INSERT INTO Witness VALUES (1, 'original')", cancellationToken);
            await ScalarAsync(owner, "CALL DOLT_COMMIT('-Am', 'base')", cancellationToken);
            var baseline = await FederationHistorySql.ReadStateAsync(owner, cancellationToken);

            var seed = root.CreateSubdirectory("seed");
            await using var stage = new MySqlConnection(stageDatabase.ConnectionString);
            await stage.OpenAsync(cancellationToken);
            await using (var transfer = new FederationDetachedRefTransfer(stage, seed, ownsSnapshot: false))
            {
                await transfer.PushAsync(owner, "main", cancellationToken);
                await transfer.FetchAsync("main", baseline.Head, cancellationToken);
                await ScalarAsync(stage, "CALL DOLT_BRANCH('candidate', @head)", cancellationToken, ("@head", baseline.Head));
            }

            var candidateSettings = new MySqlConnectionStringBuilder(stageDatabase.ConnectionString) { Pooling = false };
            candidateSettings.Database += "/candidate";
            await using var candidate = new MySqlConnection(candidateSettings.ConnectionString);
            await candidate.OpenAsync(cancellationToken);
            await ScalarAsync(candidate, "UPDATE Witness SET Value='candidate' WHERE Id=1", cancellationToken);
            await ScalarAsync(candidate, "CALL DOLT_COMMIT('-am', 'candidate')", cancellationToken);
            var candidateState = await FederationHistorySql.ReadStateAsync(candidate, cancellationToken);
            var handoff = root.CreateSubdirectory("handoff");
            await using (var transfer = new FederationDetachedRefTransfer(owner, handoff, ownsSnapshot: false))
                await transfer.PushAsync(candidate, "candidate", cancellationToken);

            var incoming = new FederationIncomingOwnerApply(gates, TimeProvider.System);
            Task<FederationHistoryState?> pending;
            FederationHistoryState during;
            FederationHistoryState admitted;
            var events = new List<string>();
            await using (await gates.EnterAsync(route.Scope, cancellationToken))
            {
                events.Add("edit-admitted");
                pending = incoming.TryAdvanceAsync(route, baseline, handoff, "candidate", candidateState.Head, cancellationToken);
                Assert.False(pending.IsCompleted);
                events.Add("integration-waiting");
                during = await FederationHistorySql.ReadStateAsync(owner, cancellationToken);
                Assert.Equal(baseline, during);
                if (input is not null)
                    await ScalarAsync(owner, "UPDATE Witness SET Value=@draft WHERE Id=1", cancellationToken, ("@draft", input.NewTitle));
                admitted = await FederationHistorySql.ReadStateAsync(owner, cancellationToken);
            }

            events.Add("edit-released");
            // 2026-12-15: TASK-FEDPH6-001, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit, TEST-MCP-237.
            // Observe the owner result after the gate releases, including the actual rejection code.
            var refused = input is null
                ? null
                : await Assert.ThrowsAsync<FederationHistoryException>(() => pending);
            var result = input is null ? await pending : null;
            var finalState = await FederationHistorySql.ReadStateAsync(owner, cancellationToken);
            var value = Assert.IsType<string>(await ScalarAsync(owner, "SELECT Value FROM Witness WHERE Id=1", cancellationToken));
            if (input is null)
            {
                Assert.Equal(candidateState, result);
                Assert.Equal(candidateState, finalState);
                Assert.Equal("candidate", value);
                return null;
            }

            Assert.Equal(input.Target.Branch, route.Branch);
            Assert.NotNull(refused);
            Assert.NotEqual(baseline.WorkingSet, admitted.WorkingSet);
            Assert.True(finalState.Dirty);
            events.Add("fingerprint-reread");
            var count = await ScalarAsync(owner, "SELECT COUNT(*) FROM DOLT_LOG(@range)", cancellationToken,
                ("@range", baseline.Head + ".." + finalState.Head));
            return new(events, during.Head == baseline.Head ? input.LocalHead : during.Head,
                during.WorkingSet == baseline.WorkingSet ? input.InitialFingerprint : during.WorkingSet,
                finalState.WorkingSet == admitted.WorkingSet ? input.NewFingerprint : finalState.WorkingSet,
                refused.Code, finalState.Head == baseline.Head ? input.LocalHead : finalState.Head,
                finalState.WorkingSet == admitted.WorkingSet ? input.NewFingerprint : finalState.WorkingSet,
                value, Convert.ToInt32(count, System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
