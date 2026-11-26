using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the mock-proven native Dolt relational-write checks through EF on Windows.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public sealed partial class DoltProviderCompatibilityTests
{
    /// <summary>Checks exact affected rows, stale EF tokens, native constraint diagnostics and durable data after reopen.</summary>
    [Theory]
    [InlineData("concurrency")]
    [InlineData("primary-key")]
    [InlineData("unique-index")]
    [InlineData("foreign-key")]
    [InlineData("not-null")]
    [InlineData("restrict-delete")]
    public void EnforcesRepresentativeRelationalWrites(string scenario)
    {
        using var probe = new Phase0Task002WriteProbe(NativeOutput);
        Phase0RelationalWriteContract.AssertWrites(probe, scenario);
    }
}

/// <summary>Seeds and observes a two-table native constraint experiment with independent reopened readback.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class Phase0Task002WriteProbe(ITestOutputHelper output) : IPhase0RelationalWriteProbe, IDisposable
{
    private readonly Phase0Task002NativeStore store = new();
    private string? suffix;
    private Phase0Task002WriteContext? contextA;
    private Phase0Task002WriteContext? contextB;

    /// <inheritdoc/>
    public Phase0RelationalWriteState Open(string scenario)
    {
        suffix = store.Create();
        using (var seed = CreateContext())
        {
            seed.Database.EnsureCreated();
            seed.Parents.AddRange(new Phase0Task002Parent { Id = "P1" }, new Phase0Task002Parent { Id = "P2" });
            seed.Children.AddRange(
                new Phase0Task002Child { Id = "C1", ParentId = "P1", Title = "seed", Code = "alpha", Revision = 7 },
                new Phase0Task002Child { Id = "C2", ParentId = "P2", Title = "unrelated", Code = "beta", Revision = 11 });
            seed.SaveChanges();
        }

        if (scenario == "concurrency")
        {
            contextA = CreateContext();
            contextB = CreateContext();
            _ = contextA.Children.Single(row => row.Id == "C1");
            _ = contextB.Children.Single(row => row.Id == "C1");
        }

        return Observe();
    }

    /// <inheritdoc/>
    public Phase0RelationalWriteState Write(string operation)
    {
        var relevantContext = operation == "winner-A" ? contextA : operation == "stale-B" ? contextB : null;
        using var isolated = relevantContext is null ? CreateContext() : null;
        var writer = relevantContext ?? isolated!;
        switch (operation)
        {
            case "winner-A":
            case "stale-B":
                var child = writer.Children.Local.Single(row => row.Id == "C1");
                child.Title = operation == "winner-A" ? "winner" : "loser";
                child.Revision = 8;
                break;
            case "restrict-delete":
                writer.Parents.Remove(new Phase0Task002Parent { Id = "P1" });
                break;
            default:
                writer.Children.Add(new Phase0Task002Child
                {
                    Id = operation == "primary-key" ? "C1" : "C3",
                    ParentId = operation == "foreign-key" ? "missing-parent" : "P1",
                    Title = operation == "not-null" ? null : "candidate",
                    Code = operation == "unique-index" ? "alpha" : "gamma",
                    Revision = 1
                });
                break;
        }

        int? affected = null;
        string? exception = null;
        string? native = null;
        try
        {
            affected = writer.SaveChanges();
        }
        catch (DbUpdateException error)
        {
            exception = error.GetType().FullName;
            native = (error.GetBaseException() as MySqlException)?.Number.ToString(CultureInfo.InvariantCulture);
            output.WriteLine($"Actual diagnostic: {exception} native={native}. {error.GetBaseException().Message}");
        }

        return Observe(affected, exception, native);
    }

    /// <inheritdoc/>
    public Phase0RelationalWriteState Reopen()
    {
        Dispose();
        return Observe();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        contextA?.Dispose();
        contextB?.Dispose();
        contextA = null;
        contextB = null;
    }

    /// <summary>Builds a fresh typed EF context on the same owned fixture database.</summary>
    private Phase0Task002WriteContext CreateContext() => new(store.ConnectionString(Database()));

    /// <summary>Requires a fresh fixture before use and returns only its locally scoped database suffix.</summary>
    private string Database() => suffix ?? throw new InvalidOperationException("No representative write fixture has been opened.");

    /// <summary>Reads physical rules and reopened durable rows independently of the tracked writers.</summary>
    private Phase0RelationalWriteState Observe(int? affected = null, string? exception = null, string? native = null)
    {
        using var context = CreateContext();
        var parents = context.Parents.AsNoTracking().OrderBy(row => row.Id).Select(row => row.Id).ToArray();
        var children = context.Children.AsNoTracking().OrderBy(row => row.Id)
            .Select(row => new Phase0WriteFixtureRow(row.Id, row.ParentId, row.Title, row.Code, row.Revision)).ToArray();
        using var connection = store.Native.OpenDolt(Database());
        var rules = ReadRules(connection);
        var tokens = new Dictionary<string, int>();
        if (contextA is not null)
            tokens.Add("A", contextA.ChangeTracker.Entries<Phase0Task002Child>().Single().OriginalValues.GetValue<int>(nameof(Phase0Task002Child.Revision)));
        if (contextB is not null)
            tokens.Add("B", contextB.ChangeTracker.Entries<Phase0Task002Child>().Single().OriginalValues.GetValue<int>(nameof(Phase0Task002Child.Revision)));
        var state = new Phase0RelationalWriteState(parents, children, rules, tokens, affected, exception, native);
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(state));
        return state;
    }

    /// <summary>Reads the actual named table key and constraint observations without consulting EF flags.</summary>
    private static IReadOnlyList<Phase0PhysicalRule> ReadRules(MySqlConnection connection)
    {
        var rules = new List<Phase0PhysicalRule>();
        using (var indexes = new MySqlCommand("""
            SELECT table_name, index_name, column_name FROM information_schema.statistics
            WHERE table_schema = DATABASE() AND table_name IN ('compat_parents','compat_children') AND non_unique=0
            ORDER BY table_name, index_name, seq_in_index
            """, connection))
        using (var reader = indexes.ExecuteReader())
        {
            var grouped = new Dictionary<(string Table, string Index), List<string>>();
            while (reader.Read())
            {
                var key = (reader.GetString(0), reader.GetString(1));
                if (!grouped.TryGetValue(key, out var columns))
                    grouped.Add(key, columns = []);
                columns.Add(reader.GetString(2));
            }
            rules.AddRange(grouped.Select(entry => new Phase0PhysicalRule(entry.Key.Table,
                entry.Key.Index == "PRIMARY" ? "PrimaryKey" : "Unique", entry.Value, null, [], null)));
        }

        using (var notNull = new MySqlCommand("""
            SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = DATABASE()
                AND table_name='compat_children' AND column_name='Title' AND is_nullable='NO'
            """, connection))
        using (var reader = notNull.ExecuteReader())
            while (reader.Read())
                rules.Add(new Phase0PhysicalRule(reader.GetString(0), "NotNull", [reader.GetString(1)], null, [], null));

        using var keys = new MySqlCommand("""
            SELECT k.table_name,k.column_name,k.referenced_table_name,k.referenced_column_name,r.delete_rule
            FROM information_schema.key_column_usage k
            JOIN information_schema.referential_constraints r ON r.constraint_schema=k.constraint_schema
                AND r.table_name=k.table_name AND r.constraint_name=k.constraint_name
            WHERE k.table_schema=DATABASE() AND k.table_name='compat_children'
            ORDER BY k.ordinal_position
            """, connection);
        using var foreignKeys = keys.ExecuteReader();
        while (foreignKeys.Read())
        {
            rules.Add(new Phase0PhysicalRule(foreignKeys.GetString(0), "ForeignKey", [foreignKeys.GetString(1)],
                foreignKeys.GetString(2), [foreignKeys.GetString(3)], Phase0Task002SchemaFixture.ReferentialAction(foreignKeys.GetString(4))));
        }
        return rules;
    }
}

