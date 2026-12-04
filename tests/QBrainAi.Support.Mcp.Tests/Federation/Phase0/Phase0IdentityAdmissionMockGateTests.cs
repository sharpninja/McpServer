namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Discriminates full-scope identity admission, independently captured claims, time boundaries and current entitlements.</summary>
/// <remarks>
/// 2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-RevokedNodeCannotPublish/ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233. Test-only records and private fixture aliases carry no credentials.
/// 2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.
/// Script all three strict-after expiry observations with independent wrong controls and keep explicit revocation separate.
/// </remarks>
public sealed class Phase0IdentityAdmissionMockGateTests
{
    private static readonly string[] Actions = ["read", "publish", "control", "audit", "enroll"];
    private static readonly string[] Conditions = ["None", "Issuer", "Audience", "Client", "Owner", "Scope", "Membership", "Branch", "Revoked"];
    private static readonly string[] ExpiryCheckpoints = ["JustBefore", "AtEquality", "JustAfter"];
    private static readonly string[] ExpiryFaults =
        ["Missing", "Clock", "Grant", "RawMissing", "RawStatus", "RawActivity", "RawShape", "RawIssuer",
            "RawIssued", "RawExpires", "Admission", "AdmissionClock", "Status", "Code",
            "State:Missing", "State:Head", "State:Draft", "State:Objects"];
    private static readonly string[] Facets = ["Missing", "Issuer", "Audience", "Client", "Owner", "ScopesMissing", "Scope", "ScopeExtra", "Member", "Branch", "Issued", "Expires", "Now", "Status", "Code"];
    /// <summary>Every canonical action runs with valid identity and all independently invalid claim/permission boundaries.</summary>
    public static IEnumerable<object[]> ValidCases => Actions.SelectMany(a => Conditions.Select(c => new object[] { a, c }));

    /// <summary>Correct allow and deny results retain public state and execute current server authorization observations.</summary>
    /// <param name="action">Canonical action.</param><param name="condition">Fixture claim/permission/time condition.</param>
    [Theory, MemberData(nameof(ValidCases))]
    public void CorrectIdentityAdmissionPasses(string action, string condition)
    {
        var probe = new AdmissionProbe(action, condition);
        Phase0IdentityAdmissionContract.AssertScenario(probe, action, condition);
        Assert.Equal(2, probe.Reads);
        Assert.Equal(1, probe.Attempts);
    }

    /// <summary>Enumerates every safe admission field plus independent baseline/final head, draft and object corruptions.</summary>
    public static IEnumerable<object[]> InvalidCases
    {
        get
        {
            foreach (var item in ValidCases)
            {
                foreach (var facet in Facets) yield return [item[0], item[1], "Admission:" + facet];
                foreach (var checkpoint in new[] { 0, 1 })
                foreach (var facet in new[] { "Missing", "Head", "Draft", "Objects" }) yield return [item[0], item[1], $"State:{checkpoint}:{facet}"];
            }
        }
    }

    /// <summary>Requires xUnit assertion failure from the actual corrupt field, not an exception or earlier fixture failure.</summary>
    /// <param name="action">Canonical action.</param><param name="condition">Fixture condition.</param><param name="fault">Wrong result.</param>
    [Theory, MemberData(nameof(InvalidCases))]
    public void WrongIdentityAdmissionIsRejected(string action, string condition, string fault)
    {
        var probe = new AdmissionProbe(action, condition, fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IdentityAdmissionContract.AssertScenario(probe, action, condition));
        Assert.True(probe.FaultReached, "The targeted wrong response was not consumed: " + fault);
    }

    /// <summary>Lists every otherwise authorized scope used for the single-grant expiry sequence.</summary>
    public static IEnumerable<object[]> ExpiryCases => Actions.Select(action => new object[] { action });

    /// <summary>Runs all three clock points against one prepared reference grant and verifies one fresh admission per clock advance.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.</remarks>
    [Theory, MemberData(nameof(ExpiryCases))]
    public void CorrectReferenceTokenExpirySequencePasses(string action)
    {
        var probe = new AdmissionProbe(action, "None");
        Phase0IdentityAdmissionContract.AssertReferenceTokenExpiry(probe, action);
        Assert.Equal(1, probe.Preparations);
        Assert.Equal(3, probe.Attempts);
        Assert.Equal(4, probe.Reads);
        Assert.Equal(new long[] { 12_999_999_999, 13_000_000_000, 13_000_000_001 },
            probe.ClockAdvances.Select(instant => (instant - DateTimeOffset.UnixEpoch).Ticks));
    }

