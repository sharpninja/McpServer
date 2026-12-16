using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Binds Task002's migration, typed CRUD and query assertions to a real Dolt process.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// The native Windows receipt is independent of the prior mock execution. 2026-12-04: Enroll the same disposable-fixture assertions on Windows and Linux under the existing criteria.</remarks>
/// <remarks>2026-12-16: FR-MCP-186 ac-FourProvidersResolve and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Serialize catalog introspection against the shared Dolt fixture
/// to prevent other tests from changing the catalog while these assertions read information_schema.</remarks>
[Collection(DoltNativeCatalogCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Category", "FederationProviders")]
public sealed partial class DoltProviderCompatibilityTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper NativeOutput = output;
    /// <summary>Reopens typed values after the baseline, additive upgrade and no-op reapply.</summary>
    [Fact]
    public void MigratesEmptyDatabaseAndPreservesCrudThroughAdditiveUpgrade()
        => Phase0StorageBoundaryContract.AssertBaselineAndUpgrade(new Phase0Task002CompatibilityProbe(NativeOutput));

    /// <summary>Materializes exact LINQ page and group results and a separately parameterized SQL command.</summary>
    [Fact]
    public void TranslatesPinnedLinqCasesAndBindsRawSql()
        => Phase0QueryTransactionContract.AssertQueries(new Phase0Task002CompatibilityProbe(NativeOutput));
}

/// <summary>Observes the actual provider migration history, storage and query outputs for the pinned cases.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class Phase0Task002CompatibilityProbe(ITestOutputHelper output) : IPhase0MigrationProbe, IPhase0QueryProbe
{
    private readonly FederationDoltContractStore store = new();
    private string? migrationDatabase;

    /// <inheritdoc/>
    public Phase0MigrationStage InspectEmpty()
    {
        migrationDatabase = store.Create();
        using var connection = store.OpenDolt(migrationDatabase);
        using var command = new MySqlCommand("SHOW TABLES", connection);
        using var rows = command.ExecuteReader();
        Assert.False(rows.Read(), "The initial Dolt application database must have no tables.");
        return ObserveStage(changesApplied: 0);
    }

    /// <inheritdoc/>
    public Phase0MigrationStage ApplySchema(int schemaVersion)
    {
        using var context = store.OpenContext(MigrationDatabase());
        var before = context.Database.GetAppliedMigrations().ToArray();
        var target = schemaVersion == 1 ? Phase0Task002NativeContext.Schema1 : Phase0Task002NativeContext.Schema2;
        context.GetService<IMigrator>().Migrate(target);
        var changes = context.Database.GetAppliedMigrations().Except(before, StringComparer.Ordinal).Count();
        return ObserveStage(changes);
    }

    /// <inheritdoc/>
    public Phase0CrudObservation ExerciseCrud(bool seedIfMissing)
    {
        var when = new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero).AddTicks(1234567);
        using (var writer = store.OpenContext(MigrationDatabase()))
        {
            if (seedIfMissing)
                writer.Rows.Add(Phase0Task002NativeRow.FromFixture(new("T1", "seed", 12.3400m, when, null)));
            writer.Rows.Add(Phase0Task002NativeRow.FromFixture(new("T2", "created", 12.3400m, when, "Ångström 文")));
            writer.SaveChanges();
        }

        var created = ReadRow("T2");
        using (var writer = store.OpenContext(MigrationDatabase()))
        {
            writer.Rows.Single(row => row.Id == "T2").Title = "updated";
            writer.SaveChanges();
        }

        var updated = ReadRow("T2");
        using (var writer = store.OpenContext(MigrationDatabase()))
        {
            writer.Rows.Remove(writer.Rows.Single(row => row.Id == "T2"));
            writer.SaveChanges();
        }

        var observation = new Phase0CrudObservation(created, updated, ReadRow("T2"), ReadRow("T1"));
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(observation));
        return observation;
    }

    /// <inheritdoc/>
    public Phase0QueryObservation Execute(string query, IReadOnlyList<Phase0FixtureRow> seed,
        string? rawSql, IReadOnlyDictionary<string, string> parameters)
    {
        var database = store.Create();
        using (var setup = store.OpenContext(database))
        {
            setup.Database.EnsureCreated();
            setup.Rows.AddRange(seed.Select(Phase0Task002NativeRow.FromFixture));
            setup.SaveChanges();
        }

        using var context = store.OpenContext(database);
        Phase0QueryObservation result = query switch
        {
            "filter-order-page" => new(context.Rows.AsNoTracking().Where(row => row.Amount >= 10)
                .OrderByDescending(row => row.Amount).ThenBy(row => row.Id).Skip(1).Take(2)
                .AsEnumerable().Select(row => row.Observe()).ToArray(), [], null, new Dictionary<string, string>()),
            "group-aggregate" => ObserveAggregate(database, context),
            "raw-parameter" => ExecuteRaw(database, rawSql ?? throw new ArgumentNullException(nameof(rawSql)), parameters),
            _ => throw new ArgumentOutOfRangeException(nameof(query), query, "Unknown pinned query.")
        };

        output.WriteLine($"{query}: {System.Text.Json.JsonSerializer.Serialize(result)}");
        return result;
    }

    /// <summary>Records exact EF and native aggregate representations before the unchanged query assertions.</summary>
    /// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Separates column scale, native aggregate wire values and connector materialization. Does not normalize observations.</remarks>
    private Phase0QueryObservation ObserveAggregate(string database, Phase0Task002NativeContext context)
    {
        var amount = context.Model.FindEntityType(typeof(Phase0Task002NativeRow))!
            .FindProperty(nameof(Phase0Task002NativeRow.Amount))!;
        output.WriteLine($"EF Amount: {amount.GetColumnType()} precision={amount.GetPrecision()} scale={amount.GetScale()}");
        using var connection = store.OpenDolt(database);
        var physicalAmount = FederationDoltContractStore.Scalar(connection, """
            SELECT CONCAT(column_type, ' precision=', numeric_precision, ' scale=', numeric_scale)
            FROM information_schema.columns
            WHERE table_schema = DATABASE() AND table_name = 'compat_rows' AND column_name = 'Amount'
            """);
        output.WriteLine($"information_schema Amount: {physicalAmount}");
        using (var command = new MySqlCommand("""
            SELECT Notes IS NOT NULL, COUNT(*), SUM(Amount), CAST(SUM(Amount) AS DECIMAL(18,4)),
                   CAST(SUM(Amount) AS CHAR), CAST(CAST(SUM(Amount) AS DECIMAL(18,4)) AS CHAR)
            FROM compat_rows GROUP BY Notes IS NOT NULL ORDER BY Notes IS NOT NULL
            """, connection))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                output.WriteLine($"native SUM count={reader.GetInt32(1)} bits={string.Join(",", decimal.GetBits(reader.GetDecimal(2)))} " +
                    $"CAST bits={string.Join(",", decimal.GetBits(reader.GetDecimal(3)))} " +
                    $"SUM text={reader.GetString(4)} CAST text={reader.GetString(5)}");
            }
        }

        var query = context.Rows.GroupBy(row => row.Notes != null).OrderBy(group => group.Key)
            .Select(group => new Phase0QueryAggregate(group.Key, group.Count(),
                Phase0Task002NativeContext.ProjectDecimalAmount(group.Sum(row => row.Amount))));
        output.WriteLine(query.ToQueryString());
        return new([], query.ToArray(), null, new Dictionary<string, string>());
    }

    /// <summary>Reads physical schema state, actual EF history and all materialized rows from a fresh context.</summary>
    private Phase0MigrationStage ObserveStage(int changesApplied)
    {
        using var connection = store.OpenDolt(MigrationDatabase());
        var rowTable = Convert.ToInt32(FederationDoltContractStore.Scalar(connection, """
            SELECT COUNT(*) FROM information_schema.tables
            WHERE table_schema = DATABASE() AND table_name = 'compat_rows'
            """), CultureInfo.InvariantCulture);
        var upgradeIndex = Convert.ToInt32(FederationDoltContractStore.Scalar(connection, """
            SELECT COUNT(*) FROM information_schema.statistics
            WHERE table_schema = DATABASE() AND table_name = 'compat_rows' AND index_name = @p0
            """, Phase0Task002NativeContext.RecordedAtIndex), CultureInfo.InvariantCulture);
        using var context = store.OpenContext(MigrationDatabase());
        var history = context.Database.GetAppliedMigrations().Select(id => id[(id.IndexOf('_') + 1)..]).ToArray();
        var values = rowTable == 0 ? [] : context.Rows.AsNoTracking().OrderBy(value => value.Id)
            .AsEnumerable().Select(value => value.Observe()).ToArray();
        var observation = new Phase0MigrationStage(rowTable + upgradeIndex, history, changesApplied, values);
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(observation));
        return observation;
    }

    /// <summary>Reads a row through a fresh EF context, which cannot return a previously tracked value.</summary>
    private Phase0FixtureRow? ReadRow(string id)
    {
        using var context = store.OpenContext(MigrationDatabase());
        return context.Rows.AsNoTracking().SingleOrDefault(row => row.Id == id)?.Observe();
    }

    /// <summary>Runs the pinned SQL and captures the actual command and bound values.</summary>
    private Phase0QueryObservation ExecuteRaw(string database, string sql, IReadOnlyDictionary<string, string> parameters)
    {
        using var connection = store.OpenDolt(database);
        using var command = new MySqlCommand(sql, connection);
        foreach (var parameter in parameters)
            command.Parameters.AddWithValue(parameter.Key, parameter.Value);

        using var reader = command.ExecuteReader();
        var rows = new List<Phase0FixtureRow>();
        while (reader.Read())
        {
            rows.Add(new Phase0FixtureRow(reader.GetString(0), reader.GetString(1), reader.GetDecimal(2),
                DateTimeOffset.ParseExact(reader.GetString(3), "O", CultureInfo.InvariantCulture, DateTimeStyles.None),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return new Phase0QueryObservation(rows, [], command.CommandText,
            command.Parameters.ToDictionary(value => value.ParameterName, value => (string)value.Value!, StringComparer.Ordinal));
    }

    /// <summary>Requires the empty-state checkpoint before later migration operations.</summary>
    private string MigrationDatabase() => migrationDatabase ?? throw new InvalidOperationException("Migration fixture was not opened.");
}