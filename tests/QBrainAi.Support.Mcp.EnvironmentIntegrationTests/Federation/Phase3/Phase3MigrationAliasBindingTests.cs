using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Exercises reviewed legacy alias resolution and durability in the real control store.</summary>
/// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences and ac-DifferentIdsSameTodoDetected;
/// TR-MCP-FEDERATION-009; TEST-MCP-230. The source and target fixtures remain disposable.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase3MigrationAliasBindingTests
{
    private const string Family = "EXEC-TODO";
    private const string Legacy = "TODO-7";
    private const string LabCanonical = "EXEC-TODO-LA-007";
    private const string LegionCanonical = "EXEC-TODO-LG-007";

    /// <summary>Checks exact origin mapping, idempotent durable writes and rejection of a conflicting batch.</summary>
    [Fact]
    public async Task ReviewedAliasesArePermanentAndCutoverConflictWritesNoPartialBatch()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("qbrain-phase3-alias-control-");
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(folder.FullName, "control.db"),
                Pooling = false,
            }.ConnectionString;
            var manifest = CreatePlan([
                new("LAB", Family, Legacy, LabCanonical, "review-1"),
                new("LAB", Family, "TODO-007", LabCanonical, "review-1"),
                new("LEGION", Family, Legacy, LegionCanonical, "review-1"),
            ]);
            var map = new FederationMigrationIdentityMap(manifest);
            Assert.Equal(LabCanonical, map.Resolve("LAB", Family, Legacy));
            Assert.Equal(LegionCanonical, map.Resolve("LEGION", Family, Legacy));
            Assert.Equal(LabCanonical, map.Resolve("LAB", Family, "TODO-007"));
            Assert.Equal("todo-7", map.Resolve("LAB", Family, "todo-7"));
            Assert.Equal(Legacy, map.Resolve("another-node", Family, Legacy));

            await using (var provider = OpenProvider(connectionString))
            {
                await using var scope = provider.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<McpDbContext>();
                await context.Database.EnsureCreatedAsync(cancellationToken);

                var store = provider.GetRequiredService<FederationIdentityStore>();
                await store.PersistMigrationAliasesAsync(manifest, cancellationToken);
                await store.PersistMigrationAliasesAsync(manifest, cancellationToken);
            }

            await using var restarted = OpenProvider(connectionString);
            var reloaded = restarted.GetRequiredService<FederationIdentityStore>();
            Assert.Equal(LabCanonical, await reloaded.ResolveAliasAsync(manifest.ProjectId, Family, Legacy, "LAB", cancellationToken));
            Assert.Equal(LegionCanonical, await reloaded.ResolveAliasAsync(manifest.ProjectId, Family, Legacy, "LEGION", cancellationToken));
            Assert.Equal(LabCanonical, await reloaded.ResolveAliasAsync(manifest.ProjectId, Family, "TODO-007", "LAB", cancellationToken));
            Assert.Equal("ambiguous_legacy_id", (await Assert.ThrowsAsync<InvalidOperationException>(
                () => reloaded.ResolveAliasAsync(manifest.ProjectId, Family, Legacy, cancellationToken: cancellationToken))).Message);

            var conflictedPlan = CreatePlan([
                new("EARLIER-SORTED", Family, "TODO-99", "EXEC-TODO-LA-099", "review-2"),
                new("LAB", Family, Legacy, LegionCanonical, "review-2"),
            ]);
            Assert.Equal("legacy_alias_conflict", (await Assert.ThrowsAsync<InvalidOperationException>(
                () => reloaded.PersistMigrationAliasesAsync(conflictedPlan, cancellationToken))).Message);
            Assert.Null(await reloaded.ResolveAliasAsync(manifest.ProjectId, Family, "TODO-99", "EARLIER-SORTED", cancellationToken));
            Assert.Equal(LabCanonical, await reloaded.ResolveAliasAsync(manifest.ProjectId, Family, Legacy, "LAB", cancellationToken));

            await using var observer = restarted.CreateAsyncScope();
            var database = observer.ServiceProvider.GetRequiredService<McpDbContext>();
            Assert.Equal(3, await database.DataAuditLogs.IgnoreQueryFilters()
                .CountAsync(row => row.SourceType == "FederationIdAlias", cancellationToken));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Plans an exact duplicate candidate from two native read-only TODO graphs with reviewed dependency aliases.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    [Fact]
    public async Task NativeLegacyTodoGraphsProduceOnePendingDuplicateAfterDependencyMapping()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("qbrain-phase3-duplicate-source-");
        try
        {
            ImmutableArray<FederationMigrationAlias> aliases =
            [
                new("LAB", Family, "dep-A", "DEP-CANONICAL", "dependency-review"),
                new("LEGION", Family, "dep-Z", "DEP-CANONICAL", "dependency-review"),
            ];
            await ReadFactsAsync(folder.FullName, "LAB", "TODO-7", " Fix  login ", "dep-A", aliases, cancellationToken);
            var legion = await ReadFactsAsync(folder.FullName, "LEGION", "TODO-91", "fix login", "dep-Z", aliases, cancellationToken);

            var path = Path.Combine(folder.FullName, "LAB.sqlite");
            var original = await File.ReadAllBytesAsync(path, cancellationToken);
            var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original));
            var settings = McpDatabaseProviderFactory.CreateOptions("sqlite",
                new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString);
            var baseline = CreatePlan(aliases);
            var input = new FederationMigrationPlanInput(
                baseline.MigrationId, baseline.ProjectId, "Atlas", baseline.Provider, baseline.SourceSchema,
                baseline.TargetSchema, fingerprint, baseline.TransformationRevision,
                [], [], ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                baseline.Writers.ToImmutableDictionary(StringComparer.Ordinal), aliases, legion)
            {
                SourceOriginNodeId = "LAB",
            };
            var projections = ImmutableDictionary<string, FederationMigrationProjection>.Empty
                .Add("TodoItems", new("todo-v1", [new("Id", FederationMigrationValueKind.Text),
                    new("Title", FederationMigrationValueKind.Text)], "WorkspaceId"))
                .Add("TodoItemListItems", new("list-v1", [new("TodoId", FederationMigrationValueKind.Text),
                    new("ListType", FederationMigrationValueKind.Text), new("Ordinal", FederationMigrationValueKind.Int32),
                    new("Value", FederationMigrationValueKind.Text)], "WorkspaceId"));
            var policy = new FederationMigrationPolicy(FederationMigrationDisposition.Project, "authored graph");
            var catalog = ImmutableDictionary<string, FederationSeedTableRule>.Empty
                .Add("TodoItems", new(policy, ["Id", "Title", "WorkspaceId"], projections["TodoItems"].Columns))
                .Add("TodoItemListItems", new(policy,
                    ["ListType", "Ordinal", "TodoId", "Value", "WorkspaceId"], projections["TodoItemListItems"].Columns));

            await using var source = await FederationFrozenMigrationSource.OpenAsync(settings, cancellationToken);
            var plan = await FederationSeedMigrationPlanner.CreatePlanAsync(source, input, catalog, projections, cancellationToken);
            Assert.Equal("LAB", plan.SourceOriginNodeId);
            Assert.Equal("seed", plan.Mode);
            Assert.Equal(original, await File.ReadAllBytesAsync(path, cancellationToken));
            var candidate = Assert.Single(plan.Duplicates);
            Assert.Equal(("LAB", "TODO-7", "LEGION", "TODO-91"),
                (candidate.FirstOriginNodeId, candidate.FirstId, candidate.SecondOriginNodeId, candidate.SecondId));
            Assert.Equal(2, plan.Aliases.Length);
            Assert.DoesNotContain(plan.Aliases, alias => alias.LegacyId.StartsWith("TODO-", StringComparison.Ordinal));
            Assert.Matches("^[0-9A-F]{64}$", candidate.EvidenceHash);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task<ImmutableArray<FederationMigrationTodo>> ReadFactsAsync(
        string folder, string origin, string id, string title, string dependency, ImmutableArray<FederationMigrationAlias> aliases,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, origin + ".sqlite");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
        await using (var database = new SqliteConnection(connectionString))
        {
            await database.OpenAsync(cancellationToken);
            await using var seed = database.CreateCommand();
            seed.CommandText = """
                CREATE TABLE TodoItems (Id TEXT NOT NULL, WorkspaceId TEXT NOT NULL COLLATE NOCASE, Title TEXT NOT NULL,
                    PRIMARY KEY (WorkspaceId, Id));
                CREATE TABLE TodoItemListItems (TodoId TEXT NOT NULL, WorkspaceId TEXT NOT NULL COLLATE NOCASE,
                    ListType TEXT NOT NULL, Ordinal INTEGER NOT NULL, Value TEXT NOT NULL,
                    FOREIGN KEY (WorkspaceId, TodoId) REFERENCES TodoItems(WorkspaceId, Id));
                INSERT INTO TodoItems VALUES ($id, 'Atlas', $title), ('FOREIGN', 'BOREALIS', $title);
                INSERT INTO TodoItemListItems VALUES ($id, 'Atlas', 'Description', 1, 'access'),
                    ($id, 'Atlas', 'DependsOn', 0, $dependency), ($id, 'Atlas', 'Description', 0, 'Restores'),
                    ('FOREIGN', 'BOREALIS', 'DependsOn', 0, 'unrelated');
                """;
            seed.Parameters.AddWithValue("$id", id);
            seed.Parameters.AddWithValue("$title", title);
            seed.Parameters.AddWithValue("$dependency", dependency);
            await seed.ExecuteNonQueryAsync(cancellationToken);
        }

        var original = await File.ReadAllBytesAsync(path, cancellationToken);
        ImmutableArray<FederationMigrationTodo> facts;
        await using (var frozen = await FederationFrozenMigrationSource.OpenAsync(
            McpDatabaseProviderFactory.CreateOptions("sqlite", connectionString), cancellationToken))
        {
            facts = await FederationSeedMigrationPlanner.ReadTodoFactsAsync(frozen, new("", "TodoItems"),
                new("", "TodoItemListItems"), "Atlas", origin, aliases, cancellationToken);
        }

        var item = Assert.Single(facts);
        Assert.Equal(id, item.Id);
        Assert.Equal(title, item.Title);
        Assert.Equal("Restores\naccess", item.Description);
        Assert.Equal(new[] { "DEP-CANONICAL" }, item.Dependencies);
        Assert.Equal(original, await File.ReadAllBytesAsync(path, cancellationToken));
        return facts;
    }

    private static ServiceProvider OpenProvider(string connectionString) =>
        new ServiceCollection()
            .AddDbContext<McpDbContext>(options => options.UseSqlite(connectionString))
            .AddSingleton<FederationIdentityStore>()
            .BuildServiceProvider();

    private static FederationMigrationManifest CreatePlan(ImmutableArray<FederationMigrationAlias> aliases) =>
        FederationSeedMigrationPlanner.CreatePlan(new(
            Guid.Parse("11442434-7c9f-4c69-98c3-eed4f4c15a69"),
            Guid.Parse("d0851508-c6f4-46d8-8234-597739bc616b"),
            "legacy-fixture-workspace",
            McpDatabaseProviderKind.Sqlite,
            "alias-fixture-source-v1",
            "alias-fixture-target-v1",
            "alias-fixture-frozen",
            "alias-fixture-transformation-v1",
            [new("TodoItems", 3, 3, "alias-fixture-table-digest")],
            [],
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty.WithComparers(StringComparer.Ordinal)
                .Add("TodoItems", new(FederationMigrationDisposition.Project, "Review fixture")),
            ImmutableDictionary<string, FederationMigrationPolicy>.Empty.WithComparers(StringComparer.Ordinal),
            aliases,
            []));
}