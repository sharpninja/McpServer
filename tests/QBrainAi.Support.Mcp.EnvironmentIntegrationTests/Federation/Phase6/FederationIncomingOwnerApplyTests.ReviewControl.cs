using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using Conflict = QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationConflictReviewContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

/// <summary>Uses a disposable relational control store for the review ageing contract.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Projects age from the original durable receipt and stores local warning and escalation entries.</summary>
    [Fact]
    public Task ControlStorePreservesAgeAndInboxAcrossReopen() => Conflict.VerifyReviewAgeAsync(ObserveReviewAgeAsync);

    /// <summary>Observes independent persisted inbox rows across clock changes and new control contexts.</summary>
    private static async Task<Conflict.AgeObservation> ObserveReviewAgeAsync(Conflict.AgeInput input)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("qbrain-review-control-");
        try
        {
            var path = Path.Combine(root.FullName, "control.db");
            await using var services = new ServiceCollection()
                .AddDbContext<McpDbContext>(options => options.UseSqlite($"Data Source={path};Pooling=False"))
                .BuildServiceProvider();
            var scopes = services.GetRequiredService<IServiceScopeFactory>();
            await using (var context = scopes.CreateAsyncScope())
                await context.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);

            var scope = new FederationBranchScope(Guid.NewGuid(), "BB", input.Target.Branch);
            var clock = new ReviewTestClock(input.Opened);
            var native = new FederationArchivedConflict(input.ReviewId, new('a', 32), new('b', 32), new('c', 32),
                $"review/{input.ReviewId:D}/candidate", new('d', 32));
            var store = new FederationReviewControlStore(scopes, clock);
            await store.RecordAsync(scope, native, token);
            Assert.Single(await store.ReadInboxAsync(scope, token));
            var replayId = Guid.NewGuid();
            var duplicate = await store.RecordAsync(scope,
                native with { Id = replayId, CandidateRef = $"review/{replayId:D}/candidate" }, token);
            Assert.Equal(native, duplicate);
            Assert.Equal(native, await store.FindAsync(scope, native.LocalHead, native.IncomingHead, token));
            Assert.Empty(await store.ReadInboxAsync(scope with { Branch = "feature" }, token));

            clock.Now = input.WarningAt;
            var warning = Assert.Single(await store.ReadOpenAgesAsync(scope, token));
            await store.ObserveAsync(scope, input.ReviewId, token);
            clock.Now = input.WarningAt.AddSeconds(20);
            await store.ObserveAsync(scope, input.ReviewId, token);
            clock.Now = input.CriticalAt;
            var reopened = new FederationReviewControlStore(scopes, clock);
            var critical = Assert.Single(await reopened.ReadOpenAgesAsync(scope, token));
            await reopened.ObserveAsync(scope, input.ReviewId, token);
            clock.Now = input.CriticalAt.AddSeconds(20);
            await reopened.ObserveAsync(scope, input.ReviewId, token);
            var inbox = await reopened.ReadInboxAsync(scope, token);
            await using var reader = scopes.CreateAsyncScope();
            var database = reader.ServiceProvider.GetRequiredService<McpDbContext>();
            Assert.Equal(3, await database.DataAuditLogs.CountAsync(row => row.SourceType == "FederationConflictReview", token));
            Assert.Equal(new[] { "needs_review", "warning", "critical" }, inbox.Select(entry => entry.Severity));
            Assert.All(inbox, entry => Assert.Equal(input.ReviewId, entry.Id));
            Assert.Equal(new int?[] { 0, 900, 86400 }, inbox.Select(entry => entry.AgeSeconds));

            return new(new(warning.Id, warning.Severity, warning.AgeSeconds),
                new(critical.Id, critical.Severity, critical.AgeSeconds),
                inbox.Select(entry => new Conflict.InboxEntry(entry.Id, entry.Severity, entry.ObservedAt)).ToArray(), []);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Supplies deterministic review opening and severity boundary times.</summary>
    private sealed class ReviewTestClock(DateTimeOffset opened) : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = opened;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
