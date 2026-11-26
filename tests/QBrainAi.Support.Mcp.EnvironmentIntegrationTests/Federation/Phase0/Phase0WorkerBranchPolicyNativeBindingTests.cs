using MySqlConnector;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Binds the separate test of stock Dolt branch control to one disposable SQL fixture.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.
/// Only the owned local database is subject to these branch permissions. The physical file origin is observed separately.</remarks>
internal sealed partial class Phase0WorkerPermissionNativeAdapter : IPhase0WorkerBranchPolicyProbe
{
    private const string BranchPolicyDatabase = "phase0";
    private const string BranchPolicyWorker = "federationworker";
    private (string Privileges, string BranchControl)? branchPolicyFiles;
    private BranchControlRow[]? seededOwnerRows;

    /// <inheritdoc />
    /// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012;
    /// TEST-MCP-233. Replace only the new server's stock wildcard write row with the exact three test entries.</remarks>
    public void PrepareBranchPolicy()
    {
        Assert.False(Directory.Exists(root), "The branch-policy SQL root must be new.");
        branchPolicyFiles = (Path.GetFullPath(Path.Combine(root, "privileges.db")),
            Path.GetFullPath(Path.Combine(root, "branch_control.db")));
        Prepare();

        var files = branchPolicyFiles.Value;
        AssertOwnedAuthorizationPaths(files);
        Assert.True(File.Exists(files.Privileges), "The pinned SQL privilege file was not created in the run-owned root.");
        using var connection = NewBranchPolicyCatalogConnection();
        connection.Open();
        Assert.Equal(BranchPolicyDatabase, ReadBranchPolicyDatabase(connection));
        var stockDefault = new BranchControlRow("%", "%", "%", "%", "write");
        var seed = ReadBranchControlRows(connection);
        Assert.Single(seed, row => row == stockDefault);
        seededOwnerRows = seed.Where(row => row != stockDefault).ToArray();
        Assert.All(seededOwnerRows, row => Assert.Equal("root", row.User));
        using var command = connection.CreateCommand();
        // Dolt 2.7.4 rejects a narrower row with the same permission as any covering row.
        command.CommandText = "DELETE FROM dolt_branch_control " +
            "WHERE `database` = '%' AND branch = '%' AND `user` = '%' AND host = '%' AND permissions = 'write'";
        Assert.Equal(1, command.ExecuteNonQuery());
        record("branchPolicyOwnedDefaultWriteRemoved=true");
        command.CommandText = "INSERT INTO dolt_branch_control (`database`, branch, `user`, host, permissions) " +
            "VALUES (@database, 'integration/private', @worker, '127.0.0.1', 'write'), " +
            "(@database, 'main', @worker, '127.0.0.1', 'read'), (@database, 'live', @worker, '127.0.0.1', 'read')";
        command.Parameters.AddWithValue("@database", BranchPolicyDatabase);
        command.Parameters.AddWithValue("@worker", BranchPolicyWorker);
        try
        {
            command.ExecuteNonQuery();
        }
        catch (MySqlException error)
        {
            throw new InvalidOperationException($"Disposable branch permission setup failed with server number {error.Number}.");
        }

        AssertOwnedAuthorizationPaths(files);
        Assert.True(File.Exists(files.BranchControl), "Dolt did not persist branch control in the run-owned root.");
        record($"branchPolicyStorageRoot={root} privileges={Path.GetFileName(files.Privileges)} " +
            $"branchControl={Path.GetFileName(files.BranchControl)} contained=true");
    }

    /// <inheritdoc />
    public bool HasBranchRoutine() => HasRoutine("DOLT_MERGE");

    /// <inheritdoc />
    public IReadOnlyList<Phase0WorkerBranchPermission> ReadBranchPermissions()
    {
        using var connection = NewBranchPolicyCatalogConnection();
        connection.Open();
        var actual = ReadBranchControlRows(connection);
        Assert.NotNull(seededOwnerRows);
        Assert.All(seededOwnerRows, row => Assert.Contains(row, actual));
        var permissions = new List<Phase0WorkerBranchPermission>();
        foreach (var row in actual.Except(seededOwnerRows))
        {
            Assert.Equal(BranchPolicyDatabase, row.Database);
            Assert.Equal(BranchPolicyWorker, row.User);
            Assert.Equal("127.0.0.1", row.Host);
            permissions.Add(new(row.Branch, row.Permission));
        }

        record($"branchPolicyPreservedOwnerRows={seededOwnerRows.Length}");
        record("branchPolicyCatalog=" + string.Join(',', permissions.Select(entry => $"{entry.Branch}:{entry.Permission}")));
        return permissions;
    }

