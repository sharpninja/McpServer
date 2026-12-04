using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Tracks and materializes one typed Task002 row through the disposable Dolt provider.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Retains the mock contract's exact decimal scale, seven-digit timestamps and optional text.</remarks>
internal sealed class Phase0Task002NativeRow
{
    /// <summary>Gets or sets the stable row key.</summary>
    internal string Id { get; set; } = "";

    /// <summary>Gets or sets the ordinal title.</summary>
    internal string Title { get; set; } = "";

    /// <summary>Gets or sets the four-place decimal amount.</summary>
    internal decimal Amount { get; set; }

    /// <summary>Gets or sets the exact recorded instant.</summary>
    internal DateTimeOffset RecordedAt { get; set; }

    /// <summary>Gets or sets optional Unicode notes.</summary>
    internal string? Notes { get; set; }

    /// <summary>Constructs a writable EF entity from one fixed test input.</summary>
    internal static Phase0Task002NativeRow FromFixture(Phase0FixtureRow row) => new()
    {
        Id = row.Id,
        Title = row.Title,
        Amount = row.Amount,
        RecordedAt = row.RecordedAt,
        Notes = row.Notes
    };

    /// <summary>Reads the actual materialized values without using the seed or expected result.</summary>
    internal Phase0FixtureRow Observe() => new(Id, Title, Amount, RecordedAt, Notes);
}

/// <summary>Runs the test-owned migrations and EF operations using the exact B1 MySQL-wire provider.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, FR-MCP-175 ac-SaveDoesNotPublish,
/// TR-MCP-FEDERATION-013 and TR-MCP-FEDERATION-002, TEST-MCP-234 and TEST-MCP-223.</remarks>
internal sealed class Phase0Task002NativeContext(string connectionString) : DbContext
{
    internal const string Schema1 = "20261126000001_schema1";
    internal const string Schema2 = "20261126000002_schema2";
    internal const string RecordedAtIndex = "IX_compat_rows_RecordedAt";

    /// <summary>Gets the test-only rows used by the same mock-proven compatibility cases.</summary>
    internal DbSet<Phase0Task002NativeRow> Rows => Set<Phase0Task002NativeRow>();

    /// <inheritdoc/>
    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 33)));

    /// <inheritdoc/>
    protected override void OnModelCreating(ModelBuilder modelBuilder) => MapRows(modelBuilder);

    /// <summary>Maps baseline rows and the additive schema2 index without requiring the index in runtime queries.</summary>
    /// <param name="modelBuilder">Runtime or migration snapshot model builder.</param>
    internal static void MapRows(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_bin");
        var row = modelBuilder.Entity<Phase0Task002NativeRow>();
        row.ToTable("compat_rows");
        row.HasKey(value => value.Id);
        row.Property(value => value.Id).HasColumnType("varchar(64)").ValueGeneratedNever();
        row.Property(value => value.Title).HasColumnType("varchar(256)").IsRequired();
        row.Property(value => value.Amount).HasColumnType("decimal(18,4)").HasPrecision(18, 4);
        row.Property(value => value.RecordedAt).HasColumnType("varchar(33)").HasConversion(
            value => value.ToString("O", CultureInfo.InvariantCulture),
            value => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None));
        row.Property(value => value.Notes).HasColumnType("longtext").IsRequired(false);
        row.HasIndex(value => value.RecordedAt).HasDatabaseName(RecordedAtIndex);
        modelBuilder.HasDbFunction(() => ProjectDecimalAmount(default))
            .HasTranslation(arguments =>
            {
                var amount = arguments.Single();
                return new SqlFunctionExpression("CONVERT", [amount, new SqlFragmentExpression("DECIMAL(18,4)")],
                    nullable: false, argumentsPropagateNullability: [false, false], typeof(decimal), amount.TypeMapping);
            });
    }

    /// <summary>Projects the aggregate into the fixture's exact four-place decimal representation on the server.</summary>
    /// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Dolt's native SUM materializes at scale two for these fixtures unless the projected type carries an explicit scale.</remarks>
    /// <param name="amount">The translated numeric result to cast without client evaluation.</param>
    /// <returns>The server-cast decimal.</returns>
    /// <exception cref="InvalidOperationException">Called outside its EF SQL translation.</exception>
    internal static decimal ProjectDecimalAmount(decimal amount)
        => throw new InvalidOperationException("The fixed-scale aggregate projection must run on Dolt.");
}

/// <summary>Creates the independent baseline fixture with the exact required typed columns.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
[DbContext(typeof(Phase0Task002NativeContext))]
[Migration(Phase0Task002NativeContext.Schema1)]
internal sealed class Phase0Task002Schema1Migration : Migration
{
    /// <inheritdoc/>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE compat_rows (
            Id varchar(64) NOT NULL,
            Title varchar(256) NOT NULL,
            Amount decimal(18,4) NOT NULL,
            RecordedAt varchar(33) NOT NULL,
            Notes longtext NULL,
            PRIMARY KEY (Id)
        ) DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin
        """);

    /// <inheritdoc/>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("compat_rows");
}

/// <summary>Adds a physical secondary index and preserves every existing row.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
[DbContext(typeof(Phase0Task002NativeContext))]
[Migration(Phase0Task002NativeContext.Schema2)]
internal sealed class Phase0Task002Schema2Migration : Migration
{
    /// <inheritdoc/>
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.CreateIndex(Phase0Task002NativeContext.RecordedAtIndex, "compat_rows", "RecordedAt");

    /// <inheritdoc/>
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropIndex(Phase0Task002NativeContext.RecordedAtIndex, "compat_rows");
}

/// <summary>Declares the current model of these two disposable migrations.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
[DbContext(typeof(Phase0Task002NativeContext))]
internal sealed class Phase0Task002ModelSnapshot : ModelSnapshot
{
    /// <inheritdoc/>
    protected override void BuildModel(ModelBuilder modelBuilder)
        => Phase0Task002NativeContext.MapRows(modelBuilder);
}