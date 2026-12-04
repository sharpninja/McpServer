namespace QBrainAi.Repl.Core.Tests;

/// <summary>Checks the same-build executable layouts expected by the owned REPL integration fixture.</summary>
/// <remarks>2026-11-26, FR-MCP-TESTRESOURCE-001 ac-fr-mcp-testresource-001-outputs; checked-in TR-MCP-NUKE-019 AC-6 (historical): verify the scratch process selects a runnable output and retains its existing ownership.</remarks>
public sealed partial class ScratchChildAssemblyContractTests
{
    /// <summary>Accepts exact prescribed results and rejects plausible wrong paths and false refusals.</summary>
    [Fact]
    public void ScriptedResultsDiscriminateIncompleteCopiesAndWrongPivots()
    {
        int?[] scriptedSelections = [0, 0, null, null, 0, 0, null];
        var nextSelection = 0;
        AssertLayoutContract(row => scriptedSelections[nextSelection++] is { } index
            ? row.RunnableAssemblies[index]
            : null);
        Assert.Equal(scriptedSelections.Length, nextSelection);
        foreach (var row in Layouts())
        {
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertLayout(row, _ => row.WrongAssembly));
        }
    }

    /// <summary>Applies the same fixed layout observations to the shared executable selector.</summary>
    [Fact]
    public void ProductionSelectorSatisfiesTheSameLayoutContract()
        => AssertLayoutContract(row => QBrainAi.Tests.Shared.ScratchChildAssembly.Resolve(
            row.Repository, row.TestOutput, row.TestProject, row.ChildProject,
            candidate => row.RunnableAssemblies.Contains(candidate, StringComparer.Ordinal)));

    /// <summary>Runs the fixed layout assertions against one implementation provider.</summary>
    /// <param name="resolve">The executable selector under test.</param>
    private static void AssertLayoutContract(Func<Layout, string?> resolve)
    {
        foreach (var row in Layouts())
        {
            AssertLayout(row, resolve);
        }
    }

    /// <summary>Asserts the exact candidate or refusal for the independently pinned observation.</summary>
    /// <param name="row">The build and test-output paths and expected result.</param>
    /// <param name="resolve">The executable selector under test.</param>
    private static void AssertLayout(Layout row, Func<Layout, string?> resolve)
    {
        Assert.Equal(row.ExpectedAssembly, resolve(row));
    }

    /// <summary>Defines successful and refused layouts with truth values independent of the selector.</summary>
    /// <returns>The build-output observations in path precedence order.</returns>
    private static IEnumerable<Layout> Layouts()
    {
        const string testProject = "QBrainAi.Repl.IntegrationTests";
        const string repl = "QBrainAi.Repl.Host";
        const string support = "QBrainAi.Support.Mcp";
        var root = Path.GetFullPath("fixture-repository");
        var artifactsBin = Path.GetFullPath("fixture-artifacts/bin");
        var testOutput = Path.Combine(artifactsBin, testProject, "debug");
        var expectedSdk = Path.Combine(artifactsBin, repl, "debug", repl + ".dll");
        var wrongPivot = Path.Combine(artifactsBin, repl, "release", repl + ".dll");
        var sdkCopy = Path.Combine(testOutput, repl + ".dll");
        var oldTestOutput = Path.Combine(root, "tests", testProject, "bin", "Debug", "net10.0");
        var expectedLegacy = Path.Combine(root, "src", repl, "bin", "Debug", "net10.0", repl + ".dll");
        var oldCopy = Path.Combine(oldTestOutput, repl + ".dll");
        var customPivot = Path.Combine(artifactsBin, testProject, "staging_net10.0");
        var expectedCustom = Path.Combine(artifactsBin, support, "staging_net10.0", support + ".dll");

        yield return new(root, testOutput, testProject, repl, [expectedSdk, wrongPivot], expectedSdk, sdkCopy);
        yield return new(root, customPivot, testProject, support, [expectedCustom], expectedCustom, null);
        yield return new(root, testOutput, testProject, repl, [wrongPivot, expectedLegacy], null, wrongPivot);
        yield return new(root, testOutput, testProject, repl, [sdkCopy], null, sdkCopy);
        yield return new(root, oldTestOutput, testProject, repl, [expectedLegacy, oldCopy], expectedLegacy, oldCopy);
        yield return new(root, oldTestOutput, testProject, repl, [oldCopy], oldCopy, null);
        yield return new(root, oldTestOutput, testProject, repl, [], null, oldCopy);
    }

    /// <summary>Defines observations for one executable resolution case.</summary>
    /// <param name="Repository">The disposable fixture's checkout root.</param>
    /// <param name="TestOutput">The test DLL's containing directory.</param>
    /// <param name="TestProject">The current test assembly's project name.</param>
    /// <param name="ChildProject">The framework-dependent child executable's project name.</param>
    /// <param name="RunnableAssemblies">The files with a complete runtime graph.</param>
    /// <param name="ExpectedAssembly">The expected exact candidate, or no candidate on refusal.</param>
    /// <param name="WrongAssembly">A purposely wrong choice used as a negative control.</param>
    private sealed record Layout(string Repository, string TestOutput, string TestProject, string ChildProject,
        string[] RunnableAssemblies, string? ExpectedAssembly, string? WrongAssembly);
}