/// <summary>Models the independent parent, child, and explicit optimistic revision token.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class Phase0Task002WriteContext(string connectionString) : DbContext
{
    /// <summary>Gets the actual persistence set used by both stale readers and write operations.</summary>
    internal DbSet<Phase0Task002Child> Children => Set<Phase0Task002Child>();

    /// <summary>Gets the parent set for seed and restrict-delete operations.</summary>
    internal DbSet<Phase0Task002Parent> Parents => Set<Phase0Task002Parent>();

    /// <inheritdoc/>
    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 33)));

    /// <inheritdoc/>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_bin");
        var parent = modelBuilder.Entity<Phase0Task002Parent>();
        parent.ToTable("compat_parents").HasKey(row => row.Id);
        parent.Property(row => row.Id).HasMaxLength(64).ValueGeneratedNever();
        var child = modelBuilder.Entity<Phase0Task002Child>();
        child.ToTable("compat_children").HasKey(row => row.Id);
        child.Property(row => row.Id).HasMaxLength(64).ValueGeneratedNever();
        child.Property(row => row.ParentId).HasMaxLength(64).IsRequired();
        child.Property(row => row.Title).HasMaxLength(256).IsRequired();
        child.Property(row => row.Code).HasMaxLength(64).IsRequired();
        child.Property(row => row.Revision).IsConcurrencyToken();
        child.HasIndex(row => row.Code).IsUnique();
        child.HasOne<Phase0Task002Parent>().WithMany().HasForeignKey(row => row.ParentId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Represents the committed parent row in the test-only relational model.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class Phase0Task002Parent
{
    /// <summary>Gets or sets the exact parent primary key.</summary>
    internal string Id { get; set; } = "";
}

/// <summary>Represents one typed child and its original revision in the representative Dolt application table.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class Phase0Task002Child
{
    /// <summary>Gets or sets the exact primary key.</summary>
    internal string Id { get; set; } = "";

    /// <summary>Gets or sets the required parent foreign key.</summary>
    internal string ParentId { get; set; } = "";

    /// <summary>Gets or sets the required physical title, allowing an explicit negative-operation null.</summary>
    internal string? Title { get; set; }

    /// <summary>Gets or sets the independently unique code.</summary>
    internal string Code { get; set; } = "";

    /// <summary>Gets or sets the real EF optimistic concurrency token.</summary>
    internal int Revision { get; set; }
}
