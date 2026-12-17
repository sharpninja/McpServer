using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using QBrainAi.Client;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationWorkerGateContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

public sealed partial class FederationIncomingOwnerApplyTests
{
    /// <summary>Runs the hosted worker against its HTTPS boundary and real native owner during an admitted edit.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-001, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
    /// TR-MCP-FEDERATION-016 and TEST-MCP-237. A controlled claim releases pending incoming work at the held gate.</remarks>
    [Fact]
    public Task WorkerPollWaitsOnHeldOwnerGateThenReturnsWaitingLocalWork() => VerifyWorkerGateFixtureAsync(maintenanceFenced: false);

    /// <summary>Verifies the node worker stays running during a fenced maintenance interval and resumes after release.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    [Fact]
    public Task WorkerSurvivesMaintenanceFenceAndResumesAfterRelease() => VerifyWorkerGateFixtureAsync(maintenanceFenced: true);

    /// <summary>Starts an isolated native repository and executes the selected worker boundary case.</summary>
    private static async Task VerifyWorkerGateFixtureAsync(bool maintenanceFenced)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        using var ownerDatabase = new DoltNativeMigrationProbe();
        var root = Directory.CreateTempSubdirectory("qbrain-fed-worker-");
        try
        {
            await VerifyWorkerGateAsync(ownerDatabase.ConnectionString, root, maintenanceFenced, token);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Observes the worker's explicit maintenance refusal without inferring timing from a sleep.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested and TEST-MCP-234.</remarks>
    private sealed class MaintenanceWorkerLogger(ILogger<FederationNodePollingWorker> inner) : ILogger<FederationNodePollingWorker>
    {
        private readonly TaskCompletionSource _refused = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the worker observes the active maintenance fence.</summary>
        internal Task Refused => _refused.Task;

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        /// <inheritdoc />
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).Contains("maintenance_not_ready", StringComparison.Ordinal))
                _refused.TrySetResult();

