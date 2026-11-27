namespace NukeBuild.Tests;

/// <summary>Exercises the production Windows SQL readiness policy through the same mock-gate scenarios and assertions.</summary>
/// <remarks>2026-11-27, TR-MCP-NUKE-019 and TEST-MCP-NUKE-019, ac-IntegrationRunsWithoutElevation and ac-InvalidSqlFixtureFailsBeforeDiscovery.</remarks>
public sealed class WindowsIntegrationSqlPreflightBindingTests
{
    /// <summary>Runs the production preparation boundary with a scripted, observable provider probe.</summary>
    /// <param name="caseId">Stable case ID from the independent prerequisite contract.</param>
    [Theory]
    [InlineData("default-installed")]
    [InlineData("default-minimum-version")]
    [InlineData("override-available-without-localdb")]
    [InlineData("blank-override")]
    [InlineData("default-missing")]
    [InlineData("default-too-old")]
    [InlineData("override-invalid")]
    [InlineData("override-unavailable")]
    public void ProductionPrerequisiteMatchesContract(string caseId)
        => WindowsIntegrationSqlPreflightContract.AssertCase(caseId, (scenario, probe, observe) =>
        {
            try
            {
                WindowsIntegrationSqlPreflight.BeforeProviderProvisioning(
                    scenario.Setting, probe, () => observe("discover"));
                return null;
            }
            catch (InvalidOperationException error)
            {
                return error.Message;
            }
        });

    /// <summary>Verifies that the real binding includes every case exercised before the production change.</summary>
    [Fact]
    public void TheoryCoversEveryNamedCase()
        => InlineTheoryCoverage.AssertRows<WindowsIntegrationSqlPreflightBindingTests>(
            nameof(ProductionPrerequisiteMatchesContract), WindowsIntegrationSqlPreflightContract.CaseIds);
}
