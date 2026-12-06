using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Holds the observation checks shared with native project, outbox, and evidence handlers.</summary>
internal static class FederationDataBoundaryContract
{
    /// <summary>Demonstrates selective project export with independently retained control values.</summary>
    internal static async Task AssertCloneAsync(IFederationCloneProbe probe)
    {
        var clone = await probe.CloneAsync();
        Assert.Contains("fixture-control-only", clone.ControlValues);
        Assert.Contains("F:/Fixture/Atlas", clone.ControlValues);
        Assert.Contains("T1", clone.ProjectRows);
        Assert.Contains("C0", clone.ProjectHistory);
        foreach (var value in clone.ControlValues)
        {
            Assert.All(clone.ProjectRows, row => Assert.DoesNotContain(value, row, StringComparison.Ordinal));
            Assert.All(clone.ProjectHistory, history => Assert.DoesNotContain(value, history, StringComparison.Ordinal));
        }
    }

    /// <summary>Checks durable origin capture, disconnected behavior, exact delivery and unchanged history.</summary>
    internal static Task AssertAuditAsync(IFederationAuditProbe probe) =>
        AssertAuditAsync(probe, Guid.Parse("4c436032-235a-44f4-8689-2fb7e4c4d257"));

    /// <summary>Checks the same script with the runtime-generated identifier observed from durable origin storage.</summary>
    internal static Task AssertGeneratedAuditAsync(IFederationAuditProbe probe) => AssertAuditAsync(probe, null);

    /// <summary>Runs the shared script for an independently fixed fixture ID or a runtime-generated ID.</summary>
    private static async Task AssertAuditAsync(IFederationAuditProbe probe, Guid? expectedId)
    {
        probe.SetConnectivity(false);
        await probe.RecordOfflineEditAsync("T1", "local");
        await probe.ReopenOriginAsync();
        Assert.Equal(0, await probe.TryDeliverAsync());
        var offline = await probe.ReadAuditAsync();
        var captured = Assert.Single(offline.Origin);
        Assert.NotEqual(Guid.Empty, captured.Id);
        var entry = new AuditEntry("LG", expectedId ?? captured.Id, "Atlas", "T1", "TODO title changed");
        Assert.Equal(entry, captured);
        Assert.Empty(offline.Hub);
        Assert.Equal("C0", offline.Main);
        Assert.Equal("C0", offline.Remote);

        probe.SetConnectivity(true);
        Assert.Equal(1, await probe.TryDeliverAsync());
        var online = await probe.ReadAuditAsync();
        Assert.Equal(entry, Assert.Single(online.Origin));
        Assert.Equal(entry, Assert.Single(online.Hub));
        Assert.Equal(offline.Main, online.Main);
        Assert.Equal(offline.Remote, online.Remote);
    }

    /// <summary>Checks complete evidence retention and observes that the historical command is inert.</summary>
    internal static async Task AssertInertImportAsync(IFederationEffectProbe probe)
    {
        Assert.Equal(new ImportReadback("send-email", "archived-receipt", 0),
            await probe.ImportHistoricalEvidenceAsync("send-email", "archived-receipt"));
    }

    /// <summary>Confirms all authorized federation operations reached their handlers without keyserver calls.</summary>
    internal static async Task AssertKeyserverBoundaryAsync(IFederationEffectProbe probe)
    {
        var result = await probe.RunWithDegradedCoordinatorAsync();
        Assert.Equal(new[] { "audit", "commit", "control" }, result.CompletedFederationCommands.Order(StringComparer.Ordinal));
        Assert.Equal(0, result.FederationKeyserverCalls);
        Assert.Equal(1, result.QuadBrainKeyserverCalls);
    }
}

/// <summary>Commands and independent observations at the project/control and audit/effect boundaries.</summary>
internal interface IFederationCloneProbe
{
    /// <summary>Clones the fixture project and inspects its row values and history independently of the control store.</summary>
    Task<CloneReadback> CloneAsync();
}

/// <summary>Exercises real or scripted audit capture, restart, delivery, and readback.</summary>
internal interface IFederationAuditProbe
{
    /// <summary>Changes the test fixture's network availability.</summary>
    void SetConnectivity(bool isOnline);

    /// <summary>Performs the ordinary local edit expected to create one operational audit record.</summary>
    Task RecordOfflineEditAsync(string todo, string title);

    /// <summary>Reopens origin storage to test audit retention across restart.</summary>
    Task ReopenOriginAsync();

    /// <summary>Runs one dispatch opportunity and returns the number of observed remote requests.</summary>
    Task<int> TryDeliverAsync();

    /// <summary>Reads the durable origin and receiver records as well as separate versioned refs.</summary>
    Task<AuditReadback> ReadAuditAsync();

}

/// <summary>Combines the project, audit and effect observation boundaries for the mock matrix.</summary>
internal interface IFederationDataBoundaryProbe : IFederationCloneProbe, IFederationAuditProbe, IFederationEffectProbe
{
}

/// <summary>Observes inert history intake and the independent QuadBrain signing boundary.</summary>
internal interface IFederationEffectProbe
{
    /// <summary>Sends one historical receipt as evidence and observes whether its named command executes.</summary>
    Task<ImportReadback> ImportHistoricalEvidenceAsync(string commandName, string receipt);

    /// <summary>Executes federation and QuadBrain command controls against an unavailable keyserver.</summary>
    Task<CoordinatorReadback> RunWithDegradedCoordinatorAsync();
}

/// <summary>Control values and independently read values from cloned rows and version history.</summary>
internal sealed record CloneReadback(string[] ControlValues, string[] ProjectRows, string[] ProjectHistory);

/// <summary>Immutable audit identity and content in a fixed fixture.</summary>
internal sealed record AuditEntry(string Origin, Guid Id, string Project, string Row, string Payload);

/// <summary>Independently observed ledgers and project refs.</summary>
internal sealed record AuditReadback(AuditEntry[] Origin, AuditEntry[] Hub, string Main, string Remote);

/// <summary>Stored historical command evidence and count of observed outbound executions.</summary>
internal sealed record ImportReadback(string? CommandName, string? Receipt, int Executions);

/// <summary>Successful command names and independently observed server-specific dependency calls.</summary>
internal sealed record CoordinatorReadback(string[] CompletedFederationCommands, int FederationKeyserverCalls, int QuadBrainKeyserverCalls);
