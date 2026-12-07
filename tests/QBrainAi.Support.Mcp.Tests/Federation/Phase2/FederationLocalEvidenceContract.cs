using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Shares the projection and session-action observations between the mock and native gates.</summary>
/// <remarks>2026-12-07: TASK-FEDPH2-009/010, FR-MCP-184 ac-SecondAgentLoggingNeedsNoLease,
/// TR-MCP-FEDERATION-011 and TR-MCP-TODO-006. Tests the first Phase 2 group review findings F2 and F3.</remarks>
internal static class FederationLocalEvidenceContract
{
    /// <summary>Identifies the existing-session action that must survive on the local control store.</summary>
    internal const string ActionDescription = "Second agent observed the offline edit";

    /// <summary>Requires an exact action and its own audit, with no branch or lease changes.</summary>
    internal static void AssertSecondAgentAction(SessionActionEvidence evidence)
    {
        Assert.NotEqual(evidence.Before.LeaseOwner, evidence.SessionId);
        Assert.Equal(ActionDescription, Assert.Single(evidence.Actions));
        Assert.Equal(ActionDescription, Assert.Single(evidence.AuditedActions));
        Assert.Equal(evidence.Before, evidence.AfterWrite);
        Assert.Equal(evidence.Before, evidence.AfterReopen);
    }

    /// <summary>Requires a durable projection failure, a readable authoritative edit, and safe repair.</summary>
    internal static void AssertProjectionRepair(ProjectionRepairEvidence evidence)
    {
        Assert.Equal("dolt", evidence.Failed.AuthoritativeSource);
        Assert.True(evidence.Failed.RepairRequired);
        Assert.False(evidence.Failed.Consistent);
        Assert.False(string.IsNullOrWhiteSpace(evidence.Failed.Diagnostic));
        Assert.Equal(evidence.ControlDiagnostic, evidence.Failed.Diagnostic);
        Assert.Equal(evidence.ControlFailureTime, evidence.Failed.FailureTime);
        Assert.NotNull(evidence.ControlFailureTime);
        Assert.Equal("local", evidence.AuthoritativeTitle);

        Assert.Equal("dolt", evidence.Repaired.AuthoritativeSource);
        Assert.True(evidence.Repaired.Consistent);
        Assert.False(evidence.Repaired.RepairRequired);
        Assert.Null(evidence.Repaired.Diagnostic);
        Assert.Null(evidence.Repaired.FailureTime);
        Assert.NotNull(evidence.ControlProjectionTime);
        Assert.Equal(evidence.ControlProjectionTime, evidence.Repaired.ProjectionTime);
        Assert.Equal("local", evidence.ProjectedTitle);
        Assert.Equal(evidence.BeforeRepair, evidence.AfterRepair);
        Assert.Equal(evidence.AuditCountBeforeRepair, evidence.AuditCountAfterRepair);
    }
}

/// <summary>Identifies the current branch owners and independent storage state.</summary>
internal sealed record SessionActionBranchState(string LeaseOwner, string LeaseReceipt, string WorkingRoot);

/// <summary>Records the session action, matching audit, and current branch observations.</summary>
internal sealed record SessionActionEvidence(
    string SessionId,
    string[] Actions,
    string[] AuditedActions,
    SessionActionBranchState Before,
    SessionActionBranchState AfterWrite,
    SessionActionBranchState AfterReopen);

/// <summary>Records public projection diagnostics and consistency at one observation.</summary>
internal sealed record ProjectionEvidence(
    string AuthoritativeSource,
    bool RepairRequired,
    bool Consistent,
    string? Diagnostic,
    string? FailureTime,
    string? ProjectionTime);

/// <summary>Relates two product responses to independent control and branch reads.</summary>
internal sealed record ProjectionRepairEvidence(
    ProjectionEvidence Failed,
    ProjectionEvidence Repaired,
    string AuthoritativeTitle,
    string ProjectedTitle,
    string ControlDiagnostic,
    string? ControlFailureTime,
    string? ControlProjectionTime,
    BranchProjectionState BeforeRepair,
    BranchProjectionState AfterRepair,
    int AuditCountBeforeRepair,
    int AuditCountAfterRepair);

/// <summary>Records exact local and remote refs and the local authoring root.</summary>
internal sealed record BranchProjectionState(string Main, string Remote, string WorkingRoot);
