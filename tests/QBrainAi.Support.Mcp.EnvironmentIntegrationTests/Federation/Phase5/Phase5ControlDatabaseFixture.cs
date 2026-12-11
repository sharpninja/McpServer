using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Owns the physical control catalogs used by an existing Phase 5 polling scenario.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006/008,
/// TEST-MCP-227/229. Retains the older state through each existing provider's native backup mechanism.</remarks>
internal sealed class Phase5ControlDatabaseFixture : IAsyncDisposable
{
    private const string Live = "live";
    private const string Older = "older";
    private const string Restored = "restored";

    private readonly string _prefix = "p5control_" + Guid.NewGuid().ToString("N");
    private readonly List<string> _catalogs = [];
    private readonly string? _serverConnection;
    private readonly DirectoryInfo _root;
    private string? _doltBackupUri;
    private string? _sqlBackupPath;
    private bool _captureStarted;
    private bool _captured;
    private bool _restoreStarted;

    /// <summary>Resolves the provider lease and isolates this case from other test databases.</summary>
    private Phase5ControlDatabaseFixture(string providerKey, DirectoryInfo directory, string fixtureDoltConnection)
    {
        _serverConnection = providerKey switch
        {
            "sqlite" => null,
            "postgresql" => RequiredFixtureSetting("MCP_TEST_POSTGRES_CONNECTION"),
            "sqlserver" => RequiredFixtureSetting("MCP_TEST_SQLSERVER_CONNECTION"),
            "dolt" when !string.IsNullOrWhiteSpace(fixtureDoltConnection) => fixtureDoltConnection,
            _ => throw new ArgumentException("An owned Phase 5 control fixture is required for the selected provider.", nameof(providerKey)),
        };
        _root = new DirectoryInfo(Path.Combine(directory.FullName, _prefix));
        Provider = McpDatabaseProviderFactory.CreateOptions(providerKey, ConnectionString(providerKey, Live, create: true));
    }

    /// <summary>Gets the live catalog connection and migration options for the original hub.</summary>
    internal McpDatabaseProviderOptions Provider { get; }

    /// <summary>Creates an isolated catalog using the fixture lease and removes any partial creation on failure.</summary>
    internal static async Task<Phase5ControlDatabaseFixture> CreateAsync(string providerKey, DirectoryInfo directory,
        string fixtureDoltConnection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fixture = new Phase5ControlDatabaseFixture(providerKey, directory, fixtureDoltConnection);
        try
        {
            fixture._root.Create();
            if (fixture.Provider.ProviderKind != McpDatabaseProviderKind.Sqlite)
                await fixture.CreateCatalogAsync(Live, cancellationToken);
            await using var connection = fixture.NewConnection(Live, create: true);
            await connection.OpenAsync(cancellationToken);
            TestContext.Current.TestOutputHelper?.WriteLine($"Phase 5 control store {providerKey}: {fixture.CatalogName(Live)}");
            return fixture;
        }
        catch (Exception failure)
        {
            try
            {
                await fixture.DisposeAsync();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Phase 5 control fixture creation and cleanup failed.", failure, cleanup);
            }

            throw;
        }
    }

