using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Checks actual EF model classifications against the independently retained B2 decisions.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and FR-MCP-FED-BACKFILL-001
/// review20261110-1; TR-MCP-FEDERATION-014 and TR-MCP-FED-BACKFILL-001; TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.
/// Builds provider models without opening a database.</remarks>
public sealed class Phase3MigrationModelCatalogTests
{
    /// <summary>Classifies the full legacy storage model and selects only the approved target columns.</summary>
    /// <param name="provider">Legacy provider whose relational metadata is examined.</param>
    /// <param name="schema">Its physical default schema prefix.</param>
    [Theory]
    [InlineData("sqlite", "")]
    [InlineData("postgresql", "public.")]
    [InlineData("sqlserver", "dbo.")]
    public void OriginalProviderModelUsesB2TableAndColumnDispositions(string provider, string schema)
    {
        var connection = provider switch
        {
            "sqlite" => "Data Source=:memory:",
            "postgresql" => "Host=127.0.0.1;Database=fixture;Username=fixture",
            "sqlserver" => "Server=127.0.0.1;Database=fixture;Integrated Security=True",
            _ => throw new InvalidOperationException(),
        };
        var sourceOptions = McpDatabaseProviderFactory.CreateOptions(provider, connection);
        var sourceBuilder = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(sourceBuilder, sourceOptions);
        using var source = new McpDbContext(sourceBuilder.Options);

        var route = new FederationProjectRoute(Guid.Parse("cc06fd62-9975-45da-acf4-3577e76a2c92"),
            "LG", "fixture-owner", "F:/Fixture/Atlas", "current", "main",
            "Server=127.0.0.1;Database=fixture;User ID=fixture");
        var workspace = new WorkspaceContext();
        workspace.BindProject(route);
        var projectBuilder = new DbContextOptionsBuilder<McpDbContext>();
        route.ConfigureDatabase(projectBuilder);
        using var project = new McpDbContext(projectBuilder.Options, workspace);
        var sourceModel = source.GetService<IDesignTimeModel>().Model;
        var projectModel = project.GetService<IDesignTimeModel>().Model;

        var observed = FederationSeedModelCatalog.Create(sourceModel.GetRelationalModel(),
            projectModel.GetRelationalModel(), sourceOptions.ProviderKind);
        var expectedAudit = new[] { $"{schema}DataAuditLogs", $"{schema}TodoAuditHistory" };
        Assert.Equal(expectedAudit, observed.Where(pair => pair.Value.Policy.Disposition == FederationMigrationDisposition.Audit)
            .Select(pair => pair.Key).Order(StringComparer.Ordinal));
        Assert.Equal(FederationMigrationDisposition.Excluded, observed[$"{schema}__EFMigrationsHistory"].Policy.Disposition);

        using var raw = typeof(Phase3MigrationModelCatalogTests).Assembly
            .GetManifestResourceStream("Federation.Phase0.proposed-storage-classification.json");
        using var b2 = JsonDocument.Parse(Assert.IsAssignableFrom<Stream>(raw));
        var expectedEntities = b2.RootElement.GetProperty("entities").EnumerateArray()
            .Where(row => string.Equals(row.GetProperty("inputModel").GetString(), "baseline-ef-model.json", StringComparison.Ordinal))
            .ToDictionary(row => row.GetProperty("name").GetString()!, StringComparer.Ordinal);

        Assert.Equal(expectedEntities.Count + (provider == "sqlite" ? 2 : 1), observed.Count);
        if (provider == "sqlite")
        {
            var providerLock = observed["__EFMigrationsLock"];
            Assert.Equal(FederationMigrationDisposition.Operational, providerLock.Policy.Disposition);
            Assert.True(providerLock.MayBeAbsent);
            Assert.True(providerLock.MustBeEmpty);
        }
        foreach (var entity in sourceModel.GetEntityTypes())
        {
            var table = schema + entity.GetTableName();
            Assert.True(expectedEntities.TryGetValue(entity.ClrType.Name, out var decision), entity.ClrType.Name);
            var approved = decision.GetProperty("destination").GetString();
            var rule = observed[table];
            var disposition = approved switch
            {
                "ProjectVersioned" => FederationMigrationDisposition.Project,
                "Derived" => FederationMigrationDisposition.Derived,
                "LocalOperational" when expectedAudit.Contains(table, StringComparer.Ordinal) => FederationMigrationDisposition.Audit,
                "LocalOperational" => FederationMigrationDisposition.Operational,
                _ => throw new InvalidOperationException("Unrecognized B2 disposition."),
            };
            Assert.Equal(disposition, rule.Policy.Disposition);
            if (disposition != FederationMigrationDisposition.Project)
                continue;

            var target = projectModel.GetRelationalModel().FindTable(entity.GetTableName()!, null);
            Assert.NotNull(target);
            Assert.Equal(target.Columns.Select(column => column.Name).Order(StringComparer.Ordinal),
                rule.AdmittedColumns.Select(column => column.Name));
            var excluded = decision.GetProperty("properties").EnumerateArray()
                .Where(row => row.GetProperty("destination").GetString() != "ProjectVersioned")
                .Select(row => row.GetProperty("name").GetString());
            Assert.DoesNotContain(rule.AdmittedColumns, column => excluded.Contains(column.Name, StringComparer.Ordinal));
        }

        Assert.Equal(24, observed.Count(pair => pair.Value.Policy.Disposition == FederationMigrationDisposition.Project));
        Assert.Equal(26, observed.Count(pair => pair.Value.Projection is not null));
        Assert.All(observed.Values.Where(rule => rule.Projection is { RowScope: FederationMigrationRowScope.Workspace }),
            rule => Assert.Equal("WorkspaceId", rule.Projection!.ProjectColumn));
        Assert.Equal(FederationMigrationRowScope.Memory, observed[$"{schema}Memories"].Projection!.RowScope);
        Assert.Equal("WorkspaceId", observed[$"{schema}Memories"].Projection!.ProjectColumn);
        Assert.Equal(FederationMigrationRowScope.MemoryVersion, observed[$"{schema}MemoryVersions"].Projection!.RowScope);
        Assert.Null(observed[$"{schema}MemoryVersions"].Projection!.ProjectColumn);
        Assert.Equal(FederationMigrationRowScope.MemoryEdge, observed[$"{schema}MemoryEdges"].Projection!.RowScope);
        Assert.Null(observed[$"{schema}MemoryEdges"].Projection!.ProjectColumn);
    }
}