namespace NukeBuild.Tests;

/// <summary>Proves the operator's opt-in test exclusion before applying it to the Nuke lanes.</summary>
/// <remarks>2026-12-17: PLAN-FEDDOLT-001 verification scope, TR-MCP-NUKE-019/020. The operator excluded Ollama tests.</remarks>
public sealed class OperatorProviderExclusionContractTests
{
    // Scripted filter from the independently inventoried test subjects and names.
    private const string ScriptedExclusion =
        "FullyQualifiedName!~Ollama" +
        "&FullyQualifiedName!~.BrainSlotChatClientFactoryTests.ExtractOpenAiCompatibleMessageText_" +
        "&FullyQualifiedName!~.IntegrationLaneExecutionContractTests.ScriptedLinuxWorker_" +
        "&FullyQualifiedName!~.IntegrationLaneExecutionBindingTests.ProductionLinuxWorker_" +
        "&FullyQualifiedName!~.IntegrationLaneDetachedWorkerTests.LinuxWorker_ClosesParentPipesAndKeepsLogging";

    /// <summary>Checks that matching cases leave the selected inventory and that applicability is opt-in.</summary>
    [Fact]
    public void ScriptedScopePreservesTheBaselineAndOtherCases()
    {
        AssertSelection((filter, excluded) => excluded ? filter + "&" + ScriptedExclusion : filter);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSelection((filter, _) => filter));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertSelection((filter, _) => filter + "&" + ScriptedExclusion));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertSelection((filter, excluded) => excluded ? filter + "&FullyQualifiedName!~Ollama" : filter));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertSelection((filter, excluded) => excluded
                ? filter + "&" + ScriptedExclusion + "&FullyQualifiedName!~.BrainSlotChatClientFactoryTests."
                : filter));
    }

    /// <summary>Binds the same expectations to the real runner filter and both supported hosts' lane composition.</summary>
    [Fact]
    public void RunScopePreservesTheBaselineAndOtherCases()
    {
        AssertSelection(OllamaTestScope.Apply);

        var projects = IntegrationLaneExecutionContractTests.Projects;
        foreach (var host in new[] { IntegrationLaneHost.Windows, IntegrationLaneHost.Linux })
        {
            var baseline = IntegrationLaneExecution.Compose(projects, host);
            var excluded = IntegrationLaneExecution.Compose(projects, host, excludeOllamaTests: true);
            Assert.Equal(baseline.Select(run => run.Name), excluded.Select(run => run.Name));
            Assert.All(baseline.Zip(excluded), pair =>
            {
                Assert.Equal(OllamaTestScope.Apply(pair.First.Filter, true), pair.Second.Filter);
                Assert.Contains(pair.Second.Filter, pair.Second.LogLine, StringComparison.Ordinal);
            });

            var group = new[] { $"{projects[0].Name}:BrainSlotChatClientFactoryTests" };
            var normalGroup = Assert.Single(TestGroupExecution.Compose(group, projects, host));
            var excludedGroup = Assert.Single(TestGroupExecution.Compose(group, projects, host, excludeOllamaTests: true));
            Assert.Equal(normalGroup.Classes, excludedGroup.Classes);
            Assert.Equal(OllamaTestScope.Apply(normalGroup.Run.Filter, true), excludedGroup.Run.Filter);
        }
    }

    /// <summary>Verifies the composed runner inputs using named cases with fixed inclusion expectations.</summary>
    internal static void AssertSelection(Func<string, bool, string> compose)
    {
        const string baseline = "Category!=Integration";
        Assert.Equal(baseline, compose(baseline, false));
        var clauses = compose(baseline, true).Split('&');
        Assert.Equal(baseline, clauses[0]);
        var exclusions = clauses.Skip(1).Select(clause =>
        {
            Assert.StartsWith("FullyQualifiedName!~", clause, StringComparison.Ordinal);
            return clause["FullyQualifiedName!~".Length..];
        }).ToArray();

        string[] omitted =
        [
            "Tests.OllamaServerControllerTests.FiltersOutOtherProcesses",
            "Tests.QuadBrainOllamaEndpointIntegrationTests.ReportsStatus",
            "Tests.BrainSlotChatClientFactoryTests.ExtractOpenAiCompatibleMessageText_WhenContentPresent_ReturnsContent",
            "Tests.IntegrationLaneExecutionContractTests.ScriptedLinuxWorker_SatisfiesContractAndRejectsInheritedPipes",
            "Tests.IntegrationLaneExecutionBindingTests.ProductionLinuxWorker_SatisfiesMockGatedContract",
            "Tests.IntegrationLaneDetachedWorkerTests.LinuxWorker_ClosesParentPipesAndKeepsLogging",
        ];
        string[] kept =
        [
            "Tests.FederationOwnerManagementNativeBindingTests.ProtectedLifecycleRetainsExactOwnerAndRejectsTheOldCredential",
            "Tests.OwnedDatabaseSelectionTests.RefusesExternalDatabase",
            "Tests.BrainSlotChatClientFactoryTests.BuildOpenAiCompatibleRequestJson_WhenTemperatureSupplied_IncludesTemperature",
            "Tests.IntegrationLaneExecutionBindingTests.ProductionTrxCheck_SatisfiesMockGatedContract",
        ];
        Assert.All(omitted, name => Assert.Contains(exclusions, clause => name.Contains(clause, StringComparison.OrdinalIgnoreCase)));
        Assert.All(kept, name => Assert.DoesNotContain(exclusions, clause => name.Contains(clause, StringComparison.OrdinalIgnoreCase)));
    }
}
