namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Runs the exact mock-proven B5 identity cases and assertions against the native Duende fixture.</summary>
/// <remarks>
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; acceptance criterion; change and reason</description></listheader>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185
/// ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233:
/// bound the unchanged platform, management and admission contracts to real Duende issuance, introspection and stores.</description></item>
/// </list>
/// </remarks>
[Trait("Category", "Integration")]
public sealed class Phase0IdentityNativeBindingTests
{
    private static readonly string[] ManagementScenarios =
    [
        "Enroll", "EnrollDenied", "Unapproved", "WrongOwner", "SecondOwner", "ScopeElevation",
        "Rotate", "RotateDenied", "StoreUnavailable", "ProvisionOwner", "ProvisionDenied",
    ];
    private static readonly string[] Actions = ["read", "publish", "control", "audit", "enroll"];
    private static readonly string[] Conditions = ["None", "Issuer", "Audience", "Client", "Owner", "Scope", "Membership", "Branch", "Revoked"];

    /// <summary>Retains both approved disabled-client status variants while the native server returns its actual one.</summary>
    public static IEnumerable<object[]> PlatformCases => new[] { 400, 401 }.Select(x => new object[] { x });

    /// <summary>Retains every approved management scenario and harmless protected-store ordering variant.</summary>
    public static IEnumerable<object[]> ManagementCases => ManagementScenarios.SelectMany(s =>
        new[] { new object[] { s, false }, new object[] { s, true } });

    /// <summary>Retains every canonical action crossed with every claim, permission and time condition.</summary>
    public static IEnumerable<object[]> AdmissionCases => Actions.SelectMany(action =>
        Conditions.Select(condition => new object[] { action, condition }));

    /// <summary>Executes issuance, durable restart, client-plus-grant revocation and uncached rejection.</summary>
    [Theory, MemberData(nameof(PlatformCases))]
    public void NativeIdentityPlatformPasses(int approvedDisabledStatus)
    {
        _ = approvedDisabledStatus;
        using var adapter = new Phase0IdentityPlatformNativeAdapter();
        Phase0IdentityPlatformContract.AssertRevocationLifecycle(adapter);
    }

    /// <summary>Executes every host-user, single-owner, scope, rotation and store-failure management scenario.</summary>
    [Theory, MemberData(nameof(ManagementCases))]
    public void NativeIdentityManagementPasses(string scenario, bool reverseStores)
    {
        using var adapter = new Phase0IdentityManagementNativeAdapter(reverseStores);
        Phase0IdentityManagementContract.AssertScenario(adapter, scenario);
    }

    /// <summary>Executes every canonical action against real issued and introspected claim data plus current entitlements.</summary>
    [Theory, MemberData(nameof(AdmissionCases))]
    public void NativeIdentityAdmissionPasses(string action, string condition)
    {
        using var adapter = new Phase0IdentityAdmissionNativeAdapter();
        Phase0IdentityAdmissionContract.AssertScenario(adapter, action, condition);
    }

    /// <summary>Lists every authorized action for native expiry of the same retained reference token.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.</remarks>
    public static IEnumerable<object[]> ExpiryCases => Actions.Select(action => new object[] { action });

    /// <summary>Binds the same mock-proven expiry assertion to one real issued grant and three native introspection requests.</summary>
    /// <param name="action">Canonical requested action.</param>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.</remarks>
    [Theory, MemberData(nameof(ExpiryCases))]
    public void NativeReferenceTokenExpiryFollowsIssuerBoundary(string action)
    {
        using var adapter = new Phase0IdentityAdmissionNativeAdapter();
        Phase0IdentityAdmissionContract.AssertReferenceTokenExpiry(adapter, action);
    }
}

/// <summary>Runs the exact mock-proven worker and ordinary-editor SQL permission cases against disposable Dolt.</summary>
/// <remarks>
/// 2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: bound the unchanged worker permission contract to the pinned native Dolt fixture.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class Phase0WorkerPermissionNativeBindingTests
{
    private static readonly string[] Operations =
        ["RemoteFetch", "RemotePush", "RemotePull", "WritePublicRef", "WriteLiveRef", "WriteIntegrationRef"];

    /// <summary>Retains all six native operations under both ordinary-editor and federation-worker principals.</summary>
    public static IEnumerable<object[]> PermissionCases => new[] { "OrdinaryEditor", "FederationWorker" }
        .SelectMany(principal => Operations.Select(operation => new object[] { principal + ":" + operation }));

    /// <summary>Executes actual SQL grants and independently observes public, live, integration and object effects.</summary>
    [Theory, MemberData(nameof(PermissionCases))]
    public void NativeWorkerPermissionPasses(string scenario)
    {
        using var adapter = new Phase0WorkerPermissionNativeAdapter();
        Phase0WorkerPermissionContract.AssertScenario(adapter, scenario);
    }
}
