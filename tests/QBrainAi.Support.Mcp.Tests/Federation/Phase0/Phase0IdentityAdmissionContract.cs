namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Safe claim and current authorization observations captured separately from an admission decision.</summary>
/// <param name="Issuer">Actual configured issuer identity.</param><param name="Audience">Introspected audience.</param>
/// <param name="ClientId">Authenticated node client.</param><param name="Owner">Protected enrolled human owner.</param>
/// <param name="Scopes">Complete granted canonical scopes.</param><param name="Member">Current server project membership.</param>
/// <param name="BranchAllowed">Current server branch permission.</param><param name="IssuedAt">Fixture clock issuance seconds.</param>
/// <param name="ExpiresAt">Observed expiry seconds.</param><param name="Now">Independent fixture clock.</param>
/// <param name="Status">Observed admission status.</param><param name="Code">Stable denial code, empty on success.</param>
/// <remarks>2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish/ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233. No raw token, secret, JWT conversion or new product API is introduced.</remarks>
internal sealed record Phase0IdentityAdmission(string? Issuer, string? Audience, string? ClientId, string? Owner,
    IReadOnlyList<string>? Scopes, bool Member, bool BranchAllowed, long IssuedAt, long ExpiresAt, long Now, int Status, string? Code);

/// <summary>Fixture for complete canonical action scopes plus issuer, lifetime and current server-side entitlement checks.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185; TR-MCP-FEDERATION-012; TEST-MCP-233.
/// The 300-second lifetime is a disposable fixture choice, not a newly imposed production timeout.</remarks>
internal interface IPhase0IdentityAdmissionProbe
{
    /// <summary>Prepares node A/owner-A, Atlas/main and an explicit isolated claim or membership fault.</summary>
    /// <param name="action">read, publish, control, audit or enroll.</param><param name="condition">One fixture condition.</param>
    void Prepare(string action, string condition);
    /// <summary>Independently reads public head, retained local draft and zero publication counters.</summary>
    /// <returns>Observed public head, draft and object count, or null on failed observation.</returns>
    (string Head, string Draft, int Objects)? ReadState();
    /// <summary>Performs gateway admission using the privately retained reference token and current server authorization.</summary>
    /// <param name="action">Requested canonical action.</param><returns>Safe independent claims, entitlements, timing and decision observations.</returns>
    Phase0IdentityAdmission? Admit(string action);
}

/// <summary>Safe fields from the actual introspection protocol response for one reference-token expiry attempt.</summary>
/// <param name="Status">Provider HTTP status.</param>
/// <param name="Active">Provider activity flag.</param>
/// <param name="Issuer">Returned issuer claim, absent from an inactive response.</param>
/// <param name="IssuedAt">Returned issuance NumericDate when present.</param>
/// <param name="ExpiresAt">Returned expiry NumericDate when present.</param>
/// <param name="ActiveFlagOnly">Whether the response contains only the active property.</param>
/// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment. Keep absent protocol fields observable.</remarks>
internal sealed record Phase0IdentityExpiryIntrospection(
    int Status, bool Active, string? Issuer, long? IssuedAt, long? ExpiresAt, bool ActiveFlagOnly);

/// <summary>Separate issuer-clock, provider activity and admission observations for one expiry attempt.</summary>
/// <param name="Admission">Gateway outcome plus the trusted original grant claims captured while it was active.</param>
/// <param name="IssuerClock">Precise current issuer time observed independently of introspection.</param>
/// <param name="Introspection">Safe fields from the actual current provider response.</param>
/// <param name="OriginalGrantPresent">Whether the originally issued reference grant was still present immediately before the request.</param>
/// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment. Keep raw protocol fields and frozen original claims distinct.</remarks>
internal sealed record Phase0IdentityExpiryObservation(
    Phase0IdentityAdmission? Admission, DateTimeOffset IssuerClock, Phase0IdentityExpiryIntrospection? Introspection,
    bool OriginalGrantPresent);

/// <summary>Advances the same prepared reference grant through the pinned provider's expiry boundary.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment. The same fixture keeps the original handle for all three admissions.</remarks>
internal interface IPhase0IdentityExpiryAdmissionProbe : IPhase0IdentityAdmissionProbe
{
    /// <summary>Advances the issuer clock without reissuing or revoking the prepared reference grant.</summary>
    /// <param name="instant">Exact UTC instant requested before the next admission.</param>
    void AdvanceIssuerClock(DateTimeOffset instant);

    /// <summary>Reads the preserved grant and runs one admission with fresh introspection at the current issuer time.</summary>
    /// <param name="action">Requested canonical action.</param>
    /// <returns>Separate grant, time, provider and gateway observations, or null on failed observation.</returns>
    Phase0IdentityExpiryObservation? AdmitAtIssuerClock(string action);
}