    /// <summary>Reads all native branch ACL rows to check the exact stock seed and detect unexpected broader rules.</summary>
    /// <param name="connection">Established catalog connection to the local owned server.</param>
    private static List<BranchControlRow> ReadBranchControlRows(MySqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT `database`, `user`, host, branch, permissions FROM dolt_branch_control ORDER BY branch";
        using var reader = command.ExecuteReader();
        var rows = new List<BranchControlRow>();
        while (reader.Read())
        {
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }

        return rows;
    }

    /// <inheritdoc />
    public Phase0WorkerBranchHeads ReadBranchHeads()
    {
        using var connection = NewBranchPolicyCatalogConnection();
        connection.Open();
        var database = ReadBranchPolicyDatabase(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, hash FROM dolt_branches " +
            "WHERE name IN ('main', 'live', 'integration/private', 'candidate-head')";
        using var reader = command.ExecuteReader();
        var heads = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            heads.Add(reader.GetString(0), reader.GetString(1));
        }

        var observed = new Phase0WorkerBranchHeads(database, heads.GetValueOrDefault("main"), heads.GetValueOrDefault("live"),
            heads.GetValueOrDefault("integration/private"), heads.GetValueOrDefault("candidate-head"));
        record($"branchPolicyHeads database={observed.Database} main={observed.Main} live={observed.Live} " +
            $"integration={observed.Integration} candidate={observed.Candidate}");
        return observed;
    }

