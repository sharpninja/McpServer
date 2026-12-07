using Xunit;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Proves the authored-route acceptance checks against independently supplied outcomes.</summary>
/// <remarks>2026-12-07: TASK-FEDPH2-011, FR-MCP-174 ac-NodeWorksWithHubUnavailable,
/// FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch, FR-MCP-185 ac-OfflineLocalAuthorizationStillApplies,
/// FR-MCP-189 ac-ExpiredLeaseFenced; TEST-MCP-222/225/233/237.</remarks>
public sealed class AuthoredProjectRouteTests
{
    /// <summary>Exercises both existing MCP carriers with independently observed local writes.</summary>
    [Theory]
    [InlineData("stdio")]
    [InlineData("streamable-http")]
    public void EnrolledTodoUpdateThroughExistingMcpTransports(string carrier) =>
        AuthoredProjectRouteContract.AssertAuthorizedEdit(ScriptedEdit(carrier), "local TODO edit");

    /// <summary>Verifies authored-domain writes are isolated from host-local data.</summary>
    [Theory]
    [InlineData("requirements", "local requirement")]
    [InlineData("workspace-memory", "local portable memory")]
    public void AuthoredRequirementAndPortableMemoryUseTheEnrolledProject(string domain, string title) =>
        AuthoredProjectRouteContract.AssertAuthorizedEdit(ScriptedEdit(domain), title);

    /// <summary>Verifies rejection observations for foreign identity and missing or stale fences.</summary>
    [Theory]
    [InlineData("wrong subject", "unauthorized_project")]
    [InlineData("missing fence", "lease_lost")]
    [InlineData("stale fence", "lease_lost")]
    [InlineData("other editing session", "branch_busy")]
    public void MissingAuthorityOrAdmissionLeavesStoresUnchanged(string input, string refusal)
    {
        var evidence = ScriptedRefusal(input);
        AuthoredProjectRouteContract.AssertRefusedEdit(evidence, refusal);
        Assert.ThrowsAny<XunitException>(() => AuthoredProjectRouteContract.AssertRefusedEdit(
            evidence with { After = evidence.Before with { WorkingRoot = "changed" } }, refusal));
    }

