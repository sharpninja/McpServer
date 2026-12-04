namespace NukeBuild.Tests;

/// <summary>Proves the Windows SQL integration prerequisite assertions against independent scripted observations.</summary>
/// <remarks>
/// 2026-11-27, FR-MCP-BUILD-001, TR-MCP-NUKE-019 and TEST-MCP-NUKE-019,
/// ac-IntegrationRunsWithoutElevation and ac-InvalidSqlFixtureFailsBeforeDiscovery.
/// Establishes discovery order, exact fixture choice, safe diagnostics and the refusal of privileged actions.
/// </remarks>
public sealed class WindowsIntegrationSqlPreflightMockGateTests
{
    /// <summary>Exercises every approved positive or fail-closed scenario through the shared assertions.</summary>
    /// <param name="caseId">Stable ID of the fixture-selection case.</param>
    [Theory]
    [InlineData("default-installed")]
    [InlineData("default-minimum-version")]
    [InlineData("override-available-without-localdb")]
    [InlineData("blank-override")]
    [InlineData("default-missing")]
    [InlineData("default-too-old")]
    [InlineData("override-invalid")]
    [InlineData("override-unavailable")]
    public void ScriptedPrerequisiteMatchesContract(string caseId)
        => WindowsIntegrationSqlPreflightContract.AssertCase(caseId, Observe);

    /// <summary>Checks that the mock theory covers the complete named matrix.</summary>
    [Fact]
    public void TheoryCoversEveryNamedCase()
        => InlineTheoryCoverage.AssertRows<WindowsIntegrationSqlPreflightMockGateTests>(
            nameof(ScriptedPrerequisiteMatchesContract), WindowsIntegrationSqlPreflightContract.CaseIds);

    /// <summary>Proves the assertions detect a corrupted success, failure, or process boundary.</summary>
    /// <param name="caseId">Case under corruption.</param>
    /// <param name="fault">Exact operation or report field to corrupt.</param>
    [Theory]
    [InlineData("default-installed", "install-package")]
    [InlineData("default-installed", "register-service")]
    [InlineData("default-installed", "elevate")]
    [InlineData("default-installed", "change-machine-state")]
    [InlineData("default-installed", "skip-probe")]
    [InlineData("default-installed", "change-default-timeout")]
    [InlineData("default-installed", "missing-default-section")]
    [InlineData("default-installed", "duplicate-default-section")]
    [InlineData("default-installed", "discover-before-probe")]
    [InlineData("default-missing", "discover-on-failure")]
    [InlineData("default-too-old", "omit-hint")]
    [InlineData("override-invalid", "fall-back")]
    [InlineData("override-unavailable", "disclose-connection")]
    [InlineData("override-available-without-localdb", "rewrite-connection")]
    public void DeliberateCorruptionFailsTheContract(string caseId, string fault)
    {
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => WindowsIntegrationSqlPreflightContract.AssertCase(
            caseId, (scenario, probe, observe) =>
            {
                if (fault is "install-package" or "register-service" or "elevate" or "change-machine-state")
                    observe(fault);

                if (fault is "discover-before-probe" or "discover-on-failure")
                    observe("discover");

                if (fault == "skip-probe")
                {
                    observe("discover");
                    return null;
                }

                if (fault is "change-default-timeout" or "missing-default-section" or "duplicate-default-section")
                {
                    const string timeout = ";connect timeout=120";
                    const string connection = WindowsIntegrationSqlPreflightContract.DefaultConnection;
                    _ = probe(fault switch
                    {
                        "change-default-timeout" => connection.Replace(timeout, ";connect timeout=1", StringComparison.Ordinal),
                        "missing-default-section" => connection.Replace(timeout, string.Empty, StringComparison.Ordinal),
                        _ => connection + timeout,
                    });
                    return null;
                }

                if (fault == "rewrite-connection")
                    return Observe(scenario with { Setting = scenario.Setting + ";Timeout=1" }, probe, observe);

                var diagnostic = Observe(scenario, probe, observe);
                return fault switch
                {
                    "omit-hint" => "Unavailable.",
                    "fall-back" => probe(WindowsIntegrationSqlPreflightContract.DefaultConnection) is null ? diagnostic : null,
                    "disclose-connection" => diagnostic + " " + scenario.Setting,
                    _ => diagnostic,
                };
            }));
    }

    private static string? Observe(
        WindowsIntegrationSqlPreflightContract.Scenario scenario, Func<string, Version?> probe, Action<string> observe)
    {
        const string reorderedDefault = @"connect timeout=120;data source=(localdb)\MSSQLLocalDB;trust server certificate=True;integrated security=True";
        switch (scenario.Id)
        {
            case "default-installed":
            case "default-minimum-version":
            case "blank-override":
                _ = probe(reorderedDefault);
                observe("discover");
                return null;
            case "override-available-without-localdb":
                _ = probe(scenario.Setting!);
                observe("discover");
                return null;
            case "default-missing":
            case "default-too-old":
                _ = probe(reorderedDefault);
                return "A supported LocalDB instance or MCP_TEST_SQLSERVER_CONNECTION is required.";
            case "override-invalid":
            case "override-unavailable":
                _ = probe(scenario.Setting!);
                return "MCP_TEST_SQLSERVER_CONNECTION did not identify a usable SQL fixture.";
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }
}

