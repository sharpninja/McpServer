using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase4.FederationBranchContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Shares the native host and independent branch observers with the Phase 4 branch contract.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 and FR-MCP-183, TEST-MCP-225/231.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Runs one native branch scenario with a real authenticated project publish grant.</summary>
    internal static async Task ExecuteBranchContractAsync(string scenario)
    {
        var clock = new LeaseClock();
        var publishScope = $"fed.project.{FederationLocalExecutionContract.Atlas:D}.publish";
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy", clock, issuer: new LocalTokenIssuer(publishScope));
        await probe.PrepareAsync();
        probe.PrepareBranchAssertions(clock);
        await AssertScenarioAsync(scenario, probe);
        if (scenario == "merge")
            await probe.VerifyMergeAfterRefreshAsync();
    }

    /// <summary>Uses HTTP routes for the branch and lease operations and SQL for independent native evidence.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, TEST-MCP-225/231.</remarks>
    private sealed partial class NativeLocalExecutionProbe : IFederationBranchProbe
    {
        private const string FeatureBranch = "feature/search";
        private string _branchBase = "";
        private string? _firstFeatureHead;
        private string? _secondFeatureHead;
        private FederationBranchEditToken? _featureLease;
        private LeaseClock? _branchClock;

        /// <summary>Captures the exact local baseline before any feature route is authored.</summary>
        internal void PrepareBranchAssertions(LeaseClock clock)
        {
            _branchClock = clock;
            var (local, peer) = CommitNative.ReadNativeHeads();
            Assert.Equal(local, peer);
            _branchBase = local;
        }

        /// <inheritdoc />
        public async Task CreateFeatureAsync()
        {
            using var create = BranchHttpRequest(HttpMethod.Post, "branches");
            create.Content = JsonContent.Create(new FederationBranchCreateRequest(Guid.NewGuid(), "main", _branchBase, FeatureBranch));
            using var created = await Client.SendAsync(create, CommitToken);
            var body = await RequireCommitSuccessAsync(created);
            Assert.Equal(201, (int)created.StatusCode);
            Assert.Equal(FeatureBranch, body.GetProperty("branch").GetString());
            Assert.Equal(_branchBase, body.GetProperty("head").GetString());
            Assert.Equal(_branchBase, CommitNative.ReadNativeBranch(FeatureBranch));

            await using var scope = OpenProjectScope(branch: FeatureBranch);
            var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var lease = await Leases.RequestAsync(db, "session-a", TimeSpan.FromMinutes(1), cancellationToken: CommitToken);
            _featureLease = new FederationBranchEditToken(lease.OwnerSessionId, lease.Fence);
            _firstFeatureHead = await AuthorFeatureAsync("first feature commit");
        }

        /// <inheritdoc />
        public async Task SelectFeatureAsync(string sessionId)
        {
            var token = Assert.IsType<FederationBranchEditToken>(_featureLease);
            Assert.Equal(sessionId, token.SessionId);
            using var select = BranchHttpRequest(HttpMethod.Post, "branches/select", token);
            select.Content = JsonContent.Create(new FederationBranchSelectRequest(Guid.NewGuid(), sessionId, FeatureBranch, token.Fence));
            using var response = await Client.SendAsync(select, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            Assert.Equal(200, (int)response.StatusCode);
            Assert.Equal(sessionId, body.GetProperty("sessionId").GetString());
            Assert.Equal(_firstFeatureHead, body.GetProperty("head").GetString());
        }

        /// <inheritdoc />
        public async Task<string> ReadSelectionAsync(string sessionId)
        {
            var token = new FederationBranchEditToken(sessionId, 1);
            using var status = BranchHttpRequest(HttpMethod.Get, "status", token);
            using var response = await Client.SendAsync(status, CommitToken);
            var body = await RequireCommitSuccessAsync(response);

            using var todo = CreateRequest(HttpMethod.Get, FederationLocalExecutionContract.TodoId, token, Route.OwnerSubjectId);
            using var observed = await Client.SendAsync(todo, CommitToken);
            var row = await RequireCommitSuccessAsync(observed);
            Assert.Equal(sessionId == "session-a" ? "first feature commit" : "old", row.GetProperty("title").GetString());
            return body.GetProperty("branch").GetString()!;
        }

        /// <inheritdoc />
        public async Task PublishFeatureAsync(string expectedHead)
        {
            Assert.Equal("F1", expectedHead);
            var local = Assert.IsType<string>(CommitNative.ReadNativeBranch(FeatureBranch));
            Assert.Equal(_firstFeatureHead, local);
            Assert.Null(CommitNative.ReadNativeBranch(FeatureBranch, remote: true));
            await using (var scope = Host.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
                var intents = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters()
                    .Where(row => row.SourceType == "FederationCommitIntent").ToArrayAsync(CommitToken);
                var intent = Assert.Single(intents);
                Assert.Equal(FeatureBranch, intent.EntityKey);
                Assert.Equal(Route.ProjectId.ToString("D"), intent.WorkspaceId);
                Assert.Equal(local, intent.FederationOperationId);
            }

            CommitNative.TransferFeatureToPeer(FeatureBranch);
            var peerHead = Assert.IsType<string>(CommitNative.ReadNativeBranch(FeatureBranch, remote: true));
            await CommitHistory.ObservePublishedHeadAsync(Route.ForBranch(FeatureBranch), peerHead, CommitToken);
        }

        /// <inheritdoc />
        public async Task<BranchMergeHeads> PreviewMergeAsync()
        {
            using var request = BranchHttpRequest(HttpMethod.Get, "branches");
            using var response = await Client.SendAsync(request, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            var branches = body.GetProperty("items").EnumerateArray().ToDictionary(
                branch => branch.GetProperty("name").GetString()!, branch => branch.GetProperty("head").GetString()!,
                StringComparer.Ordinal);
            return new(LabelNativeBranch(branches["main"])!, LabelNativeBranch(branches[FeatureBranch])!);
        }

        /// <inheritdoc />
        public async Task AdvanceFeatureAsync() =>
            _secondFeatureHead = await AuthorFeatureAsync("second feature commit");

        /// <inheritdoc />
        public async Task<BranchMergeReply> MergeAsync(BranchMergeHeads heads)
        {
            var token = Assert.IsType<FederationBranchEditToken>(_editToken);
            Assert.Equal(new BranchMergeHeads("C0", "F1"), heads);
            using var request = BranchHttpRequest(HttpMethod.Post, "branches/merge", token);
            request.Content = JsonContent.Create(new FederationBranchMergeRequest(Guid.NewGuid(), FeatureBranch, "main",
                Assert.IsType<string>(_firstFeatureHead), _branchBase, token.Fence, "Merge reviewed feature"));
            using var response = await Client.SendAsync(request, CommitToken);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(CommitToken);
            return new((int)response.StatusCode,
                body.GetProperty(response.IsSuccessStatusCode ? "publicationState" : "code").GetString()!);
        }

        /// <summary>Verifies the same endpoint accepts a fresh preview and replays the single native merge.</summary>
        /// <remarks>2026-12-08: FR-MCP-177 ac-BranchMergeRequiresExpectedHeads, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
        internal async Task VerifyMergeAfterRefreshAsync()
        {
            var preview = await PreviewMergeAsync();
            Assert.Equal(new BranchMergeHeads("C0", "F2"), preview);
            var source = Assert.IsType<string>(_secondFeatureHead);
            var token = Assert.IsType<FederationBranchEditToken>(_editToken);
            var merge = new FederationBranchMergeRequest(Guid.NewGuid(), FeatureBranch, "main",
                source, _branchBase, token.Fence, "Merge refreshed feature");

            var commit = await SendFreshMergeAsync(merge, token, expectedStatus: 201);
            Assert.NotEqual(source, commit);
            Assert.NotEqual(_branchBase, commit);
            Assert.Equal(commit, await SendFreshMergeAsync(merge, token, expectedStatus: 200));
            var main = CommitNative.ReadNativeHeads();
            Assert.Equal(commit, main.Local);
            Assert.Equal(_branchBase, main.Remote);
            Assert.Equal(source, CommitNative.ReadNativeBranch(FeatureBranch));

            await using var connection = new MySqlConnection(CommitNative.ProjectConnection);
            await connection.OpenAsync(CommitToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@hash ORDER BY parent_index";
            command.Parameters.AddWithValue("@hash", commit);
            var parents = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(CommitToken);
            while (await reader.ReadAsync(CommitToken))
                parents.Add(reader.GetString(0));

            Assert.Equal(new[] { _branchBase, source }, parents);
        }

        /// <summary>Reads the exact acknowledgement from the ordinary merge route.</summary>
        private async Task<string> SendFreshMergeAsync(FederationBranchMergeRequest merge,
            FederationBranchEditToken token, int expectedStatus)
        {
            using var request = BranchHttpRequest(HttpMethod.Post, "branches/merge", token);
            request.Content = JsonContent.Create(merge);
            using var response = await Client.SendAsync(request, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            Assert.Equal(expectedStatus, (int)response.StatusCode);
            Assert.Equal("committed_locally", body.GetProperty("publicationState").GetString());
            return body.GetProperty("commitHash").GetString()!;
        }

        /// <inheritdoc />
        public async Task ExpireObservationAsync(DateTimeOffset observedAt)
        {
            Assert.IsType<LeaseClock>(_branchClock).Set(observedAt);
            var head = Assert.IsType<string>(CommitNative.ReadNativeBranch(FeatureBranch));
            await CommitHistory.ObservePublishedHeadAsync(Route.ForBranch(FeatureBranch), head, CommitToken);
            await WriteFeatureDraftAsync("offline feature draft");
        }

        /// <inheritdoc />
        public async Task<BranchObservation> GetFeatureStatusAsync(DateTimeOffset now)
        {
            Assert.IsType<LeaseClock>(_branchClock).Set(now);
            using var status = BranchHttpRequest(HttpMethod.Get, "status?branch=" + Uri.EscapeDataString(FeatureBranch));
            using var response = await Client.SendAsync(status, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            return new(body.GetProperty("stale").GetBoolean(), body.GetProperty("observedUtc").GetDateTimeOffset());
        }

        /// <inheritdoc />
        async Task<BranchContractState> IFederationBranchProbe.ReadAsync()
        {
            var heads = CommitNative.ReadNativeHeads();
            var feature = CommitNative.ReadNativeBranch(FeatureBranch);
            var published = CommitNative.ReadNativeBranch(FeatureBranch, remote: true);
            await using var featureView = OpenAuthoredObserver(FeatureBranch);
            var draft = await featureView.TodoItems.AsNoTracking()
                .Where(item => item.Id == FederationLocalExecutionContract.TodoId)
                .Select(item => item.Title).SingleAsync(CommitToken);

            await using var main = new MySqlConnection(CommitNative.ProjectConnection);
            await main.OpenAsync(CommitToken);
            await using var command = main.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM dolt_commit_ancestors WHERE parent_index=1";
            var merges = Convert.ToInt32(await command.ExecuteScalarAsync(CommitToken), CultureInfo.InvariantCulture);
            return new(LabelNativeBranch(heads.Local)!, LabelNativeBranch(heads.Remote)!,
                LabelNativeBranch(feature), LabelNativeBranch(published), draft, merges);
        }

        /// <summary>Saves an ordinary tracked feature edit and commits only its exact reviewed working root.</summary>
        private async Task<string> AuthorFeatureAsync(string title)
        {
            await WriteFeatureDraftAsync(title);
            using var preview = BranchHttpRequest(HttpMethod.Get, "commit-preview?branch=" + Uri.EscapeDataString(FeatureBranch));
            using var reviewed = await Client.SendAsync(preview, CommitToken);
            var body = await RequireCommitSuccessAsync(reviewed);
            var token = Assert.IsType<FederationBranchEditToken>(_featureLease);
            using var commit = BranchHttpRequest(HttpMethod.Post,
                "branches/" + Uri.EscapeDataString(FeatureBranch) + "/commits", token);
            commit.Content = JsonContent.Create(new FederationLocalCommitRequest(Guid.NewGuid(), body.GetProperty("head").GetString()!,
                body.GetProperty("workingSet").GetString()!, token.Fence, Route.OwnerSubjectId, title));
            using var response = await Client.SendAsync(commit, CommitToken);
            var reply = await RequireCommitSuccessAsync(response);
            Assert.Equal(201, (int)response.StatusCode);
            Assert.Equal("committed_locally", reply.GetProperty("publicationState").GetString());
            var head = Assert.IsType<string>(CommitNative.ReadNativeBranch(FeatureBranch));
            Assert.Equal(head, reply.GetProperty("commitHash").GetString());
            return head;
        }

        /// <summary>Uses the real branch write journal while seeding each isolated fixture draft.</summary>
        private async Task WriteFeatureDraftAsync(string title)
        {
            await using var scope = OpenProjectScope(Assert.IsType<FederationBranchEditToken>(_featureLease), FeatureBranch);
            var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var item = await db.TodoItems.SingleAsync(row => row.Id == FederationLocalExecutionContract.TodoId, CommitToken);
            item.Title = title;
            await db.SaveChangesAsync(CommitToken);
        }

        /// <summary>Uses the ordinary auth and explicit edit headers for branch routes.</summary>
        private HttpRequestMessage BranchHttpRequest(HttpMethod method, string route, FederationBranchEditToken? token = null)
        {
            var request = CreateRequest(method, "", token, Route.OwnerSubjectId);
            request.RequestUri = new Uri($"/qbrainai/federation/projects/{Route.ProjectId:D}/{route}", UriKind.Relative);
            return request;
        }

        /// <summary>Projects only exact, independently observed hashes to the shared fixture's labels.</summary>
        private string? LabelNativeBranch(string? head)
        {
            if (head is null)
                return null;
            if (head == _branchBase)
                return "C0";
            if (head == _firstFeatureHead)
                return "F1";
            return head == _secondFeatureHead ? "F2" : head;
        }
    }
}