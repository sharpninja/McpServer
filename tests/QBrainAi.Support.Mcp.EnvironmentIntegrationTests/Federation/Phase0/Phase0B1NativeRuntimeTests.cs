using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Verifies the local Dolt and SQLite fixtures without requiring a container engine.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0B1LocalRuntimeTests(ITestOutputHelper output)
{
    /// <summary>Measures the pinned local Dolt process and SQLite engine through their real managed drivers.</summary>
    [Fact]
    public async Task LocalDoltAndSqliteUseExactFixtureVersions()
    {
        foreach (var provider in new[] { "dolt", "sqlite" })
        {
            var row = await Phase0B1NativeRuntimeProbe.ReadAsync(provider, TestContext.Current.CancellationToken);
            output.WriteLine(JsonSerializer.Serialize(row));
            Phase0B1RuntimeContract.AssertFixture(provider, row);
        }
    }
}

/// <summary>Verifies the native Windows PostgreSQL fixture in isolation.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0B1WindowsPostgresRuntimeTests(ITestOutputHelper output)
{
    /// <summary>Measures the pinned PostgreSQL engine through the real managed driver.</summary>
    [Fact]
    public async Task WindowsPostgresUsesExactFixtureVersion()
    {
        const string provider = "postgresql";
        var row = await Phase0B1NativeRuntimeProbe.ReadAsync(provider, TestContext.Current.CancellationToken);
        output.WriteLine(JsonSerializer.Serialize(row));
        Phase0B1RuntimeContract.AssertFixture(provider, row);
    }
}

/// <summary>Verifies a private, native Windows SQL Server 2025 instance.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234. Uses a run-owned LocalDB instance and records the complete SQL Server 17.0 build.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0B1WindowsSqlServerRuntimeTests(ITestOutputHelper output)
{
    /// <summary>Opens the disposable SQL Server engine through SqlClient and reads its actual build.</summary>
    [Fact]
    public async Task WindowsSqlServerUsesNative17Dot0Fixture()
    {
        const string provider = "sqlserver";
        var row = await Phase0B1NativeRuntimeProbe.ReadAsync(provider, TestContext.Current.CancellationToken);
        output.WriteLine(JsonSerializer.Serialize(row));
        Phase0B1RuntimeContract.AssertFixture(provider, row, windowsSqlServer2025: true);
    }
}

/// <summary>Binds the full B1 runtime inventory to separately provisioned, run-owned local fixtures.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0B1FourProviderRuntimeTests(ITestOutputHelper output)
{
    /// <summary>Requires all four real engines and drivers to satisfy the same assertions as the mock inventory.</summary>
    [Fact]
    public async Task FourFixtureDriversResolveAndOpenOnTheCurrentHost()
    {
        var observations = new List<Phase0B1RuntimeObservation>();
        foreach (var provider in new[] { "dolt", "postgresql", "sqlite", "sqlserver" })
        {
            var row = await Phase0B1NativeRuntimeProbe.ReadAsync(provider, TestContext.Current.CancellationToken);
            output.WriteLine(JsonSerializer.Serialize(row));
            observations.Add(row);
        }

        Phase0B1RuntimeContract.AssertInventory(observations, windowsSqlServer2025: OperatingSystem.IsWindows());
    }
}

/// <summary>Opens run-provisioned loopback fixtures and measures engine versions using read-only SQL.</summary>
/// <remarks>
/// 2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Linux Dolt uses a run-specific container account. Native Windows Dolt uses a local root account.
/// 2026-11-24: Native Windows SQL Server uses a private LocalDB instance with integrated authentication.
/// </remarks>
internal static class Phase0B1NativeRuntimeProbe
{
    /// <summary>Reads engine and connection identity and evaluates an independent scalar query.</summary>
    /// <param name="provider">Requested fixture identity.</param>
    /// <param name="cancellationToken">Test cancellation token.</param>
    /// <returns>Observed connection type, server version, and scalar result.</returns>
    internal static async Task<Phase0B1RuntimeObservation> ReadAsync(string provider, CancellationToken cancellationToken)
    {
        var (connection, versionStatement) = OpenDefinition(provider);
        await using var ownedConnection = connection;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        await ownedConnection.OpenAsync(deadline.Token);
        await using var command = ownedConnection.CreateCommand();
        command.CommandTimeout = 5;
        command.CommandText = versionStatement;
        var version = Convert.ToString(await command.ExecuteScalarAsync(deadline.Token), CultureInfo.InvariantCulture);
        Assert.False(string.IsNullOrWhiteSpace(version), $"No engine version was returned for {provider}.");
        command.CommandText = "SELECT 1";
        var one = Convert.ToInt32(await command.ExecuteScalarAsync(deadline.Token), CultureInfo.InvariantCulture);

        return new Phase0B1RuntimeObservation(provider, version!, ownedConnection.GetType().FullName!, one);
    }