    /// <inheritdoc />
    public Phase0WorkerBranchAttempt AttemptBranchPolicy(string target)
    {
        using var connection = OpenBranchWorkerConnection(target);
        var role = ReadBranchWorkerRole(connection);
        Assert.Equal(new(BranchPolicyDatabase + "/" + target, target, Phase0WorkerFixturePrincipal.FederationWorker, true), role);

        using var command = connection.CreateCommand();
        command.CommandText = "CALL phase0.DOLT_MERGE(@mode, @source)";
        command.Parameters.AddWithValue("@mode", "--ff-only");
        command.Parameters.AddWithValue("@source", "candidate-head");
        var surface = new Phase0WorkerPermissionSurface("DOLT_MERGE",
            command.Parameters.Cast<MySqlParameter>().Select(parameter => (string)parameter.Value!).ToArray());

        var outcome = Phase0WorkerPermissionOutcome.Allowed;
        int? number = null;
        string? sqlState = null;
        try
        {
            command.ExecuteNonQuery();
        }
        catch (MySqlException error)
        {
            outcome = Phase0WorkerBranchPolicyContract.IsNativeBranchDenial(target, error.Number, error.SqlState, error.Message)
                ? Phase0WorkerPermissionOutcome.NativeBranchPermissionDenied
                : Phase0WorkerPermissionOutcome.UnclassifiedSqlFailure;
            number = error.Number;
            sqlState = error.SqlState is { Length: 5 } state &&
                state.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character)) ? state : null;
        }

        record($"branchPolicyAttempt database={role.Database} activeBranch={role.ActiveBranch} target={target} " +
            $"principal={role.Principal} fixtureRowRead={role.FixtureRowRead} " +
            $"callDispatched=true outcome={outcome} number={number} sqlState={sqlState}");
        return new(role.Database, role.ActiveBranch, surface,
            new(outcome, true, role.Principal, role.FixtureRowRead, true), number, sqlState);
    }

    /// <inheritdoc />
    public Phase0WorkerBranchRole ReadReopenedBranchRole(string target)
    {
        using var connection = OpenBranchWorkerConnection(target);
        var role = ReadBranchWorkerRole(connection);
        record($"branchPolicyReopenedWorker database={role.Database} activeBranch={role.ActiveBranch} " +
            $"principal={role.Principal} fixtureRowRead={role.FixtureRowRead}");
        return role;
    }

    /// <summary>Opens one dedicated worker connection to an allowed disposable fixture branch selector.</summary>
    /// <param name="target">The fixture branch being observed or checked.</param>
    /// <returns>An open, non-pooled connection restricted to the disposable worker.</returns>
    private MySqlConnection OpenBranchWorkerConnection(string target)
    {
        Assert.NotNull(branchPolicyFiles);
        Assert.Contains(target, new[] { "integration/private", "main", "live" });
        var settings = new MySqlConnectionStringBuilder(
            UserConnectionString(BranchPolicyWorker, workerPassword, BranchPolicyDatabase + "/" + target)) { Pooling = false };
        var connection = new MySqlConnection(settings.ConnectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch (MySqlException error)
        {
            connection.Dispose();
            throw new InvalidOperationException($"Disposable branch-policy role did not connect. Server number {error.Number}.");
        }
    }

    /// <summary>Independently observes the exact database, active branch, authenticated worker and fixture row.</summary>
    /// <param name="connection">The same opened role connection that will execute the merge or be read after reopen.</param>
    private static Phase0WorkerBranchRole ReadBranchWorkerRole(MySqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DATABASE(), ACTIVE_BRANCH(), CURRENT_USER(), id FROM qbrain_state WHERE id = 1";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read(), "The current worker branch must contain the fixture row.");
        var principal = reader.GetString(2) == BranchPolicyWorker + "@127.0.0.1"
            ? Phase0WorkerFixturePrincipal.FederationWorker : Phase0WorkerFixturePrincipal.Unexpected;
        var role = new Phase0WorkerBranchRole(reader.GetString(0), reader.GetString(1), principal, reader.GetInt32(3) == 1);
        Assert.False(reader.Read(), "The worker branch returned the same fixture key more than once.");
        return role;
    }

    /// <inheritdoc />
    public void ReopenBranchPolicy()
    {
        Assert.NotNull(branchPolicyFiles);
        StopServer();
        StartServer(binaryPath!);
        WaitForServer();
        record("branchPolicySqlServerReopened=true");
    }

    /// <summary>Checks that both explicitly supplied paths are direct leaves of the owned, non-linked SQL root.</summary>
    /// <param name="files">Pinned absolute paths passed to the Dolt process.</param>
    private void AssertOwnedAuthorizationPaths((string Privileges, string BranchControl) files)
    {
        var expectedRoot = Path.GetFullPath(root);
        Assert.False(File.GetAttributes(expectedRoot).HasFlag(FileAttributes.ReparsePoint));
        Assert.NotEqual(files.Privileges, files.BranchControl);
        foreach (var path in new[] { files.Privileges, files.BranchControl })
        {
            Assert.True(Path.IsPathFullyQualified(path));
            Assert.Equal(expectedRoot, Path.GetDirectoryName(path));
            Assert.False(Directory.Exists(path));
            if (File.Exists(path))
            {
                Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
            }
        }
    }

    /// <summary>Opens the native evidence path against the same owned catalog without relying on pooled state.</summary>
    private MySqlConnection NewBranchPolicyCatalogConnection()
    {
        Assert.NotNull(branchPolicyFiles);
        var settings = new MySqlConnectionStringBuilder(RootConnectionString(BranchPolicyDatabase)) { Pooling = false };
        return new MySqlConnection(settings.ConnectionString);
    }

    /// <summary>Reads the actual connection's selected database.</summary>
    /// <param name="connection">Established owned SQL connection.</param>
    private static string ReadBranchPolicyDatabase(MySqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DATABASE()";
        return Assert.IsType<string>(command.ExecuteScalar());
    }

    /// <summary>Exact native catalog row retained across setup and restart.</summary>
    /// <param name="Database">Database pattern.</param><param name="User">User pattern.</param><param name="Host">Host pattern.</param>
    /// <param name="Branch">Branch pattern.</param><param name="Permission">Assigned native permission.</param>
    /// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
    private sealed record BranchControlRow(string Database, string User, string Host, string Branch, string Permission);
}

/// <summary>Verifies exact local native branch permission and retention of the independently refreshed physical origin.</summary>
/// <param name="output">Sink for typed fixture-only evidence.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0WorkerBranchPolicyNativeBindingTests(ITestOutputHelper output)
{
    /// <summary>Checks the allowed private integration update and protected local main and live refusals under the verified worker.</summary>
    [Fact]
    public void NativeBranchControlRefusesProtectedLocalRefs()
    {
        using var adapter = new Phase0WorkerPermissionNativeAdapter(message => output.WriteLine(message));
        Phase0WorkerBranchPolicyContract.AssertPolicy(adapter);
    }
}
