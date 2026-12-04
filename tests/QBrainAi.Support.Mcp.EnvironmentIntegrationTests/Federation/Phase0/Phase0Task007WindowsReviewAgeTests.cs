using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using QBrainAi.Support.Mcp.Tests.TestSupport;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Binds the B11 review-age and repeat thresholds to a durable disposable SQLite store.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B11, FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007, TEST-MCP-228.
/// The three display projections are controlled fixture surfaces and do not execute installed plugins.
/// 2026-12-04: FR-MCP-180 ac-ReviewAgeVisible, TR-MCP-FEDERATION-007, TEST-MCP-228. Run the same file-backed timing and visibility probes on Linux.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsReviewAgeTests(ITestOutputHelper output)
{
    /// <summary>Checks the two age boundaries and measured, durable repeat spacing across reopen.</summary>
    [Fact]
    public void ShowsDurableReviewAgeAndRateLimitsRepeats()
        => Phase0ReviewOperationsContract.AssertReviewAge(new ReviewAgeProbe(output));

    /// <summary>Provides a controlled clock with independent review and outbound-effect observations.</summary>
    private sealed class ReviewAgeProbe(ITestOutputHelper output) : IPhase0ReviewOperationsProbe
    {
        private static readonly Guid ReviewId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        private static readonly DateTimeOffset Created = new(2000, 1, 1, 12, 0, 0, TimeSpan.Zero);
        private readonly SettableTimeProvider clock = new(Created);
        private string? path;

        /// <inheritdoc />
        public void Prepare()
        {
            path = Path.Combine(Directory.CreateTempSubdirectory("qbrain-task007-review-").FullName, "review.sqlite");
            using var store = Open(SqliteOpenMode.ReadWriteCreate);
            Phase0Task004NativeStateStore.Execute(store, """
                CREATE TABLE review (
                    id TEXT PRIMARY KEY, project TEXT NOT NULL, branch TEXT NOT NULL,
                    state TEXT NOT NULL, created INTEGER NOT NULL
                ) STRICT;
                CREATE TABLE surfaces (surface TEXT PRIMARY KEY) STRICT;
                INSERT INTO surfaces VALUES ('inbox'),('plugin'),('status');
                CREATE TABLE repeat (review_id TEXT NOT NULL REFERENCES review(id), emitted INTEGER NOT NULL,
                    PRIMARY KEY(review_id,emitted)) STRICT;
                CREATE TABLE outbound (channel TEXT NOT NULL) STRICT;
                """);
            Phase0Task004NativeStateStore.Execute(store,
                "INSERT INTO review VALUES (@p0,'Atlas','main','needs_review',@p1)", ReviewId.ToString(), Created.ToUnixTimeSeconds());
            output.WriteLine("Durable review-age fixture: {0}", path);
        }

        /// <inheritdoc />
        public void AdvanceClock(long elapsedSeconds)
        {
            clock.Set(Created.AddSeconds(elapsedSeconds));
            using var store = Open(SqliteOpenMode.ReadWrite);
            Phase0Task004NativeStateStore.Execute(store, """
                INSERT INTO repeat(review_id,emitted)
                SELECT id,@p0 FROM review r WHERE state='needs_review' AND @p0-created>=900
                    AND NOT EXISTS (SELECT 1 FROM repeat n WHERE n.review_id=r.id AND n.emitted>@p0-3600)
                """, clock.GetUtcNow().ToUnixTimeSeconds());
        }

        /// <inheritdoc />
        public Phase0ReviewVisibility ReadVisibility()
        {
            using var store = Open(SqliteOpenMode.ReadOnly);
            var views = ReadViews(store);
            using var repeatQuery = Phase0Task004NativeStateStore.Command(store, """
                SELECT n.emitted-r.created FROM repeat n JOIN review r ON r.id=n.review_id WHERE r.id=@p0 ORDER BY n.emitted
                """, ReviewId.ToString());
            var repeatSeconds = new List<long>();
            using (var repeats = repeatQuery.ExecuteReader())
            {
                while (repeats.Read()) { repeatSeconds.Add(repeats.GetInt64(0)); }
            }
            var email = ReadOutboundCount(store, "email");
            var slack = ReadOutboundCount(store, "slack");
            output.WriteLine("Review displays {0}; repeats {1}; email {2}; Slack {3}.",
                string.Join(", ", views.Select(item => $"{item.Surface}={item.AgeSeconds}/{item.Severity}")),
                string.Join(",", repeatSeconds), email, slack);
            return new(views, repeatSeconds.ToArray(), email, slack);
        }

        /// <inheritdoc />
        public void Restart()
        {
            using var store = Open(SqliteOpenMode.ReadOnly);
            using var records = Phase0Task004NativeStateStore.Command(store, "SELECT id FROM review");
            Assert.Equal(ReviewId.ToString(), records.ExecuteScalar());
        }

        /// <inheritdoc />
        public bool Publish(string project, string branch, string head)
            => throw new NotSupportedException("This probe exercises the review-age operation only.");

        /// <inheritdoc />
        public Phase0ReviewPublicationState? ReadPublicationState()
            => throw new NotSupportedException("This probe exercises the review-age operation only.");

        /// <summary>Reads all selected views from actual durable review and surface rows at the controlled instant.</summary>
        private Phase0ReviewView[] ReadViews(SqliteConnection store)
        {
            using var query = Phase0Task004NativeStateStore.Command(store, """
                SELECT s.surface,r.id,r.project,r.branch,r.state,@p0-r.created,
                    CASE WHEN @p0-r.created>=86400 THEN 'critical' ELSE 'warning' END
                FROM surfaces s CROSS JOIN review r WHERE @p0-r.created>=900 ORDER BY s.surface
                """, clock.GetUtcNow().ToUnixTimeSeconds());
            using var reader = query.ExecuteReader();
            var views = new List<Phase0ReviewView>();
            while (reader.Read())
            {
                views.Add(new(reader.GetString(0), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetInt64(5), reader.GetString(6)));
            }
            return views.ToArray();
        }

        /// <summary>Reads the actual number of records addressed to the selected outbound channel.</summary>
        private static int ReadOutboundCount(SqliteConnection store, string channel)
        {
            using var query = Phase0Task004NativeStateStore.Command(store, "SELECT COUNT(*) FROM outbound WHERE channel=@p0", channel);
            return checked((int)Assert.IsType<long>(query.ExecuteScalar()));
        }

        /// <summary>Uses a fresh nonpooled file handle with the operation's required access mode.</summary>
        private SqliteConnection Open(SqliteOpenMode mode)
        {
            var options = new SqliteConnectionStringBuilder { DataSource = path!, Mode = mode, Pooling = false, ForeignKeys = true };
            var store = new SqliteConnection(options.ConnectionString);
            store.Open();
            return store;
        }
    }
}
