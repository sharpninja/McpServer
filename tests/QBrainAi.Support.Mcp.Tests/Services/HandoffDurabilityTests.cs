using QBrainAi.Support.Mcp.Ingestion;
using QBrainAi.Support.Mcp.Models;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using MsOptions = Microsoft.Extensions.Options.Options;
using NSubstitute;
using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Services;

/// <summary>
/// TEST-HANDOFF-005 / TEST-HANDOFF-007: durable ingest/approval leases, TODO provenance,
/// SaveChanges compensation, and Success/ErrorCode honesty.
/// </summary>
/// <remarks>
/// Test data: one temporary SQLite database file per test in the test's own temporary workspace, opened without
/// connection pooling, so every context (each competing service and the test's own polling) has its own connection
/// to that database, as production does, and SQLite's per-connection rows-affected count belongs to the statement
/// that produced it (triage-report-9b96ada18d72483dad2a3113e455c01b; operator 2026-10-20: "Fix the race in PR 87
/// (Recommended)"; the harness assertion and its negative controls are in <see cref="HandoffTestDatabaseTests"/>).
/// </remarks>
public sealed class HandoffDurabilityTests : IDisposable
{
    private readonly string _workspace;
    private readonly DbContextOptions<McpDbContext> _dbOptions;
    private readonly AdjustableTimeProvider _time = new(new DateTimeOffset(2026, 8, 17, 0, 0, 0, TimeSpan.Zero));
    private readonly FailNextSaveInterceptor _failNextSave = new();

