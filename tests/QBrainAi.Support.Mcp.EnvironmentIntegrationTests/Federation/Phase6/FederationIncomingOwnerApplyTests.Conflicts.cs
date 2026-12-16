using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using Conflict = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationConflictReviewContract;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

/// <summary>Binds the previously validated conflict assertions to native Dolt candidates.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
/// TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Retains exact competing alternatives and leaves both input histories untouched.</summary>
    [Theory]
    [InlineData("T1.priority")]
    [InlineData("T1.title")]
    public Task PrivateNativeReviewPreservesCompetingValues(string field) =>
        Conflict.VerifyConflictAsync(ObserveNativeConflictAsync, field);

    /// <summary>Creates two independent native histories and reads the review artifacts from its detached output.</summary>
    private static async Task<Conflict.ConflictObservation> ObserveNativeConflictAsync(Conflict.ConflictInput input)
    {
        var token = TestContext.Current.CancellationToken;
        using var ownerDatabase = new DoltNativeMigrationProbe();
        using var incomingDatabase = new DoltNativeMigrationProbe();
        using var observerDatabase = new DoltNativeMigrationProbe();
        var directory = Directory.CreateTempSubdirectory("qbrain-review-contract-");
        try
        {
            var route = new FederationProjectRoute(Guid.NewGuid(), "BB", "owner-b", directory.FullName,
                "phase3", input.Target.Branch, ownerDatabase.ConnectionString);
            await using (var schema = route.CreateUntrackedContext())
                await schema.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(token);

            await using var owner = new MySqlConnection(ownerDatabase.ConnectionString);
            await using var incoming = new MySqlConnection(incomingDatabase.ConnectionString);
            await using var observer = new MySqlConnection(observerDatabase.ConnectionString);
            await owner.OpenAsync(token);
            await incoming.OpenAsync(token);
            await observer.OpenAsync(token);
            var isPriority = input.Cell.Field == "T1.priority";
            await ScalarAsync(owner, """
                INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                VALUES ('atlas', 'T1', @title, 'Tasks', @priority, 0, 'standard', 0, 0)
                """, token, ("@title", isPriority ? "old" : input.Cell.Base.Value!),
                ("@priority", isPriority ? input.Cell.Base.Value! : "low"));
            var baseline = await CommitWriterAsync(owner, input.Baseline, token);
            var seed = directory.CreateSubdirectory("seed");
            await using (var transfer = new FederationDetachedRefTransfer(owner, seed, ownsSnapshot: false))
                await transfer.PushAsync(owner, input.Target.Branch, token);
            await RestoreBaselineAsync(incoming, seed, input.Target.Branch, baseline, token);

            var update = isPriority ? "UPDATE TodoItems SET Priority=@value WHERE Id='T1'" :
                "UPDATE TodoItems SET Title=@value WHERE Id='T1'";
            await ScalarAsync(owner, update, token, ("@value", input.Cell.Local.Value!));
            var local = await CommitWriterAsync(owner, input.Local, token);
            if (input.Cell.Incoming.Deleted)
                await ScalarAsync(incoming, "DELETE FROM TodoItems WHERE Id='T1'", token);
            else
                await ScalarAsync(incoming, update, token, ("@value", input.Cell.Incoming.Value!));
            var remote = await CommitWriterAsync(incoming, input.Incoming, token);

            var ownerArchive = directory.CreateSubdirectory("owner");
            await using (var transfer = new FederationDetachedRefTransfer(owner, ownerArchive, ownsSnapshot: false))
                await transfer.PushAsync(owner, input.Target.Branch, token);
            await RestoreBaselineAsync(observer, ownerArchive, input.Target.Branch, local, token);
            var publicBefore = await FederationHistorySql.ReadStateAsync(observer, token);
            var cleanHandoff = directory.CreateSubdirectory("clean-handoff");
            var blocked = await Assert.ThrowsAsync<FederationHistoryException>(() =>
                FederationIncomingCandidateBuilder.BuildAsync(route, incomingDatabase.ConnectionString, ownerArchive,
                    local, remote, cleanHandoff, token));
            Assert.Empty(cleanHandoff.EnumerateFileSystemInfos());
            var reviewArchive = directory.CreateSubdirectory("review");
            var review = await FederationIncomingCandidateBuilder.ArchiveConflictAsync(route,
                incomingDatabase.ConnectionString, ownerArchive, local, remote, reviewArchive, token);

            using var retentionCatalog = new DoltNativeMigrationProbe();
            await using var retentionInspector = new MySqlConnection(retentionCatalog.ConnectionString);
            await retentionInspector.OpenAsync(token);
            var protectedArchive = directory.CreateSubdirectory("protected-archive");
            var rejectedPin = await Assert.ThrowsAsync<FederationHistoryException>(() => FederationReviewArchiveRetention.CopyVerifiedAsync(
                retentionInspector, reviewArchive, protectedArchive, review with { LocalHead = remote }, token));
            Assert.Equal("head_changed", rejectedPin.Code);
            Assert.Empty(protectedArchive.EnumerateFileSystemInfos());

            protectedArchive = await VerifyHubReceiptAsync(directory, route, reviewArchive, retentionCatalog.ConnectionString,
                review, input.Cell, token);
            await using (var transfer = new FederationDetachedRefTransfer(observer, protectedArchive, ownsSnapshot: false))
            {
                var prefix = "review/" + review.Id.ToString("D") + "/";
                Assert.Equal(prefix + "candidate", review.CandidateRef);
                await transfer.FetchAsync(prefix + "base", baseline, token);
                await transfer.FetchAsync(prefix + "local", local, token);
                await transfer.FetchAsync(prefix + "incoming", remote, token);
                await transfer.FetchAsync(review.CandidateRef, review.CandidateHead, token);
                await ScalarAsync(observer, "CALL DOLT_BRANCH(@ref, @head)", token,
                    ("@ref", review.CandidateRef), ("@head", review.CandidateHead));
            }

            await using var inspection = new MySqlConnection(new MySqlConnectionStringBuilder(observerDatabase.ConnectionString)
            {
                Database = new MySqlConnectionStringBuilder(observerDatabase.ConnectionString).Database + "/" + review.CandidateRef,
            }.ConnectionString);
            await inspection.OpenAsync(token);
            var cells = await ReadNativeAlternativesAsync(inspection, isPriority, input.Cell.Field, token);
            var archivedRow = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<FederationReviewRow>>(review.ConflictRows));
            Assert.Equal("TodoItems", archivedRow.Table, ignoreCase: true);
            var column = isPriority ? "Priority" : "Title";
            var compare = Assert.Single(cells);
            Assert.Equal(compare.Base.Value, archivedRow.Base![column].GetString());
            Assert.Equal(compare.Local.Value, archivedRow.Local![column].GetString());
            Assert.Equal(compare.Incoming.Deleted, archivedRow.Incoming is null);
            if (archivedRow.Incoming is not null)
                Assert.Equal(compare.Incoming.Value, archivedRow.Incoming[column].GetString());
            var currentLocal = await FederationHistorySql.ReadStateAsync(owner, token);
            var currentIncoming = await FederationHistorySql.ReadStateAsync(incoming, token);
            Assert.Equal(remote, currentIncoming.Head);
            Assert.False(currentLocal.Dirty);
            Assert.False(currentIncoming.Dirty);
            var labels = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [baseline] = input.Baseline, [local] = input.Local, [remote] = input.Incoming,
            };
            var publicAfter = await FederationHistorySql.ReadStateAsync(observer, token);
            Assert.Equal(publicBefore, publicAfter);
            if (isPriority)
                await VerifyReviewedNativeMoveAsync(directory, route, ownerArchive, incomingDatabase.ConnectionString,
                    review, input.Cell.Local.Value!, token);
            return new(review.Id, blocked.Code, input.Target, [labels[review.BaseHead]], labels[review.LocalHead],
                labels[review.IncomingHead], review.CandidateRef, cells, labels[currentLocal.Head], labels[publicAfter.Head],
                publicBefore.Head == publicAfter.Head ? 0 : 1);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Reads the hub receipt across reopened store scopes and finds its single retained native archive.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    private static async Task<DirectoryInfo> VerifyHubReceiptAsync(DirectoryInfo root, FederationProjectRoute route,
        DirectoryInfo uploaded, string catalog, FederationArchivedConflict review, Conflict.ConflictCell expectedCell, CancellationToken token)
    {
        var databaseFile = Path.Combine(root.FullName, "hub-review.db");
        await using var services = new ServiceCollection()
            .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={databaseFile};Pooling=False"))
            .BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        await using (var creation = scopes.CreateAsyncScope())
            await creation.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);

        var retention = root.CreateSubdirectory("hub-review-retention");
        var scope = new FederationBranchScope(route.ProjectId, route.NodeId, route.Branch);
        var local = new FederationReviewControlStore(scopes, TimeProvider.System);
        var prepared = await local.RecordPendingAsync(scope, review, uploaded, token);
        Assert.Equal(review.Id, prepared.Review.Id);
        Assert.Equal(uploaded.FullName, prepared.ArchivePath);
        var reopenedLocal = new FederationReviewControlStore(scopes, TimeProvider.System);
        var pending = await reopenedLocal.FindPendingAsync(scope, review.LocalHead, review.IncomingHead, token);
        Assert.Equal(review.Id, pending?.Review.Id);
        Assert.Null(await reopenedLocal.FindAsync(scope, review.LocalHead, review.IncomingHead, token));
        Assert.Empty(await reopenedLocal.ReadInboxAsync(scope, token));

        var store = new FederationHubReviewReceiptStore(scopes, TimeProvider.System, retention.FullName);
        var receipt = await store.RetainAsync(scope, review, route.OwnerSubjectId, catalog, uploaded.FullName, token);
        Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
        Assert.Equal(new FederationReviewReceiptBinding(route.ProjectId, route.NodeId, route.Branch,
            review.Id, review.BaseHead, review.LocalHead, review.IncomingHead, review.CandidateHead), receipt.Binding);

        var reopened = new FederationHubReviewReceiptStore(scopes, TimeProvider.System, retention.FullName);
        var replay = await reopened.RetainAsync(scope, review, route.OwnerSubjectId, catalog, uploaded.FullName, token);
        Assert.Equal(receipt, replay);
        var opened = await reopenedLocal.RecordAsync(scope, pending!.Review with { HubReceiptId = receipt.ReceiptId }, token);
        Assert.Equal(receipt.ReceiptId, opened.HubReceiptId);
        var details = Assert.Single(await reopenedLocal.ReadReviewsAsync(scope, review.Id, token));
        Assert.Equal(review.Id, details.ReviewId);
        Assert.Single(details.ConflictingRows);
        var conflict = Assert.Single(details.ConflictingCells);
        Conflict.VerifyWireCell(JsonSerializer.SerializeToElement(conflict, JsonSerializerOptions.Web),
            expectedCell.Field == "T1.priority" ? "Priority" : "Title",
            expectedCell.Base, expectedCell.Local, expectedCell.Incoming);
        Assert.Empty(await reopenedLocal.ReadReviewsAsync(scope with { Branch = "feature" }, review.Id, token));
        Assert.Single(await reopenedLocal.ReadInboxAsync(scope, token));
        var changed = await Assert.ThrowsAsync<FederationHistoryException>(() => reopened.RetainAsync(scope,
            review with { LocalHead = review.IncomingHead }, route.OwnerSubjectId, catalog, uploaded.FullName, token));
        Assert.Equal("request_id_conflict", changed.Code);

        await using var reader = scopes.CreateAsyncScope();
        var database = reader.ServiceProvider.GetRequiredService<McpDbContext>();
        var row = Assert.Single(await database.DataAuditLogs.IgnoreQueryFilters()
            .Where(entry => entry.SourceType == "FederationRetainedReview").ToListAsync(token));
        Assert.Equal(review.Id.ToString("D"), row.RequestId);
        Assert.Equal(route.ProjectId.ToString("D"), row.WorkspaceId);
        var operation = Assert.Single(retention.CreateSubdirectory(route.ProjectId.ToString("N")).EnumerateDirectories());
        return Assert.Single(operation.EnumerateDirectories());
    }

    /// <summary>Exercises the real native resolution, stale denial, owner lease, and exact request replay.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected and ac-SameCellConflictNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    private static async Task VerifyReviewedNativeMoveAsync(DirectoryInfo root, FederationProjectRoute route, DirectoryInfo ownerArchive,
        string incomingCatalog, FederationArchivedConflict review, string localPriority, CancellationToken token)
    {
        using var target = new DoltNativeMigrationProbe();
        var ownerRoute = route.ForIsolatedSeed(target.ConnectionString);
        await using var original = new MySqlConnection(target.ConnectionString);
        await original.OpenAsync(token);
        await RestoreBaselineAsync(original, ownerArchive, route.Branch, review.LocalHead, token);
        var before = await FederationHistorySql.ReadStateAsync(original, token);

        var controlFile = Path.Combine(root.FullName, "resolution-control.db");
        await using var services = new ServiceCollection()
            .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={controlFile};Pooling=False"))
            .BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        await using (var setup = scopes.CreateAsyncScope())
            await setup.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
        var clock = TimeProvider.System;
        var gates = new FederationBranchEditLeaseStore(scopes, clock, root.CreateSubdirectory("resolution-gates").FullName);
        var history = new FederationLocalHistoryService(gates, new FederationCommitIntentStore(scopes, clock),
            new FederationPublishedObservationStore(scopes, clock), value => value, () => true, clock);
        var apply = new FederationIncomingOwnerApply(gates, clock);
        await using var project = ownerRoute.CreateUntrackedContext();
        var lease = await gates.RequestAsync(project, "reviewer", TimeSpan.FromMinutes(3), cancellationToken: token);
        var editor = new FederationBranchEditToken("reviewer", lease.Fence);

        var archive = root.CreateSubdirectory("resolution-handoff");
        var trailer = new FederationCommitTrailer(route.ProjectId, route.NodeId, route.Branch,
            Guid.NewGuid(), review.LocalHead, new string('1', 64)) { IncomingIntegration = true };
        var candidate = await FederationIncomingCandidateBuilder.BuildReviewedAsync(ownerRoute, incomingCatalog, ownerArchive,
            review, archive, trailer, "keep_local", route.OwnerSubjectId, history, token);

        var rejected = await Assert.ThrowsAsync<FederationHistoryException>(() => apply.AdvanceReviewedAsync(ownerRoute, editor,
            before, trailer, archive, candidate.Branch, candidate.Head,
            _ => Task.FromException(new FederationHistoryException("stale_review")), token));
        Assert.Equal("stale_review", rejected.Code);
        Assert.Equal(before, await FederationHistorySql.ReadStateAsync(original, token));
        Assert.Null(await apply.FindReviewReplayAsync(ownerRoute, trailer, token));

        var result = await apply.AdvanceReviewedAsync(ownerRoute, editor, before, trailer, archive, candidate.Branch,
            candidate.Head, _ => Task.CompletedTask, token);
        Assert.False(result.AlreadyApplied);
        Assert.Equal(candidate.Head, result.CommitHash);
        Assert.Equal(localPriority, await ScalarAsync(original, "SELECT Priority FROM TodoItems WHERE Id='T1'", token));
        var replay = await apply.FindReviewReplayAsync(ownerRoute, trailer, token);
        Assert.Equal(new FederationLocalCommitResult(result.CommitHash, AlreadyApplied: true), replay);
    }

    /// <summary>Reads the persisted native conflict table and distinguishes deleted rows from null cells.</summary>
    private static async Task<IReadOnlyList<Conflict.ConflictCell>> ReadNativeAlternativesAsync(MySqlConnection inspection,
        bool priority, string field, CancellationToken token)
    {
        await using var command = inspection.CreateCommand();
        command.CommandText = priority
            ? "SELECT base_Id,our_Id,their_Id,base_Priority,our_Priority,their_Priority FROM dolt_conflicts_TodoItems"
            : "SELECT base_Id,our_Id,their_Id,base_Title,our_Title,their_Title FROM dolt_conflicts_TodoItems";
        await using var reader = await command.ExecuteReaderAsync(token);
        var cells = new List<Conflict.ConflictCell>();
        while (await reader.ReadAsync(token))
        {
            var values = new Conflict.CellValue[3];
            for (var side = 0; side < values.Length; side++)
                values[side] = new(reader.IsDBNull(side), reader.IsDBNull(side + 3) ? null : reader.GetString(side + 3));
            cells.Add(new(field, values[0], values[1], values[2]));
        }
        return cells;
    }

    /// <summary>Checks the original schema alternatives against a fresh replay of the retained exact input refs.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// Uses the Phase 0 B6 divergent column types and retains the pre-commit alternatives.</remarks>
    [Fact]
    public async Task NativeSchemaReviewReplaysRetainedAlternatives()
    {
        var token = TestContext.Current.CancellationToken;
        using var ownerDatabase = new DoltNativeMigrationProbe();
        using var incomingDatabase = new DoltNativeMigrationProbe();
        using var readerDatabase = new DoltNativeMigrationProbe();
        var root = Directory.CreateTempSubdirectory("qbrain-fed-schema-review-");
        try
        {
            var route = new FederationProjectRoute(Guid.NewGuid(), "BB", "owner-b", root.FullName,
                "phase3", "main", ownerDatabase.ConnectionString);
            await using var owner = new MySqlConnection(ownerDatabase.ConnectionString);
            await using var incoming = new MySqlConnection(incomingDatabase.ConnectionString);
            await using var reader = new MySqlConnection(readerDatabase.ConnectionString);
            await owner.OpenAsync(token);
            await incoming.OpenAsync(token);
            await reader.OpenAsync(token);
            await ScalarAsync(owner, "CREATE TABLE todos (id int NOT NULL PRIMARY KEY, title varchar(64) NOT NULL)", token);
            await ScalarAsync(owner, "INSERT INTO todos VALUES (1, '123')", token);
            var common = await CommitWriterAsync(owner, "common schema", token);
            var seed = root.CreateSubdirectory("common");
            await using (var transfer = new FederationDetachedRefTransfer(owner, seed, ownsSnapshot: false))
                await transfer.PushAsync(owner, route.Branch, token);
            await RestoreBaselineAsync(incoming, seed, route.Branch, common, token);

            await ScalarAsync(owner, "ALTER TABLE todos MODIFY COLUMN title varchar(128) NOT NULL", token);
            var local = await CommitWriterAsync(owner, "widen title", token);
            await ScalarAsync(incoming, "ALTER TABLE todos MODIFY COLUMN title int NOT NULL", token);
            var remote = await CommitWriterAsync(incoming, "numeric title", token);
            var ownerArchive = root.CreateSubdirectory("owner");
            await using (var transfer = new FederationDetachedRefTransfer(owner, ownerArchive, ownsSnapshot: false))
                await transfer.PushAsync(owner, route.Branch, token);

            var reviewArchive = root.CreateSubdirectory("review");
            var archived = await FederationIncomingCandidateBuilder.ArchiveConflictAsync(route,
                incomingDatabase.ConnectionString, ownerArchive, local, remote, reviewArchive, token);
            Assert.Equal((common, local, remote), (archived.BaseHead, archived.LocalHead, archived.IncomingHead));
            var prefix = "review/" + archived.Id.ToString("D") + "/";
            await using var archiveRead = new FederationDetachedRefTransfer(reader, reviewArchive, ownsSnapshot: false);
            await archiveRead.FetchAsync(prefix + "base", common, token);
            await archiveRead.FetchAsync(prefix + "local", local, token);
            await archiveRead.FetchAsync(prefix + "incoming", remote, token);
            await archiveRead.FetchAsync(archived.CandidateRef, archived.CandidateHead, token);

            await ScalarAsync(reader, "CALL DOLT_BRANCH('oracle', @head)", token, ("@head", local));
            var settings = new MySqlConnectionStringBuilder(readerDatabase.ConnectionString);
            settings.Database += "/oracle";
            await using var replay = new MySqlConnection(settings.ConnectionString);
            await replay.OpenAsync(token);
            await ScalarAsync(replay, "SET SESSION dolt_allow_commit_conflicts=1", token);
            await ScalarAsync(replay, "START TRANSACTION", token);
            await ScalarAsync(replay, "CALL DOLT_MERGE('--no-commit','--no-ff', @head)", token, ("@head", remote));
            await using var alternatives = replay.CreateCommand();
            alternatives.CommandText = "SELECT base_schema,our_schema,their_schema,description FROM dolt_schema_conflicts WHERE table_name='todos'";
            var schema = Assert.Single(archived.SchemaConflicts!);
            Assert.Equal("todos", schema.Table);
            await using (var values = await alternatives.ExecuteReaderAsync(token))
            {
                Assert.True(await values.ReadAsync(token));
                Assert.Equal(new[] { values.GetString(0), values.GetString(1), values.GetString(2), values.GetString(3) },
                    new[] { schema.BaseSchema, schema.LocalSchema, schema.IncomingSchema, schema.Description });
                Assert.False(await values.ReadAsync(token));
            }

            Assert.Contains("varchar(64)", schema.BaseSchema, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("varchar(128)", schema.LocalSchema, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("int", schema.IncomingSchema, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(local, (await FederationHistorySql.ReadStateAsync(owner, token)).Head);
            Assert.Equal(remote, (await FederationHistorySql.ReadStateAsync(incoming, token)).Head);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
