using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase1;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Executes the proven schema write assertions against a disposable Dolt SQL store.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// The observations come from newly opened SQL sessions independent of the EF write.</remarks>
/// <param name="writerFixture">The class-owned EF MySQL writer services.</param>
[Trait("Category", "Integration")]
[Trait("Category", "FederationMigrations")]
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class DoltSchemaWriteBindingTests(DoltSchemaWriteBindingTests.WriterFixture writerFixture)
    : IClassFixture<DoltSchemaWriteBindingTests.WriterFixture>
{
    /// <summary>Requires exact retained data and no changes for rejected operations.</summary>
    [Theory]
    [InlineData(DoltSchemaWriteCase.OlderApplicationSharedField, true)]
    [InlineData(DoltSchemaWriteCase.SharedFieldWithVerifiedConstraint, true)]
    [InlineData(DoltSchemaWriteCase.NewerApplicationSharedField, true)]
    [InlineData(DoltSchemaWriteCase.MissingStoredField, false)]
    [InlineData(DoltSchemaWriteCase.LostPrecision, false)]
    [InlineData(DoltSchemaWriteCase.ChangedDefault, false)]
    [InlineData(DoltSchemaWriteCase.UnmappedGeneratedValue, false)]
    [InlineData(DoltSchemaWriteCase.ChangedApplicableConstraint, false)]
    [InlineData(DoltSchemaWriteCase.MissingEvidence, false)]
    [InlineData(DoltSchemaWriteCase.StaleEvidence, false)]
    public void WritesRequireVerifiedSchema(DoltSchemaWriteCase operation, bool compatible)
        => DoltSchemaWriteContract.AssertOperation(operation, compatible, new NativeProbe(operation, writerFixture.Provider));

    /// <summary>Checks the MCP storage readiness probe on a reachable and missing Dolt catalog.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StorageHealthFollowsTheConfiguredDoltCatalog(bool reachable)
    {
        var fixture = new NativeProbe(DoltSchemaWriteCase.OlderApplicationSharedField, writerFixture.Provider);
        var configuration = new MySqlConnectionStringBuilder(fixture.ConnectionString);
        if (!reachable)
            configuration.Database += "_missing";

        var services = new ServiceCollection();
        var provider = McpDatabaseProviderFactory.CreateOptions("dolt", configuration.ConnectionString);
        services.AddDbContext<McpDbContext>(options => McpDatabaseProviderFactory.Configure(options, provider));
        await using var container = services.BuildServiceProvider();
        var check = new StorageConnectivityHealthCheck(container.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<StorageConnectivityHealthCheck>.Instance);
        var result = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);
        Assert.Equal(reachable ? HealthStatus.Healthy : HealthStatus.Unhealthy, result.Status);
    }

    /// <summary>Owns the internal EF MySQL services shared by this class's schema write cases.</summary>
    /// <remarks>2026-12-11: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
    /// Reuse one writer service provider across isolated catalogs without changing EF warning behavior.</remarks>
    public sealed class WriterFixture : IAsyncDisposable
    {
        private readonly ServiceProvider _provider = new ServiceCollection()
            .AddEntityFrameworkMySql()
            .BuildServiceProvider(validateScopes: true);

        /// <summary>Gets the internal EF provider used only by the native schema writers.</summary>
        internal IServiceProvider Provider => _provider;

        /// <inheritdoc />
        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }

    /// <summary>Prepares a physical schema independently of the model and observes persisted records and heads.</summary>
    private sealed class NativeProbe : IDoltSchemaWriteProbe
    {
        private readonly DoltSchemaWriteCase _operation;
        private readonly string _connectionString;
        private readonly IServiceProvider _writerServices;
        private readonly bool _hasExtra;
        private int _writeCount;

        /// <summary>Creates a uniquely named database in the isolated loopback fixture.</summary>
        /// <remarks>2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.
        /// Send each transaction-start command separately to the Dolt SQL fixture.</remarks>
        /// <param name="operation">The schema operation exercised by the probe.</param>
        /// <param name="writerServices">The class-owned internal EF provider for the writer.</param>
        internal NativeProbe(DoltSchemaWriteCase operation, IServiceProvider writerServices)
        {
            _operation = operation;
            _writerServices = writerServices;
            _hasExtra = operation is not (DoltSchemaWriteCase.NewerApplicationSharedField or DoltSchemaWriteCase.MissingStoredField);
            var configuredPort = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_DOLT_PORT");
            Assert.True(uint.TryParse(configuredPort, out var port) && port is >= 1024 and <= 65535,
                "QBRAIN_FEDERATION_DOLT_PORT must contain a verified disposable Dolt listener's port.");
            var configuration = new MySqlConnectionStringBuilder
            {
                Server = "127.0.0.1",
                Port = port,
                UserID = "root",
                Pooling = false,
                Pipelining = false,
            };
            using var admin = Open(configuration.ConnectionString);
            Assert.Equal("2.7.4", Scalar(admin, "SELECT DOLT_VERSION()"));
            configuration.Database = "schema_contract_" + Guid.NewGuid().ToString("N");
            Execute(admin, "CREATE DATABASE " + configuration.Database);
            _connectionString = configuration.ConnectionString;
            using var seed = Open(_connectionString);
            var precision = operation == DoltSchemaWriteCase.LostPrecision ? "decimal(8,2)" : "decimal(10,4)";
            var extra = operation switch
            {
                DoltSchemaWriteCase.UnmappedGeneratedValue => ", ExtraValue int AS (CAST(Amount * 100 AS SIGNED)) STORED",
                DoltSchemaWriteCase.ChangedDefault => ", ExtraValue varchar(80) NULL DEFAULT 'different'",
                _ when _hasExtra => ", ExtraValue varchar(80) NULL DEFAULT 'approved'",
                _ => "",
            };
            var check = operation switch
            {
                DoltSchemaWriteCase.ChangedApplicableConstraint => ", CONSTRAINT CK_ProofRows_Amount CHECK (Amount < 15)",
                DoltSchemaWriteCase.SharedFieldWithVerifiedConstraint => ", CONSTRAINT CK_ProofRows_Amount CHECK (Amount < 30)",
                _ => "",
            };
            Execute(seed, $"""
                CREATE TABLE ProofRows (
                    Id varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL PRIMARY KEY,
                    Amount decimal(8,2) NOT NULL, ParentId varchar(40) NOT NULL, PrecisionValue {precision} NULL{extra}{check})
                """);
            Execute(seed, "INSERT INTO ProofRows (Id, Amount, ParentId) VALUES ('seed', 11.25, 'parent-existing')");
            if (_hasExtra && operation != DoltSchemaWriteCase.UnmappedGeneratedValue)
            {
                Execute(seed, operation == DoltSchemaWriteCase.OlderApplicationSharedField
                    ? "UPDATE ProofRows SET ExtraValue = 'existing new field'"
                    : "UPDATE ProofRows SET ExtraValue = NULL");
            }

            Execute(seed, "CALL DOLT_ADD('.')");
            Execute(seed, "CALL DOLT_COMMIT('-m','schema write fixture baseline')");
        }

        /// <summary>Connection string for the run-owned fixture catalog.</summary>
        internal string ConnectionString => _connectionString;

        /// <inheritdoc />
        public DoltSchemaWriteState Read(bool reopen)
        {
            using var observer = Open(_connectionString);
            var head = Assert.IsType<string>(Scalar(observer, "SELECT DOLT_HASHOF('HEAD')"));
            using var query = observer.CreateCommand();
            query.CommandText = _hasExtra
                ? "SELECT Amount, CAST(ExtraValue AS CHAR), ParentId FROM ProofRows WHERE Id = 'seed'"
                : "SELECT Amount, NULL, ParentId FROM ProofRows WHERE Id = 'seed'";
            using var rows = query.ExecuteReader();
            Assert.True(rows.Read());
            return new DoltSchemaWriteState(
                rows.GetDecimal(0), rows.IsDBNull(1) ? null : rows.GetString(1), rows.GetString(2), head, _writeCount);
        }

        /// <inheritdoc />
        public string? Apply(DoltSchemaWriteCase operation)
        {
            Assert.Equal(_operation, operation);
            var interceptor = new RevisionObserver(operation == DoltSchemaWriteCase.StaleEvidence);
            var options = new DbContextOptionsBuilder()
                .UseInternalServiceProvider(_writerServices)
                .UseMySql(_connectionString, new MySqlServerVersion(new Version(8, 0, 33)))
                .AddInterceptors(interceptor).Options;
            using var writer = MakeWriter(options, operation);
            var row = new ProofRow { Id = "seed", ParentId = "parent-existing", Amount = 19.75m };
            if (operation == DoltSchemaWriteCase.ChangedDefault)
            {
                row.Id = "unexpected-insert";
                writer.Add(row);
            }
            else
            {
                var entry = writer.Attach(row);
                entry.Property(x => x.Amount).IsModified = true;
                if (operation == DoltSchemaWriteCase.MissingStoredField)
                    entry.Property(x => x.ExtraValue).CurrentValue = "needs the missing column";
                if (operation == DoltSchemaWriteCase.LostPrecision)
                    entry.Property(x => x.PrecisionValue).CurrentValue = 3.1257m;
            }

            try
            {
                DoltSchemaWriteGuard.SaveAsync(
                    writer,
                    (acceptChanges, cancellationToken) =>
                    {
                        _writeCount++;
                        return writer.SaveChangesAsync(acceptChanges, cancellationToken);
                    },
                    acceptAllChangesOnSuccess: true,
                    TestContext.Current.CancellationToken).GetAwaiter().GetResult();
                return null;
            }
            catch (DoltIncompatibleSchemaException)
            {
                return DoltIncompatibleSchemaException.ErrorCode;
            }
        }

        /// <summary>Chooses independently modeled older, newer, or unavailable table shapes.</summary>
        private static DbContext MakeWriter(DbContextOptions options, DoltSchemaWriteCase operation) => operation switch
        {
            DoltSchemaWriteCase.OlderApplicationSharedField or DoltSchemaWriteCase.UnmappedGeneratedValue
                => new OlderSchemaContext(options),
            DoltSchemaWriteCase.MissingEvidence => new UnverifiedTableContext(options),
            DoltSchemaWriteCase.SharedFieldWithVerifiedConstraint => new VerifiedCheckContext(options),
            _ => new NewerSchemaContext(options),
        };

        /// <summary>Opens a single nonpooled native connection.</summary>
        private static MySqlConnection Open(string connectionString)
        {
            var connection = new MySqlConnection(connectionString);
            connection.Open();
            return connection;
        }

        /// <summary>Executes one fixture setup statement.</summary>
        private static void Execute(MySqlConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        /// <summary>Reads a single native scalar observation.</summary>
        private static object? Scalar(MySqlConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
    }

    /// <summary>Models the columns referenced by the guarded domain write.</summary>
    private sealed class ProofRow
    {
        public string Id { get; set; } = "";
        public decimal Amount { get; set; }
        public string ParentId { get; set; } = "";
        public decimal? PrecisionValue { get; set; }
        public string? ExtraValue { get; set; }
    }

    /// <summary>Supplies fixed intended model metadata independent of the native fixture DDL.</summary>
    private abstract class SchemaContext(DbContextOptions options, string table, bool extra) : DbContext(options)
    {
        /// <inheritdoc />
        protected override void OnModelCreating(ModelBuilder builder)
        {
            var row = builder.Entity<ProofRow>();
            row.ToTable(table);
            row.HasKey(entity => entity.Id);
            // 2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
            // Independently specify the key equality contract for the older and newer representations.
            row.Property(entity => entity.Id).HasColumnType("varchar(40)").UseCollation("utf8mb4_0900_bin");
            row.Property(entity => entity.Amount).HasColumnType("decimal(8,2)");
            row.Property(entity => entity.ParentId).HasColumnType("varchar(40)");
            row.Property(entity => entity.PrecisionValue).HasColumnType("decimal(10,4)");
            if (extra)
                row.Property(entity => entity.ExtraValue).HasColumnType("varchar(80)").HasDefaultValue("approved");
            else
                row.Ignore(entity => entity.ExtraValue);
        }
    }

    /// <summary>Models an application that does not know the extra column.</summary>
    private sealed class OlderSchemaContext(DbContextOptions options) : SchemaContext(options, "ProofRows", extra: false);

    /// <summary>Models an application that knows the extra column.</summary>
    private sealed class NewerSchemaContext(DbContextOptions options) : SchemaContext(options, "ProofRows", extra: true);

    /// <summary>Uses the modeled check matching the expected native table.</summary>
    private sealed class VerifiedCheckContext(DbContextOptions options) : SchemaContext(options, "ProofRows", extra: true)
    {
        /// <inheritdoc />
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<ProofRow>().ToTable("ProofRows", table =>
                table.HasCheckConstraint("CK_ProofRows_Amount", "Amount < 30"));
        }
    }

    /// <summary>Requests a table for which there is no physical evidence.</summary>
    private sealed class UnverifiedTableContext(DbContextOptions options) : SchemaContext(options, "UnverifiedRows", extra: true);

    /// <summary>Injects a changed final revision observation while using the real Dolt write transaction.</summary>
    private sealed class RevisionObserver(bool changeFinalObservation) : DbCommandInterceptor
    {
        private int _observations;

        /// <inheritdoc />
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (changeFinalObservation && command.CommandText.Contains("DOLT_HASHOF_DB('WORKING')", StringComparison.Ordinal)
                && ++_observations == 2)
            {
                command.CommandText = "SELECT 'changed-branch-revision' AS Value";
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
