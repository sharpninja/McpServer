using QBrainAi.Support.Mcp.Tests.Federation.Phase1;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Binds the mock-proven migration contract to disposable SQL databases and the actual startup boundary.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-OriginalProviderMigrationsUnchanged,
/// ac-VersionedProjectNotMigratedAtStartup, ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationMigrations")]
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class DoltMigrationBindingTests(ITestOutputHelper output)
{
    /// <summary>Reads the Dolt-owned EF catalog and snapshot independently of the migration runner.</summary>
    [Fact]
    public void DoltHasSeparateMigrationCatalog()
    {
        using var probe = new DoltNativeMigrationProbe(output);
        DoltMigrationContract.AssertCatalog(probe);
    }

    /// <summary>Migrates an empty catalog and upgrades it around exact CRUD and no-op repeat assertions.</summary>
    [Fact]
    public void DoltBaselineAndUpgrade()
    {
        using var probe = new DoltNativeMigrationProbe(output);
        DoltMigrationContract.AssertBaselineAndUpgrade(probe);
    }

    /// <summary>Verifies the physical TODO singleton constraint and domain write at both Dolt schema versions.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-UnsupportedSchemaRejected;
    /// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void DoltMigrationPreservesTodoSingleton(int schema)
    {
        using var probe = new DoltNativeMigrationProbe(output);
        DoltMigrationContract.AssertTodoSingleton(probe, schema);
    }

    /// <summary>Interrupts a real migration after the additive DDL and before the history write, then starts a new host.</summary>
    [Fact]
    public void InterruptedStartupRetries()
    {
        using var probe = new DoltNativeMigrationProbe(output);
        DoltMigrationContract.AssertInterruptedStartupRetry(probe);
    }

    /// <summary>Refuses a changed physical column while preserving the prior data and history.</summary>
    [Fact]
    public void SchemaDriftIsRefused()
    {
        using var probe = new DoltNativeMigrationProbe(output);
        DoltMigrationContract.AssertDriftRefused(probe);
    }

    /// <summary>Exercises HTTP and stdio compositions with each startup role and automatic migration setting.</summary>
    [Theory]
    [InlineData("http", "versioned-project", true)]
    [InlineData("http", "versioned-project", false)]
    [InlineData("stdio", "versioned-project", true)]
    [InlineData("stdio", "versioned-project", false)]
    [InlineData("http", "standalone", true)]
    [InlineData("http", "standalone", false)]
    [InlineData("stdio", "standalone", true)]
    [InlineData("stdio", "standalone", false)]
    [InlineData("http", "control", true)]
    [InlineData("http", "control", false)]
    [InlineData("stdio", "control", true)]
    [InlineData("stdio", "control", false)]
    public void VersionedProjectNotMigratedAtStartup(string host, string context, bool autoMigrate)
    {
        using var probe = new DoltNativeMigrationProbe(output);
        DoltMigrationContract.AssertStartup(probe, host, context, autoMigrate);
    }

    /// <summary>Upgrades a real seed and checks the unchanged source pin for each existing migration provider.</summary>
    [Theory]
    [InlineData("sqlite", "486669fe750ef6174b03388a47089836e1c854b6")]
    [InlineData("postgresql", "67d88fa7c6679ef931658b7f90366fb230ed9886")]
    [InlineData("sqlserver", "cae132d2dded7098ea5a1dce8c4ee44c9cee3f3f")]
    public void OriginalProviderMigrationsUnchanged(string provider, string tree)
    {
        using var probe = new DoltNativeMigrationProbe(output);
        DoltMigrationContract.AssertOriginalProvider(provider, tree, probe);
    }
}