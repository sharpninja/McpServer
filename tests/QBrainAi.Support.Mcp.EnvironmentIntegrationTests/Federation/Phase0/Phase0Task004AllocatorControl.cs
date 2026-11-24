using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Identifies the native provider under one disposable Task004 allocator control run.</summary>
internal enum Phase0Task004AllocatorProvider
{
    /// <summary>File-backed SQLite control.</summary>
    Sqlite,
    /// <summary>PostgreSQL control.</summary>
    PostgreSql,
    /// <summary>SQL Server control.</summary>
    SqlServer,
    /// <summary>Dolt SQL control in a repository physically separate from the project.</summary>
    Dolt
}

/// <summary>Owns the per-case native control databases and provider-native restore paths.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230. The external fixture routes accept only the approved local test scopes.</remarks>
internal sealed partial class Phase0Task004AllocatorControl
{
    private const string SqlServerVariable = "MCP_TEST_SQLSERVER_CONNECTION";
    private readonly Phase0Task004NativeStateStore _stores;
    private readonly Phase0Task004AllocatorProvider _provider;
    private readonly NpgsqlConnectionStringBuilder? _postgres;
    private readonly SqlConnectionStringBuilder? _sqlServer;
    private readonly string _prefix = "task004_" + Guid.NewGuid().ToString("N") + "_";

    /// <summary>Verifies the supplied disposable server version before permitting any test database creation.</summary>
    /// <remarks>2026-11-24: TEST-MCP-230 native distinct-creator and legacy-preservation lanes can supply their exact runtime pin.</remarks>
    /// <param name="stores">The owned project and local-store fixture.</param>
    /// <param name="provider">The native control provider.</param>
    /// <param name="postgresConnection">The explicit disposable PostgreSQL server connection.</param>
    /// <param name="expectedServerVersion">An exact external server version for this lane, using the numeric form for PostgreSQL.</param>
    internal Phase0Task004AllocatorControl(Phase0Task004NativeStateStore stores,
        Phase0Task004AllocatorProvider provider, string? postgresConnection = null, string? expectedServerVersion = null)
    {
        _stores = stores;
        _provider = provider;
        switch (provider)
        {
            case Phase0Task004AllocatorProvider.Sqlite:
            case Phase0Task004AllocatorProvider.Dolt:
                return;
            case Phase0Task004AllocatorProvider.PostgreSql:
                ArgumentException.ThrowIfNullOrWhiteSpace(postgresConnection);
                _postgres = new NpgsqlConnectionStringBuilder(postgresConnection)
                {
                    Database = "postgres", Pooling = false, Timeout = 5
                };
                if (_postgres.Port is < 1024 or > 65535 || _postgres.Host is not ("127.0.0.1" or "localhost"))
                {
                    throw new InvalidOperationException("Expected a disposable PostgreSQL loopback server.");
                }
                break;
            case Phase0Task004AllocatorProvider.SqlServer:
                var settings = Environment.GetEnvironmentVariable(SqlServerVariable);
                Assert.False(string.IsNullOrWhiteSpace(settings), "Expected the exact owned Task004 SQL Server connection.");
                _sqlServer = new SqlConnectionStringBuilder(settings)
                {
                    InitialCatalog = "master", Pooling = false, ConnectTimeout = 5
                };
                var valid = OperatingSystem.IsWindows()
                    ? _sqlServer.IntegratedSecurity && LocalDbName().IsMatch(_sqlServer.DataSource)
                    : !_sqlServer.IntegratedSecurity && LoopbackSqlEndpoint().IsMatch(_sqlServer.DataSource);
                if (!valid)
                {
                    throw new InvalidOperationException("Expected the exact owned Task004 LocalDB or loopback SQL Server endpoint.");
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider));
        }

