using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using QBrainAi.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Owns a persistent working copy, an independent remote catalog, and one native Dolt listener.</summary>
/// <remarks>2026-12-06: FR-MCP-174 ac-OfflineLocalReadAfterWrite; TEST-MCP-222.
/// Restart the real process against its original data directory and observe both refs via fresh SQL connections.
/// </remarks>
internal sealed class LocalProjectDoltFixture(string directory) : IDisposable
{
    internal const string ProjectDatabase = "project_working";
    private const string RemoteDatabase = "project_remote";

    private int _port;
    private string? _binary;
    private string? _baseline;
    private Process? _server;
    private Task<string>? _stdout;
    private Task<string>? _stderr;

    /// <summary>Gets the host-local connection string for the owned working copy.</summary>
    internal string ProjectConnection => ConnectionString(ProjectDatabase);

    /// <summary>Gets the native SQL port reserved for the owned disposable process.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Provides stable routing to an owned Atlas peer.</remarks>
    internal uint Port => checked((uint)_port);

    /// <summary>Starts an empty standalone instance for the caller to provision.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Reuses the pinned Dolt process for the report boundary.</remarks>
    internal async Task StartEmptyAsync(CancellationToken cancellationToken)
    {
        _binary = await ResolveBinaryAsync(cancellationToken);
        await StartAsync(cancellationToken);
    }

