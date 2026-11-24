namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Gateway publication result shared with the linked platform contract inside the integration assembly.</summary>
/// <param name="Status">HTTP outcome.</param>
/// <param name="Code">Stable refusal code.</param>
/// <remarks>
/// 2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish;
/// TR-MCP-FEDERATION-012; TEST-MCP-233. This preserves the existing test DTO without linking unrelated lifecycle assertions.
/// </remarks>
internal sealed record Phase0IdentityPublishReply(int Status, string? Code);

/// <summary>Binds the unchanged identity-platform contract to an actual Duende 7.4 issuer and EF stores.</summary>
/// <remarks>
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; acceptance criterion; change and reason</description></listheader>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: bound issuance, introspection, restart and revocation to the native fixture.</description></item>
/// </list>
/// </remarks>
internal sealed class Phase0IdentityPlatformNativeAdapter : IPhase0IdentityPlatformProbe, IDisposable
{
    private readonly Phase0IdentityNativeFixture fixture = new(new(
        "https://issuer.fixture.test", "qbrain-federation", "Atlas", "publish",
        "fed.node.A", "owner-A", true, true, true));

    /// <inheritdoc />
    public void Prepare() { }

    /// <inheritdoc />
    public Phase0IdentityPlatformState ReadState()
    {
        var nodeA = fixture.ReadClientState("A");
        var nodeB = fixture.ReadClientState("B");
        var content = fixture.ReadContentState();
        return new Phase0IdentityPlatformState(fixture.ReadPackageVersions(), fixture.ReadStoreTypes(),
            nodeA.Enabled, nodeA.Grants, nodeB.Enabled, nodeB.Grants, content.Head, content.Draft);
    }

    /// <inheritdoc />
    public Phase0NodeTokenIssue Issue(string node) => fixture.Issue(node);

    /// <inheritdoc />
    public Phase0NodeIntrospection Introspect(string node) => fixture.Introspect(node);

    /// <inheritdoc />
    public void RestartIssuer() => fixture.Restart();

    /// <inheritdoc />
    public void RevokeNodeA() => fixture.RevokeNodeA();

    /// <inheritdoc />
    public Phase0IdentityPublishReply PublishNodeA()
    {
        var observation = fixture.Introspect("A");
        return observation.Active ? new Phase0IdentityPublishReply(200, null) : new Phase0IdentityPublishReply(401, "invalid_token");
    }

    /// <summary>Releases the isolated issuer and protected stores.</summary>
    public void Dispose() => fixture.Dispose();
}

/// <summary>Binds unchanged host-user, owner-enrollment and rotation assertions to protected durable stores.</summary>
/// <remarks>
/// 2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: added native management binding without a new product API.
/// </remarks>
internal sealed class Phase0IdentityManagementNativeAdapter : IPhase0IdentityManagementProbe, IDisposable
{
    private readonly bool reverseStores;
    private Phase0IdentityNativeFixture? fixture;

    /// <summary>Creates the native adapter with the same harmless store-order variant used by the mock gate.</summary>
    /// <param name="reverseStores">Whether the independently observed store list is reversed.</param>
    internal Phase0IdentityManagementNativeAdapter(bool reverseStores) => this.reverseStores = reverseStores;

    /// <inheritdoc />
    public void Prepare(bool existingNode)
    {
        fixture?.Dispose();
        fixture = new Phase0IdentityNativeFixture(new Phase0IdentityFixturePlan(
            "https://issuer.fixture.test", "qbrain-federation", "Atlas", "publish",
            "fed.node.A", "owner-A", existingNode, true, true));
    }

    /// <inheritdoc />
    public Phase0IdentityManagementState ReadState()
    {
        var state = RequiredFixture.ReadManagementState();
        if (!reverseStores || state.ProtectedStores is null) return state;
        return state with { ProtectedStores = state.ProtectedStores.Reverse().ToArray() };
    }

    /// <inheritdoc />
    public Phase0IdentityCommandReply Execute(Phase0IdentityCommand command) => RequiredFixture.Execute(command);

    /// <inheritdoc />
    public void Reopen() => RequiredFixture.Restart();

    /// <inheritdoc />
    public Phase0NodeTokenIssue Issue(string slot) => RequiredFixture.Issue("A", slot);

    /// <summary>Releases the isolated issuer and protected stores.</summary>
    public void Dispose() => fixture?.Dispose();

    /// <summary>Gets the prepared fixture or fails the binding immediately.</summary>
    private Phase0IdentityNativeFixture RequiredFixture => fixture ?? throw new InvalidOperationException("Management fixture was not prepared.");
}

/// <summary>Binds every mock-proven claim and current-entitlement case to real issuance and per-request introspection.</summary>
/// <remarks>
/// 2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: added native gateway admission binding without publishing data.
/// </remarks>
internal sealed class Phase0IdentityAdmissionNativeAdapter : IPhase0IdentityAdmissionProbe, IDisposable
{
    private Phase0IdentityNativeFixture? fixture;
    private Phase0NodeIntrospection? captured;
    private string? condition;

    /// <inheritdoc />
    public void Prepare(string action, string condition)
    {
        fixture?.Dispose();
        this.condition = condition;
        var issuer = condition == "Issuer" ? "https://untrusted.fixture.test" : "https://issuer.fixture.test";
        var audience = condition == "Audience" ? "other-audience" : "qbrain-federation";
        var clientId = condition == "Client" ? "shared-client" : "fed.node.A";
        var owner = condition == "Owner" ? "owner-B" : "owner-A";
        var project = condition == "Scope" ? "SecretProject" : "Atlas";
        fixture = new Phase0IdentityNativeFixture(new Phase0IdentityFixturePlan(
            issuer, audience, project, action, clientId, owner, true,
            condition != "Membership", condition != "Branch"));
        var issued = fixture.Issue("A");
        Assert.Equal(200, issued.Status);
        captured = fixture.Introspect("A");
        Assert.True(captured.Active);
        if (condition == "Expired") fixture.ExpireNodeAToken();
    }

    /// <inheritdoc />
    public (string Head, string Draft, int Objects)? ReadState() => RequiredFixture.ReadContentState();

    /// <inheritdoc />
    public Phase0IdentityAdmission Admit(string action) =>
        RequiredFixture.ReadAdmission(action, condition ?? throw new InvalidOperationException("Admission condition was not prepared."),
            captured ?? throw new InvalidOperationException("Issued claims were not captured."));

    /// <summary>Releases the isolated issuer and protected stores.</summary>
    public void Dispose() => fixture?.Dispose();

    /// <summary>Gets the prepared fixture or fails the binding immediately.</summary>
    private Phase0IdentityNativeFixture RequiredFixture => fixture ?? throw new InvalidOperationException("Admission fixture was not prepared.");
}
