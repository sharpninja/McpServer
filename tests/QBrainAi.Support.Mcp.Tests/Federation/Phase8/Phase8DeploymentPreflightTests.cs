using Xunit.Sdk;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8DeploymentPreflightContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Proves the deployment assertions discriminate refusal at the required boundary.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch and ac-Phase8DirtyDraftRefusedBeforeBinarySwap.</remarks>
public sealed class Phase8DeploymentPreflightTests
{
    /// <summary>Checks the two independent refusals and an exact positive readiness control.</summary>
    [Theory]
    [InlineData("dirty", 409, "protected draft")]
    [InlineData("unattested", 409, "unpublished")]
    [InlineData("ready", 200, "unpublished")]
    public void NukeDeploymentRefusesDirtyOrUnattestedFixtureBeforeAnyMutation(string scenario, int status, string title)
    {
        var before = new Contract.Snapshot("original-binary", "staged-binary", "owned-service", "schema2", "A1", "F1", "dirty-root", title);
        Contract.AssertPreflight(scenario, new(scenario, 1, status, false, false, before, before with { }));
    }

    /// <summary>Rejects command and state observations that would hide an incorrect readiness result.</summary>
    [Theory]
    [InlineData("wrong-scenario")]
    [InlineData("exit-success")]
    [InlineData("wrong-refusal")]
    [InlineData("begin")]
    [InlineData("replacement")]
    [InlineData("binary")]
    [InlineData("staged")]
    [InlineData("service")]
    [InlineData("schema")]
    [InlineData("main")]
    [InlineData("feature-head")]
    [InlineData("feature-root")]
    [InlineData("lost-draft")]
    public void IncorrectDeploymentRefusalObservationsAreRejected(string fault)
    {
        var before = new Contract.Snapshot("original-binary", "staged-binary", "owned-service", "schema2", "A1", "F1", "dirty-root", "protected draft");
        var actual = new Contract.Readback("dirty", 1, 409, false, false, before, before with { });
        var wrong = fault switch
        {
            "wrong-scenario" => actual with { Scenario = "unattested" },
            "exit-success" => actual with { ExitCode = 0 },
            "wrong-refusal" => actual with { ReadinessStatus = 200 },
            "begin" => actual with { BeginReached = true },
            "replacement" => actual with { ReplacementReached = true },
            "binary" => actual with { After = before with { BinaryHash = "updated" } },
            "staged" => actual with { After = before with { StagedHash = "other-stage" } },
            "service" => actual with { After = before with { ServiceIdentity = "restarted" } },
            "schema" => actual with { After = before with { Schema = "schema3" } },
            "main" => actual with { After = before with { MainHead = "A2" } },
            "feature-head" => actual with { After = before with { FeatureHead = "F2" } },
            "feature-root" => actual with { After = before with { FeatureRoot = "clean-root" } },
            "lost-draft" => actual with { After = before with { FeatureTitle = "unpublished" } },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => Contract.AssertPreflight("dirty", wrong));
    }
}