    /// <summary>Seeds a committed TODO and an independent remote with the same head.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-001, TEST-MCP-232. Supports the promoted-session schema for a disposable secret fixture.</remarks>
    internal async Task PrepareAsync(
        CancellationToken cancellationToken, Guid? projectId = null, string title = "old", string schema = "phase1",
        bool seedOldSchema = false)
    {
        await StartEmptyAsync(cancellationToken);

        using (var admin = Open())
            FederationDoltContractStore.Execute(admin, "CREATE DATABASE project_working");

        var route = new FederationProjectRoute(
            projectId ?? FederationLocalExecutionContract.Atlas, "LG", FederationLocalExecutionContract.AuthorizedOwner,
            directory, schema, "main", ProjectConnection);
        var options = new DbContextOptionsBuilder<McpDbContext>();
        route.ConfigureDatabase(options);
        var workspace = new WorkspaceContext();
        workspace.BindProject(route);

        await using (var database = new McpDbContext(options.Options, workspace))
        {
            // The fixture already owns this empty catalog. Provision the authored model without a
            // server-level existence probe or the standalone migration chain.
            await database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(cancellationToken);
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO TodoItems (WorkspaceId, Id, Title, Section, Priority, Done, ItemKind, SectionOrder, ItemOrder)
                VALUES ({database.CurrentWorkspaceId}, {FederationLocalExecutionContract.TodoId}, {title}, 'Phase 2', 'Medium', 0, 'standard', 0, 0)
                """, cancellationToken);
        }

        using var source = Open(ProjectDatabase);
        // 2026-12-16: FR-MCP-186 ac-FeatureBranchSchemaCatchUp and TEST-MCP-234.
        if (seedOldSchema)
        {
            FederationDoltContractStore.Execute(source, "ALTER TABLE TodoItems DROP COLUMN Note");
            FederationDoltContractStore.Execute(source,
                "CREATE TABLE __EFMigrationsHistory (MigrationId VARCHAR(150) PRIMARY KEY, ProductVersion VARCHAR(32) NOT NULL)");
            FederationDoltContractStore.Execute(source,
                "INSERT INTO __EFMigrationsHistory VALUES ('20261204220949_Schema1','10.0.0')");
        }

        FederationDoltContractStore.Execute(
            source, "CALL DOLT_COMMIT('-Am', 'Phase 2 working copy', '--author', 'Fixture <fixture@example.invalid>')");
        _baseline = Head(source);

        var backup = new Uri(Path.Combine(directory, "remote-backup")).AbsoluteUri;
        FederationDoltContractStore.Execute(source, "CALL DOLT_BACKUP('sync-url', @p0)", backup);
        FederationDoltContractStore.Execute(source, "CALL DOLT_BACKUP('restore', @p0, @p1)", backup, RemoteDatabase);
        using var remote = Open(RemoteDatabase);
        Assert.Equal(_baseline, Head(remote));
    }

    /// <summary>Discards an authored test draft and starts a new branch from the disposable fixture baseline.</summary>
    /// <remarks>2026-12-06: FR-MCP-182 ac-BranchRevertDoesNotReuseSequence; TR-MCP-FEDERATION-009.</remarks>
    internal void RevertAndCreateIdentityBranch()
    {
        using var main = Open(ProjectDatabase);
        FederationDoltContractStore.Execute(main, "CALL DOLT_RESET('--hard', 'HEAD')");
        FederationDoltContractStore.Execute(main, "CALL DOLT_BRANCH('feature/identity')");
    }

    /// <summary>Seeds the original agent's draft while leaving the C0 history intact.</summary>
    internal void SeedBranchDraft()
    {
        using var main = Open(ProjectDatabase);
        FederationDoltContractStore.Execute(main, "UPDATE TodoItems SET Title='agent1 draft' WHERE Id='T1'");
    }

    /// <summary>Creates a feature checkout without altering the main working set or head.</summary>
    /// <remarks>2026-12-06: TR-MCP-FEDERATION-004 ac-PooledConnectionDoesNotLeakBranch.</remarks>
    internal void SeedFeatureBranch()
    {
        using (var main = Open(ProjectDatabase))
            FederationDoltContractStore.Execute(main, "CALL DOLT_BRANCH('feature/search')");

        using var feature = Open(ProjectDatabase + "/feature/search");
        FederationDoltContractStore.Execute(feature, "UPDATE TodoItems SET Title='feature' WHERE Id='T1'");
    }

    /// <summary>Creates two local commits and one independent commit on a side branch from the same initial head.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    internal (string Initial, string Local, string Side) CreateDivergentStatusHistory()
    {
        using var main = Open(ProjectDatabase);
        var initial = Head(main);
        FederationDoltContractStore.Execute(main, "CALL DOLT_BRANCH('status-divergence')");
        CommitTitle(main, "First local commit");
        CommitTitle(main, "Second local commit");
        using var side = Open(ProjectDatabase + "/status-divergence");
        CommitTitle(side, "Independent public commit");
        var localHead = Head(main);
        var sideHead = Assert.IsType<string>(
            FederationDoltContractStore.Scalar(side, "SELECT DOLT_HASHOF('HEAD')"));
        Assert.NotEqual(initial, sideHead);
        Assert.NotEqual(localHead, sideHead);
        return (initial, localHead, sideHead);

        static void CommitTitle(MySqlConnection connection, string title)
        {
            FederationDoltContractStore.Execute(connection, "UPDATE TodoItems SET Title=@p0 WHERE Id='T1'", title);
            FederationDoltContractStore.Execute(connection,
                "CALL DOLT_COMMIT('-Am', @p0, '--author', 'Fixture <fixture@example.invalid>')", title);
        }
    }

    /// <summary>Reads every cell of the cloned project's current and committed SQL tables.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    internal (string[] Current, string[] Committed, string[] Tables) ReadClone()
    {
        const string cloneDatabase = "project_clone";
        var backup = new Uri(Path.Combine(directory, "clone-backup")).AbsoluteUri;
        using (var source = Open(ProjectDatabase))
        {
            FederationDoltContractStore.Execute(source, "CALL DOLT_BACKUP('sync-url', @p0)", backup);
            FederationDoltContractStore.Execute(source, "CALL DOLT_BACKUP('restore', @p0, @p1)", backup, cloneDatabase);
        }

        using var clone = Open(cloneDatabase);
        var tables = ReadCells(clone, "SELECT TABLE_NAME FROM information_schema.tables WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE='BASE TABLE'");
        var current = new List<string>();
        var committed = new List<string> { Label(Head(clone)) };
        foreach (var table in tables)
        {
            var identifier = Identifier(table);
            current.AddRange(ReadCells(clone, "SELECT * FROM " + identifier));
            committed.AddRange(ReadCells(clone, "SELECT * FROM " + identifier + " AS OF 'HEAD'"));
        }
        return (current.ToArray(), committed.ToArray(), tables);
    }

    /// <summary>Stages an incoming publication candidate in the independent catalog without advancing its main ref.</summary>
    /// <remarks>2026-12-08: FR-MCP-175 ac-HubRequestDoesNotCommitDraft, TR-MCP-FEDERATION-002, TEST-MCP-223.</remarks>
    internal string CreateIncomingCandidate()
    {
        using (var remote = Open(RemoteDatabase))
            FederationDoltContractStore.Execute(remote, "CALL DOLT_BRANCH('candidate')");

        using var candidate = Open(RemoteDatabase + "/candidate");
        FederationDoltContractStore.Execute(candidate, "UPDATE TodoItems SET Title='hub candidate' WHERE Id='T1'");
        FederationDoltContractStore.Execute(candidate,
            "CALL DOLT_COMMIT('-Am', 'Incoming fixture', '--author', 'Hub <hub@example.invalid>')");
        return Assert.IsType<string>(FederationDoltContractStore.Scalar(candidate, "SELECT DOLT_HASHOF('HEAD')"));
    }

    /// <summary>Reads an exact named branch from one independent native catalog.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 and TEST-MCP-225.</remarks>
    internal string? ReadNativeBranch(string branch, bool remote = false)
    {
        using var connection = Open(remote ? RemoteDatabase : ProjectDatabase);
        return FederationDoltContractStore.Scalar(connection,
            "SELECT hash FROM dolt_branches WHERE name=@p0", branch) as string;
    }

    /// <summary>Transfers an exact feature ref through a disposable native file transport into an independent catalog.</summary>
    /// <remarks>2026-12-08: FR-MCP-177 ac-FeaturePublicationLeavesMainUnchanged and TEST-MCP-225.
    /// This supplies a native peer for the scoped Phase 4 contract.</remarks>
    internal void TransferFeatureToPeer(string branch)
    {
        const string remoteName = "phase4-feature-publish";
        var path = Directory.CreateDirectory(Path.Combine(directory, remoteName)).FullName;
        var remote = new Uri(path).AbsoluteUri;
        using (var local = Open(ProjectDatabase))
        {
            FederationDoltContractStore.Execute(local, "CALL DOLT_REMOTE('add', @p0, @p1)", remoteName, remote);
            FederationDoltContractStore.Execute(local, "CALL DOLT_PUSH(@p0, @p1)", remoteName, branch);
        }

        using var peer = Open(RemoteDatabase);
        FederationDoltContractStore.Execute(peer, "CALL DOLT_REMOTE('add', @p0, @p1)", remoteName, remote);
        FederationDoltContractStore.Execute(peer, "CALL DOLT_FETCH(@p0)", remoteName);
        FederationDoltContractStore.Execute(peer, "CALL DOLT_BRANCH(@p0, @p1)", branch, remoteName + "/" + branch);
    }

    /// <summary>Moves two immutable test objects between independent native catalogs without publishing main.</summary>
    /// <remarks>2026-12-08: FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart, TR-MCP-FEDERATION-002, TEST-MCP-223.</remarks>
    internal string ImportRecoveryPeerCommit(string localHead, Guid projectId)
    {
        const string upload = "upload/phase4-recovery-local";
        const string incoming = "integration/phase4-recovery-peer";
        using var local = Open(ProjectDatabase);
        using var peer = Open(RemoteDatabase);
        FederationDoltContractStore.Execute(local, "CALL DOLT_BRANCH(@p0, @p1)", upload, localHead);
        TransferRecoveryRef(local, peer, upload, "phase4-recovery-to-peer");
        FederationDoltContractStore.Execute(peer, "CALL DOLT_BRANCH(@p0, @p1)", incoming, localHead);

        string imported;
        using (var candidate = Open(RemoteDatabase + "/" + incoming))
        {
            FederationDoltContractStore.Execute(candidate, "UPDATE TodoItems SET Title='peer commit' WHERE Id='T1'");
            var metadata = JsonSerializer.Serialize(new
            {
                ProjectId = projectId,
                NodeId = "peer-node",
                Branch = "main",
                RequestId = Guid.NewGuid(),
                Parent = localHead,
                PayloadHash = new string('A', 64),
            });
            FederationDoltContractStore.Execute(candidate, "CALL DOLT_COMMIT('-Am', @p0, '--author', @p1)",
                "Independent peer commit\n\nMCP-Federation: " + metadata, "Peer <federation@project.invalid>");
            imported = Assert.IsType<string>(FederationDoltContractStore.Scalar(candidate, "SELECT DOLT_HASHOF('HEAD')"));
        }

        TransferRecoveryRef(peer, local, incoming, "phase4-recovery-from-peer");
        Assert.Equal(imported, ReadNativeBranch(incoming));
        FederationDoltContractStore.Execute(local, "CALL DOLT_MERGE('--ff-only', @p0)", incoming);
        Assert.Equal(imported, ReadNativeBranch("main"));
        return imported;
    }

    /// <summary>Advances the fixture peer's published head and anchors the receipt to the observed native object.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-003, TEST-MCP-223. This is an isolated peer adapter for the delivery contract.</remarks>
    internal string AcceptRecoveryPublication(string expectedHead, Guid requestId)
    {
        var receipt = "upload/phase4-receipt/" + requestId.ToString("N");
        using var peer = Open(RemoteDatabase);
        if (ReadNativeBranch(receipt, remote: true) is { } retained)
        {
            Assert.Equal(expectedHead, retained);
            return receipt;
        }

        const string upload = "upload/phase4-recovery-local";
        Assert.Equal(expectedHead, ReadNativeBranch(upload, remote: true));
        if (Head(peer) != expectedHead)
            FederationDoltContractStore.Execute(peer, "CALL DOLT_MERGE('--ff-only', @p0)", upload);
        Assert.Equal(expectedHead, ReadNativeBranch("main", remote: true));
        FederationDoltContractStore.Execute(peer, "CALL DOLT_BRANCH(@p0, @p1)", receipt, expectedHead);
        Assert.Equal(expectedHead, ReadNativeBranch(receipt, remote: true));
        return receipt;
    }

    /// <summary>Transfers one test ref over a fixture-owned native file remote.</summary>
    private void TransferRecoveryRef(MySqlConnection source, MySqlConnection target, string branch, string remoteName)
    {
        var path = new Uri(Directory.CreateDirectory(Path.Combine(directory, remoteName)).FullName).AbsoluteUri;
        FederationDoltContractStore.Execute(source, "CALL DOLT_REMOTE('add', @p0, @p1)", remoteName, path);
        FederationDoltContractStore.Execute(source, "CALL DOLT_PUSH(@p0, @p1)", remoteName, branch);
        FederationDoltContractStore.Execute(target, "CALL DOLT_REMOTE('add', @p0, @p1)", remoteName, path);
        FederationDoltContractStore.Execute(target, "CALL DOLT_FETCH(@p0)", remoteName);
        FederationDoltContractStore.Execute(target, "CALL DOLT_BRANCH(@p0, @p1)", branch, remoteName + "/" + branch);
    }

    /// <summary>Reads all values in a native query without deriving results from EF metadata.</summary>
    private static string[] ReadCells(MySqlConnection connection, string sql)
    {
        using var command = FederationDoltContractStore.Command(connection, sql);
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            for (var index = 0; index < reader.FieldCount; index++)
            {
                if (!reader.IsDBNull(index))
                    values.Add(Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture)!);
            }
        }
        return values.ToArray();
    }

    /// <summary>Quotes an observed table name for the fixture's read-only scan.</summary>
    private static string Identifier(string table) => "`" + table.Replace("`", "``", StringComparison.Ordinal) + "`";

    /// <summary>Restarts the owned native process on a new loopback port.</summary>
    internal async Task RestartAsync(CancellationToken cancellationToken)
    {
        Stop();
        await StartAsync(cancellationToken);
    }

    /// <summary>Crashes and replaces the owned Dolt server on the same endpoint and original data directory.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Confirms an unavailable SQL probe
    /// between verified process identities so the existing application can reconnect through its original configuration.
    /// The optional observer runs while the process is down.</remarks>
    internal async Task<(int OriginalPid, int ReplacementPid, DateTimeOffset Stopped, DateTimeOffset Ready)> RestartOnOriginalPortAsync(
        CancellationToken cancellationToken, Func<Task>? observeUnavailable = null)
    {
        var server = Assert.IsType<Process>(_server);
        Assert.False(server.HasExited);
        var original = server.Id;
        var port = _port;
        Stop();
        var stopped = DateTimeOffset.Now;
        await using (var probe = new MySqlConnection(ConnectionString(string.Empty, connectionTimeout: 1)))
        {
            await Assert.ThrowsAsync<MySqlException>(() => probe.OpenAsync(cancellationToken));
        }

        try
        {
            if (observeUnavailable is not null)
                await observeUnavailable();
        }
        finally
        {
            await StartOnCurrentPortAsync(cancellationToken);
        }

        var replacement = Assert.IsType<Process>(_server);
        Assert.NotEqual(original, replacement.Id);
        Assert.Equal(port, _port);
        return (original, replacement.Id, stopped, DateTimeOffset.Now);
    }

    /// <summary>Reads the current project working-set fingerprint independently of EF.</summary>
    internal string ReadWorkingRoot()
    {
        using var local = Open(ProjectDatabase);
        return Assert.IsType<string>(FederationDoltContractStore.Scalar(local, "SELECT DOLT_HASHOF_DB('WORKING')"));
    }

    /// <summary>Reads the actual independently observed project and remote heads.</summary>
    internal (string Local, string Remote) ReadHeads()
    {
        var (local, remote) = ReadNativeHeads();
        return (Label(local), Label(remote));
    }

    /// <summary>Reads both native main hashes without applying symbolic test labels.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-001, TEST-MCP-223/237. Compare the wire acknowledgement with a separate SQL observation.</remarks>
    internal (string Local, string Remote) ReadNativeHeads()
    {
        using var local = Open(ProjectDatabase);
        using var remote = Open(RemoteDatabase);
        return (Head(local), Head(remote));
    }

    /// <summary>Stops the owned fixture process before its caller removes the test directory.</summary>
    public void Dispose() => Stop();

    /// <summary>Uses the repository's pinned binary resolver for the current native OS.</summary>
    private static async Task<string> ResolveBinaryAsync(CancellationToken cancellationToken)
    {
        var root = TestRepositoryRoot.Resolve();
        var start = new ProcessStartInfo("pwsh") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[]
        {
            "-NoProfile", "-NonInteractive", "-File",
            Path.Combine(root, "tools", "powershell", "federation", "Invoke-DoltTestInstance.ps1"),
            "-Operation", "ResolveBinary", "-RepositoryRoot", root,
        })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to launch the Dolt pin resolver.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        Assert.True(process.ExitCode == 0, await error);
        using var resolved = JsonDocument.Parse(await output);
        return resolved.RootElement.GetProperty("path").GetString()
            ?? throw new InvalidOperationException("The Dolt pin resolver did not return a binary.");
    }

    /// <summary>Starts the pinned server, retrying loopback allocation when the owned listener never reaches SQL.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, TEST-MCP-225/231. Mirrors the Nuke Dolt fixture's bounded port
    /// retries. Every failed attempt stops and reports its process before opening another listener.</remarks>
    private async Task StartAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await StartOnNewPortAsync(cancellationToken);
                return;
            }
            catch (InvalidOperationException error) when (attempt < 3 && error.InnerException is MySqlException)
            {
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"Dolt loopback startup attempt {attempt} on port {_port} failed: {error.Message}");
            }
        }
    }

    /// <summary>Starts one owned loopback process and verifies its native SQL version before use.</summary>
    private Task StartOnNewPortAsync(CancellationToken cancellationToken)
    {
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        return StartOnCurrentPortAsync(cancellationToken);
    }

    /// <summary>Starts the pinned fixture on the selected port without changing its data directory.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Allows restart fault tests to retain live routing.</remarks>
    private async Task StartOnCurrentPortAsync(CancellationToken cancellationToken)
    {
        var store = Directory.CreateDirectory(Path.Combine(directory, "dolt")).FullName;
        var start = new ProcessStartInfo(_binary ?? throw new InvalidOperationException("No pinned Dolt binary."))
        {
            WorkingDirectory = store,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "1";
        foreach (var argument in new[] { "sql-server", "--host", "127.0.0.1", "--port", _port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--data-dir", store })
            start.ArgumentList.Add(argument);

        _server = Process.Start(start) ?? throw new InvalidOperationException("Unable to start the disposable Dolt server.");
        _stdout = _server.StandardOutput.ReadToEndAsync(cancellationToken);
        _stderr = _server.StandardError.ReadToEndAsync(cancellationToken);
        var wait = Stopwatch.StartNew();
        MySqlException? lastConnectionError = null;
        while (wait.Elapsed < TimeSpan.FromSeconds(25) && !_server.HasExited)
        {
            try
            {
                using var connection = Open(connectionTimeout: 2);
                Assert.Equal("2.7.4", FederationDoltContractStore.Scalar(connection, "SELECT DOLT_VERSION()"));
                return;
            }
            catch (MySqlException error)
            {
                lastConnectionError = error;
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
            }
        }

        Stop();
        throw new InvalidOperationException(
            $"The disposable Dolt server failed its SQL readiness probe. {await _stdout} {await _stderr}",
            lastConnectionError);
    }

    /// <summary>Stops and joins only the captured process for this test's directory.</summary>
    private void Stop()
    {
        var server = _server;
        if (server is null)
            return;

        _server = null;
        using (server)
        {
            if (!server.HasExited)
                server.Kill(entireProcessTree: true);
            Assert.True(server.WaitForExit(10_000), "The owned Dolt test process did not stop.");
        }
    }

    /// <summary>Opens an independent native observer connection.</summary>
    private MySqlConnection Open(string database = "", uint connectionTimeout = 5)
    {
        var connection = new MySqlConnection(ConnectionString(database, connectionTimeout));
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Keeps test credentials and connection lifetime confined to the owned loopback server.</summary>
    /// <remarks>2026-12-16: TEST-MCP-223/225/226/227/234/235. Allow an established native fixture
    /// the same five-second handshake window as the other isolated Dolt bindings under migration-suite load.</remarks>
    private string ConnectionString(string database, uint connectionTimeout = 5) => new MySqlConnectionStringBuilder
    {
        Server = "127.0.0.1",
        Port = checked((uint)_port),
        UserID = "root",
        Database = database,
        Pooling = false,
        Pipelining = false,
        ConnectionTimeout = connectionTimeout,
    }.ConnectionString;

    /// <summary>Reads main from the Dolt branch catalog.</summary>
    private static string Head(MySqlConnection connection) =>
        Assert.IsType<string>(FederationDoltContractStore.Scalar(connection, "SELECT hash FROM dolt_branches WHERE name='main'"));

    /// <summary>Maps only the exact baseline hash to the mock-proven fixture's C0 symbol.</summary>
    private string Label(string hash) =>
        string.Equals(hash, _baseline, StringComparison.Ordinal) ? FederationLocalExecutionContract.InitialHead : hash;
}
