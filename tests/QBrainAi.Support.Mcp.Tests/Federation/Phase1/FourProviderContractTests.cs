namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Preserves accepted provider-name input across runtime and EF design-time selection.</summary>
/// <remarks>2026-12-04: TASK-FEDPH1-001; FR-MCP-186 ac-FourProvidersResolve;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Original aliases are pinned from the accepted develop strategy declarations.</remarks>
public sealed class FourProviderContractTests
{
    /// <summary>Every existing alias resolves to its original strategy and migration history on both paths.</summary>
    /// <param name="requested">Exact input from an existing strategy or a case/whitespace variant.</param>
    /// <param name="canonical">Expected canonical provider from the approved provider list.</param>
    [Theory]
    [InlineData("  SQLiTE  ", "sqlite")]
    [InlineData("postgres", "postgresql")]
    [InlineData("npgsql", "postgresql")]
    [InlineData("  POSTGRESQL ", "postgresql")]
    [InlineData("sql-server", "sqlserver")]
    [InlineData("mssql", "sqlserver")]
    [InlineData("  SQLSERVER ", "sqlserver")]
    [InlineData(" DOLT ", "dolt")]
    public void AcceptedAliasesPreserveCanonicalSelection(string requested, string canonical)
    {
        AssertAlias(requested, canonical, new AliasFixture(requested, canonical));
        AssertAlias(requested, canonical, new ConfiguredProviderResolutionProbe());
    }

    /// <summary>Loss of alias support on either path is rejected by the same assertions.</summary>
    /// <param name="path">The single path receiving a deliberately wrong result.</param>
    [Theory]
    [InlineData(ProviderFactoryPath.Runtime)]
    [InlineData(ProviderFactoryPath.DesignTime)]
    public void ARefusedAliasFailsOnEitherFactoryPath(ProviderFactoryPath path)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertAlias("mssql", "sqlserver", new AliasFixture("mssql", "sqlserver", path)));

    /// <summary>Runs the four-provider oracle with the exact supplied name at the real or mock boundary.</summary>
    /// <param name="requested">The exact name passed to the provider factory.</param>
    /// <param name="canonical">Canonical provider whose strategy and history must be observed.</param>
    /// <param name="probe">The provider observation boundary.</param>
    internal static void AssertAlias(string requested, string canonical, IProviderResolutionProbe probe)
        => DoltProviderResolutionContract.AssertProvider(canonical, new RequestedNameProbe(requested, probe));

    private sealed class RequestedNameProbe(string requested, IProviderResolutionProbe probe) : IProviderResolutionProbe
    {
        public ProviderResolution? Resolve(string? providerKey, ProviderFactoryPath path)
            => probe.Resolve(requested, path);
    }

    private sealed class AliasFixture(string expectedInput, string canonical, ProviderFactoryPath? refusedPath = null)
        : IProviderResolutionProbe
    {
        public ProviderResolution? Resolve(string? providerKey, ProviderFactoryPath path)
        {
            Assert.Equal(expectedInput, providerKey);
            if (path == refusedPath)
            {
                return new ProviderResolution(null, null, null, "unsupported_provider");
            }

            return canonical switch
            {
                "sqlite" => new("sqlite", "SqliteMcpDatabaseProviderStrategy", "QBrainAi.Storage.SqliteMigrations", null),
                "postgresql" => new("postgresql", "PostgreSqlMcpDatabaseProviderStrategy",
                    "QBrainAi.Storage.PostgreSqlMigrations", null),
                "sqlserver" => new("sqlserver", "SqlServerMcpDatabaseProviderStrategy",
                    "QBrainAi.Storage.SqlServerMigrations", null),
                "dolt" => new("dolt", "DoltMcpDatabaseProviderStrategy", "QBrainAi.Storage.DoltMigrations", null),
                _ => throw new ArgumentOutOfRangeException(nameof(canonical)),
            };
        }
    }
}