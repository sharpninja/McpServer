using System.Collections.Immutable;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Binds frozen catalog accounting to the actual SQLite provider and a retained database file.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-187 ac-ChangedSnapshotRejected;
/// FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FEDERATION-014 and TR-MCP-FED-BACKFILL-001;
/// TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001. This is the source inspection binding.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase3FrozenSourceBindingTests
{
    /// <summary>Reads real base tables and counts within the frozen provider, including an unknown table.</summary>
    /// <param name="sourceChange">The independent deviation in the frozen source fixture.</param>
    [Theory]
    [InlineData("none")]
    [InlineData("unknown-table")]
    [InlineData("unknown-column")]
    [InlineData("unknown-trigger")]
    [InlineData("unexpected-migration")]
    [InlineData("changed-snapshot")]
    public async Task NativeSqliteInventoryBindsExactFrozenSnapshot(string sourceChange)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-source-");
        try
        {
            var path = Path.Combine(directory.FullName, "source.sqlite");
            var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
            await CreateSourceAsync(connectionString, sourceChange, cancellationToken);
            var before = await ReadDigestAsync(path, cancellationToken);
            string? beforeContent = null;
            var options = McpDatabaseProviderFactory.CreateOptions("sqlite", connectionString);
            var contentTables = new[] { (new FederationMigrationTableName("", "TodoItems"),
                ImmutableArray.Create("Title", "TodoId", "WorkspaceId")) };
            if (sourceChange == "changed-snapshot")
            {
                await using (var snapshot = await FederationFrozenMigrationSource.OpenAsync(options, cancellationToken))
                {
                    beforeContent = await snapshot.ReadContentFingerprintAsync(contentTables, cancellationToken);
                    Assert.Equal(beforeContent, await snapshot.ReadContentFingerprintAsync(contentTables, cancellationToken));
                }

                await ChangeOtherProjectAsync(connectionString, cancellationToken);
            }

            var opened = await ReadDigestAsync(path, cancellationToken);
            Assert.Equal(sourceChange == "changed-snapshot", !string.Equals(before, opened, StringComparison.Ordinal));
            await using var frozen = await FederationFrozenMigrationSource.OpenAsync(options, cancellationToken);
            if (beforeContent is not null)
                Assert.NotEqual(beforeContent, await frozen.ReadContentFingerprintAsync(contentTables, cancellationToken));
            var tables = await frozen.ReadTablesAsync(cancellationToken);
            var expected = sourceChange == "unknown-table"
                ? new[] { "TodoItemListItems", "TodoItems", "UnclassifiedSourceRows", "__EFMigrationsHistory" }
                : ["TodoItemListItems", "TodoItems", "__EFMigrationsHistory"];
            Assert.Equal(expected, tables.Select(table => table.Table));

            var policy = new FederationMigrationPolicy(FederationMigrationDisposition.Project, "authored TODO graph");
            var input = new FederationMigrationPlanInput(
                Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"),
                Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb"),
                "project-a",
                McpDatabaseProviderKind.Sqlite,
                "202612080002_FixtureCurrent",
                "fixture-dolt-v1",
                before,
                "fixture-approved-v1",
                [],
                [],
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty.WithComparers(StringComparer.Ordinal)
                    .Add("TodoItemListItems", policy)
                    .Add("TodoItems", policy),
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty.WithComparers(StringComparer.Ordinal),
                [],
                []);

            var projections = ImmutableDictionary<string, FederationMigrationProjection>.Empty.WithComparers(StringComparer.Ordinal)
                .Add("TodoItems", new("test-TodoItems-v1",
                    [new("TodoId", FederationMigrationValueKind.Text), new("Title", FederationMigrationValueKind.Text)], "WorkspaceId"))
                .Add("TodoItemListItems", new("test-TodoItemListItems-v1",
                    [new("ListItemId", FederationMigrationValueKind.Text), new("TodoId", FederationMigrationValueKind.Text)], "WorkspaceId"));
            var catalog = ImmutableDictionary<string, FederationSeedTableRule>.Empty.WithComparers(StringComparer.Ordinal)
                .Add("TodoItems", new(policy, ["Title", "TodoId", "WorkspaceId"], projections["TodoItems"].Columns))
                .Add("TodoItemListItems", new(policy, ["ListItemId", "TodoId", "WorkspaceId"], projections["TodoItemListItems"].Columns))
                .Add("__EFMigrationsHistory", new(new(FederationMigrationDisposition.Excluded, "retained source schema history"),
                    ["MigrationId", "ProductVersion"], []));
            input = input with { ExpectedSourceMigrations = ["202612080001_FixtureBaseline", "202612080002_FixtureCurrent"] };
            Task<FederationMigrationManifest> ReadPlan() => FederationSeedMigrationPlanner.CreatePlanAsync(
                frozen, input, catalog, projections, cancellationToken);

            var expectedError = sourceChange switch
            {
                "changed-snapshot" => "migration_source_changed",
                "unknown-table" => "Unclassified migration table 'UnclassifiedSourceRows'.",
                "unknown-column" => "Unclassified or missing migration columns in 'TodoItems'.",
                "unknown-trigger" => "Unclassified migration writer 'trigger:TodoItems:UnclassifiedWriter'.",
                "unexpected-migration" => "The frozen source migration history does not match the selected schema.",
                _ => null,
            };
            if (expectedError is not null)
            {
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(ReadPlan);
                Assert.Equal(expectedError, refused.Message);
            }
            else
            {
                var plan = await ReadPlan();
                Assert.Equal(expected, plan.Tables.Select(table => table.Table.Name));
                Assert.Equal(before, plan.SourceFingerprint);
                Assert.Equal("202612080002_FixtureCurrent", plan.SourceSchema);
                Assert.Equal(new long[] { 1, 4, 2 }, plan.Tables.Select(table => table.Table.Rows));
                Assert.Equal(new long[] { 1, 2, 0 }, plan.Tables.Select(table => table.Table.ProjectRows));
                Assert.Equal(
                    new[] { "91588EB0C4784CE5818D83C1F1563823FDDF1DDCFD5C8D7285D0EC8262EADAEA", "FC8C2C48F3DAA40CFAD0FE7B7ADE6BE51FF5FD6D505FC8ECFDD8BD781239FC20" },
                    plan.Tables.Where(table => table.Policy.Disposition == FederationMigrationDisposition.Project)
                        .Select(table => table.Table.TypedHash));
                Assert.Equal(McpDatabaseProviderKind.Sqlite, plan.Provider);

                var columns = projections["TodoItems"].Columns;
                var cursor = new FederationMigrationKeyset([columns[0]], [], 1);
                var pagedIds = new List<string>();
                for (var page = 0; page < 3; page++)
                {
                    await foreach (var item in frozen.ReadRowsAsync(new("", "TodoItems"), columns,
                        new("WorkspaceId", "project-a"), cancellationToken, cursor))
                    {
                        pagedIds.Add(Assert.IsType<string>(item[0]));
                        cursor = cursor with { After = [item[0]] };
                    }
                }

                Assert.Equal(new[] { "T1", "T2" }, pagedIds);
            }

            Assert.Equal(opened, await ReadDigestAsync(path, cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Reads the mock-proven typed fixture from SQLite, retaining exact UTC, decimal, UTF-8 and binary values.</summary>
    /// <param name="lossyDecimal">Whether the stored decimal text exceeds the canonical precision.</param>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeSqliteReadsOnlyLosslessTypedValues(bool lossyDecimal)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-typed-source-");
        try
        {
            var path = Path.Combine(directory.FullName, "source.sqlite");
            var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
            await using (var sqlite = new SqliteConnection(connectionString))
            {
                await sqlite.OpenAsync(cancellationToken);
                await using var populate = sqlite.CreateCommand();
                populate.CommandText = """
                    CREATE TABLE FixtureParents (Id TEXT PRIMARY KEY, WorkspaceId TEXT NOT NULL);
                    CREATE TABLE FixtureItems (Id TEXT PRIMARY KEY, ParentId TEXT NOT NULL REFERENCES FixtureParents(Id),
                        Title TEXT NOT NULL, Notes TEXT, Amount TEXT NOT NULL, RecordedAt TEXT NOT NULL,
                        Payload BLOB NOT NULL, WorkspaceId TEXT NOT NULL);
                    INSERT INTO FixtureParents VALUES ('P1', 'Atlas');
                    INSERT INTO FixtureItems VALUES ('T1', 'P1', 'résumé κόσμος', NULL, $amount,
                        '2026-01-02 03:04:05.1234560', X'00FF01', 'Atlas');
                    """;
                populate.Parameters.AddWithValue("$amount", lossyDecimal ? "123.4500000000000000000000000001" : "123.450");
                await populate.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var source = await FederationFrozenMigrationSource.OpenAsync(
                McpDatabaseProviderFactory.CreateOptions("sqlite", connectionString), cancellationToken);
            var scope = new FederationMigrationSourceScope("WorkspaceId", "Atlas");
            var parent = await source.ReadProjectionAsync(new("", "FixtureParents"), "phase3-fixture-parent-v1",
                [new("Id", FederationMigrationValueKind.Text)], scope, cancellationToken);
            Assert.Equal((1L, "8E2C9BCDEF905C4AE84370D94581D9405192AE6E55F8C0D5C10C9E7CC4E0148E"), parent);

            ImmutableArray<FederationMigrationColumn> itemColumns =
            [
                new("Id", FederationMigrationValueKind.Text),
                new("ParentId", FederationMigrationValueKind.Text),
                new("Title", FederationMigrationValueKind.Text),
                new("Notes", FederationMigrationValueKind.Text),
                new("Amount", FederationMigrationValueKind.Decimal),
                new("RecordedAt", FederationMigrationValueKind.UtcInstant),
                new("Payload", FederationMigrationValueKind.Bytes),
            ];
            Task<(long Rows, string Digest)> ReadItem() => source.ReadProjectionAsync(
                new("", "FixtureItems"), "phase3-fixture-item-v1", itemColumns, scope, cancellationToken);

            if (lossyDecimal)
            {
                var exception = await Assert.ThrowsAsync<InvalidOperationException>(ReadItem);
                Assert.Contains("Amount", exception.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal((1L, "707A1543E43780BD78812061108EA7417676A16F60837D1D812FFE7F32D1BEC0"), await ReadItem());
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Plans only complete portable workspace memory graphs and authored internal links.</summary>
    /// <remarks>2026-12-08: FR-MCP-MEMORY-008 and FR-MCP-187 ac-ThreeSourceProviderRoundTrip;
    /// TR-MCP-FEDERATION-014 and TEST-MCP-235. Uses independent source IDs for every exclusion case.</remarks>
    [Fact]
    public async Task NativeSqliteScopesMemoryVersionsAndEdgesByAdmittedParents()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-memory-");
        try
        {
            var path = Path.Combine(directory.FullName, "source.sqlite");
            var provider = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
            await using (var connection = new SqliteConnection(provider))
            {
                await connection.OpenAsync(cancellationToken);
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE Memories (Id TEXT PRIMARY KEY, Scope TEXT NOT NULL, WorkspaceId TEXT COLLATE NOCASE, Text TEXT NOT NULL);
                    CREATE TABLE MemoryVersions (VersionRowId INTEGER PRIMARY KEY, MemoryId TEXT NOT NULL, Content TEXT NOT NULL);
                    CREATE TABLE MemoryEdges (EdgeRowId INTEGER PRIMARY KEY, FromMemoryId TEXT NOT NULL, ToMemoryId TEXT NOT NULL, EdgeType TEXT NOT NULL);
                    INSERT INTO Memories VALUES ('M1','Workspace','Atlas','portable'),
                        ('M2','Workspace','Atlas','linked'), ('M3','Global','Atlas','global'),
                        ('M4','Workspace','ATLAS','other workspace'), ('M5','Workspace','Atlas','fixture-local'),
                        ('M6','Workspace','Atlas','portable current version');
                    INSERT INTO MemoryVersions VALUES (11,'M1','first'), (12,'M1','second'),
                        (21,'M2','linked'), (31,'M3','global'), (41,'M4','other'),
                        (51,'M5','local'), (61,'M6','prior safe value'), (62,'M6','fixture-local');
                    INSERT INTO MemoryEdges VALUES (1,'M1','M2','explicit'), (2,'M1','M2','co-retrieved'),
                        (3,'M1','M3','explicit'), (4,'M2','M4','explicit'), (5,'M5','M2','related'), (6,'M1','M6','related');
                    """;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            var fingerprint = await ReadDigestAsync(path, cancellationToken);
            await using var source = await FederationFrozenMigrationSource.OpenAsync(
                McpDatabaseProviderFactory.CreateOptions("sqlite", provider), cancellationToken);
            var memory = new FederationMigrationProjection("fixtures:memories:1",
                [new("Id", FederationMigrationValueKind.Text), new("Scope", FederationMigrationValueKind.Text),
                    new("Text", FederationMigrationValueKind.Text), new("WorkspaceId", FederationMigrationValueKind.Text)], "WorkspaceId")
                { RowScope = FederationMigrationRowScope.Memory };
            var version = new FederationMigrationProjection("fixtures:versions:1",
                [new("Content", FederationMigrationValueKind.Text), new("MemoryId", FederationMigrationValueKind.Text),
                    new("VersionRowId", FederationMigrationValueKind.Int64)], null)
                { RowScope = FederationMigrationRowScope.MemoryVersion };
            var edge = new FederationMigrationProjection("fixtures:edges:1",
                [new("EdgeRowId", FederationMigrationValueKind.Int64), new("EdgeType", FederationMigrationValueKind.Text),
                    new("FromMemoryId", FederationMigrationValueKind.Text), new("ToMemoryId", FederationMigrationValueKind.Text)], null)
                { RowScope = FederationMigrationRowScope.MemoryEdge };
            var projections = ImmutableDictionary<string, FederationMigrationProjection>.Empty.WithComparers(StringComparer.Ordinal)
                .Add("Memories", memory).Add("MemoryVersions", version).Add("MemoryEdges", edge);
            var policy = new FederationMigrationPolicy(FederationMigrationDisposition.Project, "portable project memory graph");
            var catalog = projections.ToImmutableDictionary(row => row.Key,
                row => new FederationSeedTableRule(policy, [.. row.Value.Columns.Select(column => column.Name)],
                    row.Value.Columns, row.Value), StringComparer.Ordinal);
            var request = new FederationMigrationPlanInput(
                Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"),
                Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb"), "Atlas", McpDatabaseProviderKind.Sqlite,
                "fixture-v1", "fixture-v2", fingerprint, "fixture-portability-v1", [], [],
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty, [], []);

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationSeedMigrationPlanner.CreatePlanAsync(source, request, catalog, projections, cancellationToken));
            Assert.Equal("A server memory portability policy is required.", failure.Message);
            var plan = await FederationSeedMigrationPlanner.CreatePlanAsync(source,
                request with { IsPortableMemoryValue = static (_, value) => !string.Equals(value, "fixture-local", StringComparison.Ordinal) },
                catalog, projections, cancellationToken);

            var observed = plan.Tables.ToDictionary(row => row.Table.Name, row => row.Table, StringComparer.Ordinal);
            Assert.Equal((6L, 2L), (observed["Memories"].Rows, observed["Memories"].ProjectRows));
            Assert.Equal((8L, 3L), (observed["MemoryVersions"].Rows, observed["MemoryVersions"].ProjectRows));
            Assert.Equal((6L, 1L), (observed["MemoryEdges"].Rows, observed["MemoryEdges"].ProjectRows));
            Assert.Equal(Digest(memory.SchemaIdentity,
                [new object?[] { "M1", "Workspace", "portable", "Atlas" }, ["M2", "Workspace", "linked", "Atlas"]]),
                observed["Memories"].TypedHash);
            Assert.Equal(Digest(version.SchemaIdentity,
                [new object?[] { "first", "M1", 11L }, ["second", "M1", 12L], ["linked", "M2", 21L]]),
                observed["MemoryVersions"].TypedHash);
            Assert.Equal(Digest(edge.SchemaIdentity, [new object?[] { 1L, "explicit", "M1", "M2" }]), observed["MemoryEdges"].TypedHash);
            Assert.Equal(fingerprint, await ReadDigestAsync(path, cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        static string Digest(string schema, object?[][] rows) =>
            FederationMigrationRowDigest.HashTable(rows.Select(row => FederationMigrationRowDigest.HashRow(schema, row)));
    }

    private static async Task CreateSourceAsync(
        string connectionString, string sourceChange, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE TodoItems (TodoId TEXT PRIMARY KEY, Title TEXT NOT NULL, WorkspaceId TEXT NOT NULL COLLATE NOCASE);
            CREATE TABLE TodoItemListItems (ListItemId TEXT PRIMARY KEY, TodoId TEXT NOT NULL REFERENCES TodoItems(TodoId), WorkspaceId TEXT NOT NULL);
            INSERT INTO TodoItems VALUES ('T1', 'first', 'project-a'), ('T2', 'second', 'project-a'),
                ('T3', 'same case-insensitive key', 'PROJECT-A'), ('T4', 'another project', 'project-b');
            INSERT INTO TodoItemListItems VALUES ('L1', 'T1', 'project-a');
            CREATE TABLE __EFMigrationsHistory (MigrationId TEXT PRIMARY KEY, ProductVersion TEXT NOT NULL);
            INSERT INTO __EFMigrationsHistory VALUES ('202612080002_FixtureCurrent', '10.0.0'),
                ('202612080001_FixtureBaseline', '10.0.0');
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
        var changedDefinition = sourceChange switch
        {
            "unexpected-migration" => "UPDATE __EFMigrationsHistory SET MigrationId = '202612080001_Unowned' WHERE MigrationId = '202612080001_FixtureBaseline'",
            "unknown-table" => "CREATE TABLE UnclassifiedSourceRows (Id TEXT PRIMARY KEY)",
            "unknown-column" => "ALTER TABLE TodoItems ADD COLUMN UnclassifiedValue TEXT",
            "unknown-trigger" => """
                CREATE TRIGGER UnclassifiedWriter AFTER INSERT ON TodoItems
                BEGIN
                    SELECT new.TodoId;
                END
                """,
            _ => null,
        };
        if (changedDefinition is not null)
        {
            command.CommandText = changedDefinition;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task ChangeOtherProjectAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE TodoItems SET Title = 'changed outside scope' WHERE TodoId = 'T4'";
        Assert.Equal(1, await command.ExecuteNonQueryAsync(cancellationToken));
    }

    private static async Task<string> ReadDigestAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}
