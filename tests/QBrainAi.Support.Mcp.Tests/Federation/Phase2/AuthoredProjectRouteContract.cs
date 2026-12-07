using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Defines the observable routing and admission outcomes for existing authored entry points.</summary>
/// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-NodeWorksWithHubUnavailable,
/// FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch, FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies,
/// and FR-MCP-189 ac-ExpiredLeaseFenced. These observations apply to production and scripted probes.</remarks>
internal static class AuthoredProjectRouteContract
{
    /// <summary>Requires offline persistence in the expected project and absence from the other branch and host store.</summary>
    internal static void AssertAuthorizedEdit(AuthoredProjectEvidence evidence, string title)
    {
        Assert.True(evidence.Accepted);
        Assert.Null(evidence.Refusal);
        Assert.Equal(title, evidence.PersistedValue);
        Assert.Null(evidence.OtherBranchValue);
        Assert.Null(evidence.ControlCopy);
        Assert.Equal(0, evidence.HubRequests);
        Assert.Equal(evidence.Before.Main, evidence.After.Main);
        Assert.Equal(evidence.Before.Remote, evidence.After.Remote);
        Assert.NotEqual(evidence.Before.WorkingRoot, evidence.After.WorkingRoot);
    }

    /// <summary>Requires typed rejection and zero writes or forwarding when authority or fencing fails.</summary>
    internal static void AssertRefusedEdit(AuthoredProjectEvidence evidence, string refusal)
    {
        Assert.False(evidence.Accepted);
        Assert.Equal(refusal, evidence.Refusal);
        Assert.Null(evidence.PersistedValue);
        Assert.Null(evidence.OtherBranchValue);
        Assert.Null(evidence.ControlCopy);
        Assert.Equal(0, evidence.HubRequests);
        Assert.Equal(evidence.Before, evidence.After);
    }

    /// <summary>Requires a reread of the authored aggregate under the admitted project identity.</summary>
    /// <remarks>2026-12-07: F1-R, FR-MCP-174 ac-OfflineLocalReadAfterWrite and TR-MCP-USECASE-002.</remarks>
    internal static void AssertAuthorizedUseCase(
        AuthoredUseCaseObservation observation, string title, string workspaceId, string frId)
    {
        AssertAuthorizedEdit(observation.Edit, title);
        Assert.Equal(title, observation.RereadTitle);
        Assert.Equal(workspaceId, observation.PersistedWorkspace);
        Assert.Equal(workspaceId, observation.RereadWorkspace);
        Assert.Equal("Basic", observation.RereadFlow);
        Assert.Equal(frId, observation.RereadRequirement);
    }

    /// <summary>Requires an aggregate refusal to leave the working set, refs, control copy and audit count unchanged.</summary>
    /// <remarks>2026-12-07: F1-R, FR-MCP-189 ac-LeaseLostDuringWriteRejected and TR-MCP-AUDIT-004.</remarks>
    internal static void AssertRefusedUseCase(AuthoredProjectEvidence evidence, string refusal, int auditBefore, int auditAfter)
    {
        AssertRefusedEdit(evidence, refusal);
        Assert.Equal(auditBefore, auditAfter);
    }

    /// <summary>Requires the single create audit to identify the exact durable aggregate.</summary>
    /// <remarks>2026-12-07: F1-R and TR-MCP-AUDIT-004. Reject temporary keys and duplicate records.</remarks>
    internal static void AssertUseCaseAuditIdentity(long useCaseId, IEnumerable<string> actualEntityIds) =>
        Assert.Equal(useCaseId.ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(actualEntityIds));

}

/// <summary>Records separate observations of the active project, alternate branch, and operational store.</summary>
internal sealed record AuthoredProjectEvidence(
    bool Accepted,
    string? Refusal,
    string? PersistedValue,
    string? OtherBranchValue,
    string? ControlCopy,
    int HubRequests,
    BranchProjectionState Before,
    BranchProjectionState After);

/// <summary>Captures independent project persistence and an ordinary carrier's fresh aggregate read.</summary>
/// <remarks>2026-12-07: F1-R, FR-MCP-174 ac-OfflineLocalReadAfterWrite and TR-MCP-USECASE-002.</remarks>
internal sealed record AuthoredUseCaseObservation(
    AuthoredProjectEvidence Edit,
    string? RereadTitle,
    string? PersistedWorkspace,
    string? RereadWorkspace,
    string? RereadFlow,
    string? RereadRequirement);
