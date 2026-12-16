namespace NukeBuild.Tests;

/// <summary>Independent observations for the Phase 1 provider lane from fixture preflight through TRX.</summary>
/// <remarks>2026-12-04, TASK-FEDPH1-003, FR-MCP-186 FourProvidersResolve, TR-MCP-FEDERATION-013,
/// TEST-MCP-234: establish the lane contract before binding the Nuke target, discovery and provider fixtures.
/// Mock rows use synthetic case identities and pins. The native gate requires live observations and independently
/// accepted host pins.</remarks>
internal static class FederationProviderLaneContract
{
    /// <summary>The canonical command-line value. Each provider must occur exactly once.</summary>
    internal const string Roster = "sqlite,postgresql,sqlserver,dolt";

    /// <summary>The test project that will own the retained provider and remote assertions.</summary>
    internal const string Project = "QBrainAi.Support.Mcp.EnvironmentIntegrationTests";

    /// <summary>The isolated discovery category for the maintained provider and remote assertions.</summary>
    /// <remarks>Retain Category=Integration for project ownership. Both Test and MigrationIntegrationTests
    /// must exclude Category=FederationProviders in their runner filters.</remarks>
    internal const string Category = "FederationProviders";

    /// <summary>The exact fully qualified class set maintained by the provider lane.</summary>
    /// <remarks>2026-12-16, TASK-FEDPH6-006, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// Retain the Phase 5 classes and require the tagged Phase 6 incoming owner fixture.</remarks>
    internal static readonly string[] Classes =
    [
        Project + ".Federation.Phase1.DoltProviderCompatibilityTests",
        Project + ".Federation.Phase1.DoltBranchIsolationTests",
        Project + ".Federation.Phase1.DoltCommitBoundaryTests",
        Project + ".Federation.Phase1.DoltRemoteAuthorizationTests",
        Project + ".Federation.Phase5.FederationHubPublicRepositoryBindingTests",
        Project + ".Federation.Phase5.FederationHubIdentityBindingTests",
        Project + ".Federation.Phase6.FederationIncomingOwnerApplyTests",
    ];

    /// <summary>The accepted identity for a provider fixture on one host.</summary>
    /// <param name="Provider">Canonical provider identifier.</param>
    /// <param name="Version">Accepted image tag or native/package version.</param>
    /// <param name="ImmutableIdentity">Accepted image digest or native/package checksum.</param>
    internal sealed record Pin(string Provider, string Version, string ImmutableIdentity);

    /// <summary>An observation from probing the current host.</summary>
    /// <param name="Host">The host which supplied the observation.</param>
    /// <param name="Pin">The measured provider identity.</param>
    /// <param name="Ready">Whether the required live probe succeeded.</param>
    /// <param name="ReadinessEvidence">Run-linked evidence from the probe.</param>
    internal sealed record Fixture(string Host, Pin Pin, bool Ready, string ReadinessEvidence);

    /// <summary>The structured case identity from discovery and execution, including the theory row when applicable.</summary>
    /// <param name="Class">Fully qualified class from the test adapter.</param>
    /// <param name="Identity">Stable case identity correlating discovery to an executed result.</param>
    internal sealed record TestCase(string Class, string Identity);

    /// <summary>One observed test result.</summary>
    /// <param name="Case">Case identity joined to its executed result.</param>
    /// <param name="Outcome">Exact reported outcome.</param>
    internal sealed record ProviderCaseResult(TestCase Case, string Outcome);