    /// <summary>Creates an isolated SQLite database file in a temporary workspace for durability tests.</summary>
    public HandoffDurabilityTests()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "handoff-durability", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_workspace, "handoff-durability.db"),
            Pooling = false,
        }.ToString();
        _dbOptions = new DbContextOptionsBuilder<McpDbContext>()
            .UseSqlite(connectionString)
            .AddInterceptors(_failNextSave)
            .Options;
        using var db = CreateDb();
        db.Database.EnsureCreated();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_workspace))
            Directory.Delete(_workspace, recursive: true);
    }

    /// <summary>
    /// Harness binding: every context this class creates has its own connection to the class's one test database
    /// (the assertion of <see cref="HandoffTestDatabaseTests"/>, bound to <see cref="CreateDb"/>).
    /// </summary>
    [Fact]
    public void TestDatabase_GivesEachContextItsOwnConnectionToOneDatabase() =>
        HandoffTestDatabaseTests.AssertOwnConnectionsToOneDatabase(CreateDb);

    /// <summary>A live in-flight reservation is not mapped as a completed replay.</summary>
    [Fact]
    public async Task IngestAsync_ConcurrentReplayOfLiveLease_ReturnsInProgressNotReplay()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var extractor = Substitute.For<IHandoffOneShotExtractor>();
        extractor.ExtractAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ci.Arg<CancellationToken>());
                return SuccessfulExtraction(ValidDraft("MCP-HANDOFFDEMO-101"));
            });

        var first = CreateService(extractor, Substitute.For<ITodoService>());
        var second = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-101")), Substitute.For<ITodoService>());
        var request = ContentRequest("lease-live");
        var firstTask = first.IngestAsync(request, TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var replay = await second.IngestAsync(request, TestContext.Current.CancellationToken);
        release.TrySetResult();
        var completed = await firstTask;

        Assert.False(replay.Success);
        Assert.False(replay.Replayed);
        Assert.Equal(HandoffErrorCodes.InProgress, replay.ErrorCode);
        Assert.True(completed.Success, completed.Error);
        Assert.Equal(HandoffReviewState.None, completed.Provenance!.ReviewState);
    }

    /// <summary>A stale processing lease is taken over by a second service instance.</summary>
    [Fact]
    public async Task IngestAsync_StaleLease_IsTakenOverBySecondInstance()
    {
        using (var db = CreateDb())
        {
            db.HandoffIngestionRuns.Add(IncompleteRun("handoff-run-stale", "stale-content", processingOwner: "dead-instance"));
            db.SaveChanges();
        }

        _time.Advance(HandoffLeaseDefaults.Duration + TimeSpan.FromSeconds(1));
        var todo = Substitute.For<ITodoService>();
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-102")), todo);
        var result = await sut.IngestAsync(ContentRequest("stale-content"), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Error);
        Assert.False(result.Replayed);
        Assert.Equal("MCP-HANDOFFDEMO-102", result.Draft!.Id);
        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(nameof(HandoffProcessingState.Terminal), stored.ProcessingState);
        Assert.NotEqual("dead-instance", stored.ProcessingOwner);
    }

    /// <summary>
    /// TR-MCP-USECASE-018 AC-006 binding, decision D6 of
    /// <see cref="QBrainAi.Support.Mcp.Tests.TestSupport.AgeBoundaryContractTests"/>: for each scripted reference time and
    /// each contract row, another instance's processing run whose lease expires at the row's time is taken over by an
    /// ingest at the reference exactly when the contract says (still live at its expiry instant, because only a lease that
    /// expired before now is taken over); a live lease answers in progress. Test data: the contract's times; one
    /// incomplete run per row with its own content, owned by another instance.
    /// </summary>
    /// <returns>A task that completes when every row has been asserted.</returns>
    /// <remarks>2026-11-05, TR-MCP-USECASE-018 AC-006 (appended "The same holds for every age, expiry or staleness decision a unit test checks"): added for the sibling sweep of hostile validation round 12 finding R12-F2 (S36).</remarks>
    [Fact]
    public Task ProcessingLeaseTakeover_UsesScriptedClock() =>
        QBrainAi.Support.Mcp.Tests.TestSupport.AgeBoundaryContractTests.AssertDecisionAsync("D6 handoff processing lease takeover", async (reference, recorded) =>
        {
            var content = "lease-row-" + Guid.NewGuid().ToString("N");
            using (var db = CreateDb())
            {
                var run = IncompleteRun("handoff-run-" + Guid.NewGuid().ToString("N"), content, processingOwner: "other-instance");
                run.ProcessingLeaseExpiresAtUtc = recorded;
                db.HandoffIngestionRuns.Add(run);
                db.SaveChanges();
            }

            _time.Advance(reference - _time.GetUtcNow());
            var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-150")), Substitute.For<ITodoService>());
            var result = await sut.IngestAsync(ContentRequest(content), TestContext.Current.CancellationToken);
            if (!result.Success)
                Assert.Equal(HandoffErrorCodes.InProgress, result.ErrorCode);
            return result.Success;
        });

    /// <summary>Cancellation persists a terminal failed run and then still throws.</summary>
    [Fact]
    public async Task IngestAsync_CancelledAfterReserve_PersistsFailureThenThrows()
    {
        using var cts = new CancellationTokenSource();
        var extractor = Substitute.For<IHandoffOneShotExtractor>();
        extractor.ExtractAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                cts.Cancel();
                ci.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return SuccessfulExtraction(ValidDraft("MCP-HANDOFFDEMO-103"));
            });

        var sut = CreateService(extractor, Substitute.For<ITodoService>());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.IngestAsync(ContentRequest("cancel-me"), cts.Token));

        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(nameof(HandoffReviewState.Failed), stored.ReviewState);
        Assert.Equal(HandoffErrorCodes.Cancelled, stored.ErrorCode);
        Assert.False(stored.Succeeded);
        Assert.Equal(nameof(HandoffProcessingState.Terminal), stored.ProcessingState);
    }

    /// <summary>A crashed Approving claim with an expired lease can be recovered by another instance.</summary>
    [Fact]
    public async Task ApproveAsync_StaleApprovalLease_IsRecoveredBySecondInstance()
    {
        var todo = TrackingTodo();
        var ingest = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-104", 0.9)), todo);
        var pending = await ingest.IngestAsync(ContentRequest("approve-stale", HandoffIngestionMode.RequireReview), TestContext.Current.CancellationToken);
        using (var db = CreateDb())
        {
            var run = db.HandoffIngestionRuns.Single(item => item.RunId == pending.Provenance!.RunId);
            run.ReviewState = nameof(HandoffReviewState.Approving);
            run.ApprovalOwner = "dead-approver";
            run.ApprovalLeaseExpiresAtUtc = _time.GetUtcNow().Subtract(TimeSpan.FromMinutes(1));
            db.SaveChanges();
        }

        var approver = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-104", 0.9)), todo);
        var approved = await approver.ApproveAsync(pending.Provenance!.RunId, new HandoffApprovalRequest { Approved = true, Reviewer = "ops" }, TestContext.Current.CancellationToken);

        Assert.True(approved.Created);
        Assert.Equal(1, todo.CreatedCount);
        Assert.Equal("MCP-HANDOFFDEMO-104", approved.CreatedTodoId);
    }

    /// <summary>Concurrent approvals create exactly one TODO.</summary>
    [Fact]
    public async Task ApproveAsync_TwoInstances_CreateExactlyOneTodo()
    {
        var todo = TrackingTodo();
        var ingest = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-105", 0.9)), todo);
        var pending = await ingest.IngestAsync(ContentRequest("approve-race", HandoffIngestionMode.RequireReview), TestContext.Current.CancellationToken);
        var first = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-105", 0.9)), todo);
        var second = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-105", 0.9)), todo);
        var results = await Task.WhenAll(
            first.ApproveAsync(pending.Provenance!.RunId, new HandoffApprovalRequest { Approved = true, Reviewer = "a" }, TestContext.Current.CancellationToken),
            second.ApproveAsync(pending.Provenance.RunId, new HandoffApprovalRequest { Approved = true, Reviewer = "b" }, TestContext.Current.CancellationToken));

        Assert.Equal(1, todo.CreatedCount);
        Assert.Contains(results, item => item.Created || item.Replayed);
        Assert.All(results, item => Assert.Equal("MCP-HANDOFFDEMO-105", item.CreatedTodoId ?? pending.Draft!.Id));
    }

    /// <summary>Rejection does not create a TODO and persists Rejected.</summary>
    [Fact]
    public async Task ApproveAsync_Rejection_DoesNotCreateTodo()
    {
        var todo = TrackingTodo();
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-106", 0.9)), todo);
        var pending = await sut.IngestAsync(ContentRequest("reject", HandoffIngestionMode.RequireReview), TestContext.Current.CancellationToken);
        var rejected = await sut.ApproveAsync(pending.Provenance!.RunId, new HandoffApprovalRequest { Approved = false, Reviewer = "ops" }, TestContext.Current.CancellationToken);

        Assert.False(rejected.Created);
        Assert.Equal(HandoffReviewState.Rejected, rejected.Provenance!.ReviewState);
        Assert.Equal(0, todo.CreatedCount);
    }

    /// <summary>A TODO created by this run is healed instead of reported as a caller-owned collision.</summary>
    [Fact]
    public async Task IngestAsync_ExistingTodoFromThisRun_HealsInsteadOfColliding()
    {
        var todo = TrackingTodo();
        var first = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-107", 0.9)), todo);
        var created = await first.IngestAsync(ContentRequest("heal-me", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);
        Assert.True(created.Created);
        using (var db = CreateDb())
        {
            var run = db.HandoffIngestionRuns.Single(item => item.RunId == created.Provenance!.RunId);
            run.CreatedTodoId = null;
            run.ReviewState = nameof(HandoffReviewState.None);
            run.Succeeded = false;
            run.ProcessingState = nameof(HandoffProcessingState.Processing);
            run.ProcessingLeaseExpiresAtUtc = _time.GetUtcNow().Subtract(TimeSpan.FromMinutes(1));
            db.SaveChanges();
        }

        var second = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-107", 0.9)), todo);
        var healed = await second.IngestAsync(ContentRequest("heal-me", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);

        Assert.True(healed.Created || healed.Replayed);
        Assert.Equal("MCP-HANDOFFDEMO-107", healed.CreatedTodoId);
        Assert.Equal(1, todo.CreatedCount);
        Assert.DoesNotContain(healed.Diagnostics, item => item.Code == "todo_collision");
    }

    /// <summary>A caller-owned TODO id is a recoverable non-success collision with a stable ErrorCode.</summary>
    [Fact]
    public async Task IngestAsync_CallerOwnedTodoId_IsNonSuccessCollision()
    {
        var todo = TrackingTodo();
        todo.SeedExisting("MCP-HANDOFFDEMO-108", idempotencyKey: "caller-owned");
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-108", 0.9)), todo);
        var result = await sut.IngestAsync(ContentRequest("true-collision", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Created);
        Assert.Equal(HandoffErrorCodes.TodoCollision, result.ErrorCode);
        Assert.True(result.RequiresReview);
        Assert.DoesNotContain(result.Diagnostics, item => item.Severity == HandoffDiagnosticSeverity.Error && item.Code == "todo_collision" && result.Success);
        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(HandoffErrorCodes.TodoCollision, stored.ErrorCode);
        Assert.False(stored.Succeeded);
    }

    /// <summary>Invalid RequireReview drafts are Failed and non-approvable, never Success=true.</summary>
    [Fact]
    public async Task IngestAsync_InvalidRequireReviewDraft_IsFailedAndNotSuccess()
    {
        const string json =
            """{"id":"MCP-HANDOFFDEMO-109","title":"Demo","section":"QBrain.AI","priority":"high","estimate":"2h","description":[" "],"technicalDetails":["   "],"implementationTasks":[{"task":"Write tests","done":false}],"dependsOn":[],"functionalRequirements":["FR-HANDOFF-001"],"technicalRequirements":["TR-HANDOFF-CONTRACT-001"],"confidence":0.9,"unknownSourceNotes":[]}""";
        var sut = CreateService(SuccessfulExtractor(json), TrackingTodo());
        var result = await sut.IngestAsync(ContentRequest("invalid-review", HandoffIngestionMode.RequireReview), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(HandoffReviewState.Failed, result.Provenance!.ReviewState);
        Assert.False(result.RequiresReview);
        Assert.Contains(result.Diagnostics, item => item.Severity == HandoffDiagnosticSeverity.Error);
    }

    /// <summary>GET preserves persisted Success and ErrorCode after a failed collision.</summary>
    [Fact]
    public async Task GetRunAsync_AfterCollision_PreservesPersistedSuccessAndErrorCode()
    {
        var todo = TrackingTodo();
        todo.SeedExisting("MCP-HANDOFFDEMO-110", idempotencyKey: "other");
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-110", 0.9)), todo);
        var created = await sut.IngestAsync(ContentRequest("get-collision", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);
        var loaded = await sut.GetRunAsync(created.Provenance!.RunId, TestContext.Current.CancellationToken);

        Assert.Equal(created.Success, loaded.Success);
        Assert.Equal(created.ErrorCode, loaded.ErrorCode);
        Assert.False(loaded.Success);
        Assert.Equal(HandoffErrorCodes.TodoCollision, loaded.ErrorCode);
    }

    /// <summary>Save failure after TODO creation heals the run from a fresh context without clearing unrelated tracked entities.</summary>
    [Fact]
    public async Task SaveRunAfterTodo_CommitFailure_HealsAndPreservesUnrelatedTrackedEntities()
    {
        var todo = TrackingTodo();
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-111", 0.9)), todo);
        var db = ((HandoffIngestionService)sut).GetType()
            .GetField("_db", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(sut) as McpDbContext;
        Assert.NotNull(db);
        _failNextSave.Unrelated = new AgentDefinitionEntity
        {
            Id = "agent-unrelated",
            WorkspaceId = _workspace,
            DisplayName = "Keep me",
            DefaultLaunchCommand = "dotnet",
            DefaultInstructionFile = "AGENTS.md",
            DefaultBranchStrategy = "feature/x",
            DefaultSeedPrompt = "seed",
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow,
        };
        _failNextSave.FailOnce = true;

        var result = await sut.IngestAsync(ContentRequest("save-fail", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);

        Assert.True(result.Created);
        Assert.Equal("MCP-HANDOFFDEMO-111", result.CreatedTodoId);
        Assert.Equal(EntityState.Added, db.Entry(_failNextSave.Unrelated).State);
        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(nameof(HandoffReviewState.Created), stored.ReviewState);
        Assert.Equal("MCP-HANDOFFDEMO-111", stored.CreatedTodoId);
    }

    /// <summary>Cancellation after TODO creation still persists the Created receipt and then throws.</summary>
    [Fact]
    public async Task SaveRunAfterTodo_CancellationAfterTodo_PersistsCreatedThenThrows()
    {
        var todo = TrackingTodo();
        using var cts = new CancellationTokenSource();
        todo.OnCreated = () => cts.Cancel();
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-112", 0.9)), todo);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.IngestAsync(ContentRequest("cancel-after-todo", HandoffIngestionMode.CreateWhenConfident), cts.Token));

        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(nameof(HandoffReviewState.Created), stored.ReviewState);
        Assert.Equal("MCP-HANDOFFDEMO-112", stored.CreatedTodoId);
        Assert.True(stored.Succeeded);
    }

    /// <summary>P1-1: lease expiry during a live blocked extraction is taken over; the stale owner cannot create or clobber the Created receipt.</summary>
    /// <remarks>
    /// <list type="table">
    /// <item><term>2026-11-04</term><description>TR-MCP-USECASE-018 AC-006 (as appended 2026-11-04 12:20:22: the longest delay of the awaited step is the sum of every real or scripted delay on its path, read from the sources): the bound on the processing-state wait rises from 5 s to 10 s. This wait's condition does not depend on the heartbeat (WaitUntilAsync's own 10 ms poll only), but the five WaitUntilAsync callers take one bound, set by the slowest: the heartbeat-renewal wait of ProcessingLease_RenewsAndFencesTerminalUpdates, 60 ms on its path, which 5 s was 83 times and 10 s is 167 times; the third holistic read before hostile validation round 12 raised the measure (finding d3; operator 2026-11-04: "Fix it"). Assertions unchanged.</description></item>
    /// <item><term>2026-11-04</term><description>TR-MCP-USECASE-018 AC-006 (as appended 2026-11-04 15:29:24: a wait that happens only under a condition the step can meet, such as the 150 ms Microsoft.Data.Sqlite busy retry, counts once for each poll on the path), slice Z3: the bound rises from 10 s to 36 s with the one bound of the five WaitUntilAsync callers, which the heartbeat-renewal wait of ProcessingLease_RenewsAndFencesTerminalUpdates sets: 360 ms on its path under the clause, which 10 s was 28 times and 36 s is 100 times. No other connection writes during this wait, so the clause adds nothing to its own 10 ms path (fourth holistic read before hostile validation round 12, finding g1; operator 2026-11-04: "Strengthen: include them"). Assertions unchanged.</description></item>
    /// </list>
    /// </remarks>
    [Fact]
    public async Task IngestAsync_LeaseExpiresDuringLiveExtraction_TakeoverWinsAndFirstCannotCreate()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstExtractor = Substitute.For<IHandoffOneShotExtractor>();
        firstExtractor.ExtractAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ci.Arg<CancellationToken>());
                return SuccessfulExtraction(ValidDraft("MCP-HANDOFFDEMO-201", 0.9));
            });

        var lease = ShortLease();
        var todo = TrackingTodo();
        var first = CreateService(firstExtractor, todo, lease);
        var second = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-201", 0.9)), todo, lease);
        var request = ContentRequest("live-lease-expiry", HandoffIngestionMode.CreateWhenConfident);
        var firstTask = first.IngestAsync(request, TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () =>
            {
                using var db = CreateDb();
                var run = db.HandoffIngestionRuns.SingleOrDefault();
                return run is not null
                    && run.ProcessingState == nameof(HandoffProcessingState.Processing)
                    && !string.IsNullOrWhiteSpace(run.ProcessingOwner);
            },
            TimeSpan.FromSeconds(36));
        _time.Advance(lease.Duration + TimeSpan.FromSeconds(1));
        var takeover = await second.IngestAsync(request, TestContext.Current.CancellationToken);
        release.TrySetResult();
        var firstResult = await firstTask;

        Assert.True(takeover.Created, takeover.Error);
        Assert.False(firstResult.Created);
        Assert.Equal(HandoffErrorCodes.InProgress, firstResult.ErrorCode);
        Assert.Equal(1, todo.CreatedCount);
        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(nameof(HandoffReviewState.Created), stored.ReviewState);
        Assert.Equal(nameof(HandoffProcessingState.Terminal), stored.ProcessingState);
        Assert.Equal("MCP-HANDOFFDEMO-201", stored.CreatedTodoId);
        Assert.True(stored.Succeeded);
        Assert.Equal(takeover.CreatedTodoId, stored.CreatedTodoId);
    }

    /// <summary>P1-2: an approval lease that expires during a live create is recovered by the second instance; the stale claimant cannot mark Created.</summary>
    /// <remarks>
    /// <list type="table">
    /// <item><term>2026-11-04</term><description>TR-MCP-USECASE-018 AC-006 (as appended 2026-11-04 12:20:22: the longest delay of the awaited step is the sum of every real or scripted delay on its path, read from the sources): the bound on the takeover-owner wait rises from 5 s to 10 s, and WaitForApprovalOwnerAsync's bound with it. These waits' conditions do not depend on the heartbeat (WaitUntilAsync's own 10 ms poll only), but the five WaitUntilAsync callers take one bound, set by the slowest: the heartbeat-renewal wait of ProcessingLease_RenewsAndFencesTerminalUpdates, 60 ms on its path, which 5 s was 83 times and 10 s is 167 times; the third holistic read before hostile validation round 12 raised the measure (finding d3; operator 2026-11-04: "Fix it"). Assertions unchanged.</description></item>
    /// <item><term>2026-11-04</term><description>TR-MCP-USECASE-018 AC-006 (as appended 2026-11-04 15:29:24: a wait that happens only under a condition the step can meet, such as the 150 ms Microsoft.Data.Sqlite busy retry, counts once for each poll on the path), slice Z3: the takeover-owner bound rises from 10 s to 36 s, and WaitForApprovalOwnerAsync's bound with it, with the one bound of the five WaitUntilAsync callers, which the heartbeat-renewal wait of ProcessingLease_RenewsAndFencesTerminalUpdates sets: 360 ms on its path under the clause, which 10 s was 28 times and 36 s is 100 times. Each claim here commits before its task returns, so no other connection writes during these waits and the clause adds nothing to their own 10 ms paths (fourth holistic read before hostile validation round 12, finding g1; operator 2026-11-04: "Strengthen: include them"). Assertions unchanged.</description></item>
    /// </list>
    /// </remarks>
    [Fact]
    public async Task ApproveAsync_LeaseExpiresDuringLiveCreate_SecondInstanceWins()
    {
        var lease = ShortLease();
        var todo = TrackingTodo();
        todo.CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ingest = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-202", 0.9)), todo, lease);
        var pending = await ingest.IngestAsync(ContentRequest("live-approve-expiry", HandoffIngestionMode.RequireReview), TestContext.Current.CancellationToken);
        var first = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-202", 0.9)), todo, lease);
        var firstTask = first.ApproveAsync(pending.Provenance!.RunId, new HandoffApprovalRequest { Approved = true, Reviewer = "a" }, TestContext.Current.CancellationToken);
        var firstOwner = await WaitForApprovalOwnerAsync(pending.Provenance.RunId);
        _time.Advance(lease.Duration + TimeSpan.FromSeconds(1));
        var second = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-202", 0.9)), todo, lease);
        var secondTask = second.ApproveAsync(pending.Provenance.RunId, new HandoffApprovalRequest { Approved = true, Reviewer = "b" }, TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () =>
            {
                using var db = CreateDb();
                var run = db.HandoffIngestionRuns.Single(item => item.RunId == pending.Provenance.RunId);
                return !string.IsNullOrWhiteSpace(run.ApprovalOwner)
                    && !string.Equals(run.ApprovalOwner, firstOwner, StringComparison.Ordinal);
            },
            TimeSpan.FromSeconds(36));
        todo.CreateGate.TrySetResult();
        var takeover = await secondTask;
        var firstResult = await firstTask;

        Assert.True(takeover.Created, takeover.Error);
        Assert.False(firstResult.Created);
        Assert.Equal(HandoffErrorCodes.LostOwnership, firstResult.ErrorCode);
        Assert.Equal(1, todo.CreatedCount);
        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(nameof(HandoffReviewState.Created), stored.ReviewState);
        Assert.Equal("MCP-HANDOFFDEMO-202", stored.CreatedTodoId);
        Assert.True(stored.Succeeded);
    }

    /// <summary>P1-2: a live approval claimant is not overwritten by a stale second claim.</summary>
    [Fact]
    public async Task ApproveAsync_LiveClaimant_RejectsStaleSecondClaim()
    {
        var todo = TrackingTodo();
        todo.CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ingest = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-203", 0.9)), todo);
        var pending = await ingest.IngestAsync(ContentRequest("stale-claimant", HandoffIngestionMode.RequireReview), TestContext.Current.CancellationToken);
        var first = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-203", 0.9)), todo);
        var firstTask = first.ApproveAsync(pending.Provenance!.RunId, new HandoffApprovalRequest { Approved = true, Reviewer = "a" }, TestContext.Current.CancellationToken);
        await WaitForApprovalOwnerAsync(pending.Provenance.RunId);
        var second = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-203", 0.9)), todo);
        var secondResult = await second.ApproveAsync(pending.Provenance.RunId, new HandoffApprovalRequest { Approved = true, Reviewer = "b" }, TestContext.Current.CancellationToken);
        todo.CreateGate.TrySetResult();
        var firstResult = await firstTask;

        Assert.False(secondResult.Created);
        Assert.Equal(HandoffErrorCodes.InProgress, secondResult.ErrorCode);
        Assert.True(firstResult.Created, firstResult.Error);
        Assert.Equal(1, todo.CreatedCount);
        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(nameof(HandoffReviewState.Created), stored.ReviewState);
        Assert.Equal("MCP-HANDOFFDEMO-203", stored.CreatedTodoId);
        Assert.True(stored.Succeeded);
    }

    /// <summary>P1-3: same idempotency key with a changed payload is a collision, not a heal.</summary>
    [Fact]
    public async Task IngestAsync_SameKeyChangedPayload_IsCollisionNotHeal()
    {
        var todo = TrackingTodo();
        var first = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-204", 0.9)), todo);
        var created = await first.IngestAsync(ContentRequest("changed-payload", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);
        Assert.True(created.Created);
        using (var db = CreateDb())
        {
            var run = db.HandoffIngestionRuns.Single(item => item.RunId == created.Provenance!.RunId);
            run.CreatedTodoId = null;
            run.ReviewState = nameof(HandoffReviewState.None);
            run.Succeeded = false;
            run.ProcessingState = nameof(HandoffProcessingState.Processing);
            run.ProcessingLeaseExpiresAtUtc = _time.GetUtcNow().Subtract(TimeSpan.FromMinutes(1));
            db.SaveChanges();
        }

        const string changed =
            """{"id":"MCP-HANDOFFDEMO-204","title":"Different title","section":"QBrain.AI","priority":"high","estimate":"2h","description":["Do the work"],"technicalDetails":["Use the service"],"implementationTasks":[{"task":"Write tests","done":false}],"dependsOn":[],"functionalRequirements":["FR-HANDOFF-001"],"technicalRequirements":["TR-HANDOFF-CONTRACT-001"],"confidence":0.9,"unknownSourceNotes":[]}""";
        var second = CreateService(SuccessfulExtractor(changed), todo);
        var result = await second.IngestAsync(ContentRequest("changed-payload", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);

        Assert.False(result.Created);
        Assert.Equal(HandoffErrorCodes.TodoCollision, result.ErrorCode);
        Assert.Equal(1, todo.CreatedCount);
    }

    /// <summary>P1-4: compensation does not report Created when the TODO is absent after an ambiguous save.</summary>
    [Fact]
    public async Task SaveRunAfterTodo_TodoAbsent_DoesNotReportCreatedFromMemory()
    {
        var todo = TrackingTodo();
        todo.HideFromGet = true;
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-205", 0.9)), todo);
        _failNextSave.FailOnce = true;
        var result = await sut.IngestAsync(ContentRequest("todo-absent", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);

        Assert.False(result.Created);
        Assert.Equal(HandoffErrorCodes.CompensationFailed, result.ErrorCode);
    }

    /// <summary>P1-4: caller cancellation after create persists a Created receipt then throws.</summary>
    [Fact]
    public async Task SaveRunAfterTodo_CallerCancellation_PersistsCreatedReceipt()
    {
        var todo = TrackingTodo();
        using var cts = new CancellationTokenSource();
        todo.OnCreated = () => cts.Cancel();
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-206", 0.9)), todo);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.IngestAsync(ContentRequest("cancel-receipt", HandoffIngestionMode.CreateWhenConfident), cts.Token));

        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(nameof(HandoffReviewState.Created), stored.ReviewState);
        Assert.Equal("MCP-HANDOFFDEMO-206", stored.CreatedTodoId);
    }

    /// <summary>P1-4: GetById timeout during compensation is a stable failure, not a Created memory report.</summary>
    /// <remarks>
    /// <para>2026-11-03, TR-MCP-USECASE-018 AC-006 (as appended 2026-11-03 16:37:35: a hang guard is at least 100 times the longest real or scripted delay of the awaited step): the fake TODO read's delay rises from 3 s to 5 s. It is a hang guard: it ends on its own only when the service's 50 ms compensation timeout (CompensationTimeout, armed as a CancellationTokenSource on the token the read receives) fails to cancel it, and 3 s was 60 times that timeout; the second holistic read before hostile validation round 12 found it (finding C1). On a passing run the compensation timeout cancels the read at 50 ms.</para>
    /// <para>2026-12-04, TR-MCP-USECASE-018 AC-006: arm the 50 ms deadline after TODO creation.
    /// The SQLite intent write uses the normal budget. The test verifies cancellation in the recovery read
    /// and keeps its hang guard at 100 times the recovery timeout.</para>
    /// </remarks>
    [Fact]
    public async Task SaveRunAfterTodo_CompensationTimeout_DoesNotReportCreatedFromMemory()
    {
        var todo = TrackingTodo();
        var recoveryTimeout = TimeSpan.FromMilliseconds(50);
        var lease = new HandoffLeaseOptions
        {
            Duration = TimeSpan.FromSeconds(30),
            HeartbeatInterval = TimeSpan.FromHours(1),
        };
        todo.OnCreated = () => lease.CompensationTimeout = recoveryTimeout;
        todo.GetDelay = recoveryTimeout * 100;
        todo.HideFromGet = true;
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-207", 0.9)), todo, lease);
        _failNextSave.FailOnce = true;
        var result = await sut.IngestAsync(ContentRequest("compensate-timeout", HandoffIngestionMode.CreateWhenConfident), TestContext.Current.CancellationToken);

        Assert.Equal(1, todo.CreatedCount);
        Assert.True(todo.GetDelayWasCanceled);
        Assert.False(result.Created);
        Assert.Equal(HandoffErrorCodes.CompensationFailed, result.ErrorCode);
    }

    /// <summary>P1-7: undefined mode never creates and returns a stable validation code.</summary>
    [Fact]
    public async Task IngestAsync_UndefinedMode_DoesNotCreate()
    {
        var todo = TrackingTodo();
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-208", 0.9)), todo);
        var result = await sut.IngestAsync(new HandoffIngestionRequest
        {
            SourceKind = HandoffSourceKind.Content,
            Content = "bad-mode",
            Mode = (HandoffIngestionMode)999,
        }, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Created);
        Assert.Equal(HandoffErrorCodes.InvalidMode, result.ErrorCode);
        Assert.Equal(0, todo.CreatedCount);
    }

    /// <summary>P2-2: a caller-selected prompt template is rejected so replay identity stays truthful.</summary>
    [Fact]
    public async Task IngestAsync_CustomPromptTemplate_IsRejected()
    {
        var sut = CreateService(SuccessfulExtractor(ValidDraft("MCP-HANDOFFDEMO-209")), Substitute.For<ITodoService>());
        var result = await sut.IngestAsync(new HandoffIngestionRequest
        {
            SourceKind = HandoffSourceKind.Content,
            Content = "custom-template",
            Mode = HandoffIngestionMode.DraftOnly,
            PromptTemplateId = "other-template",
        }, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(HandoffErrorCodes.InvalidPromptTemplate, result.ErrorCode);
    }

    /// <summary>P2-3: credential-bearing locator, model, and review notes are sanitized in the persisted run.</summary>
    [Fact]
    public async Task IngestAndApprove_CredentialBearingProvenance_IsSanitized()
    {
        var extractor = Substitute.For<IHandoffOneShotExtractor>();
        extractor.ExtractAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new HandoffExtractionResult
            {
                Success = true,
                ResponseText = ValidDraft("MCP-HANDOFFDEMO-210", 0.9),
                AgentName = "agent api_key=supersecretvalue",
                PromptVersion = HandoffPromptDefaults.PromptVersion,
                TemplateVersion = HandoffPromptDefaults.TemplateId,
                Model = "model api_key=supersecretvalue",
            });
        var sut = CreateService(extractor, TrackingTodo());
        var ingested = await sut.IngestAsync(new HandoffIngestionRequest
        {
            SourceKind = HandoffSourceKind.Content,
            Content = "secret-handoff",
            Mode = HandoffIngestionMode.RequireReview,
            AgentName = "agent api_key=supersecretvalue",
        }, TestContext.Current.CancellationToken);
        Assert.True(ingested.Success, ingested.Error);
        var approved = await sut.ApproveAsync(
            ingested.Provenance!.RunId,
            new HandoffApprovalRequest
            {
                Approved = false,
                Reviewer = "ops api_key=supersecretvalue",
                Notes = "token=supersecretvalue",
            },
            TestContext.Current.CancellationToken);

        Assert.DoesNotContain("supersecretvalue", approved.Provenance!.SourceLocator ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("supersecretvalue", approved.Provenance.Agent ?? string.Empty, StringComparison.Ordinal);
        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.DoesNotContain("supersecretvalue", stored.SourceLocator, StringComparison.Ordinal);
        Assert.DoesNotContain("supersecretvalue", stored.Reviewer ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("supersecretvalue", stored.ReviewNotes ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// D5 / TR-HANDOFF-AGENT-001: shipped <see cref="HandoffOneShotExtractor"/> reports the
    /// pool's effective prompt identity, and a second ingest of the same content is a
    /// deterministic replay instead of a unique-index collision.
    /// </summary>
    [Fact]
    public async Task D5_ShippedExtractor_RepeatedIngest_ReplaysDeterministicallyWithEffectiveIdentity()
    {
        const string effectivePrompt = "handoff-todo-draft/v1-effective";
        const string effectiveTemplate = "handoff-todo-draft-effective";
        var pool = Substitute.For<IAgentPoolService>();
        pool.EnqueueOneShotAsync(Arg.Any<AgentPoolOneShotRequest>(), Arg.Any<CancellationToken>())
            .Returns(new AgentPoolEnqueueResult
            {
                Success = true,
                JobId = "job-handoff-replay",
                AgentName = "plan-agent",
                Model = "test-model",
                PromptVersion = effectivePrompt,
                PromptTemplateId = effectiveTemplate,
            });
        pool.SubscribeJobStreamAsync("job-handoff-replay", Arg.Any<CancellationToken>())
            .Returns(CompletedStream(ValidDraft("MCP-HANDOFFDEMO-401")));
        var extractor = new HandoffOneShotExtractor(pool);
        var sut = CreateService(extractor, TrackingTodo());

        var first = await sut.IngestAsync(ContentRequest("effective-replay"), TestContext.Current.CancellationToken);
        Assert.True(first.Success, first.Error);
        Assert.False(first.Replayed);
        Assert.Equal(effectivePrompt, first.Provenance!.PromptVersion);
        Assert.Equal(effectiveTemplate, first.Provenance.TemplateVersion);

        var second = await sut.IngestAsync(ContentRequest("effective-replay"), TestContext.Current.CancellationToken);
        Assert.True(second.Success, second.Error);
        Assert.True(second.Replayed);
        Assert.Equal(first.Provenance.RunId, second.Provenance!.RunId);
        Assert.Equal(effectivePrompt, second.Provenance.PromptVersion);
        Assert.Equal(effectiveTemplate, second.Provenance.TemplateVersion);
    }

    private static async IAsyncEnumerable<AgentPoolJobStreamEventDto> CompletedStream(string text)
    {
        yield return new AgentPoolJobStreamEventDto
        {
            JobId = "job-handoff-replay",
            EventType = "completed",
            Status = "completed",
            Text = text,
        };
        await Task.CompletedTask;
    }

    /// <summary>
    /// TEST-HANDOFF-007 / FR-HANDOFF-006 / TR-HANDOFF-AUDIT-001: processing-lease heartbeat
    /// renews <c>ProcessingLeaseExpiresAtUtc</c> on the injected clock interval without bumping
    /// <c>StateVersion</c>, and a lost owner or version cannot persist a terminal update.
    /// Fixtures: in-memory SQLite, blocked extractor, lease/clock fakes. Takeover names stay reuse.
    /// </summary>
    /// <remarks>
    /// <list type="table">
    /// <listheader><term>Date</term><description>Requirements; AC; change and reason</description></listheader>
    /// <item><term>2026-11-03</term><description>TR-MCP-USECASE-018 AC-006 (appended "A unit test that checks a recorded time ... never sleeps to separate two times, and its result cannot change with elapsed time, scheduling delay"): after the scripted clock advances, the case waits until the heartbeat has written the renewed expiry instead of sleeping 250 ms, and asserts the exact renewed expiry (the original expiry plus the scripted advance) instead of "later than before", because the holistic read before round 11 found the sleep made the comparison depend on scheduling.</description></item>
    /// <item><term>2026-11-04</term><description>TR-MCP-USECASE-018 AC-006 (as appended 2026-11-04 12:20:22: the longest delay of the awaited step is the sum of every real or scripted delay on its path, read from the sources): the bounds on the processing-state wait and the renewed-expiry wait rise from 5 s to 10 s. After the scripted advance, the renewal waits behind the service's heartbeat poll of the adjustable clock, every 50 ms of real time (HandoffIngestionService.cs:1025-1031), and WaitUntilAsync polls its condition every 10 ms, 60 ms in all, so 5 s was 83 times it and 10 s is 167 times; the processing-state wait takes the same bound, as every WaitUntilAsync caller does. The third holistic read before hostile validation round 12 raised the measure (finding d3; operator 2026-11-04: "Fix it"). Assertions unchanged.</description></item>
    /// <item><term>2026-11-04</term><description>TR-MCP-USECASE-018 AC-006 (as appended 2026-11-04 15:29:24: a wait that happens only under a condition the step can meet, such as the 150 ms sleep before Microsoft.Data.Sqlite retries a statement that found the database busy, counts once for each poll on the path), slice Z3: both bounds rise from 10 s to 36 s. The renewal write runs on the heartbeat's own context and WaitUntilAsync reads through a new context each poll, separate connections to the same file (Pooling=False), so each of the renewed-expiry wait's two polls can meet a busy retry: 50 ms, 150 ms, 10 ms and 150 ms, 360 ms in all, which 10 s was 28 times and 36 s is 100 times; the processing-state wait takes the same bound, as every WaitUntilAsync caller does. The fourth holistic read before hostile validation round 12 raised the clause (finding g1; operator 2026-11-04: "Strengthen: include them"). Assertions unchanged.</description></item>
    /// </list>
    /// </remarks>
    [Fact]
    public async Task ProcessingLease_RenewsAndFencesTerminalUpdates()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var extractor = Substitute.For<IHandoffOneShotExtractor>();
        extractor.ExtractAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ci.Arg<CancellationToken>());
                return SuccessfulExtraction(ValidDraft("MCP-HANDOFFDEMO-301"));
            });

        var lease = new HandoffLeaseOptions
        {
            Duration = TimeSpan.FromMinutes(30),
            HeartbeatInterval = TimeSpan.FromMinutes(10),
            CompensationTimeout = TimeSpan.FromSeconds(5),
        };
        var sut = CreateService(extractor, Substitute.For<ITodoService>(), lease);
        var ingestTask = sut.IngestAsync(ContentRequest("lease-heartbeat"), TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        string? owner = null;
        int originalVersion = 0;
        DateTimeOffset originalExpiry = default;
        await WaitUntilAsync(
            () =>
            {
                using var db = CreateDb();
                var run = db.HandoffIngestionRuns.SingleOrDefault();
                if (run is null
                    || run.ProcessingState != nameof(HandoffProcessingState.Processing)
                    || string.IsNullOrWhiteSpace(run.ProcessingOwner)
                    || run.ProcessingLeaseExpiresAtUtc is null)
                {
                    return false;
                }

                owner = run.ProcessingOwner;
                originalVersion = run.StateVersion;
                originalExpiry = run.ProcessingLeaseExpiresAtUtc.Value;
                return true;
            },
            TimeSpan.FromSeconds(36));

        try
        {
            var advance = lease.HeartbeatInterval + TimeSpan.FromSeconds(1);
            var expectedExpiry = originalExpiry + advance;
            _time.Advance(advance);
            await WaitUntilAsync(
                () =>
                {
                    using var db = CreateDb();
                    return db.HandoffIngestionRuns.Single().ProcessingLeaseExpiresAtUtc == expectedExpiry;
                },
                TimeSpan.FromSeconds(36));

            DateTimeOffset? renewedExpiry;
            int versionAfterHeartbeat;
            string? ownerAfterHeartbeat;
            using (var mid = CreateDb())
            {
                var run = Assert.Single(mid.HandoffIngestionRuns);
                renewedExpiry = run.ProcessingLeaseExpiresAtUtc;
                versionAfterHeartbeat = run.StateVersion;
                ownerAfterHeartbeat = run.ProcessingOwner;
            }

            Assert.Equal(expectedExpiry, renewedExpiry);
            Assert.Equal(originalVersion, versionAfterHeartbeat);
            Assert.Equal(owner, ownerAfterHeartbeat);

            using (var steal = CreateDb())
            {
                var run = steal.HandoffIngestionRuns.Single();
                run.ProcessingOwner = "other-instance";
                run.StateVersion = originalVersion + 1;
                steal.SaveChanges();
            }

            release.TrySetResult();
            var firstResult = await ingestTask;

            Assert.False(firstResult.Success);
            Assert.Equal(HandoffErrorCodes.InProgress, firstResult.ErrorCode);
            using var verify = CreateDb();
            var stored = Assert.Single(verify.HandoffIngestionRuns);
            Assert.Equal("other-instance", stored.ProcessingOwner);
            Assert.Equal(nameof(HandoffProcessingState.Processing), stored.ProcessingState);
            Assert.Equal(originalVersion + 1, stored.StateVersion);
            Assert.NotEqual(nameof(HandoffReviewState.Failed), stored.ReviewState);
        }
        finally
        {
            release.TrySetResult();
            try
            {
                await ingestTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            }
            catch (Exception)
            {
                // Drain the in-flight ingest so Dispose does not race the heartbeat loop.
            }
        }
    }

    /// <summary>
    /// TEST-HANDOFF-003 / FR-HANDOFF-002 / TR-HANDOFF-AGENT-001: persisted provenance records the
    /// effective prompt identity and version the extractor actually used. Fixtures: in-memory SQLite
    /// and a stub extractor that reports a custom identity. Rejecting <c>PromptTemplateId</c> is reuse.
    /// </summary>
    [Fact]
    public async Task Provenance_IncludesEffectiveCustomPromptIdentityAndVersion()
    {
        const string content = "effective-custom-prompt";
        const string effectiveIdentity = "operator-handoff-custom";
        const string effectiveVersion = "operator-handoff-custom/v3";
        Assert.NotEqual(HandoffPromptDefaults.TemplateId, effectiveIdentity);
        Assert.NotEqual(HandoffPromptDefaults.PromptVersion, effectiveVersion);

        var extractor = Substitute.For<IHandoffOneShotExtractor>();
        extractor.ExtractAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new HandoffExtractionResult
            {
                Success = true,
                ResponseText = ValidDraft("MCP-HANDOFFDEMO-302"),
                AgentName = "plan-agent",
                Model = "test-model",
                PromptVersion = effectiveVersion,
                TemplateVersion = effectiveIdentity,
            });

        var sut = CreateService(extractor, Substitute.For<ITodoService>());
        var result = await sut.IngestAsync(ContentRequest(content), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Provenance);
        Assert.Equal(effectiveVersion, result.Provenance.PromptVersion);
        Assert.Equal(effectiveIdentity, result.Provenance.TemplateVersion);

        using var verify = CreateDb();
        var stored = Assert.Single(verify.HandoffIngestionRuns);
        Assert.Equal(effectiveVersion, stored.PromptVersion);
        Assert.Equal(effectiveIdentity, stored.TemplateVersion);
        Assert.Equal(
            HandoffReplayKeys.Create(ExpectedWorkspaceKey.Of(_workspace), Sha256(content), HandoffPromptDefaults.PromptVersion, force: false, stored.RunId),
            stored.ReplayIdentity);
    }

    private static HandoffLeaseOptions ShortLease()
        => new()
        {
            Duration = TimeSpan.FromMilliseconds(1),
            HeartbeatInterval = TimeSpan.FromHours(1),
            CompensationTimeout = TimeSpan.FromSeconds(5),
        };

    private async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(timeout);
        while (!condition())
        {
            await Task.Delay(10, cts.Token).ConfigureAwait(true);
        }
    }

    /// <summary>Waits until the run with <paramref name="runId"/> has an approval owner in the Approving state and returns it.</summary>
    /// <param name="runId">The handoff run to watch.</param>
    /// <returns>The approval owner the run holds.</returns>
    /// <remarks>
    /// <list type="table">
    /// <item><term>2026-11-04</term><description>TR-MCP-USECASE-018 AC-006 (as appended 2026-11-04 12:20:22: the longest delay of the awaited step is the sum of every real or scripted delay on its path, read from the sources): the bound rises from 5 s to 10 s, the one bound of the five WaitUntilAsync callers, set by the 60 ms heartbeat-renewal wait of ProcessingLease_RenewsAndFencesTerminalUpdates (5 s was 83 times, 10 s is 167 times); this condition waits only on WaitUntilAsync's 10 ms poll. The third holistic read before hostile validation round 12 raised the measure (finding d3; operator 2026-11-04: "Fix it").</description></item>
    /// <item><term>2026-11-04</term><description>TR-MCP-USECASE-018 AC-006 (as appended 2026-11-04 15:29:24: a wait that happens only under a condition the step can meet, such as the 150 ms Microsoft.Data.Sqlite busy retry, counts once for each poll on the path), slice Z3: the bound rises from 10 s to 36 s, the one bound of the five WaitUntilAsync callers, set by the heartbeat-renewal wait of ProcessingLease_RenewsAndFencesTerminalUpdates, 360 ms on its path under the clause (10 s was 28 times, 36 s is 100 times). The claim commits before the approval task returns, so no other connection writes during this wait (fourth holistic read before hostile validation round 12, finding g1; operator 2026-11-04: "Strengthen: include them").</description></item>
    /// </list>
    /// </remarks>
    private async Task<string> WaitForApprovalOwnerAsync(string runId)
    {
        string? owner = null;
        await WaitUntilAsync(
            () =>
            {
                using var db = CreateDb();
                var run = db.HandoffIngestionRuns.SingleOrDefault(item => item.RunId == runId);
                if (run is null || string.IsNullOrWhiteSpace(run.ApprovalOwner) || run.ReviewState != nameof(HandoffReviewState.Approving))
                    return false;
                owner = run.ApprovalOwner;
                return true;
            },
            TimeSpan.FromSeconds(36)).ConfigureAwait(true);
        return owner ?? throw new InvalidOperationException("Approval owner was not assigned.");
    }

    private IHandoffIngestionService CreateService(IHandoffOneShotExtractor extractor, ITodoService todo, HandoffLeaseOptions? lease = null)
    {
        var db = CreateDb();
        SeedRequirements(db);
        var ingestionOptions = MsOptions.Create(new IngestionOptions { RepoRoot = _workspace });
        var resolver = new TodoServiceResolver(todo, ingestionOptions, Substitute.For<ITodoServiceFactory>());
        var accessor = new WorkspaceServiceAccessor(resolver, Substitute.For<IHttpContextAccessor>(), ingestionOptions);
        return new HandoffIngestionService(
            new HandoffSourceResolver(db),
            extractor,
            new HandoffTodoDraftParser(),
            new HandoffTodoDraftValidator(),
            new HandoffModePolicy(),
            accessor,
            db,
            new SessionLogSanitizer(MsOptions.Create(new SessionLogSanitizationOptions { RegexTimeoutMilliseconds = 5000 })),
            _time,
            new TestDbFactory(_dbOptions, _workspace),
            lease is null ? null : MsOptions.Create(lease));
    }

    private McpDbContext CreateDb() => new(_dbOptions, new WorkspaceContext { WorkspacePath = _workspace });

    private void SeedRequirements(McpDbContext db)
    {
        if (db.Requirements.Any())
            return;
        db.Requirements.AddRange(
            new RequirementEntity { WorkspaceId = _workspace, Kind = "fr", Id = "FR-HANDOFF-001", Title = "FR", Body = "b", Priority = "high", Status = "pending" },
            new RequirementEntity { WorkspaceId = _workspace, Kind = "tr", Id = "TR-HANDOFF-CONTRACT-001", Title = "TR", Body = "b", Priority = "high", Status = "pending" });
        db.SaveChanges();
    }

    private HandoffIngestionRunEntity IncompleteRun(string runId, string content, string processingOwner)
        => new()
        {
            RunId = runId,
            WorkspaceId = _workspace,
            SourceKind = nameof(HandoffSourceKind.Content),
            SourceLocator = "content",
            ContentSha256 = Sha256(content),
            ExtractedAtUtc = _time.GetUtcNow(),
            PromptVersion = HandoffPromptDefaults.PromptVersion,
            TemplateVersion = HandoffPromptDefaults.TemplateId,
            Mode = nameof(HandoffIngestionMode.DraftOnly),
            ReviewState = nameof(HandoffReviewState.None),
            ReplayIdentity = HandoffReplayKeys.Create(ExpectedWorkspaceKey.Of(_workspace), Sha256(content), HandoffPromptDefaults.PromptVersion, force: false, runId),
            Succeeded = false,
            ProcessingState = nameof(HandoffProcessingState.Processing),
            ProcessingOwner = processingOwner,
            ProcessingLeaseExpiresAtUtc = _time.GetUtcNow(),
        };

    private HandoffIngestionRequest ContentRequest(string content, HandoffIngestionMode mode = HandoffIngestionMode.DraftOnly)
        => new()
        {
            SourceKind = HandoffSourceKind.Content,
            Content = content,
            Mode = mode,
        };

    private static IHandoffOneShotExtractor SuccessfulExtractor(string json)
    {
        var extractor = Substitute.For<IHandoffOneShotExtractor>();
        extractor.ExtractAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(SuccessfulExtraction(json));
        return extractor;
    }

    private static HandoffExtractionResult SuccessfulExtraction(string json)
        => new()
        {
            Success = true,
            ResponseText = json,
            AgentName = "plan-agent",
            PromptVersion = HandoffPromptDefaults.PromptVersion,
            TemplateVersion = HandoffPromptDefaults.TemplateId,
            Model = "test-model",
        };

    private static string ValidDraft(string id, double confidence = 0.8)
        => $$"""{"id":"{{id}}","title":"Demo","section":"QBrain.AI","priority":"high","estimate":"2h","description":["Do the work"],"technicalDetails":["Use the service"],"implementationTasks":[{"task":"Write tests","done":false}],"dependsOn":[],"functionalRequirements":["FR-HANDOFF-001"],"technicalRequirements":["TR-HANDOFF-CONTRACT-001"],"confidence":{{confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"unknownSourceNotes":[]}""";

    private static string Sha256(string content)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static TrackingTodoService TrackingTodo() => new();

    private sealed class TrackingTodoService : ITodoService
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, TodoFlatItem> _items = new(StringComparer.Ordinal);
        public int CreatedCount { get; private set; }
        public Action? OnCreated { get; set; }
        public bool HideFromGet { get; set; }
        public TaskCompletionSource? CreateGate { get; set; }
        public TimeSpan? GetDelay { get; set; }

        /// <summary>Whether the post-create lookup delay observed cancellation.</summary>
        /// <remarks>2026-12-04, TR-MCP-USECASE-018 AC-006: records the exercised timeout path for the durability assertion.</remarks>
        public bool GetDelayWasCanceled { get; private set; }

        public void SeedExisting(string id, string? idempotencyKey)
        {
            _items[id] = new TodoFlatItem
            {
                Id = id,
                Title = "Existing",
                Section = "QBrain.AI",
                Priority = "high",
                Estimate = "2h",
                Description = ["Existing work"],
                TechnicalDetails = ["Existing details"],
                ImplementationTasks = [new TodoFlatTask("Existing task", false)],
                DependsOn = [],
                FunctionalRequirements = ["FR-HANDOFF-001"],
                TechnicalRequirements = ["TR-HANDOFF-CONTRACT-001"],
                Done = false,
                IdempotencyKey = idempotencyKey,
            };
        }

        public Task<TodoQueryResult> QueryAsync(TodoQueryRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new TodoQueryResult(_items.Values.ToArray(), _items.Count));

        public async Task<TodoFlatItem?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
        {
            if (CreatedCount > 0 && GetDelay is { } delay)
            {
                try
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    GetDelayWasCanceled = true;
                    throw;
                }
            }
            if (CreatedCount > 0 && HideFromGet)
                return null;
            return _items.TryGetValue(id, out var item) ? item : null;
        }

        public async Task<TodoMutationResult> CreateAsync(TodoCreateRequest request, CancellationToken cancellationToken = default)
        {
            if (CreateGate is not null)
                await CreateGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

            TodoFlatItem item;
            lock (_sync)
            {
                if (_items.ContainsKey(request.Id))
                    return new TodoMutationResult(false, "exists", FailureKind: TodoMutationFailureKind.Conflict);

                CreatedCount++;
                item = new TodoFlatItem
                {
                    Id = request.Id,
                    Title = request.Title,
                    Section = request.Section,
                    Priority = request.Priority,
                    Estimate = request.Estimate,
                    Description = request.Description,
                    TechnicalDetails = request.TechnicalDetails,
                    ImplementationTasks = request.ImplementationTasks,
                    DependsOn = request.DependsOn,
                    FunctionalRequirements = request.FunctionalRequirements,
                    TechnicalRequirements = request.TechnicalRequirements,
                    Done = false,
                    IdempotencyKey = request.IdempotencyKey,
                };
                _items[request.Id] = item;
            }

            OnCreated?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return new TodoMutationResult(true, Item: item);
        }

        public Task<TodoMutationResult> UpdateAsync(string id, TodoUpdateRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new TodoMutationResult(false, "not used"));

        public Task<TodoMutationResult> DeleteAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(new TodoMutationResult(false, "not used"));

        public Task<TodoAuditQueryResult> GetAuditAsync(string id, int limit = 50, int offset = 0, CancellationToken cancellationToken = default)
            => Task.FromResult(new TodoAuditQueryResult([], 0));

        public Task<TodoProjectionStatusResult> GetProjectionStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new TodoProjectionStatusResult("database", "memory", "docs/todo.yaml", true, true, false, DateTime.UtcNow.ToString("O")));

        public Task<TodoProjectionRepairResult> RepairProjectionAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new TodoProjectionRepairResult(true, null, new TodoProjectionStatusResult("database", "memory", "docs/todo.yaml", true, true, false, DateTime.UtcNow.ToString("O"))));
    }

    private sealed class TestDbFactory : IDbContextFactory<McpDbContext>
    {
        private readonly DbContextOptions<McpDbContext> _options;
        private readonly string _workspace;
        public TestDbFactory(DbContextOptions<McpDbContext> options, string workspace)
        {
            _options = options;
            _workspace = workspace;
        }

        public McpDbContext CreateDbContext()
            => new(_options, new WorkspaceContext { WorkspacePath = _workspace });
    }

    private sealed class FailNextSaveInterceptor : SaveChangesInterceptor
    {
        public bool FailOnce { get; set; }
        public AgentDefinitionEntity? Unrelated { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (FailOnce
                && eventData.Context is McpDbContext db
                && db.ChangeTracker.Entries<HandoffIngestionRunEntity>().Any(entry => !string.IsNullOrWhiteSpace(entry.Entity.CreatedTodoId)))
            {
                if (Unrelated is not null)
                    db.AgentDefinitions.Add(Unrelated);
                FailOnce = false;
                throw new DbUpdateException("simulated commit ambiguity", new TimeoutException());
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class AdjustableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public AdjustableTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;
        public void Advance(TimeSpan value) => _utcNow += value;
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }
}
