using Xunit.Sdk;

namespace NukeBuild.Tests;

/// <summary>Verifies the disposable Dolt fixture's private host-side listener configuration.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Retains the root localhost boundary on native Linux and the established WSL route.</remarks>
public sealed class FederationDoltFixtureNetworkTests
{
    /// <summary>Checks the real launcher's network selection against the independently specified native and WSL routes.</summary>
    /// <param name="provider">The selected SQL provider.</param>
    /// <param name="isLinux">Whether this is a native Linux run.</param>
    /// <param name="isWsl">Whether the Windows runner is configured to use a WSL Docker engine.</param>
    /// <param name="expectedHostNetwork">The expected use of host networking for the fixture.</param>
    [Theory]
    [InlineData("dolt", true, false, true)]
    [InlineData("dolt", false, true, true)]
    [InlineData("postgresql", true, false, false)]
    [InlineData("sqlserver", true, false, false)]
    [InlineData("postgresql", false, true, true)]
    [InlineData("sqlserver", false, true, true)]
    [InlineData("sqlserver", false, false, false)]
    public void SelectsFixtureNetwork(string provider, bool isLinux, bool isWsl, bool expectedHostNetwork)
    {
        var observedHostNetwork = FederationProviderFixtures.UsesHostNetwork(provider, isLinux, isWsl);
        AssertNetwork(expectedHostNetwork, observedHostNetwork);
    }

    /// <summary>Proves the same assertion rejects the previous bridge routing and unwanted network changes.</summary>
    /// <param name="expectedHostNetwork">The independently specified network choice.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectsWrongNetwork(bool expectedHostNetwork)
    {
        Assert.ThrowsAny<XunitException>(() => AssertNetwork(expectedHostNetwork, !expectedHostNetwork));
    }

    /// <summary>Checks the launcher's actual network selection against the test contract.</summary>
    private static void AssertNetwork(bool expected, bool observed) => Assert.Equal(expected, observed);
}
