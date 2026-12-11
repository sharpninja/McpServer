using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;
using QBrainAi.Support.Mcp.Tests.Federation.Phase4;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Shares the existing native host fixture with the Phase 4 commit contract.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, TEST-MCP-223/232/237.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Prepares a new native branch and binds the same assertions to the real service graph.</summary>
    internal static async Task ExecuteCommitContractAsync(Func<IFederationCommitProbe, Task> assertion)
    {
        const string subject = "agent-1";
        var clock = new LeaseClock();
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy", clock, subject,
            new LocalTokenIssuer(), settings: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Mcp:Federation:Projects:0:OwnerSubjectId"] = subject,
                ["Mcp:Federation:Projects:0:SchemaVersion"] = "phase3",
                ["Mcp:SessionLogSanitization:Rules:0:Id"] = "phase4-fixture",
                ["Mcp:SessionLogSanitization:Rules:0:Pattern"] = FederationCommitContract.SyntheticSecret,
            });
        await probe.PrepareAsync();
        await probe.PrepareCommitAssertionsAsync(clock);
        await assertion(probe);
    }

    /// <summary>Commits an ordinary authenticated node edit and waits for its independently persisted delivery receipt.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-178,
    /// TR-MCP-FEDERATION-002/005/008 and TEST-MCP-223/226/229.</remarks>
    internal static async Task<string> VerifyPhase5PublicationOriginAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, Guid requestId, Task preparationSeen)
    {
        var project = route.ProjectId.ToString("D");
        var prefix = $"Mcp:Federation:InitialClone:{project}";
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Mcp:Federation:Projects:0:ProjectId"] = project,
            ["Mcp:Federation:Projects:0:OwnerSubjectId"] = route.OwnerSubjectId,
            ["Mcp:Federation:Projects:0:CreatorTag"] = route.CreatorTag,
            ["Mcp:Federation:Projects:0:SchemaVersion"] = route.SchemaVersion,
            ["Mcp:Federation:HubGatewayOrigin"] = remote.Endpoint.GetLeftPart(UriPartial.Authority),
            ["Mcp:Federation:HubGatewayCertificateSha256"] = pin,
            [$"Mcp:Federation:NodeCredentials:{route.NodeId}"] = secret,
            [$"{prefix}:ExecutablePath"] = remote.ExecutablePath,
            [$"{prefix}:ExecutableSha256"] = remote.ExecutableSha256,
            [$"{prefix}:TransportPolicyPath"] = remote.TransportPolicyPath,
        };
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: route.OwnerSubjectId,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        return await node.CommitPhase5CandidateAsync(requestId, preparationSeen);
    }

    /// <summary>Captures only stable codes emitted by the production polling worker during a binding failure.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TEST-MCP-226/229. Credentials and transport exceptions are excluded.</remarks>
    private sealed class PublicationWorkerDiagnostics : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _codes = new();

        public ILogger CreateLogger(string categoryName) => categoryName == typeof(FederationNodePollingWorker).FullName
            ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (state is not IReadOnlyList<KeyValuePair<string, object?>> fields)
                return;
            var code = fields.FirstOrDefault(field => field.Key == "Code").Value as string;
            if (code is { Length: > 0 and <= 64 } && code.All(character => char.IsAsciiLetterLower(character) || character == '_'))
                _codes.Enqueue($"{eventId.Name}={code}");
        }

        internal string Read() => string.Join(", ", _codes.Distinct(StringComparer.Ordinal));

        public void Dispose()
        {
        }
    }

    /// <summary>Observes native roots and durable control rows independently of the products' route responses.</summary>
    /// <remarks>2026-12-08: TR-MCP-FEDERATION-002/011/016 and TEST-MCP-223/232/237.</remarks>
    private sealed partial class NativeLocalExecutionProbe : IFederationCommitProbe
    {
        private readonly Dictionary<string, string> _commitRoots = new(StringComparer.Ordinal);
        private string _commitBase = "";
        private string? _committed;
        private bool _promotedFixture;
        private LeaseClock? _commitClock;

        private LocalProjectDoltFixture CommitNative => Assert.IsType<LocalProjectDoltFixture>(_dolt);
        private CancellationToken CommitToken => TestContext.Current.CancellationToken;
        private FederationLocalHistoryService CommitHistory => Host.Services.GetRequiredService<FederationLocalHistoryService>();

        /// <summary>Uses the normal commit endpoint and observes its worker acknowledgement without driving transport from the fixture.</summary>
        /// <remarks>2026-12-11: TASK-FEDPH5-003, TEST-MCP-226/229.</remarks>
        internal async Task<string> CommitPhase5CandidateAsync(Guid requestId, Task preparationSeen)
        {
            Assert.True(Host.Services.GetRequiredService<FederationNodeControlClient>().HasPublicationTransport(Route.ProjectId));
            var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            var edit = new LocalEdit(Route.NodeId, Route.ProjectId, Route.Branch, Route.OwnerSubjectId, "T1", "node candidate");
            Assert.Equal(200, await EditAsync(edit));
            var preview = await CommitHistory.PreviewAsync(Route, CommitToken);
            var token = Assert.IsType<FederationBranchEditToken>(_editToken);
            using var request = CommitHttpRequest(HttpMethod.Post, "branches/main/commits");
            request.Content = JsonContent.Create(new FederationLocalCommitRequest(requestId, preview.Head, preview.WorkingSet,
                token.Fence, Route.OwnerSubjectId, "Publish owned node candidate"));
            using var response = await Client.SendAsync(request, CommitToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var payload = await RequireCommitSuccessAsync(response);
            var commit = payload.GetProperty("commitHash").GetString()!;
            Assert.NotEqual(preview.Head, commit);
            var intent = new FederationPublicationIntent(Route.Scope, commit, requestId, Route.OwnerSubjectId);
            var store = Host.Services.GetRequiredService<FederationCommitIntentStore>();

            try
            {
                await preparationSeen.WaitAsync(TimeSpan.FromSeconds(15), CommitToken);
            }
            catch (TimeoutException)
            {
                Assert.Fail($"The worker did not initiate publication after the commit. Worker outcomes: {diagnostics.Read()}");
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(CommitToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                while (!await store.IsAcknowledgedAsync(intent, deadline.Token))
                    await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
            }
            catch (OperationCanceledException) when (!CommitToken.IsCancellationRequested)
            {
                var pending = (await CommitHistory.RecoverPublicationIntentsAsync(Route, CommitToken)).Count;
                Assert.Fail($"No publication acknowledgement. Pending commits: {pending}. Worker outcomes: {diagnostics.Read()}");
            }
            Assert.Equal(commit, (await CommitHistory.StatusAsync(Route, CommitToken)).Local.Head);
            Assert.Equal(edit.Title, await ReadTitleAsync(edit));
            return commit;
        }

        /// <summary>Establishes the literal fence and persists an independently observed public baseline.</summary>
        internal async Task PrepareCommitAssertionsAsync(LeaseClock leaseClock)
        {
            _commitClock = leaseClock;
            (_commitBase, var remote) = CommitNative.ReadNativeHeads();
            Assert.Equal(_commitBase, remote);
            await CommitHistory.ObservePublishedHeadAsync(Route, remote, CommitToken);
            for (var fence = 2; fence <= 4; fence++)
            {
                leaseClock.Advance();
                var lease = await RequestLeaseAsync(Route.OwnerSubjectId);
                Assert.Equal(fence, lease.Fence);
                _editToken = new FederationBranchEditToken(lease.OwnerSessionId, lease.Fence);
            }
        }

        /// <inheritdoc />
        public async Task SaveAsync(string value)
        {
            using var request = CreateRequest(HttpMethod.Put, "T1", subject: Route.OwnerSubjectId);
            request.Content = JsonContent.Create(new { title = value });
            using var response = await Client.SendAsync(request, CommitToken);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(CommitToken));
            RecordWorkingRoot();
        }

        /// <inheritdoc />
        public async Task PromoteSnapshotAsync(string value)
        {
            await using var project = OpenAuthoredObserver("main");
            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { title = value }));
            var payloadHash = Convert.ToHexString(SHA256.HashData(payload));
            await project.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO PromotedSessionSnapshots (WorkspaceId, OriginNodeId, SourceType, SessionId, `Rows`, PayloadHash, Payload)
                VALUES ({project.CurrentWorkspaceId}, 'LG', 'Codex', 'S1', 1, {payloadHash}, {payload})
                """, CommitToken);
            _promotedFixture = true;
            RecordWorkingRoot();
        }

        /// <inheritdoc />
        public async Task<CommitContractStatus> StatusAsync()
        {
            using var request = CommitHttpRequest(HttpMethod.Get, "status");
            using var response = await Client.SendAsync(request, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            Assert.NotEqual(default, body.GetProperty("observedUtc").GetDateTimeOffset());
            return new(body.GetProperty("branch").GetString()!, LabelHead(body.GetProperty("localHead").GetString()!),
                LabelHead(body.GetProperty("publishedHead").GetString()!), LabelRoot(body.GetProperty("workingSet").GetString()!),
                body.GetProperty("dirty").GetBoolean());
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<CommitContractChange>> DiffAsync(string from, string to)
        {
            using var request = CommitHttpRequest(HttpMethod.Get, $"diff?from={ResolveHead(from)}&to={ResolveRoot(to)}");
            using var response = await Client.SendAsync(request, CommitToken);
            return ReadTitleChanges(await RequireCommitSuccessAsync(response));
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> HistoryAsync()
        {
            using var request = CommitHttpRequest(HttpMethod.Get, "history");
            using var response = await Client.SendAsync(request, CommitToken);
            var body = await RequireCommitSuccessAsync(response);
            var hashes = body.GetProperty("commits").EnumerateArray()
                .Select(commit => commit.GetProperty("hash").GetString()!).ToArray();
            var baselineIndex = Array.IndexOf(hashes, _commitBase);
            Assert.True(baselineIndex >= 0);
            return hashes.Take(baselineIndex + 1).Select(LabelHead).ToArray();
        }

        /// <inheritdoc />
        public async Task<CommitContractPreview> PreviewAsync()
        {
            using var request = CommitHttpRequest(HttpMethod.Get, "commit-preview");
            using var response = await Client.SendAsync(request, CommitToken);
            var diagnostic = await response.Content.ReadAsStringAsync(CommitToken);
            using var json = JsonDocument.Parse(diagnostic);
            var body = json.RootElement;
            return response.IsSuccessStatusCode
                ? new((int)response.StatusCode, null, LabelHead(body.GetProperty("head").GetString()!),
                    LabelRoot(body.GetProperty("workingSet").GetString()!), ReadTitleChanges(body), diagnostic)
                : new((int)response.StatusCode, body.GetProperty("code").GetString(), null, null, [], diagnostic);
        }

        /// <inheritdoc />
        public async Task<CommitContractReply> CommitAsync(Guid requestId, string expectedHead, string expectedWorkingSet, long fence)
        {
            using var response = await SendCommitAsync(requestId, expectedHead, expectedWorkingSet, fence);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(CommitToken);
            return response.IsSuccessStatusCode
                ? new((int)response.StatusCode, body.GetProperty("publicationState").GetString()!,
                    LabelHead(body.GetProperty("commitHash").GetString()!))
                : new((int)response.StatusCode, body.GetProperty("code").GetString()!, null);
        }

        /// <inheritdoc />
        public async Task CommitThenLoseReplyAsync(Guid requestId, string expectedHead, string expectedWorkingSet, long fence)
        {
            using var discarded = await SendCommitAsync(requestId, expectedHead, expectedWorkingSet, fence);
            Assert.NotEqual(_commitBase, CommitNative.ReadNativeHeads().Local);
        }

        /// <inheritdoc />
        Task IFederationCommitProbe.RestartAsync() => RestartAsync("LG");

        /// <inheritdoc />
        public Task<string> PollAsync(string desiredHead)
        {
            Assert.Equal("A1", desiredHead);
            var candidate = CommitNative.CreateIncomingCandidate();
            Assert.NotEqual(_commitBase, candidate);
            Assert.IsType<LeaseClock>(_commitClock).Advance();
            return CommitHistory.AssessIncomingAsync(Route, candidate, CommitToken);
        }

        /// <inheritdoc />
        public async Task<CommitContractState> ReadAsync()
        {
            var (local, remote) = CommitNative.ReadNativeHeads();
            await using var connection = new MySqlConnection(CommitNative.ProjectConnection);
            await connection.OpenAsync(CommitToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT DOLT_HASHOF_DB('HEAD') <> DOLT_HASHOF_DB('WORKING') OR DOLT_HASHOF_DB('HEAD') <> DOLT_HASHOF_DB('STAGED')";
            var dirty = Convert.ToBoolean(await command.ExecuteScalarAsync(CommitToken), CultureInfo.InvariantCulture);
            command.CommandText = _promotedFixture
                ? "SELECT Payload FROM PromotedSessionSnapshots WHERE SessionId='S1'"
                : "SELECT Title FROM TodoItems WHERE Id='T1'";
            var value = await command.ExecuteScalarAsync(CommitToken);
            var branchValue = _promotedFixture
                ? JsonSerializer.Deserialize<JsonElement>(Assert.IsType<byte[]>(value)).GetProperty("title").GetString()!
                : Assert.IsType<string>(value);

            command.CommandText = """
                SELECT log.commit_hash, ancestor.parent_hash, log.committer, log.message
                FROM dolt_log AS log
                LEFT JOIN dolt_commit_ancestors AS ancestor
                  ON log.commit_hash = ancestor.commit_hash AND ancestor.parent_index = 0
                """;
            var authored = new List<CommitContractEntry>();
            await using (var entries = await command.ExecuteReaderAsync(CommitToken))
            {
                const string marker = "\n\nMCP-Federation: ";
                while (await entries.ReadAsync(CommitToken))
                {
                    var hash = entries.GetString(0);
                    if (string.Equals(hash, _commitBase, StringComparison.Ordinal))
                        continue;
                    var message = entries.GetString(3);
                    var offset = message.LastIndexOf(marker, StringComparison.Ordinal);
                    if (offset < 0)
                        continue;

                    using var metadata = JsonDocument.Parse(message[(offset + marker.Length)..]);
                    authored.Add(new(LabelHead(hash), LabelHead(entries.GetString(1)),
                        metadata.RootElement.GetProperty("RequestId").GetGuid(), entries.GetString(2)));
                }
            }

            await using var scope = Host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var audit = await db.DataAuditLogs.AsNoTracking().IgnoreQueryFilters().ToArrayAsync(CommitToken);
            var intents = audit.Where(row => row.SourceType == "FederationCommitIntent" && row.Action == "publication_pending")
                .Select(row =>
                {
                    Assert.Equal(Route.ProjectId.ToString("D"), row.WorkspaceId);
                    Assert.Equal(Route.Branch, row.EntityKey);
                    Assert.Equal(Route.OwnerSubjectId, row.Actor);
                    Assert.Equal(FederationCommitContract.RequestId.ToString("D"), row.RequestId);
                    return LabelHead(Assert.IsType<string>(row.FederationOperationId));
                }).ToArray();
            var diagnostics = audit.SelectMany(row => new[]
            {
                row.CurrentSnapshotJson, row.PreviousSnapshotJson, row.DiffJson, row.MetadataJson,
            }).OfType<string>().ToArray();

            return new(dirty, LabelHead(local), LabelHead(remote), LabelRoot(CommitNative.ReadWorkingRoot()),
                branchValue, authored, intents, diagnostics);
        }

        /// <summary>Submits an exact request and records the native head independently of its wire body.</summary>
        private async Task<HttpResponseMessage> SendCommitAsync(Guid id, string head, string root, long fence)
        {
            using var request = CommitHttpRequest(HttpMethod.Post, "branches/main/commits");
            request.Content = JsonContent.Create(new FederationLocalCommitRequest(
                id, ResolveHead(head), ResolveRoot(root), fence, Route.OwnerSubjectId, "Review fixture draft"));
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CommitToken);
            if (response.IsSuccessStatusCode)
                _committed ??= CommitNative.ReadNativeHeads().Local;

            return response;
        }

        /// <summary>Uses the existing workspace key and bearer claims for the normal product routes.</summary>
        private HttpRequestMessage CommitHttpRequest(HttpMethod method, string route)
        {
            var request = CreateRequest(method, "", subject: Route.OwnerSubjectId);
            request.RequestUri = new Uri($"/qbrainai/federation/projects/{Route.ProjectId:D}/{route}", UriKind.Relative);
            return request;
        }

        /// <summary>Requires success while keeping failure diagnostics available to the test runner.</summary>
        private async Task<JsonElement> RequireCommitSuccessAsync(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync(CommitToken);
            Assert.True(response.IsSuccessStatusCode, body);
            return JsonSerializer.Deserialize<JsonElement>(body);
        }

        /// <summary>Reads the actual TODO row's changed fields from the preview or diff response.</summary>
        private static CommitContractChange[] ReadTitleChanges(JsonElement body) =>
            body.GetProperty("changes").EnumerateArray().Where(item => item.GetProperty("table").GetString() == "TodoItems")
                .Select(item => item.GetProperty("after"))
                .Select(after => new CommitContractChange(after.GetProperty("Id").GetString()!,
                    "title", after.GetProperty("Title").GetString()!)).ToArray();

        /// <summary>Labels a new working root only after readback from a fresh native connection.</summary>
        private void RecordWorkingRoot() =>
            _commitRoots.Add("W" + (_commitRoots.Count + 1).ToString(CultureInfo.InvariantCulture), CommitNative.ReadWorkingRoot());

        private string LabelRoot(string hash) => _commitRoots.FirstOrDefault(entry => entry.Value == hash).Key ?? hash;
        private string ResolveRoot(string label) => _commitRoots.GetValueOrDefault(label, label);
        private string ResolveHead(string label) => label == "C0" ? _commitBase : label;
        private string LabelHead(string hash) => hash == _commitBase ? "C0" : hash == _committed ? "A1" : hash;
    }
}