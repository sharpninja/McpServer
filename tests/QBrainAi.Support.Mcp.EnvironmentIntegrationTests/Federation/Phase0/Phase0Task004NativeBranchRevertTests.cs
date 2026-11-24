using System.Data.Common;
using System.Globalization;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using QBrainAi.Support.Mcp.Tests.Storage;
using static QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0.Phase0Task004NativeStateStore;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the shared allocator lifecycle assertion with native Dolt branches and each owned control provider.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4, FR-MCP-182 ac-BranchRevertDoesNotReuseSequence,
/// TR-MCP-FEDERATION-009 and TEST-MCP-230. Uses the same allocator transactions and receipts as the safety binding.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeBranchRevertTests(ITestOutputHelper output)
{
    /// <summary>Checks the real local revert and branch switch without rolling back the independent allocator.</summary>
    /// <param name="controlProvider">The native control provider lane.</param>
    [Theory]
    [InlineData("SQLite")]
    [InlineData("Dolt")]
    [InlineData("PostgreSQL")]
    [InlineData("SQL Server")]
    public void BranchRevertRetainsHighWater(string controlProvider)
    {
        var provider = controlProvider switch
        {
            "SQLite" => Phase0Task004AllocatorProvider.Sqlite,
            "Dolt" => Phase0Task004AllocatorProvider.Dolt,
            "PostgreSQL" => Phase0Task004AllocatorProvider.PostgreSql,
            "SQL Server" => Phase0Task004AllocatorProvider.SqlServer,
            _ => throw new ArgumentOutOfRangeException(nameof(controlProvider), controlProvider, "Unknown control provider.")
        };
        if (provider == Phase0Task004AllocatorProvider.PostgreSql)
        {
            var external = Environment.GetEnvironmentVariable("MCP_TEST_POSTGRES_CONNECTION");
            Assert.Equal(!OperatingSystem.IsWindows(), !string.IsNullOrWhiteSpace(external));
        }
        using var postgres = provider == Phase0Task004AllocatorProvider.PostgreSql ? new EphemeralPostgresFixture() : null;
        var ownership = Environment.GetEnvironmentVariable(OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the run-owned Task004 Dolt fixture first.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        var control = new Phase0Task004AllocatorControl(stores, provider, postgres?.ServerConnectionString);
        using var allocator = new Phase0Task004NativeAllocatorProbe(stores, control);
        var probe = new Phase0Task004NativeBranchRevertProbe(stores, control, allocator);

        Phase0IdentityLifecycleContract.AssertBranchRevert(probe);
        probe.AssertRetainedControlReceipts();
        output.WriteLine($"Task004 branch-revert provider pair: {controlProvider} control / Dolt project");
        output.WriteLine("Task004 native allocator control version: " + probe.ControlVersion);
        output.WriteLine($"Task004 native branch commits: allocation={probe.AllocationHead}, revert={probe.RevertHead}");
        output.WriteLine("Task004 new branch durable identity: " + Assert.Single(probe.ReadTodos()).Id);
    }
}

/// <summary>Allocates independently while recording and reverting a real feature commit in the owned project.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4, FR-MCP-182 ac-BranchRevertDoesNotReuseSequence,
/// TR-MCP-FEDERATION-009 and TEST-MCP-230. The original feature history and both request receipts stay durable.</remarks>
internal sealed class Phase0Task004NativeBranchRevertProbe(
    Phase0Task004NativeStateStore stores, Phase0Task004AllocatorControl control, Phase0Task004NativeAllocatorProbe allocator)
    : IPhase0AllocatorLifecycleProbe
{
    private const string ProjectStore = "revertproject";
    private const string ControlStore = "revertcontrol";
    private const string Feature = "feature-before-revert";
    private const string AfterRevert = "feature-after-revert";
    private const string FirstRequest = "create-before-revert";
    private const string NextRequest = "create-after-revert";
    private string? _baselineRoot;

    /// <summary>Gets the independently queried native control version.</summary>
    internal string ControlVersion => control.ReadVersion(ControlStore);

    /// <summary>Gets the observed commit that originally stored the sequence-42 TODO.</summary>
    internal string? AllocationHead { get; private set; }

    /// <summary>Gets the observed commit that reverted the sequence-42 project row.</summary>
    internal string? RevertHead { get; private set; }

    /// <inheritdoc />
    public void PrepareAllocated42()
    {
        control.Create(ControlStore);
        using (var store = control.Open(ControlStore))
        {
            Phase0Task004NativeAllocatorProbe.SeedControl(store, 41, safe: true);
        }

        stores.CreateDoltDatabase(ProjectStore);
        using var project = stores.OpenDolt(ProjectStore);
        Execute(project, """
            CREATE TABLE project_todo (
                canonical_id VARCHAR(96) PRIMARY KEY,
                creator_tag CHAR(2) NOT NULL,
                issued_sequence BIGINT NOT NULL,
                title VARCHAR(256) NOT NULL,
                UNIQUE (creator_tag, issued_sequence)
            )
            """);
        Execute(project, "CALL DOLT_COMMIT('-A', '-m', 'Prepare Task004 branch lifecycle')");
        _baselineRoot = ReadText(project, "SELECT DOLT_HASHOF_DB('HEAD')");

        // Dolt branch checkout is session-local.
        // https://www.dolthub.com/docs/sql-reference/version-control/branches/
        Execute(project, "CALL DOLT_CHECKOUT('-b', @p0)", Feature);
        Assert.Equal(Feature, ReadText(project, "SELECT ACTIVE_BRANCH()"));

        var allocation = Allocate(FirstRequest);
        Assert.Equal(42L, allocation.Sequence);
        CommitTodo(project, allocation, "task before revert");
        AllocationHead = ReadText(project, "SELECT HASHOF('HEAD')");
        Assert.Equal(allocation.Id, Assert.Single(ReadProjectRows(project)).Id);
    }

    /// <inheritdoc />
    public long ReadHighWater()
    {
        using var reader = control.Open(ControlStore);
        using var command = Command(reader, """
            SELECT high_water FROM allocator_counter WHERE project_id=@p0 AND creator_tag=@p1 AND entity_kind=@p2
            """, "Atlas", "LA", "Todo");
        return Assert.IsType<long>(command.ExecuteScalar());
    }

    /// <inheritdoc />
    public void RevertAndSwitchBranch()
    {
        using var project = OpenBranch(Feature);
        Assert.Equal(AllocationHead, ReadText(project, "SELECT HASHOF('HEAD')"));

        // Dolt 2.7.4 returns the created hash and three conflict counters.
        // https://github.com/dolthub/dolt/blob/v2.7.4/go/libraries/doltcore/sqle/dprocedures/dolt_revert.go#L27-L60
        string revertedHash;
        using (var revert = Command(project, "CALL DOLT_REVERT(@p0)", AllocationHead))
        using (var result = revert.ExecuteReader())
        {
            Assert.True(result.Read());
            revertedHash = result.GetString(result.GetOrdinal("hash"));
            Assert.False(string.IsNullOrWhiteSpace(revertedHash));
            Assert.Equal(0L, result.GetInt64(result.GetOrdinal("data_conflicts")));
            Assert.Equal(0L, result.GetInt64(result.GetOrdinal("schema_conflicts")));
            Assert.Equal(0L, result.GetInt64(result.GetOrdinal("constraint_violations")));
            Assert.False(result.Read());
        }
        RevertHead = ReadText(project, "SELECT HASHOF('HEAD')");
        Assert.Equal(revertedHash, RevertHead);
        Assert.NotEqual(AllocationHead, RevertHead);
        Assert.Equal(_baselineRoot, ReadText(project, "SELECT DOLT_HASHOF_DB('HEAD')"));
        Assert.Empty(ReadProjectRows(project));
        using (var history = Command(project, "SELECT COUNT(*) FROM dolt_log WHERE commit_hash=@p0", AllocationHead))
        {
            Assert.Equal(1, Convert.ToInt32(history.ExecuteScalar(), CultureInfo.InvariantCulture));
        }

        Execute(project, "CALL DOLT_CHECKOUT('-b', @p0)", AfterRevert);
        Assert.Equal(AfterRevert, ReadText(project, "SELECT ACTIVE_BRANCH()"));
        Assert.Equal(RevertHead, ReadText(project, "SELECT HASHOF('HEAD')"));
    }

    /// <inheritdoc />
    public Phase0AllocatedIdentity? CreateTodo(string requestId, string title)
    {
        var allocation = Allocate(requestId);
        using (var writer = OpenBranch(AfterRevert))
        {
            CommitTodo(writer, allocation, title);
        }

        return ReadTodos().Single();
    }

    /// <inheritdoc />
    public IReadOnlyList<Phase0AllocatedIdentity> ReadTodos()
    {
        using var reader = OpenBranch(AfterRevert);
        return ReadProjectRows(reader);
    }

    /// <summary>Reopens the native control store and verifies both allocation receipts survived the local revert.</summary>
    internal void AssertRetainedControlReceipts()
    {
        var newRow = Assert.Single(ReadTodos());
        using var store = control.Open(ControlStore);
        using var query = Command(store, """
            SELECT request_id, issued_sequence, canonical_id FROM allocator_receipt
            WHERE project_id=@p0 AND creator_tag=@p1 AND entity_kind=@p2 ORDER BY issued_sequence
            """, "Atlas", "LA", "Todo");
        using var reader = query.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(FirstRequest, reader.GetString(0));
        Assert.Equal(42L, reader.GetInt64(1));
        Assert.NotEqual(newRow.Id, reader.GetString(2));
        Assert.True(reader.Read());
        Assert.Equal(NextRequest, reader.GetString(0));
        Assert.Equal(newRow.Sequence, reader.GetInt64(1));
        Assert.Equal(newRow.Id, reader.GetString(2));
        Assert.False(reader.Read());
    }

    /// <summary>Uses the established native transaction to issue or replay on the independent control store.</summary>
    private Phase0SafetyAllocation Allocate(string requestId)
    {
        using var store = control.Open(ControlStore);
        var reply = allocator.Allocate(store, new Phase0SafetyCommand("Allocate", requestId));
        Assert.Equal("Issued", reply.Outcome);
        return Assert.IsType<Phase0SafetyAllocation>(reply.Allocation);
    }

    /// <summary>Opens a fresh native project connection and selects the supplied existing branch.</summary>
    private DbConnection OpenBranch(string branch)
    {
        var connection = stores.OpenDolt(ProjectStore);
        try
        {
            Execute(connection, "CALL DOLT_CHECKOUT(@p0)", branch);
            Assert.Equal(branch, ReadText(connection, "SELECT ACTIVE_BRANCH()"));
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Writes the actual allocation to the active branch and creates its durable Dolt commit.</summary>
    private static void CommitTodo(DbConnection project, Phase0SafetyAllocation allocation, string title)
    {
        Execute(project, "INSERT INTO project_todo VALUES (@p0,@p1,@p2,@p3)", allocation.Id, allocation.Tag, allocation.Sequence, title);
        Execute(project, "CALL DOLT_COMMIT('-A', '-m', 'Create Task004 branch TODO')");
    }

    /// <summary>Reads all TODO rows from the connection's active branch.</summary>
    private static List<Phase0AllocatedIdentity> ReadProjectRows(DbConnection project)
    {
        using var command = Command(project, "SELECT canonical_id, creator_tag, issued_sequence, title FROM project_todo");
        using var reader = command.ExecuteReader();
        var rows = new List<Phase0AllocatedIdentity>();
        while (reader.Read())
        {
            rows.Add(new Phase0AllocatedIdentity(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3)));
        }
        return rows;
    }

    /// <summary>Reads a native scalar branch name, commit hash or database root.</summary>
    private static string ReadText(DbConnection project, string sql)
    {
        using var command = Command(project, sql);
        return Assert.IsType<string>(command.ExecuteScalar());
    }
}
