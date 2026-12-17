using System.Security.Claims;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Checks the exact owner and scoped read capability of an enrolled project.</summary>
/// <remarks>2026-12-06: FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies, ac-ForeignProjectCloneDenied;
/// TR-MCP-FEDERATION-012; TEST-MCP-233. Transport authentication precedes this policy.</remarks>
public static class FederationProjectAuthorization
{
    /// <summary>Allows the enrolled local subject or that workspace's fully validated local credential.</summary>
    public static bool CanAccessLocal(FederationProjectRoute route, ClaimsPrincipal user, bool fullWorkspaceKey)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(user);
        var authenticated = user.Identities.Where(identity => identity.IsAuthenticated).ToArray();
        if (authenticated.Length == 0)
            return fullWorkspaceKey;

        var subjects = authenticated.SelectMany(identity => identity.Claims)
            .Where(claim => claim.Type is "sub" or ClaimTypes.NameIdentifier)
            .Select(claim => claim.Value).Distinct(StringComparer.Ordinal).ToArray();
        return subjects.Length == 1 && string.Equals(subjects[0], route.OwnerSubjectId, StringComparison.Ordinal);
    }

    /// <summary>Requires the enrolled authenticated subject and the existing local federation admin role for explicit takeover.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    public static bool CanReviewEditTakeover(FederationProjectRoute route, ClaimsPrincipal user) =>
        CanAccessLocal(route, user, fullWorkspaceKey: false) &&
        user.Identities.Any(identity => identity.IsAuthenticated && identity.HasClaim(identity.RoleClaimType, "admin"));

    /// <summary>Checks an authenticated peer's exact project read scope before resolving remote objects.</summary>
    /// <remarks>Callers validate token identity, audience, and its current durable membership first.</remarks>
    public static bool HasReadScope(Guid projectId, ClaimsPrincipal peer) => HasScope(projectId, peer, "read");

    /// <summary>Checks the exact project publish grant separately from local branch ownership.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and TR-MCP-FEDERATION-010.</remarks>
    public static bool HasPublishScope(Guid projectId, ClaimsPrincipal peer) => HasScope(projectId, peer, "publish");

    /// <summary>Checks the enrollment grant for one exact logical project.</summary>
    /// <remarks>2026-12-11: FR-MCP-176 ac-UnauthorizedProjectDenied, TR-MCP-FEDERATION-003/012, TEST-MCP-224/233.</remarks>
    public static bool HasEnrollScope(Guid projectId, ClaimsPrincipal peer) => HasScope(projectId, peer, "enroll");

    /// <summary>Checks the exact project control grant used by polls, reconnect claims and reports.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179/181, TEST-MCP-227/229.</remarks>
    public static bool HasControlScope(Guid projectId, ClaimsPrincipal peer) => HasScope(projectId, peer, "control");

    /// <summary>Checks the exact project's audit delivery scope.</summary>
    /// <remarks>2026-12-11: FR-MCP-184 ac-AuditReachesHub, TR-MCP-AUDIT-004, TEST-MCP-232.</remarks>
    public static bool HasAuditScope(Guid projectId, ClaimsPrincipal peer) => HasScope(projectId, peer, "audit");

    /// <summary>Checks the individual project and access verb in the authenticated token's scopes.</summary>
    private static bool HasScope(Guid projectId, ClaimsPrincipal peer, string permission)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (projectId == Guid.Empty)
            return false;

        var scope = $"fed.project.{projectId:D}.{permission}";
        return peer.Identities.Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll("scope"))
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(scope, StringComparer.Ordinal);
    }
}
