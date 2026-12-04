using Xunit;
using Xunit.Sdk;

namespace NukeBuild.Tests;

/// <summary>Checks same-engine scheduling and restoration of the Task 005 process environment.</summary>
/// <remarks>
/// 2026-11-24, TASK-FEDPH0-005; FR-MCP-185 ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: a single Nuke engine owns TestGroups and assured cleanup after C010.
/// 2026-11-26, TASK-FEDPH0-008; FR-MCP-186 ac-RealHostAcceptanceMatrix; TR-MCP-FEDERATION-013; TEST-MCP-234:
/// verify the dedicated Task005 target also scopes and restores the Phase0 test-project enrollment.
/// </remarks>
public sealed class Phase0IdentityLinuxTargetPlanTests
{
    private const string Previous = "previous-process-value";
    private const string Owned = "task-owned-process-value";
    private const string Group = "QBrainAi.Support.Mcp.EnvironmentIntegrationTests:Phase0IdentityNativeBindingTests,Phase0WorkerPermissionNativeBindingTests";

    /// <summary>Validates the three expected single-engine outcomes without starting any service.</summary>
    /// <param name="outcome">Nuke setup and TestGroups result.</param>
    [Theory]
    [InlineData("Success")]
    [InlineData("TestFailure")]
    [InlineData("SetupFailure")]
    public void IndependentScheduleMocksPass(string outcome) => AssertSchedule(outcome, Script(outcome));

    /// <summary>Rejects one wrong scheduling, isolation, or cleanup observation at a time.</summary>
    /// <param name="fault">Incorrect observation to inject.</param>
    [Theory]
    [InlineData("NestedNuke")]
    [InlineData("WrongSelectors")]
    [InlineData("WrongVariableAtTest")]
    [InlineData("PersistentOverride")]
    [InlineData("EnrollmentAbsentAtTest")]
    [InlineData("EnrollmentLeakedAfterCleanup")]
    [InlineData("CleanupMissing")]
    [InlineData("ContinuedAfterSetupFailure")]
    public void IndependentScheduleMocksRejectWrongObservation(string fault)
    {
        var outcome = fault == "ContinuedAfterSetupFailure" ? "SetupFailure" : "TestFailure";
        var trace = Script(outcome);
        trace = fault switch
        {
            "NestedNuke" => trace with { EngineCount = 2 },
            "WrongSelectors" => trace with { Selectors = "Build.Tests:OtherCases" },
            "WrongVariableAtTest" => trace with { ValueDuringTestGroups = Previous },
            "PersistentOverride" => trace with { ValueAfterCleanup = Owned },
            "EnrollmentAbsentAtTest" => trace with { EnrollmentDuringTestGroups = null },
            "EnrollmentLeakedAfterCleanup" => trace with { EnrollmentAfterCleanup = "true" },
            "CleanupMissing" => trace with { Targets = ["TestPhase0IdentityLinux", "TestGroups"] },
            "ContinuedAfterSetupFailure" => trace with { Targets = ["TestPhase0IdentityLinux", "TestGroups", "CleanupPhase0IdentityLinux"] },
            _ => throw new InvalidOperationException(fault)
        };
        Assert.ThrowsAny<XunitException>(() => AssertSchedule(outcome, trace));
    }

    /// <summary>Returns the independent same-engine schedule and process environment contract.</summary>
    private static Schedule Script(string outcome) => outcome == "SetupFailure"
        ? new(1, ["TestPhase0IdentityLinux", "CleanupPhase0IdentityLinux"], Group, null, Previous, null, "false", false)
        : new(1, ["TestPhase0IdentityLinux", "TestGroups", "CleanupPhase0IdentityLinux"], Group, Owned, Previous, "true", "false", outcome == "Success");

    /// <summary>Checks scheduling, exact scope, runtime override, restoration, and terminal outcome.</summary>
    private static void AssertSchedule(string outcome, Schedule actual)
    {
        var expected = Script(outcome);
        Assert.Equal(expected.EngineCount, actual.EngineCount);
        Assert.Equal(expected.Targets, actual.Targets);
        Assert.Equal(expected.Selectors, actual.Selectors);
        Assert.Equal(expected.ValueDuringTestGroups, actual.ValueDuringTestGroups);
        Assert.Equal(expected.ValueAfterCleanup, actual.ValueAfterCleanup);
        Assert.Equal(expected.EnrollmentDuringTestGroups, actual.EnrollmentDuringTestGroups);
        Assert.Equal(expected.EnrollmentAfterCleanup, actual.EnrollmentAfterCleanup);
        Assert.Equal(expected.Succeeded, actual.Succeeded);
    }

    /// <summary>Observed single-build schedule and scoped connection and enrollment variables.</summary>
    private sealed record Schedule(
        int EngineCount,
        string[] Targets,
        string Selectors,
        string? ValueDuringTestGroups,
        string ValueAfterCleanup,
        string? EnrollmentDuringTestGroups,
        string? EnrollmentAfterCleanup,
        bool Succeeded);
}
