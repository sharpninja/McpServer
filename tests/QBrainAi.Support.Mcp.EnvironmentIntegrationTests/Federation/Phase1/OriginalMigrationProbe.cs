using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase1;
using QBrainAi.Tests.Shared;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Observes the original migration source and real pre-existing row before and after its last shipped rename.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-OriginalProviderMigrationsUnchanged, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal static class OriginalMigrationProbe
{
    private const string Baseline = "c16c4541bbcbf3d6a50ea591b7a4d34d673aa35b";
    private const string Previous = "20260929140000_VersionedAuditPayloads";
    private const string Latest = "20261005170000_RenameTriageIsMcpServerRelatedColumn";
    private const string Workspace = "/phase1-original-migration-fixture";
    private const string RowId = "legacy-triage";

    /// <summary>Uses an owned database on the provider's verified integration fixture.</summary>
    /// <param name="provider">One of the original three provider keys.</param>
    /// <returns>The observed source identity, applied histories and actual row values.</returns>
    internal static DoltMigrationOriginalUpgrade Upgrade(string provider)
    {
        var database = "fed_migration_" + Guid.NewGuid().ToString("N");
        using var postgres = provider == "postgresql" ? new EphemeralPostgresFixture() : null;
        var connectionString = provider switch
        {
            "postgresql" => new NpgsqlConnectionStringBuilder(postgres!.ServerConnectionString) { Database = database, Pooling = false }.ConnectionString,
            "sqlserver" => new SqlConnectionStringBuilder(SqlServerTestConnection.Server) { InitialCatalog = database, Pooling = false }.ConnectionString,
            "sqlite" => new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.Memory, Cache = SqliteCacheMode.Shared, Pooling = false }.ConnectionString,
            _ => throw new ArgumentException("An original provider is required.", nameof(provider)),
        };
        using var keepAlive = provider == "sqlite" ? new SqliteConnection(connectionString) : null;
        keepAlive?.Open();

        var settings = McpDatabaseProviderFactory.CreateOptions(provider, connectionString);
        var options = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(options, settings);
        try
        {
            using var baseline = new McpDbContext(options.Options);
            baseline.GetService<IMigrator>().Migrate(Previous);
            Seed(baseline);
            var historyBefore = baseline.Database.GetAppliedMigrations().ToArray();
            var before = Read(baseline);

            using var upgrade = new McpDbContext(options.Options);
            upgrade.GetService<IMigrator>().Migrate(Latest);
            using var reopened = new McpDbContext(options.Options);
            var historyAfter = reopened.Database.GetAppliedMigrations().ToArray();
            var after = Read(reopened);
            Assert.Equal(ObservePinnedMigrationIds(settings.MigrationsAssembly), historyAfter);
            return new DoltMigrationOriginalUpgrade(
                ObserveUnchangedTree(settings.MigrationsAssembly), historyBefore, historyAfter,
                before.Column, after.Column, before.Row, after.Row);
        }
        finally
        {
            if (keepAlive is null)
            {
                using var cleanup = new McpDbContext(options.Options);
                cleanup.Database.EnsureDeleted();
            }
        }
    }

    /// <summary>Seeds the historical table with the original physical column before the rename.</summary>
    private static void Seed(McpDbContext context)
    {
        var timestamp = new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc);
        context.Workspaces.Add(new WorkspaceEntity
        {
            WorkspaceId = Workspace, WorkspacePath = Workspace, DateTimeCreated = timestamp, DateTimeModified = timestamp,
        });
        context.SaveChanges();
        context.Database.ExecuteSqlInterpolated($"""
            INSERT INTO "TriageGroups" ("GroupId", "WorkspaceId", "GroupKey", "EffectiveWorkspacePath",
                "Title", "Summary", "Status", "ReportCount", "FirstReportAtUtc", "LastReportAtUtc",
                "QuietDeadlineUtc", "IsMcpServerRelated", "IsDeleted")
            VALUES ({RowId}, {Workspace}, {"legacy-key"}, {Workspace}, {"Legacy group"}, {"migration fixture"},
                {"open"}, {1}, {timestamp}, {timestamp}, {timestamp}, {true}, {false})
            """);
    }

    /// <summary>Reads the actual relation column name and value exposed by the provider.</summary>
    private static (string Column, (string Id, bool IsRelated) Row) Read(McpDbContext context)
    {
        context.Database.OpenConnection();
        try
        {
            using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT * FROM \"TriageGroups\" WHERE \"GroupId\" = @id";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@id";
            parameter.Value = RowId;
            command.Parameters.Add(parameter);
            using var reader = command.ExecuteReader();
            var related = Assert.Single(reader.GetColumnSchema(),
                column => column.ColumnName is "IsMcpServerRelated" or "IsQBrainAiRelated");
            Assert.True(reader.Read());
            var row = (reader.GetString(reader.GetOrdinal("GroupId")), reader.GetBoolean(related.ColumnOrdinal!.Value));
            Assert.False(reader.Read());
            return (related.ColumnName, row);
        }
        finally
        {
            context.Database.CloseConnection();
        }
    }

    /// <summary>Reads every EF migration ID from the historical Git tree, excluding designers and snapshots.</summary>
    private static string[] ObservePinnedMigrationIds(string assembly)
        => Git("ls-tree", "-r", "--name-only", Baseline, "--", "src/" + assembly)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Path.GetFileNameWithoutExtension)
            .Where(id => id is not null && Regex.IsMatch(id, @"\A\d{14}_[^./]+\z", RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1)))
            .Select(id => id!)
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>Refuses staged, unstaged or untracked changes and resolves the original project tree from Git.</summary>
    private static string ObserveUnchangedTree(string assembly)
    {
        var path = "src/" + assembly;
        Assert.Empty(Git("diff", "--name-only", Baseline, "--", path));
        Assert.Empty(Git("ls-files", "--others", "--exclude-standard", "--", path));
        return Git("rev-parse", "HEAD:" + path);
    }

    /// <summary>Runs a bounded read-only Git query against the actual worktree.</summary>
    private static string Git(params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = TestRepositoryRoot.Resolve(), UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in args)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Git did not start.");
        var output = process.StandardOutput.ReadToEnd().Trim();
        var error = process.StandardError.ReadToEnd().Trim();
        Assert.True(process.WaitForExit(10_000), "The migration source pin could not be read from Git.");
        Assert.True(process.ExitCode == 0, error);
        return output;
    }
}