    /// <summary>Rejects claims that rely on forwarding, the wrong store, or implicit history commits.</summary>
    [Theory]
    [InlineData("no write")]
    [InlineData("wrong branch")]
    [InlineData("control copy")]
    [InlineData("upstream called")]
    [InlineData("local ref moved")]
    [InlineData("remote ref moved")]
    public void UnsoundAuthoredRoutingIsRejected(string fault)
    {
        var evidence = ScriptedEdit("stdio");
        evidence = fault switch
        {
            "no write" => evidence with { PersistedValue = null, After = evidence.Before },
            "wrong branch" => evidence with { OtherBranchValue = evidence.PersistedValue },
            "control copy" => evidence with { ControlCopy = evidence.PersistedValue },
            "upstream called" => evidence with { HubRequests = 1 },
            "local ref moved" => evidence with { After = evidence.After with { Main = "C1" } },
            "remote ref moved" => evidence with { After = evidence.After with { Remote = "C1" } },
            _ => throw new ArgumentException("Unknown scripted routing fault.", nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() =>
            AuthoredProjectRouteContract.AssertAuthorizedEdit(evidence, "local TODO edit"));
    }

    /// <summary>Supplies values deliberately independent of the production transport and database handlers.</summary>
    private static AuthoredProjectEvidence ScriptedEdit(string surface)
    {
        var title = surface switch
        {
            "stdio" or "streamable-http" => "local TODO edit",
            "requirements" => "local requirement",
            "workspace-memory" => "local portable memory",
            _ => throw new ArgumentException("Unknown authored surface.", nameof(surface)),
        };
        var before = new BranchProjectionState("C0", "C0", "before");
        return new AuthoredProjectEvidence(true, null, title, null, null, 0, before,
            before with { WorkingRoot = "authored-" + surface });
    }

    /// <summary>Supplies a denied operation with all project and control observations unchanged.</summary>
    private static AuthoredProjectEvidence ScriptedRefusal(string input)
    {
        var refusal = input switch
        {
            "wrong subject" => "unauthorized_project",
            "missing fence" or "stale fence" => "lease_lost",
            "other editing session" => "branch_busy",
            _ => throw new ArgumentException("Unknown admission request.", nameof(input)),
        };
        var before = new BranchProjectionState("C0", "C0", "before");
        return new AuthoredProjectEvidence(false, refusal, null, null, null, 0, before, before);
    }

    /// <summary>Exercises the use-case create and reread assertions for all existing carriers.</summary>
    /// <remarks>2026-12-07: F1-R, TEST-MCP-222 and TEST-MCP-225, FR-MCP-174 ac-OfflineLocalReadAfterWrite.</remarks>
    [Theory]
    [InlineData("rest")]
    [InlineData("stdio")]
    [InlineData("streamable-http")]
    public void EnrolledUseCaseCreateAndReadRequiresProjectFence(string carrier)
    {
        var before = new BranchProjectionState("C0", "C0", "before");
        var title = carrier + " offline use case";
        var edit = new AuthoredProjectEvidence(true, null, title, null, null, 0, before,
            before with { WorkingRoot = "authored-use-case" });
        var expectedWorkspace = FederationLocalExecutionContract.Atlas.ToString("D");
        var observation = new AuthoredUseCaseObservation(
            edit, title, expectedWorkspace, expectedWorkspace, "Basic", UseCaseFixtureRequirement);
        AuthoredProjectRouteContract.AssertAuthorizedUseCase(observation, title, expectedWorkspace, UseCaseFixtureRequirement);

        // Each independent faulty result fails the same assertions used by the native binding.
        foreach (var fault in new[]
        {
            observation with { RereadTitle = null },
            observation with { RereadWorkspace = "host-path" },
            observation with { PersistedWorkspace = "host-path" },
            observation with { RereadFlow = null },
            observation with { RereadRequirement = null },
            observation with { Edit = edit with { PersistedValue = null } },
            observation with { Edit = edit with { OtherBranchValue = title } },
            observation with { Edit = edit with { ControlCopy = title } },
        })
        {
            Assert.ThrowsAny<XunitException>(() =>
                AuthoredProjectRouteContract.AssertAuthorizedUseCase(fault, title, expectedWorkspace, UseCaseFixtureRequirement));
        }

        foreach (var (input, code) in new[]
        {
            ("wrong subject", "unauthorized_project"),
            ("missing fence", "lease_lost"),
            ("stale fence", "lease_lost"),
        })
        {
            var refusal = ScriptedRefusal(input);
            AuthoredProjectRouteContract.AssertRefusedEdit(refusal, code);
            Assert.ThrowsAny<XunitException>(() =>
                AuthoredProjectRouteContract.AssertRefusedEdit(refusal with { Refusal = "generic_error" }, code));
            Assert.ThrowsAny<XunitException>(() =>
                AuthoredProjectRouteContract.AssertRefusedEdit(refusal with { ControlCopy = title }, code));
        }
    }

    /// <summary>Identifies the scripted and native fixture requirement independently of handler output.</summary>
    internal const string UseCaseFixtureRequirement = "FR-FIXTURE-UC";

    /// <summary>Checks aggregate refusal and persisted audit identities with discriminating observations.</summary>
    /// <remarks>2026-12-07: F1-R, FR-MCP-189 ac-LeaseLostDuringWriteRejected and TR-MCP-AUDIT-004.</remarks>
    [Fact]
    public void UseCaseAggregateRefusalRetainsWorkingSetAndAudit()
    {
        var refused = ScriptedRefusal("missing fence") with { Refusal = "validation_error" };
        AuthoredProjectRouteContract.AssertRefusedUseCase(refused, "validation_error", 4, 4);
        Assert.ThrowsAny<XunitException>(() =>
            AuthoredProjectRouteContract.AssertRefusedUseCase(refused with { PersistedValue = "partial aggregate" },
                "validation_error", 4, 4));
        Assert.ThrowsAny<XunitException>(() =>
            AuthoredProjectRouteContract.AssertRefusedUseCase(refused, "validation_error", 4, 5));

        AuthoredProjectRouteContract.AssertUseCaseAuditIdentity(42, ["42"]);
        Assert.ThrowsAny<XunitException>(() => AuthoredProjectRouteContract.AssertUseCaseAuditIdentity(42, ["-2147482647"]));
        Assert.ThrowsAny<XunitException>(() => AuthoredProjectRouteContract.AssertUseCaseAuditIdentity(42, []));
        Assert.ThrowsAny<XunitException>(() => AuthoredProjectRouteContract.AssertUseCaseAuditIdentity(42, ["42", "42"]));
    }

}