    /// <summary>Maps each fixture to its concrete managed driver and engine-specific version query.</summary>
    private static (DbConnection Connection, string VersionStatement) OpenDefinition(string provider) => provider switch
    {
        "dolt" => (new MySqlConnection(new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = (uint)ReadPort("MCP_PHASE0_B1_DOLT_PORT"),
            UserID = OperatingSystem.IsLinux() ? ReadInput("MCP_PHASE0_B1_DOLT_USER") : "root",
            Password = OperatingSystem.IsLinux() ? ReadInput("MCP_PHASE0_B1_DOLT_PASSWORD") : string.Empty,
            Pooling = false,
            SslMode = MySqlSslMode.None,
            ConnectionTimeout = 5,
        }.ConnectionString), "SELECT DOLT_VERSION()"),
        "postgresql" => (new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = ReadPort("MCP_PHASE0_B1_POSTGRES_PORT"),
            Username = "postgres",
            Password = ReadInput("MCP_PHASE0_B1_POSTGRES_PASSWORD"),
            Database = "postgres",
            Pooling = false,
            SslMode = SslMode.Disable,
            Timeout = 5,
        }.ConnectionString), "SHOW server_version_num"),
        "sqlite" => (new SqliteConnection("Data Source=:memory:;Pooling=False"), "SELECT sqlite_version()"),
        "sqlserver" when OperatingSystem.IsWindows() => (new SqlConnection(new SqlConnectionStringBuilder
        {
            DataSource = ReadWindowsLocalDbDataSource(),
            IntegratedSecurity = true,
            InitialCatalog = "master",
            Pooling = false,
            TrustServerCertificate = true,
            ConnectTimeout = 5,
        }.ConnectionString), "SELECT CONVERT(varchar(32), SERVERPROPERTY('ProductVersion'))"),
        "sqlserver" => (new SqlConnection(new SqlConnectionStringBuilder
        {
            DataSource = $"127.0.0.1,{ReadPort("MCP_PHASE0_B1_SQLSERVER_PORT")}",
            UserID = "sa",
            Password = ReadInput("MCP_PHASE0_B1_SQLSERVER_PASSWORD"),
            InitialCatalog = "master",
            Pooling = false,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = true,
            ConnectTimeout = 5,
        }.ConnectionString), "SELECT CONVERT(varchar(32), SERVERPROPERTY('ProductVersion'))"),
        _ => throw new ArgumentOutOfRangeException(nameof(provider), "Unknown Phase 0 B1 fixture."),
    };

    /// <summary>Constructs a private named-pipe endpoint from a run identifier, with no shared-instance fallback.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    private static string ReadWindowsLocalDbDataSource()
    {
        const string variable = "MCP_PHASE0_B1_SQLSERVER_LOCALDB_RUN_ID";
        Assert.True(Guid.TryParseExact(ReadInput(variable), "N", out var runId), $"Invalid private instance ID in {variable}.");
        return $@"(localdb)\McpPhase0B1_{runId:N}";
    }

    /// <summary>Accepts only the unprivileged port allocated to a disposable test instance.</summary>
    private static int ReadPort(string variable)
    {
        var text = ReadInput(variable);
        Assert.True(int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is >= 1024 and <= 65535, $"Invalid loopback port in {variable}.");
        return port;
    }

    /// <summary>Requires a run-specific input and keeps its value out of diagnostics.</summary>
    private static string ReadInput(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.False(string.IsNullOrWhiteSpace(value), $"Missing disposable fixture input {variable}.");
        return value!;
    }
}
