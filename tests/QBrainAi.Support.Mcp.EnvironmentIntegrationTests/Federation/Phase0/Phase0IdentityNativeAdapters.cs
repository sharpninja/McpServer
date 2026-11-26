namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Binds the unchanged identity-platform contract to an actual Duende 7.4 issuer and EF stores.</summary>
/// <remarks>
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; acceptance criterion; change and reason</description></listheader>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: bound issuance, introspection, restart and revocation to the native fixture.</description></item>
/// <item><term>2026-11-24</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: use the shared publication reply linked by Task004.</description></item>
/// <item><term>2026-11-26</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: record safe scoped revocation and independent durable grant observations.</description></item>
/// </list>
/// </remarks>
/// <param name="record">Per-case sink for safe store-method and state metadata.</param>
internal sealed class Phase0IdentityPlatformNativeAdapter(Action<string> record) : IPhase0IdentityPlatformProbe, IDisposable
{
    private readonly Phase0IdentityNativeFixture fixture = new(new(
        "https://issuer.fixture.test", "qbrain-federation", "Atlas", "publish",
        "fed.node.A", "owner-A", true, true, true));

    /// <inheritdoc />
    public void Prepare() => fixture.SeedNodeARevocationControl();

    /// <inheritdoc />
    public Phase0IdentityPlatformState ReadState()
    {
        var nodeA = fixture.ReadClientState("A");
        var nodeB = fixture.ReadClientState("B");
        var content = fixture.ReadContentState();
        var controlPresent = fixture.ReadNodeARevocationControl();
        record($"nodeAEnabled={nodeA.Enabled} nodeAReferenceGrants={nodeA.Grants} nodeBEnabled={nodeB.Enabled} " +
            $"nodeBReferenceGrants={nodeB.Grants} nodeAUnrelatedGrantPresent={controlPresent}");
        return new Phase0IdentityPlatformState(fixture.ReadPackageVersions(), fixture.ReadStoreTypes(),
            nodeA.Enabled, nodeA.Grants, nodeB.Enabled, nodeB.Grants, content.Head, content.Draft, controlPresent);
    }

    /// <inheritdoc />
    public Phase0NodeTokenIssue Issue(string node) => fixture.Issue(node);

    /// <inheritdoc />
    public Phase0NodeIntrospection Introspect(string node) => fixture.Introspect(node);

    /// <inheritdoc />
    public void RestartIssuer() => fixture.Restart();

    /// <inheritdoc />
    public Phase0IdentityGrantRevocation RevokeNodeA()
    {
        var removal = fixture.RevokeNodeA();
        record($"revokeStoreMethod={removal.StoreMethod} client={removal.ClientId} grantType={removal.GrantType}");
        return removal;
    }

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
/// 2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.
/// Advance the issuer clock with the original opaque grant and observe actual introspection and current authorization.
/// </remarks>
internal sealed class Phase0IdentityAdmissionNativeAdapter : IPhase0IdentityExpiryAdmissionProbe, IDisposable
{
    private readonly Phase0IdentityNativeFixture.ReferenceTokenClock clock = new(DateTimeOffset.FromUnixTimeSeconds(1000));
    private Phase0IdentityNativeFixture? fixture;
    private Phase0NodeIntrospection? captured;
    private Phase0IdentityExpiryIntrospection? originalProtocol;

    /// <inheritdoc />
    public void Prepare(string action, string condition)
    {
        fixture?.Dispose();
        clock.Set(DateTimeOffset.FromUnixTimeSeconds(1000));
        var issuer = condition == "Issuer" ? "https://untrusted.fixture.test" : "https://issuer.fixture.test";
        var audience = condition == "Audience" ? "other-audience" : "qbrain-federation";
        var clientId = condition == "Client" ? "shared-client" : "fed.node.A";
        var owner = condition == "Owner" ? "owner-B" : "owner-A";
        var project = condition == "Scope" ? "SecretProject" : "Atlas";
        fixture = new Phase0IdentityNativeFixture(new Phase0IdentityFixturePlan(
            issuer, audience, project, action, clientId, owner, true,
            condition != "Membership", condition != "Branch"), clock);
        var issued = fixture.Issue("A");
        Assert.Equal(200, issued.Status);
        Assert.Equal("Reference", issued.AccessTokenType);
        clock.Set(DateTimeOffset.FromUnixTimeSeconds(1050));
        captured = fixture.Introspect("A", out originalProtocol);
        Assert.True(captured.Active);
        Assert.NotNull(originalProtocol);
        if (condition == "Revoked") fixture.RevokeNodeA();
    }

    /// <inheritdoc />
    public (string Head, string Draft, int Objects)? ReadState() => RequiredFixture.ReadContentState();

    /// <inheritdoc />
    public Phase0IdentityAdmission Admit(string action) => ReadAdmission(action, clock.UtcNow, out _);

    /// <inheritdoc />
    public void AdvanceIssuerClock(DateTimeOffset instant) => clock.Set(instant);

    /// <inheritdoc />
    public Phase0IdentityExpiryObservation AdmitAtIssuerClock(string action)
    {
        var retained = RequiredFixture.HasStoredReferenceGrant("A");
        var now = clock.UtcNow;
        var admission = ReadAdmission(action, now, out var protocol);
        return new Phase0IdentityExpiryObservation(admission, now, protocol, retained);
    }

    /// <summary>Reads current introspection once and preserves the separate original token observation for admission.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.</remarks>
    private Phase0IdentityAdmission ReadAdmission(string action, DateTimeOffset now, out Phase0IdentityExpiryIntrospection? protocol)
    {
        var current = RequiredFixture.Introspect("A", out protocol);
        return RequiredFixture.ReadAdmission(action, current,
            captured ?? throw new InvalidOperationException("Issued claims were not captured."),
            originalProtocol ?? throw new InvalidOperationException("Original introspection was not captured."), now);
    }

    /// <summary>Releases the isolated issuer and protected stores.</summary>
    public void Dispose() => fixture?.Dispose();

    /// <summary>Gets the prepared fixture or fails the binding immediately.</summary>
    private Phase0IdentityNativeFixture RequiredFixture => fixture ?? throw new InvalidOperationException("Admission fixture was not prepared.");
}