            inner.Log(level, id, state, exception, formatter);
        }
    }

    /// <summary>Observes the real worker report, release ordering, roots and draft without interpreting a synthetic owner result.</summary>
    /// <remarks>2026-12-15: FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    private static async Task VerifyWorkerGateAsync(string ownerConnection, DirectoryInfo root, bool maintenanceFenced, CancellationToken token)
    {
        const string node = "AA";
        const string branch = "main";
        const string draft = "admitted draft";
        const long workerEpoch = 5;
        const long desiredGeneration = 7;
        var project = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var claimSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseClaim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var claimSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reported = new TaskCompletionSource<FederationSyncCommand>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pollRequests = 0;
        var failPoll = 0;

        await using var owner = new MySqlConnection(ownerConnection);
        await owner.OpenAsync(token);
        await ScalarAsync(owner, "CREATE TABLE Witness (Id INT PRIMARY KEY, Value VARCHAR(30))", token);
        await ScalarAsync(owner, "INSERT INTO Witness VALUES (1, 'original')", token);
        await ScalarAsync(owner, "CALL DOLT_COMMIT('-Am', 'base')", token);
        var baseline = await FederationHistorySql.ReadStateAsync(owner, token);
        await ScalarAsync(owner, "CALL DOLT_BRANCH('incoming', @head)", token, ("@head", baseline.Head));
        var incomingSettings = new MySqlConnectionStringBuilder(ownerConnection) { Pooling = false };
        incomingSettings.Database += "/incoming";
        await using var incomingDatabase = new MySqlConnection(incomingSettings.ConnectionString);
        await incomingDatabase.OpenAsync(token);
        await ScalarAsync(incomingDatabase, "UPDATE Witness SET Value='incoming' WHERE Id=1", token);
        await ScalarAsync(incomingDatabase, "CALL DOLT_COMMIT('-am', 'incoming candidate')", token);
        var incomingState = await FederationHistorySql.ReadStateAsync(incomingDatabase, token);
        Assert.NotEqual(baseline.Head, incomingState.Head);

        using var certificate = FederationHubIdentityBindingTests.CreateCertificate();
        var now = DateTimeOffset.UtcNow;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(server =>
            server.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate)));
        await using var gateway = builder.Build();
        gateway.MapPost("/connect/token", () => Results.Json(new FederationNodeGrant("fixture-token", "Bearer"),
            FederationNodeGrantJsonContext.Default.FederationNodeGrant));
        gateway.MapPost("/qbrainai/federation/control/poll", () =>
        {
            Interlocked.Increment(ref pollRequests);
            return Volatile.Read(ref failPoll) == 1
                ? Results.Json(new { code = "remote_unavailable" }, statusCode: 503)
                : Results.Json(new FederationSyncPoll(epoch,
                    [new(project, branch, incomingState.Head, 1, desiredGeneration, 0, workerEpoch - 1, null, null, null, now, null)]),
                    FederationSyncJsonContext.Default.FederationSyncPoll);
        });
        gateway.MapPost("/qbrainai/federation/control/claim", async (HttpContext http) =>
        {
            var command = await http.Request.ReadFromJsonAsync(FederationSyncJsonContext.Default.FederationSyncCommand, http.RequestAborted);
            Assert.NotNull(command);
            http.Response.OnCompleted(() =>
            {
                claimSent.TrySetResult();
                return Task.CompletedTask;
            });
            claimSeen.TrySetResult();
            await releaseClaim.Task.WaitAsync(http.RequestAborted);
            return Results.Json(new FederationSyncOperationReceipt(command.RequestId, Guid.NewGuid(), epoch, workerEpoch, null, null, null),
                FederationSyncJsonContext.Default.FederationSyncOperationReceipt);
        });
        gateway.MapPost("/qbrainai/federation/control/report", async (HttpContext http) =>
        {
            var command = await http.Request.ReadFromJsonAsync(FederationSyncJsonContext.Default.FederationSyncCommand, http.RequestAborted);
            Assert.NotNull(command);
            reported.TrySetResult(command);
            return new FederationSyncOperationReceipt(command.RequestId, Guid.NewGuid(), epoch, workerEpoch,
                command.ObservedGeneration, command.AcceptedHead, command.Outcome);
        });
        await gateway.StartAsync(token);
        var origin = gateway.Urls.Single();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Owner"] = ownerConnection,
            [$"Mcp:Federation:NodeCredentials:{node}"] = "fixture-secret",
            [$"Mcp:Federation:InitialClone:{project:D}:ExecutablePath"] = "unused-while-owner-blocks",
            [$"Mcp:Federation:InitialClone:{project:D}:Endpoint"] = origin,
        }).Build();
        FederationOptions options = new()
        {
            HubGatewayOrigin = origin,
            HubGatewayCertificateSha256 = certificate.GetCertHashString(HashAlgorithmName.SHA256),
            Projects = [new() { ProjectId = project, NodeId = node, OwnerSubjectId = "owner-a",
                LocalPath = root.FullName, SchemaVersion = "schema1", Branch = branch, ConnectionName = "Owner" }],
        };
        var projects = new FederationProjectCatalog(options, configuration, WorkspacePathNormalizer.Process);
        var route = Assert.Single(projects.LocalRoutes);
        var controlPath = Path.Combine(root.FullName, "control.db");
        await using var services = new ServiceCollection().AddScoped<WorkspaceContext>()
            .AddDbContext<McpDbContext>(settings => settings.UseSqlite($"Data Source={controlPath};Pooling=False"))
            .BuildServiceProvider();
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<McpDbContext>().Database.EnsureCreatedAsync(token);
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var clock = TimeProvider.System;
        var gates = new FederationBranchEditLeaseStore(scopes, clock, root.FullName);
        var intents = new FederationCommitIntentStore(scopes, clock);
        var observations = new FederationPublishedObservationStore(scopes, clock);
        var history = new FederationLocalHistoryService(gates, intents, observations,
            value => value, () => true, clock);
        using var control = new FederationNodeControlClient(options, configuration);
        Assert.True(control.HasIncomingTransport(project));
        var grant = await control.IssueControlGrantAsync(route, token);
        var work = Assert.Single((await control.PollAsync(project, grant, token)).Subscriptions);
        Assert.Equal(incomingState.Head, work.PublishedHead);
        await history.StatusAsync(route, token);
        await history.ObservePublishedHeadAsync(route, work.PublishedHead, token);
        using var workerLogs = LoggerFactory.Create(logging => logging.AddConsole());
        var ledger = new FederationAuditLedger(scopes);
        var incoming = new FederationNodeIncomingIntegration(control, new FederationIncomingOwnerApply(gates, clock),
            new FederationReviewControlStore(scopes, clock), observations, root.FullName);
        var cadence = new FederationNodePollCadence();
        var maintenanceLog = new MaintenanceWorkerLogger(workerLogs.CreateLogger<FederationNodePollingWorker>());
        using var worker = new FederationNodePollingWorker(projects, control, history, cadence,
            new FederationAuditDispatcher(ledger, scopes, new FederationProjectWriteJournal(ledger, gates)),
            new FederationPublicationRecovery(history, intents, gates), incoming, new FederationReviewControlStore(scopes, clock), maintenanceLog);
        var reader = new FederationBranchStatusReader(history, new FederationReviewControlStore(scopes, clock),
            gates, clock, Microsoft.Extensions.Options.Options.Create(options),
            new FederationBranchLifecycleService(gates, new FederationBranchSelection(), history), ledger, worker);
        var pollsBeforeStatus = Volatile.Read(ref pollRequests);
        var unknown = await reader.ReadAsync(route, token);
        Assert.Null(unknown.Connectivity);
        Assert.Null(unknown.WorkerEpoch);
        Assert.Equal(pollsBeforeStatus, Volatile.Read(ref pollRequests));

        await worker.StartAsync(token);
        try
        {
            var started = await Task.WhenAny(claimSeen.Task, Assert.IsAssignableFrom<Task>(worker.ExecuteTask)).WaitAsync(token);
            await started;
            Assert.Same(claimSeen.Task, started);
            var unclaimed = await reader.ReadAsync(route, token);
            Assert.Equal("connected", unclaimed.Connectivity);
            Assert.Equal(epoch, unclaimed.HubEpoch);
            Assert.Null(unclaimed.WorkerEpoch);
            if (maintenanceFenced)
            {
                await using var coordinator = await gates.EnterMaintenanceCoordinatorAsync(route.Scope, token);
                gates.WriteMaintenanceFence(route.Scope, "maintenance-fixture");
                releaseClaim.TrySetResult();
                var response = await Task.WhenAny(maintenanceLog.Refused, Assert.IsAssignableFrom<Task>(worker.ExecuteTask)).WaitAsync(token);
                Assert.Same(maintenanceLog.Refused, response);
                Assert.False(reported.Task.IsCompleted);
                Assert.Equal(baseline, await FederationHistorySql.ReadStateAsync(owner, token));
                gates.ReleaseMaintenanceFence(route.Scope, "maintenance-fixture");
            }

            FederationHistoryState edited;
            bool earlyReport;
            await using (await gates.EnterAsync(route.Scope, token))
            {
                releaseClaim.TrySetResult();
                await claimSent.Task.WaitAsync(token);
                earlyReport = await Task.WhenAny(reported.Task, Task.Delay(TimeSpan.FromMilliseconds(250), token)) == reported.Task;
                Assert.Equal(baseline, await FederationHistorySql.ReadStateAsync(owner, token));
                await ScalarAsync(owner, "UPDATE Witness SET Value=@draft WHERE Id=1", token, ("@draft", draft));
                edited = await FederationHistorySql.ReadStateAsync(owner, token);
            }

            if (maintenanceFenced)
                cadence.Wake();

            var report = await reported.Task.WaitAsync(token);
            var final = await FederationHistorySql.ReadStateAsync(owner, token);
            var value = await ScalarAsync(owner, "SELECT Value FROM Witness WHERE Id=1", token);
            var commits = await ScalarAsync(owner, "SELECT COUNT(*) FROM DOLT_LOG(@range)", token,
                ("@range", baseline.Head + ".." + final.Head));
            VerifyWaitingReport(new(earlyReport, report.Outcome, report.AcceptedHead,
                final.Head == baseline.Head, baseline.WorkingSet != edited.WorkingSet,
                final.Dirty && final.WorkingSet == edited.WorkingSet && Equals(draft, value),
                Convert.ToInt32(commits, System.Globalization.CultureInfo.InvariantCulture),
                report.RequestId != Guid.Empty &&
                (report.ProjectId, report.Branch, report.HubEpoch, report.WorkerEpoch, report.ObservedGeneration) ==
                (project, branch, epoch, (long?)workerEpoch, (long?)desiredGeneration)));

            // 2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract and FR-MCP-181 ac-OldWorkerEpochCannotReportSuccess.
            var connected = await reader.ReadAsync(route, token);
            Assert.Equal("connected", connected.Connectivity);
            Assert.Equal(workerEpoch, connected.WorkerEpoch);
            Assert.Null(worker.ReadControlStatus(route.Scope, Guid.NewGuid()).WorkerEpoch);
            Assert.Null(worker.ReadControlStatus(route.Scope with { ProjectId = Guid.NewGuid() }, epoch).Connectivity);
            Assert.Null(worker.ReadControlStatus(route.Scope with { Branch = "different" }, epoch).WorkerEpoch);

            Volatile.Write(ref failPoll, 1);
            cadence.Wake();
            while (worker.ReadControlStatus(route.Scope, epoch).Connectivity != "unavailable")
                await Task.Delay(TimeSpan.FromMilliseconds(20), token);
            var unavailable = await reader.ReadAsync(route, token);
            Assert.Equal("unavailable", unavailable.Connectivity);
            Assert.Null(unavailable.WorkerEpoch);
            Assert.Equal(connected.PublishedHead, unavailable.PublishedHead);
            Assert.Equal(connected.LocalHead, unavailable.LocalHead);
        }
        finally
        {
            releaseClaim.TrySetResult();
            await worker.StopAsync(token);
        }
    }
}
