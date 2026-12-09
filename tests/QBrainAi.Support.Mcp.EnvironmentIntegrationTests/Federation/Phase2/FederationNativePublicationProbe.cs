using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase4.PublicationIntentRecoveryContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Binds the shared publication recovery scenario to actual local and peer data.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-003, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart and TEST-MCP-223.</remarks>
public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Exercises native commit, interrupted intent persistence and startup recovery.</summary>
    internal static async Task ExecutePublicationRecoveryContractAsync()
    {
        var leaseClock = new LeaseClock();
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy", leaseClock,
            editingSession: FederationLocalExecutionContract.AuthorizedOwner, issuer: new LocalTokenIssuer());
        await probe.PrepareAsync();
        await probe.PrepareCommitAssertionsAsync(leaseClock);
        await probe.WaitForPublicationStartupAsync();
        await AssertRecoveryAsync(probe);
    }

    /// <summary>Separately observes actual project history, control rows and the disposable receiver's ref.</summary>
    /// <remarks>2026-12-08: FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart and TEST-MCP-223.</remarks>
    private sealed partial class NativeLocalExecutionProbe : IPublicationRecoveryProbe
    {
        private readonly Guid _offlineRequest = Guid.NewGuid();
        private string? _recoveryHead;
        private string? _importedHead;
        private NativePublicationTransport? _recoveryTransport;
        private FederationBranchScope? _recoveryScope;

        /// <inheritdoc />
        public async Task CommitOfflineThenStopBeforeIntentAsync()
        {
            _recoveryScope = Route.Scope;
            _recoveryTransport = new NativePublicationTransport(CommitNative, Route.Scope, _offlineRequest);
            await SaveAsync("offline commit");
            await ExecuteRecoveryControlSqlAsync("""
                CREATE TRIGGER refuse_commit_intent BEFORE INSERT ON DataAuditLogs
                WHEN NEW.SourceType = 'FederationCommitIntent'
                BEGIN
                    SELECT RAISE(ABORT, 'fixture stopped before intent persistence');
                END
                """);
            var preview = await CommitHistory.PreviewAsync(Route, CommitToken);
            var fence = Assert.IsType<FederationBranchEditToken>(_editToken);
            var request = new FederationLocalCommitRequest(_offlineRequest, preview.Head, preview.WorkingSet,
                fence.Fence, Route.OwnerSubjectId, "Offline authored change");
            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => CommitHistory.CommitAsync(
                Route, fence, Route.OwnerSubjectId, request, CommitToken));
            Assert.Equal(19, Assert.IsType<SqliteException>(exception.InnerException).SqliteErrorCode);
            (_recoveryHead, var remoteHead) = CommitNative.ReadNativeHeads();
            Assert.NotEqual(_commitBase, _recoveryHead);
            Assert.Equal(_commitBase, remoteHead);
            await CloseApplicationAsync();
        }

        /// <inheritdoc />
        public async Task RestartOfflineAsync()
        {
            await ExecuteRecoveryControlSqlAsync("DROP TRIGGER refuse_commit_intent");
            await RestartAsync("LG");
            await WaitForPublicationStartupAsync();
            var state = await ((IPublicationRecoveryProbe)this).ReadAsync();
            Assert.Equal(new[] { "A1" }, state.Pending);
            Assert.Empty(state.Published);
        }

        /// <inheritdoc />
        public Task ScanAsync() => Host.Services.GetRequiredService<FederationPublicationRecovery>()
            .DispatchAsync(Route, Assert.IsType<NativePublicationTransport>(_recoveryTransport), CommitToken);

        /// <inheritdoc />
        public Task ReconnectAndImportAsync(string importedHead)
        {
            Assert.Equal("B1", importedHead);
            _importedHead = CommitNative.ImportRecoveryPeerCommit(Assert.IsType<string>(_recoveryHead), Route.ProjectId);
            Assert.NotEqual(_recoveryHead, _importedHead);
            Assert.Equal(_commitBase, CommitNative.ReadNativeHeads().Remote);
            Assert.IsType<NativePublicationTransport>(_recoveryTransport).IsAvailable = true;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        async Task<PublicationRecoveryState> IPublicationRecoveryProbe.ReadAsync()
        {
            var scope = Assert.IsType<FederationBranchScope>(_recoveryScope);
            var (current, peer) = CommitNative.ReadNativeHeads();
            await using var native = new MySqlConnection(CommitNative.ProjectConnection);
            await native.OpenAsync(CommitToken);
            await using var history = native.CreateCommand();
            history.CommandText = "SELECT commit_hash FROM dolt_log";
            var authored = new List<string>();
            await using (var row = await history.ExecuteReaderAsync(CommitToken))
            {
                while (await row.ReadAsync(CommitToken))
                {
                    var head = row.GetString(0);
                    if (head == _commitBase)
                        break;

                    authored.Add(LabelRecoveryHead(head));
                }
            }

            authored.Reverse();
            Assert.Equal(LabelRecoveryHead(current), authored.LastOrDefault());
            await using var control = await OpenRecoveryControlAsync();
            await using var audit = control.CreateCommand();
            audit.CommandText = """
                SELECT SourceType, FederationOperationId, RequestId, WorkspaceId, EntityKey, CorrelationId, Actor
                  FROM DataAuditLogs
                 WHERE SourceType IN ('FederationCommitIntent', 'FederationPublicationReceipt')
                """;
            var pending = new List<string>();
            var receipts = new List<string>();
            await using (var row = await audit.ExecuteReaderAsync(CommitToken))
            {
                while (await row.ReadAsync(CommitToken))
                {
                    Assert.Equal(_offlineRequest.ToString("D"), row.GetString(2));
                    Assert.Equal(scope.ProjectId.ToString("D"), row.GetString(3));
                    Assert.Equal(scope.Branch, row.GetString(4));
                    Assert.Equal(scope.NodeId, row.GetString(5));
                    Assert.Equal(FederationLocalExecutionContract.AuthorizedOwner, row.GetString(6));
                    var head = LabelRecoveryHead(row.GetString(1));
                    (row.GetString(0) == "FederationCommitIntent" ? pending : receipts).Add(head);
                }
            }

            if (receipts.Count != 0)
            {
                Assert.Equal(_recoveryHead, CommitNative.ReadNativeBranch(
                    "upload/phase4-receipt/" + _offlineRequest.ToString("N"), remote: true));
                Assert.Equal(1, Assert.IsType<NativePublicationTransport>(_recoveryTransport).DeliveryCount);
            }

            Assert.True(pending.Count <= 1);
            return new(authored, pending.Where(head => !receipts.Contains(head)).ToArray(),
                peer == _commitBase ? [] : [LabelRecoveryHead(peer)], receipts);
        }

        /// <summary>Waits for the actual enrolled-host restart recovery before any explicit dispatch.</summary>
        internal async Task WaitForPublicationStartupAsync()
        {
            var worker = Host.Services.GetServices<IHostedService>().OfType<BackgroundService>()
                .Single(service => service.GetType().Name == "FederationPublicationRecoveryStartup");
            await Assert.IsAssignableFrom<Task>(worker.ExecuteTask).WaitAsync(CommitToken);
        }

        /// <summary>Resolves immutable test symbols without hardcoding generated native hashes.</summary>
        private string LabelRecoveryHead(string head) =>
            head == _recoveryHead ? "A1" : head == _importedHead ? "B1" : head;

        /// <summary>Opens the surviving operational catalog independently of the application lifetime.</summary>
        private async Task<SqliteConnection> OpenRecoveryControlAsync()
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_workspace, "control.db"),
                Pooling = false,
                Mode = SqliteOpenMode.ReadWrite,
            }.ConnectionString);
            try
            {
                await connection.OpenAsync(CommitToken);
                return connection;
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        /// <summary>Installs or removes the isolated interruption at the operational write boundary.</summary>
        private async Task ExecuteRecoveryControlSqlAsync(string sql)
        {
            await using var connection = await OpenRecoveryControlAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(CommitToken);
        }
    }

    /// <summary>Connects the recovery dispatch to a native peer with a persistent exact-hash receipt ref.</summary>
    /// <remarks>2026-12-08: TEST-MCP-223. The fixture advances public main only after the transport is connected.</remarks>
    private sealed class NativePublicationTransport(
        LocalProjectDoltFixture native, FederationBranchScope scope, Guid request) : IFederationPublicationTransport
    {
        /// <inheritdoc />
        public bool IsAvailable { get; set; }
        internal int DeliveryCount { get; private set; }

        /// <inheritdoc />
        public Task<FederationPublicationReceipt> PublishAsync(
            FederationPublicationIntent intent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.True(IsAvailable);
            Assert.Equal(scope, intent.Scope);
            Assert.Equal(request, intent.RequestId);
            DeliveryCount++;
            var receipt = native.AcceptRecoveryPublication(intent.Head, intent.RequestId);
            return Task.FromResult(new FederationPublicationReceipt(scope, intent.Head, intent.RequestId, receipt));
        }
    }
}