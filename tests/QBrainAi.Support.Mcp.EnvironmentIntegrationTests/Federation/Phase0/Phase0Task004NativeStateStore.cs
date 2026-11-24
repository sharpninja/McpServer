using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Owns the independent native databases and reader connections for one Task004 fixture.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B2/B3; FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch,
/// FR-MCP-182 ac-LegacyIdsRemainValid; TR-MCP-FEDERATION-009/011; TEST-MCP-230/232.
/// Project data uses the run-owned Dolt process provisioned by the ordinary-user Nuke target.
/// Local control, authentication and transaction-security files model separate unversioned stores.</remarks>
internal sealed class Phase0Task004NativeStateStore
{
    internal const string OwnershipVariable = "QBRAIN_PHASE0_TASK004_DOLT_OWNERSHIP";
    private readonly MySqlConnectionStringBuilder _dolt;
    private readonly DirectoryInfo _controlRoot;
    private readonly string _runPrefix = "task004_" + Guid.NewGuid().ToString("N");

    /// <summary>Verifies the runner's live ownership record before opening any native server connection.</summary>
    /// <remarks>2026-11-24: TEST-MCP-230; accepts the public Nuke runner's current schema 2 record,
    /// preserving schema 1 and verifying the new runtime checksum against the live executable.</remarks>
    /// <param name="ownershipPath">The ownership.json path created by the run-owned start target.</param>
    internal Phase0Task004NativeStateStore(string ownershipPath)
    {
        var ownershipFile = new FileInfo(ownershipPath);
        using var receipt = JsonDocument.Parse(File.ReadAllText(ownershipFile.FullName));
        var owner = receipt.RootElement;
        var instance = ownershipFile.Directory ?? throw new InvalidOperationException("Missing Dolt fixture directory.");
        var registry = instance.Parent;
        var port = owner.GetProperty("port").GetInt32();
        var schema = owner.GetProperty("schema").GetInt32();
        ValidateOwnershipSchema(schema);
        if (ownershipFile.Name != "ownership.json" || registry?.Name != "dolt-test-instances"
            || registry.Parent?.Name != "TestResults"
            || owner.GetProperty("state").GetString() != "Ready" || !owner.GetProperty("published").GetBoolean()
            || owner.GetProperty("runId").GetString() != instance.Name || port is < 1024 or > 65535
            || !SamePath(owner.GetProperty("root").GetString(), instance.FullName))
        {
            throw new InvalidOperationException("The supplied Dolt ownership record is not a ready Nuke test instance.");
        }

        using var process = Process.GetProcessById(owner.GetProperty("processId").GetInt32());
        var executable = process.MainModule?.FileName;
        var runtime = Path.Combine(registry.FullName, "runtime") + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (process.HasExited || ReadBirth(process) != owner.GetProperty("birth").GetInt64()
            || !SamePath(executable, owner.GetProperty("binary").GetString())
            || executable?.StartsWith(runtime, comparison) != true)
        {
            throw new InvalidOperationException("The local Dolt test process has changed since Nuke published its ownership record.");
        }

        if (schema == 2)
        {
            using var binary = File.OpenRead(executable!);
            ValidateOwnershipExecutableChecksum(owner.GetProperty("binarySha256").GetString(), binary);
        }

        _dolt = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = (uint)port,
            UserID = "root",
            SslMode = MySqlSslMode.Disabled,
            Pooling = false,
            ConnectionTimeout = 5
        };
        _controlRoot = Directory.CreateTempSubdirectory("qbrain-task004-");
    }

    /// <summary>Checks the exact published receipt schemas supported by the Task004 fixture consumer.</summary>
    /// <param name="schema">The public Nuke ownership receipt schema number.</param>
    /// <exception cref="InvalidOperationException">The receipt version has no supported validation contract.</exception>
    private static void ValidateOwnershipSchema(int schema)
    {
        if (schema is not (1 or 2))
        {
            throw new InvalidOperationException("The supplied Dolt ownership schema is unsupported.");
        }
    }

    /// <summary>Compares the schema 2 runtime checksum with the bytes of the live executable.</summary>
    /// <param name="expectedHash">The published checksum for the running Dolt image.</param>
    /// <param name="binary">The open executable stream.</param>
    /// <exception cref="InvalidOperationException">The checksum is missing or differs from the executable.</exception>
    private static void ValidateOwnershipExecutableChecksum(string? expectedHash, Stream binary)
    {
        if (expectedHash != Convert.ToHexString(SHA256.HashData(binary)))
        {
            throw new InvalidOperationException("The live Dolt executable checksum differs from the published ownership record.");
        }
    }

    /// <summary>Gets the retained run directory for the file-backed control databases.</summary>
    internal string ControlRoot => _controlRoot.FullName;

    /// <summary>Creates a distinct empty Dolt database inside the owned server.</summary>
    /// <param name="name">Fixed fixture store suffix.</param>
    internal void CreateDoltDatabase(string name)
    {
        using var connection = OpenDolt(null);
        Execute(connection, $"CREATE DATABASE {DatabaseName(name)}");
    }

    /// <summary>Creates an independent local Dolt peer from a committed fixture repository, using no network remote.</summary>
    /// <param name="source">Existing local fixture database suffix.</param>
    /// <param name="destination">New local fixture database suffix.</param>
    /// <remarks>2026-11-24: FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch; TR-MCP-FEDERATION-011 and TEST-MCP-232.
    /// The peer owns its own repository and read connection. The copy excludes all unversioned control state.</remarks>
    internal void CloneDoltDatabase(string source, string destination)
    {
        var backup = Directory.CreateDirectory(Path.Combine(ControlRoot, DatabaseName(destination) + "-backup"));
        var backupUri = new Uri(backup.FullName).AbsoluteUri;
        using var connection = OpenDolt(source);

        // DOLT_BACKUP copies the live repository through Dolt rather than reopening its active journal.
        // https://www.dolthub.com/docs/sql-reference/version-control/dolt-sql-procedures/#dolt_backup
        using var sync = Command(connection, "CALL DOLT_BACKUP('sync-url', @p0)", backupUri);
        using var restore = Command(connection, "CALL DOLT_BACKUP('restore', @p0, @p1)", backupUri, DatabaseName(destination));
        if (sync.ExecuteScalar() is not IConvertible copied || copied.ToInt32(CultureInfo.InvariantCulture) != 0
            || restore.ExecuteScalar() is not IConvertible restored || restored.ToInt32(CultureInfo.InvariantCulture) != 0)
        {
            throw new InvalidOperationException("Dolt did not complete the fixture peer backup and restore.");
        }
    }

    /// <summary>Opens a fresh nonpooled Dolt connection for a fixture database.</summary>
    /// <param name="name">Fixed fixture store suffix, or null for server initialization.</param>
    /// <returns>The opened connection. The caller owns its disposal.</returns>
    internal MySqlConnection OpenDolt(string? name)
    {
        var builder = new MySqlConnectionStringBuilder(_dolt.ConnectionString);
        if (name is not null)
        {
            builder.Database = DatabaseName(name);
        }

        var connection = new MySqlConnection(builder.ConnectionString);
        return Open(connection);
    }

    /// <summary>Opens a fresh nonpooled connection to one fixture-owned unversioned store on disk.</summary>
    /// <param name="name">Fixed fixture store suffix.</param>
    /// <param name="create">Whether initial provisioning may create the file.</param>
    /// <returns>The opened connection. The caller owns its disposal.</returns>
    internal SqliteConnection OpenLocal(string name, bool create = false)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_controlRoot.FullName, DatabaseName(name) + ".sqlite"),
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            Pooling = false,
            ForeignKeys = true
        };
        return Open(new SqliteConnection(builder.ConnectionString));
    }

    /// <summary>Executes one parameterized command on its caller's store.</summary>
    /// <param name="connection">One open fixture connection.</param>
    /// <param name="sql">A fixed SQL statement with positional parameter names @p0 and later.</param>
    /// <param name="values">Values in parameter order.</param>
    internal static void Execute(DbConnection connection, string sql, params object?[] values)
    {
        using var command = Command(connection, sql, values);
        command.ExecuteNonQuery();
    }

    /// <summary>Builds a parameterized SQL statement bound to one fixture store.</summary>
    /// <param name="connection">One open fixture connection.</param>
    /// <param name="sql">The fixed statement.</param>
    /// <param name="values">Values in parameter order.</param>
    /// <returns>The command. The caller owns its disposal.</returns>
    internal static DbCommand Command(DbConnection connection, string sql, params object?[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@p" + i.ToString(CultureInfo.InvariantCulture);
            parameter.Value = values[i] ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    /// <summary>Reads the operating system's process birth identity used by the native Nuke runner.</summary>
    private static long ReadBirth(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            return process.StartTime.ToUniversalTime().Ticks;
        }

        var stat = File.ReadAllText(FormattableString.Invariant($"/proc/{process.Id}/stat"));
        var fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return long.Parse(fields[19], CultureInfo.InvariantCulture);
    }

    /// <summary>Checks two absolute paths using the current operating system's path comparison.</summary>
    private static bool SamePath(string? left, string? right)
        => left is not null && right is not null
            && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Creates a SQL-safe identifier using the generated run prefix and a fixed ASCII suffix.</summary>
    private string DatabaseName(string name)
    {
        if (name.Length is < 1 or > 15 || !name.All(char.IsAsciiLetterLower))
        {
            throw new ArgumentException("Invalid Task004 store suffix.", nameof(name));
        }

        return _runPrefix + "_" + name;
    }

    /// <summary>Opens a connection and disposes it if initialization fails.</summary>
    private static T Open<T>(T connection) where T : DbConnection
    {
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
}
