using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MySqlConnector;
using Npgsql;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase3;
using QBrainAi.Support.Mcp.Tests.Storage;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Verifies frozen snapshot identity and exact project scope on both original client/server engines.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-ThreeSourceProviderRoundTrip;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. Each case owns a uniquely named disposable database.</remarks>
[Trait("Category", "Integration")]
// 2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, ac-FailedVerifyCannotCutover; TEST-MCP-235.
// Shared fixture catalog creation and deletion must not interrupt another case's metadata reads.
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class Phase3FrozenServerSourceTests
{
    /// <summary>Checks native PostgreSQL repeatable reads and rejects changed content outside the selected project.</summary>
    [Fact]
    public Task PostgreSqlRejectsChangedFrozenSnapshot() =>
        WithPostgreSqlFixtureAsync(VerifySourceAsync, TestContext.Current.CancellationToken);

    /// <summary>Copies the fully migrated PostgreSQL source and reads rich typed values at C0.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [Fact]
    public Task PostgreSqlSeedsTheActualDoltProject() =>
        WithPostgreSqlFixtureAsync(VerifyDoltSeedAsync, TestContext.Current.CancellationToken);

    /// <summary>Verifies exact decimal scale and raw binary through the physical migration boundaries.</summary>
    /// <param name="provider">The original fixture database engine.</param>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [Theory]
    [InlineData("sqlite")]
    [InlineData("postgresql")]
    [InlineData("sqlserver")]
    public async Task NativeFixturePreservesExactDecimalAndBinary(string provider)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        if (provider == "postgresql")
        {
            await WithPostgreSqlFixtureAsync(VerifyTypedFixtureAsync, cancellationToken);
            return;
        }

        if (provider == "sqlserver")
        {
            await WithSqlServerFixtureAsync(VerifyTypedFixtureAsync, cancellationToken);
            return;
        }

        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-typed-");
        try
        {
            var sqlite = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory.FullName, "source.db"), Pooling = false,
            };
            await VerifyTypedFixtureAsync(McpDatabaseProviderFactory.CreateOptions("sqlite", sqlite.ConnectionString),
                () => new SqliteConnection(sqlite.ConnectionString), static _ => Task.CompletedTask, cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Provides a disposable database on the real PostgreSQL fixture.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-ChangedSnapshotRejected; TEST-MCP-235.</remarks>
    private static async Task WithPostgreSqlFixtureAsync(
        Func<McpDatabaseProviderOptions, Func<DbConnection>, Func<bool, Task>, CancellationToken, Task> verify,
        CancellationToken cancellationToken)
    {
        using var fixture = new EphemeralPostgresFixture();
        var database = "qbrain_phase3_" + Guid.NewGuid().ToString("N");
        var admin = new NpgsqlConnectionStringBuilder(fixture.ServerConnectionString)
        {
            Database = "postgres", Pooling = false,
        };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await ExecuteAsync(connection, "CREATE DATABASE " + database, cancellationToken);
        try
        {
            var target = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = database };
            await verify(McpDatabaseProviderFactory.CreateOptions("postgresql", target.ConnectionString),
                () => new NpgsqlConnection(target.ConnectionString), static _ => Task.CompletedTask, cancellationToken);
        }
        finally
        {
            await ExecuteAsync(connection, "DROP DATABASE " + database, CancellationToken.None);
        }
    }

    /// <summary>Checks a real SQL Server read-only catalog and rejects a replaced snapshot.</summary>
    [Fact]
    public Task SqlServerRejectsChangedFrozenSnapshot() =>
        WithSqlServerFixtureAsync(async (options, open, freeze, token) =>
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationFrozenMigrationSource.OpenAsync(options, token));
            Assert.Equal("SQL Server migration requires a read-only frozen source database.", refused.Message);
            await VerifySourceAsync(options, open, freeze, token);
        }, TestContext.Current.CancellationToken);

    /// <summary>Copies the fully migrated SQL Server source and reads rich typed values at C0.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [Fact]
    public Task SqlServerSeedsTheActualDoltProject() =>
        WithSqlServerFixtureAsync(VerifyDoltSeedAsync, TestContext.Current.CancellationToken);

    /// <summary>Provides a disposable database on the real SQL Server fixture.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-ChangedSnapshotRejected; TEST-MCP-235.</remarks>
    internal static async Task WithSqlServerFixtureAsync(
        Func<McpDatabaseProviderOptions, Func<DbConnection>, Func<bool, Task>, CancellationToken, Task> verify,
        CancellationToken cancellationToken)
    {
        var database = "qbrain_phase3_" + Guid.NewGuid().ToString("N");
        var admin = new SqlConnectionStringBuilder(SqlServerTestConnection.Server)
        {
            InitialCatalog = "master", Pooling = false,
        };
        await using var connection = new SqlConnection(admin.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await ExecuteAsync(connection, "CREATE DATABASE " + database, cancellationToken);
        try
        {
            // LocalDB can close an idle database between the fixture's state changes.
            await ExecuteAsync(connection, $"ALTER DATABASE {database} SET AUTO_CLOSE OFF", cancellationToken);
            var target = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database };
            var options = McpDatabaseProviderFactory.CreateOptions("sqlserver", target.ConnectionString);
            await verify(options, () => new SqlConnection(target.ConnectionString),
                readOnly => SetFixtureReadOnlyAsync(connection, database, readOnly, cancellationToken),
                cancellationToken);
        }
        finally
        {
            await ExecuteAsync(connection, "DROP DATABASE " + database, CancellationToken.None);
        }
    }

    /// <summary>Runs the approved typed fixture through the native source reader and Dolt batch transaction.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// The fixture tables belong to the test and do not extend the authored project catalog.</remarks>
    private static async Task VerifyTypedFixtureAsync(McpDatabaseProviderOptions options, Func<DbConnection> openWritable,
        Func<bool, Task> freeze, CancellationToken cancellationToken)
    {
        var (provider, schema, textType, decimalType, timeType, binaryType) = options.ProviderKind switch
        {
            McpDatabaseProviderKind.Sqlite => ("sqlite", "", "text", "text", "text", "blob"),
            McpDatabaseProviderKind.PostgreSql => ("postgresql", "public", "varchar(64)", "numeric(10,3)", "timestamptz(6)", "bytea"),
            McpDatabaseProviderKind.SqlServer => ("sqlserver", "dbo", "nvarchar(64)", "decimal(10,3)", "datetimeoffset(6)", "varbinary(16)"),
            _ => throw new ArgumentOutOfRangeException(nameof(options)),
        };

        var instant = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234560);
        await using (var original = openWritable())
        {
            await original.OpenAsync(cancellationToken);
            await ExecuteAsync(original, $"""
                CREATE TABLE "FixtureParents" ("Id" {textType} NOT NULL PRIMARY KEY);
                CREATE TABLE "FixtureItems" ("Id" {textType} NOT NULL PRIMARY KEY,
                    "ParentId" {textType} NOT NULL REFERENCES "FixtureParents" ("Id"), "Title" {textType} NOT NULL,
                    "OptionalNotes" {textType} NULL, "Amount" {decimalType} NOT NULL,
                    "RecordedAt" {timeType} NOT NULL, "Payload" {binaryType} NOT NULL);
                INSERT INTO "FixtureParents" ("Id") VALUES ('P1');
                """, cancellationToken);
            await using var insert = original.CreateCommand();
            insert.CommandText = """
                INSERT INTO "FixtureItems" ("Id", "ParentId", "Title", "OptionalNotes", "Amount", "RecordedAt", "Payload")
                VALUES ('T1', 'P1', @title, NULL, @amount, @instant, @payload)
                """;
            AddParameter("@title", "résumé κόσμος");
            AddParameter("@amount", provider == "sqlite" ? "123.450" : 123.450m);
            AddParameter("@instant", provider == "sqlite" ? instant.ToString("O", CultureInfo.InvariantCulture) : instant);
            AddParameter("@payload", new byte[] { 0, 255, 1 });
            Assert.Equal(1, await insert.ExecuteNonQueryAsync(cancellationToken));

            void AddParameter(string name, object value)
            {
                var parameter = insert.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value;
                insert.Parameters.Add(parameter);
            }
        }

        await freeze(true);
        await using var source = await FederationFrozenMigrationSource.OpenAsync(options, cancellationToken);
        using var dolt = new DoltNativeMigrationProbe();
        await using var target = new MySqlConnection(dolt.ConnectionString);
        await target.OpenAsync(cancellationToken);
        await ExecuteAsync(target, """
            CREATE TABLE FixtureParents (Id VARCHAR(64) PRIMARY KEY);
            """, cancellationToken);
        await ExecuteAsync(target, """
            CREATE TABLE FixtureItems (Id VARCHAR(64) PRIMARY KEY, ParentId VARCHAR(64) NOT NULL,
                Title VARCHAR(64) NOT NULL, OptionalNotes VARCHAR(64) NULL, Amount DECIMAL(10,3) NOT NULL,
                RecordedAt VARCHAR(33) NOT NULL, Payload LONGBLOB NOT NULL,
                FOREIGN KEY (ParentId) REFERENCES FixtureParents (Id));
            """, cancellationToken);

        var manifest = new FederationMigrationManifest(Guid.NewGuid(), Guid.NewGuid(), "Atlas", source.Provider,
            "fixture-v1", "fixture-v1", "S0", "fixture-v1", new string('A', 64),
            [], ImmutableSortedDictionary<string, FederationMigrationPolicy>.Empty, [], []);
        var store = new FederationSeedBatchStore(target, manifest);
        await store.ReserveAsync(cancellationToken);
        var parent = new FederationMigrationProjection("phase3-fixture-parent-v1",
            [new("Id", FederationMigrationValueKind.Text)], null);
        var item = new FederationMigrationProjection("phase3-fixture-item-v1",
            [
                new("Id", FederationMigrationValueKind.Text), new("ParentId", FederationMigrationValueKind.Text),
                new("Title", FederationMigrationValueKind.Text), new("OptionalNotes", FederationMigrationValueKind.Text),
                new("Amount", FederationMigrationValueKind.Decimal), new("RecordedAt", FederationMigrationValueKind.UtcInstant),
                new("Payload", FederationMigrationValueKind.Bytes),
            ], null);
        var sourceInventory = new[]
        {
            await CopyFixtureRowAsync("FixtureParents", parent),
            await CopyFixtureRowAsync("FixtureItems", item),
        };
        await ExecuteAsync(target, "CALL DOLT_ADD('FixtureParents', 'FixtureItems')", cancellationToken);
        await using var readback = target.CreateCommand();
        readback.CommandText = "CALL DOLT_COMMIT('-m', 'Typed seed fixture', '--author', 'QBrain Seed <seed@localhost>')";
        var head = Assert.IsType<string>(await readback.ExecuteScalarAsync(cancellationToken));
        Assert.Matches("^[0-9a-v]{32}$", head);
        readback.Parameters.AddWithValue("@head", head);
        readback.CommandText = "SELECT Id FROM FixtureParents AS OF @head";
        var parentId = Assert.IsType<string>(await readback.ExecuteScalarAsync(cancellationToken));
        readback.CommandText = "SELECT COUNT(*) FROM FixtureParents AS OF @head";
        var parentCount = Convert.ToInt32(await readback.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        readback.CommandText = """
            SELECT Id, ParentId, Title, OptionalNotes, Amount, RecordedAt, Payload
            FROM FixtureItems AS OF @head
            """;
        await using var reader = await readback.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        var id = reader.GetString(0);
        var foreignKey = reader.GetString(1);
        var title = reader.GetString(2);
        var notes = reader.IsDBNull(3) ? null : reader.GetString(3);
        var amount = reader.GetDecimal(4);
        var recordedAt = DateTimeOffset.ParseExact(reader.GetString(5), "O", CultureInfo.InvariantCulture);
        var payload = reader.GetFieldValue<byte[]>(6);
        Assert.False(await reader.ReadAsync(cancellationToken));
        Assert.Equal(parentId, foreignKey);
        var targetInventory = new SeedTableDigest[]
        {
            new("FixtureParents", parentCount, FederationMigrationRowDigest.HashRow(parent.SchemaIdentity, [parentId])),
            new("FixtureItems", 1, FederationMigrationRowDigest.HashRow(item.SchemaIdentity,
                [id, foreignKey, title, notes, amount, recordedAt, payload])),
        };
        ThreeProviderSeedContract.AssertRoundTrip(provider,
            new(provider, 1, id, foreignKey, title, notes, amount, recordedAt, payload, sourceInventory, targetInventory));

        async Task<SeedTableDigest> CopyFixtureRowAsync(string name, FederationMigrationProjection projection)
        {
            var rows = new List<object?[]>();
            await foreach (var row in source.ReadRowsAsync(new(schema, name), projection.Columns, null, cancellationToken))
                rows.Add(row);

            var fields = Assert.Single(rows);
            var key = FederationMigrationRowDigest.HashRow("fixture-key", [fields[0]]);
            Assert.True(await store.ApplyAsync(new FederationSeedBatch(name, projection, key, key, [fields]), cancellationToken));
            return new(name, rows.Count, FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, fields));
        }
    }

    /// <summary>Uses the provider migration chain, then verifies the committed Dolt rows independently.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-SourceRetainedAfterCutover;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235. The original database stays frozen through copy and verification.</remarks>
    private static async Task VerifyDoltSeedAsync(McpDatabaseProviderOptions options, Func<DbConnection> openWritable,
        Func<bool, Task> setReadOnly, CancellationToken cancellationToken)
    {
        using var dolt = new DoltNativeMigrationProbe();
        const string workspace = "/phase3-native-server-round-trip";
        const string title = "Migration 東京 Nébuleuse";
        const string memoryId = "MEMORY-ROUTE-001";
        var instant = new DateTimeOffset(2026, 9, 12, 15, 32, 48, TimeSpan.Zero).AddTicks(6543210);
        var workspaceId = WorkspaceIdentity.GetStorageKey(workspace);
        var sourceBuilder = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(sourceBuilder, options);
        var migrationHead = await Phase3SeedPlanningServiceTests.CreateSourceAsync(sourceBuilder.Options, workspace,
            "TODO-7", title, cancellationToken);
        await using (var sourceDb = new McpDbContext(sourceBuilder.Options))
        {
            // Insert the original provider's physical shape. The optional Tags column is jsonb in the PostgreSQL legacy schema.
            await sourceDb.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Memories" ("Id", "Category", "Scope", "WorkspaceId", "Text", "Version",
                    "Confidence", "CreatedAtUtc", "UpdatedAtUtc", "Tags")
                VALUES ({memoryId}, 'FACT', 'Workspace', {workspaceId}, {title}, 1, 0.625, {instant}, {instant}, '["fixture"]')
                """, cancellationToken);
            sourceDb.MemoryVersions.Add(new MemoryVersionEntity
            {
                MemoryId = memoryId, VersionNumber = 1, Content = title, CreatedAtUtc = instant,
            });
            await sourceDb.SaveChangesAsync(cancellationToken);
        }

        await setReadOnly(true);
        var projectId = Guid.NewGuid();
        var route = new FederationProjectRoute(projectId, "LG", "fixture-owner", workspace, "phase2", "main", dolt.ConnectionString);
        var fingerprint = await ReadSourceFingerprintAsync(options, route, sourceBuilder.Options, cancellationToken);
        var input = new FederationMigrationPlanInput(Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"),
            projectId, workspaceId, options.ProviderKind, "", route.SchemaVersion, fingerprint, "native-server-v1", [], [],
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
            [new("LG", "EXEC-TODO", "TODO-7", "EXEC-TODO-LG-007", "native-review")], [])
        {
            SourceOriginNodeId = "LG",
            IsPortableMemoryValue = static (_, _) => true,
        };
        var plan = await FederationSeedPlanningService.PlanAsync(options, route, input, [], cancellationToken);
        Assert.Equal(migrationHead, plan.SourceSchema);
        var copied = await FederationSeedPlanningService.WithVerifiedProjectAsync(options, route, input, [],
            plan.ManifestHash, (manifest, reader, token) => FederationSeedExecutor.CopyAsync(route, manifest, reader, false, token),
            cancellationToken);
        Assert.Equal(("copied", 4L, 4L), (copied.State, copied.AppliedBatches, copied.Rows));
        var verified = await FederationSeedPlanningService.WithVerifiedProjectAsync(options, route, input, [],
            plan.ManifestHash, (manifest, reader, token) => FederationSeedExecutor.VerifyAsync(route, manifest, reader, token),
            cancellationToken);
        Assert.Equal("verified", verified.State);
        Assert.Equal(24, verified.Tables.Length);
        Assert.Equal(4, verified.Rows);
        Assert.Matches("^[0-9a-v]{32}$", verified.TargetHead!);
        Assert.Equal(fingerprint, await ReadSourceFingerprintAsync(options, route, sourceBuilder.Options, cancellationToken));

        await using var target = new MySqlConnection(dolt.ConnectionString);
        await target.OpenAsync(cancellationToken);
        await using var query = target.CreateCommand();
        query.Parameters.AddWithValue("@head", verified.TargetHead);
        query.CommandText = "SELECT Id, Title, Note, CAST(Done AS SIGNED) FROM TodoItems AS OF @head";
        await using (var row = await query.ExecuteReaderAsync(cancellationToken))
        {
            Assert.True(await row.ReadAsync(cancellationToken));
            Assert.Equal("EXEC-TODO-LG-007", row.GetString(0));
            Assert.Equal(title, row.GetString(1));
            Assert.True(await row.IsDBNullAsync(2, cancellationToken));
            Assert.Equal(0L, row.GetInt64(3));
            Assert.False(await row.ReadAsync(cancellationToken));
        }

        query.CommandText = "SELECT Text, Confidence, CreatedAtUtc, WorkspaceId, Tags FROM Memories AS OF @head";
        await using (var row = await query.ExecuteReaderAsync(cancellationToken))
        {
            Assert.True(await row.ReadAsync(cancellationToken));
            Assert.Equal(title, row.GetString(0));
            Assert.Equal(0.625, row.GetDouble(1));
            Assert.Equal(instant, DateTimeOffset.ParseExact(row.GetString(2), "O", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(projectId.ToString("D"), row.GetString(3));
            Assert.Equal("""["fixture"]""", row.GetString(4));
            Assert.False(await row.ReadAsync(cancellationToken));
        }

        query.CommandText = "SELECT MemoryId FROM MemoryVersions AS OF @head";
        Assert.Equal(memoryId, await query.ExecuteScalarAsync(cancellationToken));
        await using var original = openWritable();
        await original.OpenAsync(cancellationToken);
        await using var originalQuery = original.CreateCommand();
        originalQuery.CommandText = """SELECT "Id" FROM "TodoItems" """;
        Assert.Equal("TODO-7", await originalQuery.ExecuteScalarAsync(cancellationToken));
    }

    /// <summary>Captures the approved physical source fingerprint before running the seed.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task<string> ReadSourceFingerprintAsync(McpDatabaseProviderOptions options, FederationProjectRoute route,
        DbContextOptions<McpDbContext> sourceOptions, CancellationToken cancellationToken)
    {
        await using var sourceModel = new McpDbContext(sourceOptions);
        var targetOptions = new DbContextOptionsBuilder<McpDbContext>();
        var workspace = new WorkspaceContext();
        workspace.BindProject(route);
        route.ConfigureDatabase(targetOptions);
        await using var targetModel = new McpDbContext(targetOptions.Options, workspace);
        var catalog = FederationSeedModelCatalog.Create(sourceModel.GetService<IDesignTimeModel>().Model.GetRelationalModel(),
            targetModel.GetService<IDesignTimeModel>().Model.GetRelationalModel(), options.ProviderKind);
        await using var snapshot = await FederationFrozenMigrationSource.OpenAsync(options, cancellationToken);
        var tables = await snapshot.ReadTablesAsync(cancellationToken);
        return await snapshot.ReadContentFingerprintAsync(tables.Select(table => (table, catalog[table.QualifiedName].PhysicalColumns)),
            cancellationToken);
    }

    private static async Task VerifySourceAsync(
        McpDatabaseProviderOptions options, Func<DbConnection> openWritable, Func<bool, Task> setReadOnly,
        CancellationToken cancellationToken)
    {
        await using (var writable = openWritable())
        {
            await writable.OpenAsync(cancellationToken);
            await ExecuteAsync(writable, """
                CREATE TABLE "TodoItems" ("Id" varchar(48) PRIMARY KEY, "Title" varchar(128) NOT NULL, "WorkspaceId" varchar(48) NOT NULL);
                INSERT INTO "TodoItems" ("Id", "Title", "WorkspaceId") VALUES
                    ('T1', 'admitted row', 'Atlas'), ('T2', 'retained control row', 'Other');
                """, cancellationToken);
        }

        await setReadOnly(true);
        var table = new FederationMigrationTableName(
            options.ProviderKind == McpDatabaseProviderKind.PostgreSql ? "public" : "dbo", "TodoItems");
        ImmutableArray<string> physicalColumns = ["Id", "Title", "WorkspaceId"];
        var projection = new FederationMigrationProjection("test-server-source-v1",
            [new("Id", FederationMigrationValueKind.Text), new("Title", FederationMigrationValueKind.Text)], "WorkspaceId");
        var policy = new FederationMigrationPolicy(FederationMigrationDisposition.Project, "authored source fixture");
        var catalog = ImmutableDictionary<string, FederationSeedTableRule>.Empty.WithComparers(StringComparer.Ordinal)
            .Add(table.QualifiedName, new(policy, physicalColumns, projection.Columns, projection));
        var projections = ImmutableDictionary<string, FederationMigrationProjection>.Empty.WithComparers(StringComparer.Ordinal)
            .Add(table.QualifiedName, projection);
        FederationMigrationPlanInput input;
        await using (var frozen = await FederationFrozenMigrationSource.OpenAsync(options, cancellationToken))
        {
            var cursor = new FederationMigrationKeyset(projection.Columns, [], 1);
            var pages = new List<string>();
            for (var page = 0; page < 3; page++)
            {
                await foreach (var row in frozen.ReadRowsAsync(table, projection.Columns, null, cancellationToken, cursor))
                {
                    pages.Add(Assert.IsType<string>(row[0]));
                    cursor = cursor with { After = [.. row] };
                }
            }

            Assert.Equal(new[] { "T1", "T2" }, pages);
            var workspaceCursor = new FederationMigrationKeyset([projection.Columns[0]], [], 1);
            var captured = new List<string>();
            await foreach (var row in frozen.ReadRowsAsync(table, projection.Columns,
                new FederationMigrationSourceScope("WorkspaceId", "Atlas"), cancellationToken, workspaceCursor))
                captured.Add(Assert.IsType<string>(row[0]));
            Assert.Equal("T1", Assert.Single(captured));
            var digest = await frozen.ReadContentFingerprintAsync([(table, physicalColumns)], cancellationToken);
            input = new(Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"),
                Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb"), "Atlas", options.ProviderKind,
                "fixture-v1", "fixture-dolt-v1", digest, "fixture-v1", [], [],
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty, [], []);
            var plan = await FederationSeedMigrationPlanner.CreatePlanAsync(frozen, input, catalog, projections, cancellationToken);
            Assert.Equal(digest, plan.SourceFingerprint);
            var observed = Assert.Single(plan.Tables).Table;
            Assert.Equal((2L, 1L), (observed.Rows, observed.ProjectRows));
            Assert.Equal(FederationMigrationRowDigest.HashTable(
                [FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, ["T1", "admitted row"])]), observed.TypedHash);
        }

        await setReadOnly(false);
        await using (var writable = openWritable())
        {
            await writable.OpenAsync(cancellationToken);
            await ExecuteAsync(writable, """
                UPDATE "TodoItems" SET "Title" = 'changed out of scope' WHERE "Id" = 'T2'
                """, cancellationToken);
        }

        await setReadOnly(true);
        await using var replacement = await FederationFrozenMigrationSource.OpenAsync(options, cancellationToken);
        var changed = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FederationSeedMigrationPlanner.CreatePlanAsync(replacement, input, catalog, projections, cancellationToken));
        Assert.Equal("migration_source_changed", changed.Message);
    }

    /// <summary>Applies and independently confirms the engine state of this fixture's disposable catalog.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task SetFixtureReadOnlyAsync(
        SqlConnection connection, string database, bool readOnly, CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection,
            $"ALTER DATABASE {database} SET {(readOnly ? "READ_ONLY" : "READ_WRITE")}", cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT is_read_only FROM sys.databases WHERE name = @database";
        command.Parameters.AddWithValue("@database", database);
        Assert.Equal(readOnly, Assert.IsType<bool>(await command.ExecuteScalarAsync(cancellationToken)));
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
