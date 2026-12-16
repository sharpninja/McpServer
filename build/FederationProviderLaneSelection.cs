using System.Xml.Linq;

/// <summary>Accounts for every named federation case in discovery and in its real VSTest result.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// Compares exact case names, including the displayed arguments of theory rows.</remarks>
internal static class FederationProviderLaneSelection
{
    internal const string Project = "QBrainAi.Support.Mcp.EnvironmentIntegrationTests";
    internal const string Category = "FederationProviders";
    internal const string Exclusion = "Category!=" + Category;
    internal const string RequiredProviders = "sqlite,postgresql,sqlserver,dolt";

    private static readonly string[] s_classes =
    [
        Project + ".Federation.Phase1.DoltBranchIsolationTests",
        Project + ".Federation.Phase1.DoltCommitBoundaryTests",
        Project + ".Federation.Phase1.DoltProviderCompatibilityTests",
        Project + ".Federation.Phase1.DoltRemoteAuthorizationTests",
        // 2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject, TR-MCP-FEDERATION-003, TEST-MCP-224.
        Project + ".Federation.Phase5.FederationHubPublicRepositoryBindingTests",
        // 2026-12-11: FR-MCP-185 ac-RevokedCredentialFailsFetchAndPublish, TR-MCP-FEDERATION-012, TEST-MCP-233.
        Project + ".Federation.Phase5.FederationHubIdentityBindingTests",
        // 2026-12-16: TASK-FEDPH6-006, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
        // Keep the tagged Phase 6 incoming owner cases in exact discovery and TRX membership checks.
        Project + ".Federation.Phase6.FederationIncomingOwnerApplyTests",
    ];

    /// <summary>Requires one occurrence of each canonical provider before provisioning.</summary>
    internal static void RequireProviders(string? providers)
    {
        var actual = providers?.Split(',', StringSplitOptions.TrimEntries) ?? [];
        var expected = RequiredProviders.Split(',');
        if (!expected.Order(StringComparer.Ordinal).SequenceEqual(actual.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw new ArgumentException($"--providers must name each provider once: {RequiredProviders}.", nameof(providers));
    }

    /// <summary>Requires the provider filter to select every maintained case and both other filters to exclude them.</summary>
    internal static string[] CheckDiscovery(
        IReadOnlyList<string> available, IReadOnlyList<string> selected,
        IReadOnlyList<string> unit, IReadOnlyList<string> migration)
    {
        var expected = available.Where(IsProviderCase).Order(StringComparer.Ordinal).ToArray();
        foreach (var testClass in s_classes)
        {
            if (!expected.Any(name => IsCaseOf(name, testClass)))
                throw new InvalidOperationException($"Provider class '{testClass}' discovered no cases.");
        }

        if (expected.Length != expected.Distinct(StringComparer.Ordinal).Count())
            throw new InvalidOperationException("Federation discovery returned duplicate provider case identities.");
        RequireExact(expected, selected, "provider discovery");
        var overlapping = unit.Concat(migration).Where(IsProviderCase).ToArray();
        RequireExact([], overlapping, "unit and migration exclusion");
        return expected;
    }

    /// <summary>Joins the real test IDs to their declaring classes and verifies each discovered case passed once.</summary>
    internal static void CheckResults(string[] expected, string trx)
    {
        var violation = IntegrationLaneExecution.CheckTrx(Project, trx);
        if (violation is not null)
            throw new InvalidOperationException(violation);

        var run = XDocument.Parse(trx).Root ?? throw new InvalidOperationException("Missing TRX test run.");
        var ns = run.Name.Namespace;
        var definitions = run.Element(ns + "TestDefinitions")?.Elements(ns + "UnitTest")
            .ToDictionary(
                test => (string?)test.Attribute("id") ?? throw new InvalidOperationException("TRX definition omitted its ID."),
                test => (string?)test.Element(ns + "TestMethod")?.Attribute("className"),
                StringComparer.Ordinal) ?? throw new InvalidOperationException("Missing TRX test definitions.");
        var results = run.Element(ns + "Results")?.Elements(ns + "UnitTestResult")
            ?? throw new InvalidOperationException("Missing TRX test results.");
        var identities = results.Select(result =>
        {
            var id = (string?)result.Attribute("testId");
            var name = (string?)result.Attribute("testName");
            if (id is null || name is null
                || !definitions.TryGetValue(id, out var testClass) || testClass is null
                || !s_classes.Contains(testClass, StringComparer.Ordinal)
                || !IsCaseOf(name, testClass)
                || (string?)result.Attribute("outcome") != "Passed")
                throw new InvalidOperationException($"Unexpected declaring class or outcome for federation case '{name}'.");

            return name;
        }).ToArray();

        RequireExact(expected, identities, "TRX");
    }

    /// <summary>Compares case inventories as multisets and identifies the actual missing or extra names.</summary>
    private static void RequireExact(string[] expected, IEnumerable<string> actual, string stage)
    {
        var observed = actual.Order(StringComparer.Ordinal).ToArray();
        if (expected.SequenceEqual(observed, StringComparer.Ordinal))
            return;

        var missing = expected.Except(observed, StringComparer.Ordinal);
        var unexpected = observed.Except(expected, StringComparer.Ordinal);
        throw new InvalidOperationException(
            $"Federation {stage} expected {expected.Length} cases and observed {observed.Length}. " +
            $"Missing: [{string.Join(", ", missing)}]. Unexpected: [{string.Join(", ", unexpected)}].");
    }

    /// <summary>Checks membership using the exact declaring class boundary.</summary>
    private static bool IsProviderCase(string name) => s_classes.Any(testClass => IsCaseOf(name, testClass));

    /// <summary>Matches a method of the given fully qualified class, including a theory row.</summary>
    private static bool IsCaseOf(string name, string testClass) => name.StartsWith(testClass + ".", StringComparison.Ordinal);
}
