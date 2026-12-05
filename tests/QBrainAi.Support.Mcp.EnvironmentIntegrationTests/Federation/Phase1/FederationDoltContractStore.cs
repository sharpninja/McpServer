using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Owns isolated catalogs and control connections for the maintained Phase 0 assertions.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Catalogs and backup files are scoped to a disposable container. SQLite control data is scoped to this object.
/// 2026-12-05: FR-MCP-186 ac-FourProvidersResolve and ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013;
/// TEST-MCP-234. Send each transaction-start command separately to the Dolt SQL fixture.</remarks>
internal sealed class FederationDoltContractStore
{
    private readonly string _prefix = "fed_" + Guid.NewGuid().ToString("N")[..24] + "_";
    private readonly MySqlConnectionStringBuilder _admin = new()
    {
        Server = "127.0.0.1",
        Port = ReadPort(),
        UserID = "root",
        Pooling = false,
        Pipelining = false,
    };

    /// <summary>Creates a fresh untracked repository inside the dedicated SQL fixture.</summary>
    internal string Create()
    {
        var suffix = Guid.NewGuid().ToString("N");
        using var connection = OpenDolt(null);
        Assert.Equal("2.7.4", Scalar(connection, "SELECT DOLT_VERSION()"));
        Execute(connection, "CREATE DATABASE `" + Name(suffix) + "`");
        return suffix;
    }

    /// <summary>Returns the exact connection string for an owned catalog.</summary>
    internal string ConnectionString(string? suffix) =>
        new MySqlConnectionStringBuilder(_admin.ConnectionString)
        {
            Database = suffix is null ? "" : Name(suffix),
        }.ConnectionString;

    /// <summary>Opens an independent EF context for the typed compatibility contract.</summary>
    internal Phase0Task002NativeContext OpenContext(string suffix) => new(ConnectionString(suffix));

    /// <summary>Opens an independent physical SQL connection for an owned catalog.</summary>
    internal MySqlConnection OpenDolt(string? suffix)
    {
        var connection = new MySqlConnection(ConnectionString(suffix));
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

    /// <summary>Copies committed repository history through Dolt into an independently observed local peer.</summary>
    internal void CloneDoltDatabase(string source, string destination)
    {
        var backup = "file:///tmp/" + Name(destination) + "_backup";
        using var connection = OpenDolt(source);
        Assert.Equal(0, Convert.ToInt32(Scalar(connection, "CALL DOLT_BACKUP('sync-url', @p0)", backup),
            CultureInfo.InvariantCulture));
        Assert.Equal(0, Convert.ToInt32(Scalar(connection, "CALL DOLT_BACKUP('restore', @p0, @p1)", backup, Name(destination)),
            CultureInfo.InvariantCulture));
    }

    /// <summary>Opens a named memory database with a caller-owned anchor connection.</summary>
    internal SqliteConnection OpenLocal(string suffix)
    {
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = Name(suffix),
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
            ForeignKeys = true,
        };
        var connection = new SqliteConnection(settings.ConnectionString);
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

    /// <summary>Reads one result from a fixed parameterized SQL expression.</summary>
    internal static object? Scalar(DbConnection connection, string sql, params object?[] values)
    {
        using var command = Command(connection, sql, values);
        return command.ExecuteScalar();
    }

    /// <summary>Executes a fixture statement with independently supplied parameter values.</summary>
    internal static void Execute(DbConnection connection, string sql, params object?[] values)
    {
        using var command = Command(connection, sql, values);
        command.ExecuteNonQuery();
    }

    /// <summary>Creates a parameterized command without interpreting fixture values as SQL.</summary>
    internal static DbCommand Command(DbConnection connection, string sql, params object?[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        for (var index = 0; index < values.Length; index++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@p" + index.ToString(CultureInfo.InvariantCulture);
            parameter.Value = values[index] ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    /// <summary>Combines the random run prefix with a test-owned identifier.</summary>
    private string Name(string suffix)
    {
        if (suffix.Length == 0 || suffix.Any(character => !char.IsAsciiLetterOrDigit(character)))
            throw new ArgumentException("Fixture identifiers must be alphanumeric.", nameof(suffix));
        return _prefix + suffix;
    }

    /// <summary>Requires the process-local loopback port supplied by the owned fixture target.</summary>
    private static uint ReadPort()
    {
        var value = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_DOLT_PORT");
        if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1024 or > 65535)
            throw new InvalidOperationException("The federation provider target must provision the pinned Dolt fixture first.");
        return port;
    }
}