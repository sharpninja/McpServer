using System.Data.Common;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase1;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Reads the real EF catalog, Dolt state, and tracked application rows through fresh connections.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-VersionedProjectNotMigratedAtStartup,
/// ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal sealed partial class DoltNativeMigrationProbe : IDoltMigrationProbe, IDisposable
{
    /// <summary>The canonical workspace of the committed startup witness.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    internal const string Workspace = "/phase1-migration-fixture";
    private const string WitnessTable = "MigrationBindingAmounts";
    private const string Schema2Index = "IX_SessionLogs_WorkspaceId_LastUpdated";

    private readonly MySqlConnectionStringBuilder _admin;
    private readonly McpDatabaseProviderOptions _provider;
    private readonly string _database = "migration_binding_" + Guid.NewGuid().ToString("N");
    private readonly MigrationObserver _observer = new();
    private readonly ITestOutputHelper? _output;
    private int _sourceOrdinal;

    /// <summary>Creates an owned catalog on the pinned native Dolt server started by the test lane.</summary>
    internal DoltNativeMigrationProbe(ITestOutputHelper? output = null) : this(ReadFixturePort(), output)
    {
    }

    /// <summary>Creates an owned catalog on a specified loopback peer of the Nuke fixture.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. Each peer keeps its own server and catalog.</remarks>
    internal DoltNativeMigrationProbe(uint port, ITestOutputHelper? output = null)
    {
        Assert.InRange(port, 1024u, 65535u);
        _output = output;
        _admin = new MySqlConnectionStringBuilder { Server = "127.0.0.1", Port = port, UserID = "root", Pooling = false };
        using var connection = Open(_admin.ConnectionString);
        Assert.Equal("2.7.4", Scalar(connection, "SELECT DOLT_VERSION()"));
        Execute(connection, "CREATE DATABASE " + _database);

        var selected = new MySqlConnectionStringBuilder(_admin.ConnectionString) { Database = _database };
        _provider = McpDatabaseProviderFactory.CreateOptions("dolt", selected.ConnectionString);
    }

    /// <summary>Reads the original pinned native test lane port.</summary>
    private static uint ReadFixturePort()
    {
        var value = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_DOLT_PORT");
        Assert.True(uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is >= 1024 and <= 65535, "The test lane must provision the pinned loopback Dolt fixture.");
        return port;
    }

    /// <summary>Gets the owned catalog’s connection string for the disposable host proof.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    internal string ConnectionString => _provider.ConnectionString;

    /// <summary>Gets the diagnostic from the most recent intercepted incompatibility.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    internal string? LastDriftReason { get; private set; }

    /// <inheritdoc/>
    public (string Assembly, string SnapshotAssembly, string[] Definitions) ReadCatalog()
    {
        using var context = OpenContext();
        var catalog = context.GetService<IMigrationsAssembly>();
        return (catalog.Assembly.GetName().Name!, catalog.ModelSnapshot!.GetType().Assembly.GetName().Name!,
            catalog.Migrations.Keys.Select(SchemaSuffix).ToArray());
    }

    /// <inheritdoc/>
    public DoltMigrationState Inspect()
    {
        using var connection = Open(_provider.ConnectionString);
        var head = Assert.IsType<string>(Scalar(connection, "SELECT DOLT_HASHOF('HEAD')"));
        var hasSessions = Exists(connection, """
            SELECT COUNT(*) FROM information_schema.tables
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'SessionLogs'
            """);
        var hasIndex = Exists(connection, $"""
            SELECT COUNT(*) FROM information_schema.statistics
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'SessionLogs' AND INDEX_NAME = '{Schema2Index}'
            """);
        var drift = Exists(connection, """
            SELECT COUNT(*) FROM information_schema.columns
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'SessionLogs' AND COLUMN_NAME = 'LastUpdated'
                AND COLUMN_TYPE <> 'varchar(33)'
            """);
        using var context = OpenContext();
        var history = context.Database.GetAppliedMigrations().Select(SchemaSuffix).ToArray();

        var hasWitness = Exists(connection, $"""
            SELECT COUNT(*) FROM information_schema.tables
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{WitnessTable}'
            """);
        var rows = hasWitness
            ? context.SessionLogs.AsNoTracking().OrderBy(row => row.SessionId).ToArray()
                .Select(row => Observe(connection, row)).ToArray()
            : [];
        return new DoltMigrationState(hasIndex ? 2 : hasSessions ? 1 : 0, history, head, drift, rows, _observer.Writes);
    }

    /// <inheritdoc/>
    public DoltMigrationOutcome Apply(int schema)
    {
        using var context = OpenContext(observe: true);
        try
        {
            if (schema == 1)
            {
                var target = context.GetService<IMigrationsAssembly>().Migrations.Keys.Single(id => SchemaSuffix(id) == "schema1");
                context.GetService<IMigrator>().MigrateAsync(target, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            }
            else
            {
                Assert.Equal(2, schema);
                McpDatabaseMigrationCoordinator.ApplyMigrationsAsync(context, _provider, TestContext.Current.CancellationToken)
                    .GetAwaiter().GetResult();
            }

            return DoltMigrationOutcome.Succeeded;
        }
        catch (DoltIncompatibleSchemaException exception)
        {
            _output?.WriteLine(exception.Message);
            LastDriftReason = exception.Message;
            return DoltMigrationOutcome.DriftRefused;
        }
    }

    /// <inheritdoc/>
    public void Seed(DoltMigrationRow row)
    {
        using var context = OpenContext();
        context.Workspaces.Add(new WorkspaceEntity
        {
            WorkspaceId = Workspace, WorkspacePath = Workspace, DateTimeCreated = row.RecordedAt, DateTimeModified = row.RecordedAt,
        });
        context.SaveChanges();

        using var connection = Open(_provider.ConnectionString);
        // The production schema has no fixed-scale decimal column. Keep this exact Phase 0 SQL
        // witness alongside the canonical session row and compare both through independent reads.
        Execute(connection, $"""
            CREATE TABLE {WitnessTable} (Id varchar(64) NOT NULL PRIMARY KEY, Amount decimal(18,4) NOT NULL)
            """);
        Insert(row);
        Execute(connection, "CALL DOLT_COMMIT('-Am', 'migration fixture schema1')");
    }

    /// <inheritdoc/>
    public (DoltMigrationRow? Created, DoltMigrationRow? Updated, DoltMigrationRow? Deleted) ExerciseCrud(DoltMigrationRow row, string title)
    {
        Insert(row);
        var created = Read(row.Id);
        using (var context = OpenContext())
        {
            var entity = context.SessionLogs.Single(record => record.SessionId == row.Id);
            entity.Title = title;
            context.SaveChanges();
        }

        var updated = Read(row.Id);
        using (var context = OpenContext())
        {
            var entity = context.SessionLogs.Single(record => record.SessionId == row.Id);
            var key = entity.Id;
            context.SessionLogs.Remove(entity);
            context.SaveChanges();
            Assert.True(context.SessionLogs.IgnoreQueryFilters().Where(record => record.Id == key)
                .Select(record => EF.Property<bool>(record, "IsDeleted")).Single());
        }

        using var connection = Open(_provider.ConnectionString);
        ExecuteWitness(connection, $"DELETE FROM {WitnessTable} WHERE Id = @id", row.Id);
        return (created, updated, Read(row.Id));
    }

    /// <inheritdoc/>
    public (bool Saved, bool InvalidRefused, int[] StoredKeys) ExerciseTodoSingleton()
    {
        using var context = OpenContext();
        context.TodoDocumentMetadata.Add(new TodoDocumentMetadataEntity { WorkspaceId = Workspace });
        // SaveChanges includes the audit entry. Verify the exact domain row on a fresh reader below.
        var saved = context.SaveChanges() > 0;

        using (var connection = Open(_provider.ConnectionString))
        {
            var exception = Record.Exception(() => Execute(connection,
                "INSERT INTO TodoDocumentMetadata (WorkspaceId, SingletonId) VALUES ('/phase1-migration-fixture', 2)"));
            var invalidRefused = exception is MySqlException sql
                && sql.Message.Contains("CK_TodoDocumentMetadata_Singleton", StringComparison.Ordinal);

            using var reader = OpenContext();
            var keys = reader.TodoDocumentMetadata.AsNoTracking().OrderBy(row => row.SingletonId)
                .Select(row => row.SingletonId).ToArray();
            return (saved, invalidRefused, keys);
        }
    }

    /// <inheritdoc/>
    public void IntroduceDrift()
    {
        using var connection = Open(_provider.ConnectionString);
        Execute(connection, "ALTER TABLE SessionLogs MODIFY COLUMN LastUpdated varchar(34) NULL");
    }

    /// <inheritdoc/>
    public (DoltMigrationOutcome Outcome, int Invocations) Start(string host, string context, bool autoMigrate, bool interrupt = false)
    {
        var before = _observer.Invocations;
        _observer.Interrupt = interrupt;
        try
        {
            if (host == "http")
            {
                var builder = WebApplication.CreateSlimBuilder([]);
                ConfigureHost(builder.Configuration, builder.Services, context, autoMigrate);
                using var application = builder.Build();
                RunStartup(application.Services, context);
            }
            else
            {
                Assert.Equal("stdio", host);
                var builder = Host.CreateApplicationBuilder([]);
                ConfigureHost(builder.Configuration, builder.Services, context, autoMigrate);
                using var application = builder.Build();
                RunStartup(application.Services, context);
            }

            return (DoltMigrationOutcome.Succeeded, _observer.Invocations - before);
        }
        catch (InjectedMigrationInterruption)
        {
            return (DoltMigrationOutcome.Interrupted, _observer.Invocations - before);
        }
        catch (DoltIncompatibleSchemaException exception)
        {
            _output?.WriteLine(exception.Message);
            LastDriftReason = exception.Message;
            return (DoltMigrationOutcome.DriftRefused, _observer.Invocations - before);
        }
        catch (InvalidOperationException exception) when (exception.Message.StartsWith(
            "Database migrations must be applied by the schema administrator", StringComparison.Ordinal))
        {
            return (DoltMigrationOutcome.Pending, _observer.Invocations - before);
        }
    }

    /// <inheritdoc/>
    public DoltMigrationOriginalUpgrade UpgradeOriginal(string provider) => OriginalMigrationProbe.Upgrade(provider);

    /// <summary>Drops only the temporary catalog created by this fixture.</summary>
    public void Dispose()
    {
        using var connection = Open(_admin.ConnectionString);
        Execute(connection, "DROP DATABASE " + _database);
    }

    /// <summary>Configures the real production provider and startup ownership settings for one disposable host.</summary>
    private void ConfigureHost(ConfigurationManager configuration, IServiceCollection services, string role, bool autoMigrate)
    {
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Database:Provider"] = "dolt",
            ["Mcp:Database:Dolt:ConnectionString"] = _provider.ConnectionString,
            ["Mcp:Database:Role"] = role,
            ["Mcp:Database:AutoMigrate"] = autoMigrate.ToString(CultureInfo.InvariantCulture),
        });
        services.AddConfiguredMcpDbContext(configuration, instanceName: null, isTestEnvironment: false);
        services.ConfigureDbContext<McpDbContext>(ConfigureObserver);
    }

    /// <summary>Runs the production startup entry without launching a listener or unrelated background services.</summary>
    private static void RunStartup(IServiceProvider services, string role)
    {
        var calls = 0;
        var ready = StartupStorageBootstrap.TryInitializeDatabaseAsync(services, (_, _, _) =>
        {
            calls++;
            return Task.CompletedTask;
        }, NullLogger.Instance, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        Assert.Equal(role != "versioned-project", ready);
        Assert.Equal(ready ? 1 : 0, calls);
    }

    /// <summary>Creates the actual application row and the independent fixed-scale SQL witness.</summary>
    private void Insert(DoltMigrationRow row)
    {
        using var context = OpenContext();
        context.SessionLogs.Add(new SessionLogEntity
        {
            // The production uniqueness key retains soft-deleted sessions. Give each fixture
            // insertion its own source while preserving the contract's repeated logical ID.
            WorkspaceId = Workspace, SourceType = FormattableString.Invariant($"MigrationBinding-{++_sourceOrdinal}"), SessionId = row.Id,
            Title = row.Title, Started = row.RecordedAt, LastUpdated = row.RecordedAt, CursorSessionLabel = row.Notes,
        });
        context.SaveChanges();

        using var connection = Open(_provider.ConnectionString);
        ExecuteWitness(connection, $"INSERT INTO {WitnessTable} (Id, Amount) VALUES (@id, @amount)", row.Id, row.Amount);
    }

    /// <summary>Gets a production row using a new context and reads its paired decimal through SQL.</summary>
    private DoltMigrationRow? Read(string id)
    {
        using var context = OpenContext();
        using var connection = Open(_provider.ConnectionString);
        var row = context.SessionLogs.AsNoTracking().SingleOrDefault(value => value.SessionId == id);
        return row is null ? null : Observe(connection, row);
    }

    /// <summary>Materializes the stored values used by the independent typed assertions.</summary>
    private static DoltMigrationRow Observe(MySqlConnection connection, SessionLogEntity row)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT Amount FROM {WitnessTable} WHERE Id = @id";
        command.Parameters.AddWithValue("@id", row.SessionId);
        var amount = Assert.IsType<decimal>(command.ExecuteScalar());
        Assert.Equal(row.Started, row.LastUpdated);
        return new DoltMigrationRow(row.SessionId, row.Title!, amount, row.LastUpdated!.Value, row.CursorSessionLabel);
    }

    /// <summary>Persists an independently typed fixture value using parameterized SQL.</summary>
    private static void ExecuteWitness(MySqlConnection connection, string sql, string id, decimal? amount = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@id", id);
        if (amount is not null)
            command.Parameters.AddWithValue("@amount", amount.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Builds a fresh production context with the fixture workspace and optional migration observations.</summary>
    private McpDbContext OpenContext(bool observe = false)
    {
        var options = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(options, _provider);
        if (observe)
            ConfigureObserver(options);
        var context = new McpDbContext(options.Options);
        context.OverrideWorkspaceId(Workspace);
        return context;
    }

    /// <summary>Counts actual EF migrator entries and preserves runtime SQL for the interruption and no-op witnesses.</summary>
    internal void ConfigureObserver(DbContextOptionsBuilder options)
    {
        options.LogTo(_ => _observer.Invocations++, [RelationalEventId.MigrateUsingConnection]);
        options.AddInterceptors(_observer);
    }

    /// <summary>Normalizes the real timed EF migration identifier to the stable assertion vocabulary.</summary>
    private static string SchemaSuffix(string id) => id.Split('_', 2)[1].ToLowerInvariant();

    /// <summary>Connects to the selected disposable fixture catalog.</summary>
    private static MySqlConnection Open(string connectionString)
    {
        var connection = new MySqlConnection(connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>Executes one fixed SQL command in the fixture.</summary>
    private static void Execute(MySqlConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>Reads a scalar value from an independent connection.</summary>
    private static object? Scalar(MySqlConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    /// <summary>Reads whether the provider reported at least one matching physical row.</summary>
    private static bool Exists(MySqlConnection connection, string sql)
        => Convert.ToInt64(Scalar(connection, sql), CultureInfo.InvariantCulture) > 0;

    /// <summary>Counts real migration writes and can interrupt once immediately before the schema2 history insert.</summary>
    private sealed class MigrationObserver : DbCommandInterceptor
    {
        /// <summary>Gets the cumulative count of migration operations that reached the actual migrator.</summary>
        internal int Invocations { get; set; }

        /// <summary>Gets the cumulative count of successfully executed migration write commands.</summary>
        internal int Writes { get; private set; }

        /// <summary>Gets the number of DDL or DML commands observed before submission to Dolt.</summary>
        /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected and ac-DoltBaselineAndUpgrade;
        /// TR-MCP-FEDERATION-013; TEST-MCP-234. Counts attempts that would otherwise be hidden by a failed write.</remarks>
        internal int AttemptedWrites { get; private set; }

        /// <summary>Gets or sets whether the next schema2 history write is interrupted.</summary>
        internal bool Interrupt { get; set; }

        /// <summary>Interrupts the baseline after its DDL and before the first migration history record.</summary>
        /// <remarks>2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
        internal bool InterruptBaseline { get; set; }

        /// <inheritdoc />
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText.TrimStart();
            if (sql.StartsWith("INSERT ", StringComparison.OrdinalIgnoreCase)
                || sql.StartsWith("UPDATE ", StringComparison.OrdinalIgnoreCase)
                || sql.StartsWith("DELETE ", StringComparison.OrdinalIgnoreCase))
            {
                AttemptedWrites++;
                Writes++;
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        /// <inheritdoc/>
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText.TrimStart();
            if (sql.StartsWith("CREATE ", StringComparison.OrdinalIgnoreCase)
                || sql.StartsWith("ALTER ", StringComparison.OrdinalIgnoreCase)
                || sql.StartsWith("INSERT ", StringComparison.OrdinalIgnoreCase)
                || sql.StartsWith("UPDATE ", StringComparison.OrdinalIgnoreCase)
                || sql.StartsWith("DELETE ", StringComparison.OrdinalIgnoreCase)
                || sql.StartsWith("DROP ", StringComparison.OrdinalIgnoreCase))
            {
                AttemptedWrites++;
            }

            if (command.CommandText.Contains("INSERT INTO `__EFMigrationsHistory`", StringComparison.Ordinal)
                && ((Interrupt && command.CommandText.Contains("_Schema2", StringComparison.Ordinal))
                    || (InterruptBaseline && command.CommandText.Contains("_Schema1", StringComparison.Ordinal))))
            {
                Interrupt = false;
                InterruptBaseline = false;
                throw new InjectedMigrationInterruption();
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        /// <inheritdoc/>
        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText.TrimStart();
            if (sql.StartsWith("CREATE ", StringComparison.Ordinal) || sql.StartsWith("ALTER ", StringComparison.Ordinal)
                || sql.StartsWith("INSERT ", StringComparison.Ordinal) || sql.StartsWith("DROP ", StringComparison.Ordinal))
            {
                Writes++;
            }

            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>Marks the controlled failure between the schema2 DDL and its EF history write.</summary>
    private sealed class InjectedMigrationInterruption : Exception;
}