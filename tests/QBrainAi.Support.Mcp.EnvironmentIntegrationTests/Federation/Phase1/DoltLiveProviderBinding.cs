using System.Globalization;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Tests.Federation.Phase1;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Binds provider selection to independent SQL probes through the real configured contexts.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public sealed partial class DoltProviderCompatibilityTests
{
    /// <summary>Resolves the canonical provider and queries its engine identity via each actual configuration path.</summary>
    [Theory]
    [InlineData("sqlite", "SELECT sqlite_version()", "3.53.3")]
    [InlineData("postgresql", "SELECT current_setting('server_version_num')", "180001")]
    [InlineData("sqlserver", "SELECT CONVERT(varchar(32), SERVERPROPERTY('ProductVersion'))", "17.0.5065.9")]
    [InlineData("dolt", "SELECT DOLT_VERSION()", "2.7.4")]
    public void ProviderConfigurationReachesThePinnedDatabase(string provider, string versionSql, string expectedVersion)
    {
        var connection = provider switch
        {
            "sqlite" => "Data Source=:memory:",
            "postgresql" => ReadFixtureSetting("MCP_TEST_POSTGRES_CONNECTION"),
            "sqlserver" => ReadFixtureSetting("MCP_TEST_SQLSERVER_CONNECTION"),
            "dolt" => new FederationDoltContractStore().ConnectionString(null),
            _ => throw new ArgumentOutOfRangeException(nameof(provider)),
        };

        var calls = 0;
        var probe = new ConfiguredProviderResolutionProbe(
            new Dictionary<string, string>(StringComparer.Ordinal) { [provider] = connection }, ObserveConnection);
        DoltProviderResolutionContract.AssertProvider(provider, probe);
        Assert.Equal(2, calls);

        void ObserveConnection(McpDbContext context, string actualProvider)
        {
            Assert.Equal(provider, actualProvider);
            context.Database.OpenConnection();
            using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = versionSql;
            Assert.Equal(expectedVersion, Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture));
            command.CommandText = "SELECT 1";
            Assert.Equal(1, Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture));
            calls++;
        }
    }

    /// <summary>Requires the configured test connection without disclosing its contents.</summary>
    private static string ReadFixtureSetting(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"The federation provider lane must supply {name}.");
}