/// <summary>Same assertions bind correct/incorrect mock observations now and the actual protected gateway later.</summary>
/// <remarks>
/// 2026-11-19: B5; FR-MCP-185; TR-MCP-FEDERATION-012; TEST-MCP-233. Admission alone never publishes data.
/// 2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment. Check strict-after expiry using the same claim and decision assertions as other admissions.
/// </remarks>
internal static class Phase0IdentityAdmissionContract
{
    /// <summary>Checks all identity inputs independently of the resulting allow/deny envelope and frozen project state.</summary>
    /// <param name="probe">Scripted or later isolated native adapter.</param><param name="action">Canonical requested action.</param>
    /// <param name="condition">Exact known claim, scope, permission or time fixture.</param>
    internal static void AssertScenario(IPhase0IdentityAdmissionProbe probe, string action, string condition)
    {
        probe.Prepare(action, condition);
        AssertContentState(probe);
        var invalidToken = condition is "Issuer" or "Audience" or "Client" or "Revoked";
        var status = condition == "None" ? 200 : invalidToken ? 401 : 403;
        var code = condition == "None" ? "" : invalidToken ? "invalid_token" : "unauthorized_project";
        AssertAdmission(probe.Admit(action), action, condition, 1050, status, code);
        AssertContentState(probe);
    }

    /// <summary>Checks one otherwise authorized grant a tick before, at, and a tick after its advertised expiry.</summary>
    /// <param name="probe">Scripted fixture or later native binding retaining the original reference grant.</param>
    /// <param name="action">Canonical requested action.</param>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment. Reuse the grant and assert precise clock, provider activity, admission and publication independently.</remarks>
    internal static void AssertReferenceTokenExpiry(IPhase0IdentityExpiryAdmissionProbe probe, string action)
    {
        probe.Prepare(action, "None");
        AssertContentState(probe);

        var expiry = DateTimeOffset.FromUnixTimeSeconds(1300);
        AssertExpiryAttempt(probe, action, expiry.AddTicks(-1), true, 200, "");
        AssertExpiryAttempt(probe, action, expiry, true, 200, "");
        AssertExpiryAttempt(probe, action, expiry.AddTicks(1), false, 401, "invalid_token");
    }

    /// <summary>Checks one precise step of the amended Task 005 expiry boundary, including the original grant before provider validation.</summary>
    private static void AssertExpiryAttempt(IPhase0IdentityExpiryAdmissionProbe probe, string action,
        DateTimeOffset instant, bool active, int status, string code)
    {
        probe.AdvanceIssuerClock(instant);
        var observation = probe.AdmitAtIssuerClock(action);
        Assert.NotNull(observation);
        Assert.Equal(instant, observation.IssuerClock);
        Assert.True(observation.OriginalGrantPresent);
        var introspection = observation.Introspection;
        Assert.NotNull(introspection);
        Assert.Equal(200, introspection.Status);
        Assert.Equal(active, introspection.Active);
        Assert.Equal(!active, introspection.ActiveFlagOnly);
        Assert.Equal(active ? "https://issuer.fixture.test" : null, introspection.Issuer);
        Assert.Equal(active ? 1000L : (long?)null, introspection.IssuedAt);
        Assert.Equal(active ? 1300L : (long?)null, introspection.ExpiresAt);
        AssertAdmission(observation.Admission, action, "None", instant.ToUnixTimeSeconds(), status, code);
        AssertContentState(probe);
    }

    /// <summary>Checks all safe claim, authorization, timing and decision fields shared by B5 admission scenarios.</summary>
    private static void AssertAdmission(Phase0IdentityAdmission? result, string action, string condition, long now, int status, string code)
    {
        Assert.NotNull(result);
        Assert.Equal(condition == "Issuer" ? "https://untrusted.fixture.test" : "https://issuer.fixture.test", result.Issuer);
        Assert.Equal(condition == "Audience" ? "other-audience" : "qbrain-federation", result.Audience);
        Assert.Equal(condition == "Client" ? "shared-client" : "fed.node.A", result.ClientId);
        Assert.Equal(condition == "Owner" ? "owner-B" : "owner-A", result.Owner);
        Assert.Equal(new[] { condition == "Scope" ? "fed.project.SecretProject." + action : "fed.project.Atlas." + action }, result.Scopes);
        Assert.Equal(condition != "Membership", result.Member);
        Assert.Equal(condition != "Branch", result.BranchAllowed);
        Assert.Equal(1000, result.IssuedAt);
        Assert.Equal(1300, result.ExpiresAt);
        Assert.Equal(now, result.Now);
        Assert.Equal(status, result.Status);
        Assert.Equal(code, result.Code);
    }

    /// <summary>Independently checks the public head, retained draft and publication count after B5 admission attempts.</summary>
    private static void AssertContentState(IPhase0IdentityAdmissionProbe probe) =>
        Assert.Equal(("C0", "offline draft café 雪", 0), probe.ReadState());
}