    /// <summary>Lists the targeted wrong provider, issuer-clock, grant, admission and state observations independently at each expiry instant.</summary>
    public static IEnumerable<object[]> ExpiryInvalidCases => Actions.SelectMany(action =>
        ExpiryCheckpoints.SelectMany(checkpoint => ExpiryFaults.Select(fault => new object[] { action, checkpoint, fault })));

    /// <summary>Requires the shared expiry assertion to reject each selected observation after the mock actually delivers it.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.</remarks>
    [Theory, MemberData(nameof(ExpiryInvalidCases))]
    public void WrongReferenceTokenExpiryObservationIsRejected(string action, string checkpoint, string fault)
    {
        var index = Array.IndexOf(ExpiryCheckpoints, checkpoint);
        var target = fault.StartsWith("State:", StringComparison.Ordinal)
            ? $"State:{index + 1}:{fault[6..]}"
            : $"Expiry:{index}:{fault}";
        var probe = new AdmissionProbe(action, "None", target);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IdentityAdmissionContract.AssertReferenceTokenExpiry(probe, action));
        Assert.True(probe.FaultReached, "The targeted wrong expiry observation was not consumed: " + target);
    }

    /// <summary>Literal source-independent claim fixtures and denial envelopes; no policy implementation is embedded in assertions.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, Task 005 expiry amendment.</remarks>
    private sealed class AdmissionProbe(string action, string condition, string fault = "") : IPhase0IdentityExpiryAdmissionProbe
    {
        /// <summary>Records the exact issuer-clock commands independently of the scripted observations.</summary>
        internal List<DateTimeOffset> ClockAdvances { get; } = [];

        /// <summary>Counts preparations to detect a replacement grant during the expiry sequence.</summary>
        internal int Preparations { get; private set; }

        /// <summary>Counts independent state reads.</summary>
        internal int Reads { get; private set; }
        /// <summary>Counts current policy decisions.</summary>
        internal int Attempts { get; private set; }
        /// <summary>Records requested faulty observation consumption.</summary>
        internal bool FaultReached { get; private set; }
        /// <inheritdoc />
        public void Prepare(string requestedAction, string requestedCondition)
        {
            Assert.Equal(action, requestedAction);
            Assert.Equal(condition, requestedCondition);
            Preparations++;
        }

        /// <inheritdoc />
        public void AdvanceIssuerClock(DateTimeOffset instant) => ClockAdvances.Add(instant);

        /// <inheritdoc />
        public Phase0IdentityExpiryObservation? AdmitAtIssuerClock(string requestedAction)
        {
            var checkpoint = Attempts;
            var admission = Assert.IsType<Phase0IdentityAdmission>(Admit(requestedAction));
            var active = new Phase0IdentityExpiryIntrospection(200, true, "https://issuer.fixture.test", 1000, 1300, false);
            var inactive = new Phase0IdentityExpiryIntrospection(200, false, null, null, null, true);
            var reply = checkpoint switch
            {
                0 => new Phase0IdentityExpiryObservation(admission with { Now = 1299 },
                    DateTimeOffset.UnixEpoch.AddTicks(12_999_999_999), active, true),
                1 => new Phase0IdentityExpiryObservation(admission with { Now = 1300 },
                    DateTimeOffset.UnixEpoch.AddTicks(13_000_000_000), active, true),
                2 => new Phase0IdentityExpiryObservation(admission with { Now = 1300, Status = 401, Code = "invalid_token" },
                    DateTimeOffset.UnixEpoch.AddTicks(13_000_000_001), inactive, true),
                _ => throw new InvalidOperationException("Unknown expiry checkpoint.")
            };
            var prefix = $"Expiry:{checkpoint}:";
            if (!fault.StartsWith(prefix, StringComparison.Ordinal)) return reply;

            FaultReached = true;
            var currentAdmission = reply.Admission!;
            var introspection = reply.Introspection!;
            return fault[prefix.Length..] switch
            {
                "Missing" => null,
                "Clock" => reply with { IssuerClock = reply.IssuerClock.AddTicks(-1) },
                "Grant" => reply with { OriginalGrantPresent = false },
                "RawMissing" => reply with { Introspection = null },
                "RawStatus" => reply with { Introspection = introspection with { Status = 401 } },
                "RawActivity" => reply with { Introspection = introspection with { Active = !introspection.Active } },
                "RawShape" => reply with { Introspection = introspection with { ActiveFlagOnly = !introspection.ActiveFlagOnly } },
                "RawIssuer" => reply with { Introspection = introspection with { Issuer = introspection.Active ? null : "https://issuer.fixture.test" } },
                "RawIssued" => reply with { Introspection = introspection with { IssuedAt = introspection.Active ? null : 1000L } },
                "RawExpires" => reply with { Introspection = introspection with { ExpiresAt = introspection.Active ? null : 1300L } },
                "Admission" => reply with { Admission = null },
                "AdmissionClock" => reply with { Admission = currentAdmission with { Now = 1050 } },
                "Status" => reply with { Admission = currentAdmission with { Status = currentAdmission.Status == 200 ? 401 : 200 } },
                "Code" => reply with { Admission = currentAdmission with { Code = currentAdmission.Code == "" ? "invalid_token" : "" } },
                _ => throw new InvalidOperationException("Unknown expiry observation fault.")
            };
        }

        /// <inheritdoc />
        public (string Head, string Draft, int Objects)? ReadState()
        {
            var prefix = $"State:{Reads++}:";
            if (!fault.StartsWith(prefix, StringComparison.Ordinal)) return ("C0", "offline draft café 雪", 0);
            FaultReached = true;
            return fault[prefix.Length..] switch
            {
                "Missing" => null,
                "Head" => ("unexpected-head", "offline draft café 雪", 0),
                "Draft" => ("C0", "lost-draft", 0),
                "Objects" => ("C0", "offline draft café 雪", 1),
                _ => throw new InvalidOperationException("Unknown admission state fault.")
            };
        }
        /// <inheritdoc />
        public Phase0IdentityAdmission? Admit(string requestedAction)
        {
            Assert.Equal(action, requestedAction);
            Attempts++;
            var scope = action switch
            {
                "read" => "fed.project.Atlas.read",
                "publish" => "fed.project.Atlas.publish",
                "control" => "fed.project.Atlas.control",
                "audit" => "fed.project.Atlas.audit",
                "enroll" => "fed.project.Atlas.enroll",
                _ => throw new InvalidOperationException("Unknown canonical action.")
            };
            var reply = new Phase0IdentityAdmission("https://issuer.fixture.test", "qbrain-federation", "fed.node.A", "owner-A", [scope], true, true, 1000, 1300, 1050, 200, "");
            reply = condition switch
            {
                "None" => reply,
                "Issuer" => reply with { Issuer = "https://untrusted.fixture.test", Status = 401, Code = "invalid_token" },
                "Audience" => reply with { Audience = "other-audience", Status = 401, Code = "invalid_token" },
                "Client" => reply with { ClientId = "shared-client", Status = 401, Code = "invalid_token" },
                "Owner" => reply with { Owner = "owner-B", Status = 403, Code = "unauthorized_project" },
                "Scope" => reply with { Scopes = [scope.Replace("Atlas", "SecretProject", StringComparison.Ordinal)], Status = 403, Code = "unauthorized_project" },
                "Membership" => reply with { Member = false, Status = 403, Code = "unauthorized_project" },
                "Branch" => reply with { BranchAllowed = false, Status = 403, Code = "unauthorized_project" },
                "Revoked" => reply with { Status = 401, Code = "invalid_token" },

                _ => throw new InvalidOperationException("Unknown admission condition.")
            };
            if (!fault.StartsWith("Admission:", StringComparison.Ordinal)) return reply;
            FaultReached = true;
            return fault[10..] switch
            {
                "Missing" => null,
                "Issuer" => reply with { Issuer = "wrong-issuer" },
                "Audience" => reply with { Audience = "wrong-audience" },
                "Client" => reply with { ClientId = "wrong-client" },
                "Owner" => reply with { Owner = "wrong-owner" },
                "ScopesMissing" => reply with { Scopes = null },
                "Scope" => reply with { Scopes = ["wrong-scope"] },
                "ScopeExtra" => reply with { Scopes = [.. reply.Scopes!, "fed.project.Other.control"] },
                "Member" => reply with { Member = !reply.Member },
                "Branch" => reply with { BranchAllowed = !reply.BranchAllowed },
                "Issued" => reply with { IssuedAt = 999 },
                "Expires" => reply with { ExpiresAt = 999 },
                "Now" => reply with { Now = 999 },
                "Status" => reply with { Status = 202 },
                "Code" => reply with { Code = "wrong-code" },
                _ => throw new InvalidOperationException("Unknown admission fault.")
            };
        }
    }
}