    /// <summary>Captures the live catalog once while it still holds the older generation.</summary>
    internal async Task CaptureAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_captureStarted)
            throw new InvalidOperationException("The Phase 5 fixture can take only one older backup.");

        _captureStarted = true;
        switch (Provider.ProviderKind)
        {
            case McpDatabaseProviderKind.Sqlite:
                await CopySqliteAsync(Live, Older, cancellationToken);
                break;
            case McpDatabaseProviderKind.PostgreSql:
                await CreateCatalogAsync(Older, cancellationToken, template: Live);
                break;
            case McpDatabaseProviderKind.SqlServer:
                await CaptureSqlServerAsync(cancellationToken);
                break;
            case McpDatabaseProviderKind.Dolt:
                await CaptureDoltAsync(cancellationToken);
                break;
        }

        _captured = true;
    }

    /// <summary>Restores the saved generation into a fresh catalog and returns its provider options.</summary>
    internal async Task<McpDatabaseProviderOptions> RestoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_captured || _restoreStarted)
            throw new InvalidOperationException("A successfully captured Phase 5 backup can be restored only once.");

        _restoreStarted = true;
        switch (Provider.ProviderKind)
        {
            case McpDatabaseProviderKind.Sqlite:
                await CopySqliteAsync(Older, Restored, cancellationToken);
                break;
            case McpDatabaseProviderKind.PostgreSql:
                await CreateCatalogAsync(Restored, cancellationToken, template: Older);
                break;
            case McpDatabaseProviderKind.SqlServer:
                await RestoreSqlServerAsync(cancellationToken);
                break;
            case McpDatabaseProviderKind.Dolt:
                await RestoreDoltAsync(cancellationToken);
                break;
        }

        await using var connection = NewConnection(Restored);
        await connection.OpenAsync(cancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Phase 5 control restore {Provider.ProviderName}: {CatalogName(Restored)}");
        return McpDatabaseProviderFactory.CreateOptions(Provider.ProviderName, ConnectionString(Provider.ProviderName, Restored));
    }

    /// <summary>Drops exactly the names reserved by this case, even when a native call failed after it started.</summary>
    public async ValueTask DisposeAsync()
    {
        List<Exception> failures = [];
        if (_catalogs.Count != 0)
        {
            try
            {
                await using var connection = NewConnection(null);
                await connection.OpenAsync(CancellationToken.None);
                foreach (var catalog in _catalogs.AsEnumerable().Reverse())
                {
                    try
                    {
                        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {catalog}", CancellationToken.None);
                    }
                    catch (DbException failure)
                    {
                        failures.Add(failure);
                    }
                }
            }
            catch (DbException failure)
            {
                failures.Add(failure);
            }
        }

        try
        {
            _root.Refresh();
            if (_root.Exists)
                _root.Delete(recursive: true);
        }
        catch (IOException failure)
        {
            failures.Add(failure);
        }

        if (failures.Count != 0)
            throw new AggregateException("Phase 5 control fixture cleanup failed.", failures);
    }

    /// <summary>Creates a provider catalog or a PostgreSQL template copy after all source connections have closed.</summary>
    private async Task CreateCatalogAsync(string suffix, CancellationToken cancellationToken, string? template = null)
    {
        await using var connection = NewConnection(null);
        await connection.OpenAsync(cancellationToken);
        var catalog = CatalogName(suffix);
        var command = template is null
            ? $"CREATE DATABASE {catalog}"
            : $"CREATE DATABASE {catalog} TEMPLATE {CatalogName(template)}";
        _catalogs.Add(catalog);
        await ExecuteAsync(connection, command, cancellationToken);
    }

    /// <summary>Copies a SQLite database using its transactional backup API.</summary>
    private async Task CopySqliteAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var original = new SqliteConnection(ConnectionString("sqlite", source));
        await using var copy = new SqliteConnection(ConnectionString("sqlite", destination, create: true));
        await original.OpenAsync(cancellationToken);
        await copy.OpenAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        original.BackupDatabase(copy);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Retains a committed snapshot of the isolated Dolt control catalog on its owning host.</summary>
    private async Task CaptureDoltAsync(CancellationToken cancellationToken)
    {
        _doltBackupUri = new Uri(_root.CreateSubdirectory("older-dolt").FullName).AbsoluteUri;
        await using var connection = NewConnection(Live);
        await connection.OpenAsync(cancellationToken);
        await ExecuteAsync(connection,
            "CALL DOLT_COMMIT('-A', '-m', 'Phase 5 retained control backup', '--author', 'Phase 5 Fixture <fixture@example.invalid>')",
            cancellationToken);
        AssertDoltBackup(await ScalarAsync(connection, "CALL DOLT_BACKUP('sync-url', @p0)", cancellationToken, _doltBackupUri));
    }

    /// <summary>Restores the Dolt snapshot to a fresh control repository in the same owned fixture process.</summary>
    private async Task RestoreDoltAsync(CancellationToken cancellationToken)
    {
        await using var connection = NewConnection(Live);
        await connection.OpenAsync(cancellationToken);
        var catalog = CatalogName(Restored);
        _catalogs.Add(catalog);
        AssertDoltBackup(await ScalarAsync(connection, "CALL DOLT_BACKUP('restore', @p0, @p1)", cancellationToken,
            _doltBackupUri, catalog));
    }

    /// <summary>Writes a copy-only SQL Server backup inside the disposable server fixture's owned volume.</summary>
    private async Task CaptureSqlServerAsync(CancellationToken cancellationToken)
    {
        await using var connection = NewConnection(null);
        await connection.OpenAsync(cancellationToken);
        var dataPath = await ReadSqlServerPathAsync(connection, "InstanceDefaultDataPath", cancellationToken);
        _sqlBackupPath = ServerPath(dataPath, CatalogName(Older) + ".bak");
        await ExecuteAsync(connection, $"BACKUP DATABASE {CatalogName(Live)} TO DISK = @p0 WITH COPY_ONLY, CHECKSUM",
            cancellationToken, _sqlBackupPath);
        // The outer Nuke or standalone SQL fixture lease owns and disposes this server-local backup volume.
    }

    /// <summary>Restores SQL Server data and log files into new names inside that server's own file system.</summary>
    private async Task RestoreSqlServerAsync(CancellationToken cancellationToken)
    {
        await using var connection = NewConnection(null);
        await connection.OpenAsync(cancellationToken);
        var dataPath = await ReadSqlServerPathAsync(connection, "InstanceDefaultDataPath", cancellationToken);
        var logPath = await ReadSqlServerPathAsync(connection, "InstanceDefaultLogPath", cancellationToken);
        var live = CatalogName(Live);
        var dataFile = await ScalarTextAsync(connection,
            "SELECT name FROM sys.master_files WHERE database_id = DB_ID(@p0) AND type = 0", cancellationToken, live);
        var logFile = await ScalarTextAsync(connection,
            "SELECT name FROM sys.master_files WHERE database_id = DB_ID(@p0) AND type = 1", cancellationToken, live);
        var catalog = CatalogName(Restored);
        _catalogs.Add(catalog);
        await ExecuteAsync(connection, $"""
            RESTORE DATABASE {catalog} FROM DISK = @p0 WITH CHECKSUM,
            MOVE {SqlText(dataFile)} TO {SqlText(ServerPath(dataPath, catalog + ".mdf"))},
            MOVE {SqlText(logFile)} TO {SqlText(ServerPath(logPath, catalog + ".ldf"))}
            """, cancellationToken, _sqlBackupPath);
    }

    /// <summary>Builds an isolated connection with pooling disabled for template and cleanup operations.</summary>
    private string ConnectionString(string providerKey, string? suffix, bool create = false) => providerKey switch
    {
        "sqlite" => new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root.FullName, suffix + ".sqlite"),
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ConnectionString,
        "postgresql" => new NpgsqlConnectionStringBuilder(_serverConnection)
        {
            Database = suffix is null ? "postgres" : CatalogName(suffix), Pooling = false,
        }.ConnectionString,
        "sqlserver" => new SqlConnectionStringBuilder(_serverConnection)
        {
            InitialCatalog = suffix is null ? "master" : CatalogName(suffix), Pooling = false,
        }.ConnectionString,
        "dolt" => new MySqlConnectionStringBuilder(_serverConnection
            ?? throw new InvalidOperationException("The Phase 5 Dolt fixture requires its owned server connection."))
        {
            Database = suffix is null ? "" : CatalogName(suffix), Pooling = false, Pipelining = false,
        }.ConnectionString,
        _ => throw new InvalidOperationException("The Phase 5 fixture provider was not resolved."),
    };

    /// <summary>Creates a fresh, closed connection to a fixed administration or fixture catalog.</summary>
    private DbConnection NewConnection(string? suffix, bool create = false)
    {
        var connectionString = ConnectionString(Provider.ProviderName, suffix, create);
        return Provider.ProviderKind switch
        {
            McpDatabaseProviderKind.Sqlite => new SqliteConnection(connectionString),
            McpDatabaseProviderKind.PostgreSql => new NpgsqlConnection(connectionString),
            McpDatabaseProviderKind.SqlServer => new SqlConnection(connectionString),
            McpDatabaseProviderKind.Dolt => new MySqlConnection(connectionString),
            _ => throw new InvalidOperationException("The Phase 5 fixture provider was not resolved."),
        };
    }

    /// <summary>Combines a generated prefix and one of the fixture's fixed store names.</summary>
    private string CatalogName(string suffix) => _prefix + "_" + suffix;

    /// <summary>Uses only the Nuke or standalone fixture lease supplied to this test process.</summary>
    private static string RequiredFixtureSetting(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"The Phase 5 control fixture requires {name}.");

    /// <summary>Checks the scalar status of a native Dolt backup operation.</summary>
    private static void AssertDoltBackup(object? value)
    {
        var status = Assert.IsAssignableFrom<IConvertible>(value);
        Assert.Equal(0, status.ToInt32(CultureInfo.InvariantCulture));
    }

    /// <summary>Reads the SQL Server instance path on the database server, which can differ from the test host.</summary>
    private static Task<string> ReadSqlServerPathAsync(DbConnection connection, string property, CancellationToken cancellationToken) =>
        ScalarTextAsync(connection, "SELECT CONVERT(nvarchar(260), SERVERPROPERTY(@p0))", cancellationToken, property);

    /// <summary>Appends a fixed fixture filename using the remote database server's directory separator.</summary>
    private static string ServerPath(string folder, string file)
    {
        var separator = folder.StartsWith('/') ? '/' : '\\';
        return folder.TrimEnd('/', '\\') + separator + file;
    }

    /// <summary>Quotes native SQL Server restore metadata in the MOVE clause.</summary>
    private static string SqlText(string value) => "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Executes a fixed native fixture command with the shared provider command binding.</summary>
    private static async Task ExecuteAsync(DbConnection connection, string sql, CancellationToken cancellationToken,
        params object?[] values)
    {
        await using var command = FederationDoltContractStore.Command(connection, sql, values);
        command.CommandTimeout = 90;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Reads one native result with the shared provider command binding.</summary>
    private static async Task<object?> ScalarAsync(DbConnection connection, string sql, CancellationToken cancellationToken,
        params object?[] values)
    {
        await using var command = FederationDoltContractStore.Command(connection, sql, values);
        command.CommandTimeout = 90;
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>Reads a required nonempty SQL Server catalog or path value.</summary>
    private static async Task<string> ScalarTextAsync(DbConnection connection, string sql, CancellationToken cancellationToken,
        params object?[] values)
    {
        var value = await ScalarAsync(connection, sql, cancellationToken, values) as string;
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException("SQL Server did not report required fixture metadata.")
            : value;
    }
}