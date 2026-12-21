using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Verifies the production branch admission lock across native Windows processes.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-002, FR-MCP-186 ac-WindowsWriterLockAndRestart,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. The isolated Dolt catalog outlives the crashed lock owner.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase8WindowsWriterRestartTests
{
    private const string ChildRoot = "QBRAIN_TEST_PHASE8_WRITER_RESTART_ROOT";
    private const string ChildMode = "QBRAIN_TEST_PHASE8_WRITER_RESTART_MODE";
    private static readonly FederationBranchScope Scope =
        new(new Guid("53386b14-ef63-4ecc-bef9-74a4273e7fb6"), "fixture-node", "feature/unpublished");

    /// <summary>Denies a competing writer and admits a replacement after owner death, preserving exact Dolt state.</summary>
    [Fact]
    public async Task ProcessDeathReleasesBranchWriterAndKeepsCommittedData()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var services = new ServiceCollection().BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        if (Environment.GetEnvironmentVariable(ChildRoot) is { } childRoot)
        {
            await RunChildAsync(scopes, childRoot, cancellation);
            return;
        }

        using var dolt = new DoltNativeMigrationProbe();
        await using var connection = new MySqlConnection(dolt.ConnectionString);
        await connection.OpenAsync(cancellation);
        await ExecuteAsync(connection, "CREATE TABLE WriterWitness (Id INT PRIMARY KEY, Title VARCHAR(40) NOT NULL)", cancellation);
        await ExecuteAsync(connection, "INSERT INTO WriterWitness VALUES (1, 'before feature')", cancellation);
        await ExecuteAsync(connection, "CALL DOLT_COMMIT('-Am', 'fixture main')", cancellation);
        var main = await ReadAtAsync(connection, "SELECT DOLT_HASHOF('main')", cancellation);
        await ExecuteAsync(connection, "CALL DOLT_CHECKOUT('-b', 'feature/unpublished')", cancellation);
        await ExecuteAsync(connection, "UPDATE WriterWitness SET Title = 'committed feature' WHERE Id = 1", cancellation);
        var feature = await ReadAtAsync(connection, "CALL DOLT_COMMIT('-am', 'fixture feature')", cancellation);
        Assert.NotEqual(main, feature);
        await connection.CloseAsync();

        var root = Directory.CreateTempSubdirectory("qbrain-phase8-writer-");
        try
        {
            using var owner = StartChild(root.FullName, "owner");
            try
            {
                await WaitUntilOwnerHasLockAsync(owner, root.FullName, cancellation);
                var contender = new FederationBranchEditLeaseStore(scopes, TimeProvider.System, root.FullName);
                using var contention = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                contention.CancelAfter(TimeSpan.FromMilliseconds(500));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await using var held = await contender.EnterAsync(Scope, contention.Token);
                });
                cancellation.ThrowIfCancellationRequested();
                Assert.False(owner.HasExited);
                owner.Kill();
                await owner.WaitForExitAsync(cancellation);
                Assert.NotEqual(0, owner.ExitCode);
            }
            finally
            {
                if (!owner.HasExited)
                {
                    owner.Kill();
                    await owner.WaitForExitAsync(CancellationToken.None);
                }
            }

            using var restarted = StartChild(root.FullName, "restart");
            try
            {
                await restarted.WaitForExitAsync(cancellation).WaitAsync(TimeSpan.FromSeconds(30), cancellation);
                Assert.Equal(0, restarted.ExitCode);
                Assert.True(File.Exists(Path.Combine(root.FullName, "restart")));
            }
            finally
            {
                if (!restarted.HasExited)
                {
                    restarted.Kill();
                    await restarted.WaitForExitAsync(CancellationToken.None);
                }
            }

            await using var reopened = new MySqlConnection(dolt.ConnectionString);
            await reopened.OpenAsync(cancellation);
            Assert.Equal(main, await ReadAtAsync(reopened, "SELECT DOLT_HASHOF('main')", cancellation));
            Assert.Equal(feature, await ReadAtAsync(reopened, "SELECT DOLT_HASHOF('feature/unpublished')", cancellation));
            Assert.Equal("before feature", await ReadAtAsync(reopened,
                "SELECT Title FROM WriterWitness AS OF 'main' WHERE Id = 1", cancellation));
            Assert.Equal("committed feature", await ReadAtAsync(reopened,
                "SELECT Title FROM WriterWitness AS OF 'feature/unpublished' WHERE Id = 1", cancellation));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Runs the same test in a child with the normal branch gate and a shared fixture directory.</summary>
    private static Process StartChild(string root, string mode)
    {
        var executable = Path.ChangeExtension(typeof(Phase8WindowsWriterRestartTests).Assembly.Location, ".exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(typeof(Phase8WindowsWriterRestartTests).FullName + "." +
            nameof(ProcessDeathReleasesBranchWriterAndKeepsCommittedData));
        start.Environment[ChildRoot] = root;
        start.Environment[ChildMode] = mode;
        return Assert.IsType<Process>(Process.Start(start));
    }

    /// <summary>Signals only after production admission succeeds and retains the lock until process death.</summary>
    private static async Task RunChildAsync(IServiceScopeFactory scopes, string root, CancellationToken cancellation)
    {
        var mode = Environment.GetEnvironmentVariable(ChildMode);
        Assert.True(mode is "owner" or "restart");
        var store = new FederationBranchEditLeaseStore(scopes, TimeProvider.System, root);
        await using var gate = await store.EnterAsync(Scope, cancellation);
        await using (File.Create(Path.Combine(root, mode!)))
        {
        }

        if (mode == "owner")
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
    }

    /// <summary>Waits for the actual lock handshake and fails promptly if the child exits first.</summary>
    private static async Task WaitUntilOwnerHasLockAsync(Process owner, string root, CancellationToken cancellation)
    {
        using var readiness = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        readiness.CancelAfter(TimeSpan.FromSeconds(30));
        while (!File.Exists(Path.Combine(root, "owner")))
        {
            Assert.False(owner.HasExited, "The fixture owner exited before acquiring the branch lock.");
            await Task.Delay(TimeSpan.FromMilliseconds(25), readiness.Token);
        }
    }

    /// <summary>Runs one statement against the disposable catalog.</summary>
    private static async Task ExecuteAsync(MySqlConnection connection, string statement, CancellationToken cancellation)
    {
        await using var command = new MySqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    /// <summary>Reads the exact committed value or named ref from the disposable catalog.</summary>
    private static async Task<string> ReadAtAsync(MySqlConnection connection, string statement, CancellationToken cancellation)
    {
        await using var command = new MySqlCommand(statement, connection);
        return Assert.IsType<string>(await command.ExecuteScalarAsync(cancellation));
    }
}