    /// <summary>The observations from the command boundary, with the actual stage order recorded by its adapters.</summary>
    /// <param name="Host">The executing host.</param>
    /// <param name="RunId">The caller-supplied artifact run identifier.</param>
    /// <param name="Providers">The canonical provider identifiers admitted by preflight.</param>
    /// <param name="Error">A concrete failure diagnostic, absent on success.</param>
    /// <param name="Stages">Chronological stages recorded at their call sites.</param>
    /// <param name="Fixtures">Measured provider fixture identity and readiness.</param>
    /// <param name="ProjectName">The project passed to the runner.</param>
    /// <param name="ProviderCategory">The category used to discover and select provider cases.</param>
    /// <param name="Available">Unfiltered cases discovered in the owning project.</param>
    /// <param name="Selected">Cases discovered with the provider lane's execution filter.</param>
    /// <param name="Unit">The unit runner's selected case identities.</param>
    /// <param name="Migration">The migration runner's selected case identities.</param>
    /// <param name="Results">All results recorded for the single provider execution.</param>
    internal sealed record Observation(
        string Host,
        string RunId,
        string[] Providers,
        string? Error,
        string[] Stages,
        Fixture[] Fixtures,
        string ProjectName,
        string ProviderCategory,
        TestCase[] Available,
        TestCase[] Selected,
        TestCase[] Unit,
        TestCase[] Migration,
        ProviderCaseResult[] Results);

    /// <summary>Checks the complete success path against independent host pins and adapter discovery.</summary>
    internal static void AssertAccepted(string host, string runId, Pin[] expectedPins, Observation observed)
    {
        Assert.Null(observed.Error);
        Assert.Equal(host, observed.Host);
        Assert.Equal(runId, observed.RunId);
        var canonicalProviders = Roster.Split(',');
        Assert.Equal(canonicalProviders, observed.Providers);
        Assert.Equal(canonicalProviders.Order(StringComparer.Ordinal),
            expectedPins.Select(pin => pin.Provider).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "fixtures", "discovery", "execute" }, observed.Stages);
        Assert.Equal(expectedPins.OrderBy(pin => pin.Provider, StringComparer.Ordinal),
            observed.Fixtures.Select(fixture => fixture.Pin).OrderBy(pin => pin.Provider, StringComparer.Ordinal));
        Assert.All(observed.Fixtures, fixture =>
        {
            Assert.Equal(host, fixture.Host);
            Assert.True(fixture.Ready, fixture.Pin.Provider);
            Assert.False(string.IsNullOrWhiteSpace(fixture.ReadinessEvidence), fixture.Pin.Provider);
        });

        Assert.Equal(Project, observed.ProjectName);
        Assert.Equal(Category, observed.ProviderCategory);
        var expectedCases = observed.Available.Where(test => Classes.Contains(test.Class, StringComparer.Ordinal)).ToArray();
        var expectedClasses = expectedCases.Select(test => test.Class).Distinct(StringComparer.Ordinal);
        Assert.Equal(Classes.Order(StringComparer.Ordinal), expectedClasses.Order(StringComparer.Ordinal));
        AssertExactCases(expectedCases, observed.Selected);
        Assert.DoesNotContain(observed.Unit, test => Classes.Contains(test.Class, StringComparer.Ordinal));
        Assert.DoesNotContain(observed.Migration, test => Classes.Contains(test.Class, StringComparer.Ordinal));
        AssertExactCases(expectedCases, observed.Results.Select(result => result.Case));
        Assert.All(observed.Results, result => Assert.Equal("Passed", result.Outcome));
    }

    /// <summary>Checks the failure diagnostic and proves that the rejected preflight never executes tests.</summary>
    internal static void AssertRefused(string diagnostic, string[] expectedStages, Observation observed)
    {
        Assert.NotNull(observed.Error);
        Assert.Contains(diagnostic, observed.Error, StringComparison.Ordinal);
        Assert.Equal(expectedStages, observed.Stages);
        Assert.Empty(observed.Results);
    }

    /// <summary>Compares all identities with ordinal semantics while detecting duplicate or missing rows.</summary>
    private static void AssertExactCases(TestCase[] expected, IEnumerable<TestCase> actual)
    {
        Assert.All(expected, test => Assert.False(string.IsNullOrWhiteSpace(test.Identity)));
        Assert.Equal(expected.Length, expected.Distinct().Count());
        Assert.Equal(
            expected.OrderBy(test => test.Class, StringComparer.Ordinal).ThenBy(test => test.Identity, StringComparer.Ordinal),
            actual.OrderBy(test => test.Class, StringComparer.Ordinal).ThenBy(test => test.Identity, StringComparer.Ordinal));
    }
}