using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Proves the Dolt connection assertions with independent configured values.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Dolt requires separate transaction-start packets.</remarks>
public sealed class DoltWireCompatibilityMockTests
{
    /// <summary>Accepts disabled pipelining and preserves all other connector options.</summary>
    /// <param name="pipeliningOption">Explicit input setting or the connector's default.</param>
    [Theory]
    [InlineData("")]
    [InlineData(";Pipelining=true")]
    [InlineData(";Pipelining=false")]
    public void AcceptsCompatibleOptions(string pipeliningOption)
    {
        const string response =
            "Server=127.0.0.1;Port=3327;Database=fixture;User ID=tester;Password=\"fake;password\";Pooling=false;Pipelining=false";

        DoltWireCompatibilityContract.AssertOptions(DoltWireCompatibilityContract.Input + pipeliningOption, response);
    }

    /// <summary>Rejects an enabled pipeline, an omitted override, and an unrelated mutation.</summary>
    [Fact]
    public void RejectsIncompatibleOrChangedOptions()
    {
        var input = DoltWireCompatibilityContract.Input;

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => DoltWireCompatibilityContract.AssertOptions(input, input));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            DoltWireCompatibilityContract.AssertOptions(input, input + ";Pipelining=true"));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => DoltWireCompatibilityContract.AssertOptions(input,
            input.Replace("Port=3327", "Port=3328", StringComparison.Ordinal) + ";Pipelining=false"));
    }
}

/// <summary>Binds the proved connector option assertions to QBrain's real context configuration.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Verify the wire compatibility override on both factory paths.
/// Observe the strategy options before the provider adds its mandatory settings, and then inspect the connector.</remarks>
public sealed class DoltWireCompatibilityBindingTests
{
    /// <summary>Disables pipelining while preserving the caller's other Dolt options.</summary>
    /// <param name="path">Real runtime or tooling configuration path.</param>
    /// <param name="pipeliningOption">Explicit input setting or the connector's default.</param>
    [Theory]
    [InlineData(ProviderFactoryPath.Runtime, "")]
    [InlineData(ProviderFactoryPath.Runtime, ";Pipelining=true")]
    [InlineData(ProviderFactoryPath.Runtime, ";Pipelining=false")]
    [InlineData(ProviderFactoryPath.DesignTime, "")]
    [InlineData(ProviderFactoryPath.DesignTime, ";Pipelining=true")]
    [InlineData(ProviderFactoryPath.DesignTime, ";Pipelining=false")]
    public void EnforcesCompatibleOptions(ProviderFactoryPath path, string pipeliningOption)
    {
        var input = DoltWireCompatibilityContract.Input + pipeliningOption;
        string? configured = null;
        MySqlConnectionStringBuilder? effective = null;
        var probe = new ConfiguredProviderResolutionProbe(
            new Dictionary<string, string> { ["dolt"] = input },
            (context, _) =>
            {
                var options = Assert.Single(context.GetService<IDbContextOptions>()
                    .Extensions.OfType<RelationalOptionsExtension>());
                configured = options.ConnectionString;
                var connection = Assert.IsType<MySqlConnection>(context.Database.GetDbConnection());
                effective = new MySqlConnectionStringBuilder(connection.ConnectionString);
            });

        Assert.NotNull(probe.Resolve("dolt", path));
        Assert.NotNull(configured);
        DoltWireCompatibilityContract.AssertOptions(input, configured);
        Assert.NotNull(effective);
        Assert.False(effective.Pipelining);
        // The pinned EF provider independently enforces these two options on its connection.
        Assert.True(effective.AllowUserVariables);
        Assert.False(effective.UseAffectedRows);
    }
}

/// <summary>Asserts the Dolt wire options shared by the scripted and configured paths.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal static class DoltWireCompatibilityContract
{
    /// <summary>Synthetic input with a nondefault port and a quoted password.</summary>
    internal const string Input =
        "Server=127.0.0.1;Port=3327;Database=fixture;User ID=tester;Password=\"fake;password\";Pooling=false";

    /// <summary>Checks the required override and compares every other connector option.</summary>
    /// <param name="requested">The input options supplied by the caller.</param>
    /// <param name="configured">The observed options supplied to the connector.</param>
    internal static void AssertOptions(string requested, string configured)
    {
        var actual = new MySqlConnectionStringBuilder(configured);
        Assert.False(actual.Pipelining);
        actual.Remove("Pipelining");

        var expected = new MySqlConnectionStringBuilder(requested);
        expected.Remove("Pipelining");
        Assert.True(expected.EquivalentTo(actual), "Dolt compatibility changed an unrelated connection option.");
    }
}
