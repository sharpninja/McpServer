using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using QBrainAi.Support.Mcp.Tests.Storage;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the four existing Task004 allocator safety cases with disposable native Dolt and SQLite.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230. This class is the SQLite control lane.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeAllocatorTests(ITestOutputHelper output)
{
    /// <summary>Applies one exact shared safety case to a fresh SQLite control and Dolt project.</summary>
    /// <param name="scenario">One of the four pre-existing mock-proven scenarios.</param>
    /// <returns>A task that completes after independent reopen and durable state read.</returns>
    [Theory]
    [InlineData("Concurrent")]
    [InlineData("LostContent")]
    [InlineData("Restore")]
    [InlineData("Exhausted")]
    public Task NativeAllocatorSurvivesBoundaryFailures(string scenario)
        => Execute(scenario, Phase0Task004AllocatorProvider.Sqlite, output);

    /// <summary>Applies the shared oracle and records the actual provider and mechanism used.</summary>
    internal static async Task Execute(string scenario, Phase0Task004AllocatorProvider provider, ITestOutputHelper output,
        string? postgresConnection = null)
    {
        var ownership = Environment.GetEnvironmentVariable(Phase0Task004NativeStateStore.OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt test instance first.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        var control = new Phase0Task004AllocatorControl(stores, provider, postgresConnection);
        using var probe = new Phase0Task004NativeAllocatorProbe(stores, control);
        await (scenario switch
        {
            "Concurrent" => Phase0AllocatorSafetyContract.AssertConcurrentAsync(probe),
            "LostContent" => Phase0AllocatorSafetyContract.AssertLostContentAsync(probe),
            "Restore" => Phase0AllocatorSafetyContract.AssertRestoreAsync(probe),
            "Exhausted" => Phase0AllocatorSafetyContract.AssertExhaustedAsync(probe),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown Task004 allocator safety scenario.")
        });

        Assert.Equal(1, probe.Reopens);
        Assert.Equal(scenario == "LostContent", probe.ProjectConstraintRejected);
        Assert.Equal(scenario == "Restore", probe.RestoredFromBackup);
        var expectsDoltConflict = provider == Phase0Task004AllocatorProvider.Dolt && scenario == "Concurrent";
        Assert.Equal(expectsDoltConflict ? 1 : 0, probe.RetryableDoltConflicts);
        var name = provider switch
        {
            Phase0Task004AllocatorProvider.Sqlite => "SQLite",
            Phase0Task004AllocatorProvider.PostgreSql => "PostgreSQL",
            Phase0Task004AllocatorProvider.SqlServer => "SQL Server",
            _ => "Dolt"
        };
        output.WriteLine($"Task004 allocator provider pair: {name} control / Dolt project");
        output.WriteLine("Task004 native allocator control version: " + probe.ControlVersion);
        output.WriteLine($"Task004 narrow native SQLSTATE 40001 retries: {probe.RetryableDoltConflicts}");
        output.WriteLine($"Task004 native project constraint rejection: {probe.ProjectConstraintRejected}");
        output.WriteLine($"Task004 native {name} control restore: {probe.RestoredFromBackup}");
        output.WriteLine($"Task004 independent allocator reopen: {probe.Reopens}");
        output.WriteLine("Task004 retained allocator control root: " + stores.ControlRoot);
    }
}

/// <summary>Runs the Task004 allocator with separately stored versioned project and native Dolt SQL control.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeAllocatorDoltTests(ITestOutputHelper output)
{
    /// <summary>Executes an existing allocator scenario on the Dolt SQL control lane.</summary>
    [Theory]
    [InlineData("Concurrent")]
    [InlineData("LostContent")]
    [InlineData("Restore")]
    [InlineData("Exhausted")]
    public Task NativeAllocatorSurvivesBoundaryFailures(string scenario)
        => Phase0Task004NativeAllocatorTests.Execute(scenario, Phase0Task004AllocatorProvider.Dolt, output);
}

/// <summary>Runs the existing allocator scenarios with the host's approved PostgreSQL fixture candidate.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeAllocatorPostgreSqlTests(ITestOutputHelper output)
{
    /// <summary>Executes an existing allocator scenario on an owned PostgreSQL control database.</summary>
    [Theory]
    [InlineData("Concurrent")]
    [InlineData("LostContent")]
    [InlineData("Restore")]
    [InlineData("Exhausted")]
    public async Task NativeAllocatorSurvivesBoundaryFailures(string scenario)
    {
        var external = Environment.GetEnvironmentVariable("MCP_TEST_POSTGRES_CONNECTION");
        Assert.Equal(!OperatingSystem.IsWindows(), !string.IsNullOrWhiteSpace(external));
        using var postgres = new EphemeralPostgresFixture();
        await Phase0Task004NativeAllocatorTests.Execute(scenario, Phase0Task004AllocatorProvider.PostgreSql, output,
            postgres.ServerConnectionString);
    }
}

/// <summary>Runs the existing allocator scenarios with the host's approved SQL Server fixture candidate.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeAllocatorSqlServerTests(ITestOutputHelper output)
{
    /// <summary>Executes an existing allocator scenario on an owned SQL Server control database.</summary>
    [Theory]
    [InlineData("Concurrent")]
    [InlineData("LostContent")]
    [InlineData("Restore")]
    [InlineData("Exhausted")]
    public Task NativeAllocatorSurvivesBoundaryFailures(string scenario)
        => Phase0Task004NativeAllocatorTests.Execute(scenario, Phase0Task004AllocatorProvider.SqlServer, output);
}
