namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Characterizes the pinned IdentityServer endpoint's raw reference-token expiry boundary.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, exact expiry fixture boundary. Compare the pinned provider's raw response with the design's gateway boundary using the genuine grant.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0ReferenceTokenBoundaryNativeTests
{
    /// <summary>Reads the same genuine persisted reference token before, at and one clock tick after its advertised expiry.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-005 B5, TR-MCP-FEDERATION-012 and TEST-MCP-233, exact expiry fixture boundary. Assert provider activity separately from the gateway's admission contract.</remarks>
    [Fact]
    public void PinnedDuendeExpiresRetainedReferenceTokenOnlyAfterAdvertisedExpiry()
    {
        var issueTime = DateTimeOffset.FromUnixTimeSeconds(1000);
        var expiryTime = DateTimeOffset.FromUnixTimeSeconds(1300);
        var clock = new Phase0IdentityNativeFixture.ReferenceTokenClock(issueTime);
        using var fixture = new Phase0IdentityNativeFixture(
            new Phase0IdentityFixturePlan("https://issuer.fixture.test", "qbrain-federation", "Atlas",
                "publish", "fed.node.A", "owner-A", true, true, true),
            clock);

        var issued = fixture.Issue("A");
        Assert.Equal(200, issued.Status);
        Assert.Equal("Reference", issued.AccessTokenType);
        Assert.Equal((true, 1), fixture.ReadClientState("A"));

        clock.Set(DateTimeOffset.FromUnixTimeSeconds(1050));
        var baseline = fixture.Introspect("A", out var baselineProtocol);
        Assert.Equal(200, baseline.Status);
        Assert.True(baseline.Active);
        Assert.Equal(new Phase0IdentityExpiryIntrospection(200, true, "https://issuer.fixture.test",
            1000, 1300, false), baselineProtocol);

        clock.Set(expiryTime.AddTicks(-1));
        Assert.True(fixture.HasStoredReferenceGrant("A"));
        Assert.True(fixture.Introspect("A").Active);
        Assert.Equal((true, 1), fixture.ReadClientState("A"));

        clock.Set(expiryTime);
        Assert.True(fixture.HasStoredReferenceGrant("A"));
        var atExpiry = fixture.Introspect("A", out var exactProtocol);
        Assert.Equal(200, atExpiry.Status);
        Assert.True(atExpiry.Active);
        Assert.Equal(baselineProtocol, exactProtocol);
        Assert.Equal((true, 1), fixture.ReadClientState("A"));

        clock.Set(expiryTime.AddTicks(1));
        Assert.True(fixture.HasStoredReferenceGrant("A"));
        var afterExpiry = fixture.Introspect("A", out var afterProtocol);
        Assert.Equal(200, afterExpiry.Status);
        Assert.False(afterExpiry.Active);
        Assert.Equal(new Phase0IdentityExpiryIntrospection(200, false, null, null, null, true), afterProtocol);
        Assert.Equal((true, 0), fixture.ReadClientState("A"));
    }
}