/// <summary>Defines the independent fixture observations and common assertions for mock and real bindings.</summary>
/// <remarks>2026-11-27, TR-MCP-NUKE-019 and TEST-MCP-NUKE-019, ac-IntegrationRunsWithoutElevation and ac-InvalidSqlFixtureFailsBeforeDiscovery.</remarks>
internal static class WindowsIntegrationSqlPreflightContract
{
    /// <summary>Existing LocalDB default, expressed independently of the code under verification.</summary>
    internal const string DefaultConnection = @"data source=(localdb)\MSSQLLocalDB;integrated security=True;trust server certificate=True;connect timeout=120";

    private const string Override = "Server=phase0-test-fixture;User ID=fixture;Password=mock-credential-sentinel";
    private const string InvalidOverride = "not-a-connection-string;mock-credential-sentinel";

    /// <summary>One contract input, its scripted fixture observations and the expected observable outcome.</summary>
    /// <param name="Id">Stable case ID.</param>
    /// <param name="Setting">Original operator setting passed to the resolver.</param>
    /// <param name="LocalVersion">Engine version returned by the simulated default fixture.</param>
    /// <param name="ExplicitVersion">Engine version returned by the simulated explicitly selected fixture.</param>
    /// <param name="ExpectedCalls">Exact ordered observation trace.</param>
    /// <param name="DiagnosticHint">Expected safe message substring, or null on success.</param>
    internal sealed record Scenario(
        string Id, string? Setting, Version? LocalVersion, Version? ExplicitVersion, string[] ExpectedCalls, string? DiagnosticHint);

    private static readonly Scenario[] Scenarios =
    [
        new("default-installed", null, new Version(17, 0), null, ["default", "discover"], null),
        new("default-minimum-version", null, new Version(15, 0), null, ["default", "discover"], null),
        new("override-available-without-localdb", Override, null, new Version(17, 0), ["explicit", "discover"], null),
        new("blank-override", "  \t", new Version(16, 0), null, ["default", "discover"], null),
        new("default-missing", null, null, null, ["default"], "LocalDB"),
        new("default-too-old", null, new Version(14, 0), null, ["default"], "LocalDB"),
        new("override-invalid", InvalidOverride, new Version(17, 0), null, ["explicit"], "MCP_TEST_SQLSERVER_CONNECTION"),
        new("override-unavailable", Override, new Version(17, 0), null, ["explicit"], "MCP_TEST_SQLSERVER_CONNECTION"),
    ];

    /// <summary>Stable IDs used identically by mock and real binding theories.</summary>
    internal static string[] CaseIds => Scenarios.Select(scenario => scenario.Id).ToArray();

    /// <summary>Asserts the exact probe and discovery trace and checks that diagnostic values remain private.</summary>
    /// <param name="caseId">Scenario to exercise.</param>
    /// <param name="run">Mock or bound provisioner runner using the supplied scripted SQL probe.</param>
    internal static void AssertCase(string caseId, Func<Scenario, Func<string, Version?>, Action<string>, string?> run)
    {
        var scenario = Assert.Single(Scenarios, row => row.Id == caseId);
        var calls = new List<string>();
        var diagnostic = run(scenario, connection =>
        {
            if (IsDefaultConnection(connection))
            {
                calls.Add("default");
                return scenario.LocalVersion;
            }

            Assert.Equal(scenario.Setting, connection);
            calls.Add("explicit");
            return scenario.ExplicitVersion;
        }, calls.Add);
        Assert.Equal(scenario.ExpectedCalls, calls);
        if (scenario.DiagnosticHint is null)
        {
            Assert.Null(diagnostic);
        }
        else
        {
            Assert.Contains(scenario.DiagnosticHint, diagnostic, StringComparison.Ordinal);
            Assert.Contains("MCP_TEST_SQLSERVER_CONNECTION", diagnostic, StringComparison.Ordinal);
            Assert.DoesNotContain("mock-credential-sentinel", diagnostic, StringComparison.Ordinal);
            Assert.DoesNotContain("phase0-test-fixture", diagnostic, StringComparison.Ordinal);
        }
    }

    private static bool IsDefaultConnection(string connection)
    {
        const StringSplitOptions options = StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries;
        var expectedSections = DefaultConnection.Split(';', options);
        var actualSections = connection.Split(';', options);
        return expectedSections.Length == actualSections.Length &&
            expectedSections.All(section => actualSections.Contains(section, StringComparer.OrdinalIgnoreCase));
    }
}