        using var admin = OpenServer(null);
        if (_provider == Phase0Task004AllocatorProvider.PostgreSql)
        {
            var expected = expectedServerVersion ?? (OperatingSystem.IsWindows() ? "170010" : "180001");
            Assert.Equal(expected, Scalar(admin, "SHOW server_version_num"));
        }
        else
        {
            var actual = Scalar(admin, "SELECT CONVERT(varchar(32), SERVERPROPERTY('ProductVersion'))");
            var expected = expectedServerVersion ?? (OperatingSystem.IsWindows() ? "16.0.1000.6" : null);
            if (expected is null)
            {
                Assert.StartsWith("17.", actual);
            }
            else
            {
                Assert.Equal(expected, actual);
            }
        }
    }

    /// <summary>Gets the runtime identity from the control engine through a fresh connection.</summary>
    internal string ReadVersion(string name)
    {
        using var connection = Open(name);
        return _provider switch
        {
            Phase0Task004AllocatorProvider.Dolt => Scalar(connection, "SELECT DOLT_VERSION()"),
            Phase0Task004AllocatorProvider.PostgreSql => Scalar(connection, "SHOW server_version"),
            Phase0Task004AllocatorProvider.SqlServer => Scalar(connection, "SELECT CONVERT(varchar(32), SERVERPROPERTY('ProductVersion'))"),
            _ => Scalar(connection, "SELECT sqlite_version()")
        };
    }

    /// <summary>Creates one empty run-specific control database for the caller's scenario.</summary>
    internal void Create(string name)
    {
        switch (_provider)
        {
            case Phase0Task004AllocatorProvider.Sqlite:
                using (_stores.OpenLocal(name, create: true)) { }
                break;
            case Phase0Task004AllocatorProvider.Dolt:
                _stores.CreateDoltDatabase(name);
                break;
            default:
                using (var server = OpenServer(null))
                {
                    Phase0Task004NativeStateStore.Execute(server, $"CREATE DATABASE {Name(name)}");
                }
                break;
        }
    }

    /// <summary>Opens a new nonpooled connection by its run-specific control database suffix.</summary>
    internal DbConnection Open(string name) => _provider switch
    {
        Phase0Task004AllocatorProvider.Sqlite => _stores.OpenLocal(name),
        Phase0Task004AllocatorProvider.Dolt => _stores.OpenDolt(name),
        _ => OpenServer(Name(name))
    };

    /// <summary>Creates the quarantined control database from a separate backup using the selected native engine.</summary>
    internal void Restore(string source, string destination)
    {
        switch (_provider)
        {
            case Phase0Task004AllocatorProvider.Sqlite:
                using (var backup = _stores.OpenLocal(source))
                using (var target = _stores.OpenLocal(destination, create: true))
                {
                    backup.BackupDatabase(target);
                }
                break;
            case Phase0Task004AllocatorProvider.Dolt:
                using (var backup = _stores.OpenDolt(source))
                {
                    Phase0Task004NativeStateStore.Execute(backup, "CALL DOLT_COMMIT('-A','-m','Task004 retained control backup')");
                }
                _stores.CloneDoltDatabase(source, destination);
                break;
            case Phase0Task004AllocatorProvider.PostgreSql:
                using (var server = OpenServer(null))
                {
                    Phase0Task004NativeStateStore.Execute(server, $"CREATE DATABASE {Name(destination)} TEMPLATE {Name(source)}");
                }
                break;
            case Phase0Task004AllocatorProvider.SqlServer:
                RestoreSqlServer(Name(source), Name(destination));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(destination));
        }
    }

    /// <summary>Creates the SQL Server backup and restores its logical data and log files into a fresh owned database.</summary>
    private void RestoreSqlServer(string source, string destination)
    {
        using var server = OpenServer(null);
        var dataPath = Scalar(server, "SELECT CONVERT(nvarchar(260), SERVERPROPERTY('InstanceDefaultDataPath'))");
        var logPath = Scalar(server, "SELECT CONVERT(nvarchar(260), SERVERPROPERTY('InstanceDefaultLogPath'))");
        var dataFile = Scalar(server, "SELECT name FROM sys.master_files WHERE database_id=DB_ID(@p0) AND type=0", source);
        var logFile = Scalar(server, "SELECT name FROM sys.master_files WHERE database_id=DB_ID(@p0) AND type=1", source);
        var backupPath = Path.Combine(dataPath, source + ".bak");
        Phase0Task004NativeStateStore.Execute(server, $"BACKUP DATABASE {source} TO DISK=@p0 WITH COPY_ONLY", backupPath);
        Phase0Task004NativeStateStore.Execute(server, $"""
            RESTORE DATABASE {destination} FROM DISK={SqlLiteral(backupPath)} WITH
            MOVE {SqlLiteral(dataFile)} TO {SqlLiteral(Path.Combine(dataPath, destination + ".mdf"))},
            MOVE {SqlLiteral(logFile)} TO {SqlLiteral(Path.Combine(logPath, destination + ".ldf"))}
            """);
    }

    /// <summary>Opens the selected explicitly supplied server using a safe fixed admin catalog.</summary>
    private DbConnection OpenServer(string? database)
    {
        DbConnection connection = _provider switch
        {
            Phase0Task004AllocatorProvider.PostgreSql when _postgres is not null => new NpgsqlConnection(
                new NpgsqlConnectionStringBuilder(_postgres.ConnectionString) { Database = database ?? "postgres" }.ConnectionString),
            Phase0Task004AllocatorProvider.SqlServer when _sqlServer is not null => new SqlConnection(
                new SqlConnectionStringBuilder(_sqlServer.ConnectionString) { InitialCatalog = database ?? "master" }.ConnectionString),
            _ => throw new InvalidOperationException("The selected Task004 control provider does not use an external fixture.")
        };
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

    /// <summary>Builds a valid, run-specific database identifier with no examiner input in SQL syntax.</summary>
    private string Name(string suffix)
    {
        if (suffix.Length is < 1 or > 15 || !suffix.All(char.IsAsciiLetterLower))
        {
            throw new ArgumentException("Invalid Task004 control database suffix.", nameof(suffix));
        }

        return _prefix + suffix;
    }

    /// <summary>Reads a required nonempty native scalar for the chosen provider.</summary>
    private static string Scalar(DbConnection connection, string sql, params object?[] values)
    {
        using var command = Phase0Task004NativeStateStore.Command(connection, sql, values);
        var result = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        Assert.False(string.IsNullOrWhiteSpace(result), "The Task004 control engine did not return a required native observation.");
        return result;
    }

    /// <summary>Quotes native system-catalog text required by SQL Server RESTORE MOVE grammar.</summary>
    private static string SqlLiteral(string text) => "N'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Accepts only an independently named task-owned Windows LocalDB instance.</summary>
    [GeneratedRegex(@"^\(localdb\)\\qbrain-task004-[0-9a-f]{8}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LocalDbName();

    /// <summary>Accepts a specific loopback port published by the disposable LAB SQL Server image.</summary>
    [GeneratedRegex(@"^127\.0\.0\.1,[1-9][0-9]{3,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex LoopbackSqlEndpoint();
}
