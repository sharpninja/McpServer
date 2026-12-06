using Xunit;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Exercises the approved project/control data boundaries through test-owned interfaces.</summary>
/// <remarks>
/// 2026-12-06: TASK-FEDPH2-002/006, FR-MCP-184 ac-CloneOmitsSecrets/ac-AuditReachesHub,
/// FR-MCP-188 ac-FederationBypassesQuadBrainKeyserver/ac-ImportedOperationalRowsRemainInert,
/// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-011/015, TEST-MCP-232/236.
/// </remarks>
public sealed class FederationDataBoundaryTests
{
    /// <summary>Observes operational canaries in their own store and verifies the cloned data and history.</summary>
    [Fact]
    public Task CloneOmitsSecrets() => FederationDataBoundaryContract.AssertCloneAsync(new ScriptedDataBoundary());

    /// <summary>Proves the offline record, reconnect delivery and unchanged refs against a test receiver.</summary>
    [Fact]
    public Task OfflineAuditOutboxReachesTestReceiver() => FederationDataBoundaryContract.AssertAuditAsync(new ScriptedDataBoundary());

    /// <summary>Proves historical operation payloads are retained without invoking domain commands.</summary>
    [Fact]
    public Task ImportedOperationalRowsRemainInert() => FederationDataBoundaryContract.AssertInertImportAsync(new ScriptedDataBoundary());

    /// <summary>Checks the reachability and effects of authorized federation commands separately from QuadBrain work.</summary>
    [Fact]
    public Task FederationBypassesQuadBrainKeyserver() => FederationDataBoundaryContract.AssertKeyserverBoundaryAsync(new ScriptedDataBoundary());

    /// <summary>Rejects canaries in cloned rows, in project history, and an omitted versioned row.</summary>
    [Theory]
    [InlineData("path cloned")]
    [InlineData("path embedded in row")]
    [InlineData("credential in history")]
    [InlineData("source row omitted")]
    [InlineData("control record discarded")]
    public Task WrongCloneIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() => FederationDataBoundaryContract.AssertCloneAsync(new ScriptedDataBoundary(fault)));

    /// <summary>Rejects loss, duplication and reliance on history changes during independent audit delivery.</summary>
    [Theory]
    [InlineData("outbox lost on reopen")]
    [InlineData("delivery omitted")]
    [InlineData("duplicate delivery")]
    [InlineData("origin pruned")]
    [InlineData("ref modified")]
    [InlineData("offline transport called")]
    public Task WrongDeliveryIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() => FederationDataBoundaryContract.AssertAuditAsync(new ScriptedDataBoundary(fault)));

    /// <summary>Rejects a replay of the historical effect and rejects lost audit evidence.</summary>
    [Theory]
    [InlineData("import replayed")]
    [InlineData("import discarded")]
    public Task WrongImportIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() => FederationDataBoundaryContract.AssertInertImportAsync(new ScriptedDataBoundary(fault)));

    /// <summary>Rejects unnecessary keyserver dependencies, swallowed operations, and bypass of actual QuadBrain work.</summary>
    [Theory]
    [InlineData("federation called keyserver")]
    [InlineData("work swallowed")]
    [InlineData("quadbrain bypassed")]
    public Task WrongCoordinatorUseIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() => FederationDataBoundaryContract.AssertKeyserverBoundaryAsync(new ScriptedDataBoundary(fault)));

    /// <summary>Provides independently scripted readbacks for the project clone, local outbox, and effect boundaries.</summary>
    private sealed class ScriptedDataBoundary(string fault = "") : IFederationDataBoundaryProbe
    {
        private readonly AuditEntry entry = new("LG", Guid.Parse("4c436032-235a-44f4-8689-2fb7e4c4d257"), "Atlas", "T1", "TODO title changed");
        private readonly List<AuditEntry> origin = [];
        private readonly List<AuditEntry> receiver = [];
        private bool online;

        /// <inheritdoc />
        public Task<CloneReadback> CloneAsync()
        {
            string[] control = fault == "control record discarded" ? ["fixture-local-owner"] : ["fixture-control-only", "F:/Fixture/Atlas"];
            string[] rows = fault == "source row omitted" ? [] : fault == "path cloned" ? ["T1", "F:/Fixture/Atlas"] :
                fault == "path embedded in row" ? ["T1", "root=F:/Fixture/Atlas;active=true"] : ["T1"];
            string[] history = fault == "credential in history" ? ["C0", "fixture-control-only"] : ["C0"];
            return Task.FromResult(new CloneReadback(control, rows, history));
        }

        /// <inheritdoc />
        public void SetConnectivity(bool isOnline) => online = isOnline;

        /// <inheritdoc />
        public Task RecordOfflineEditAsync(string todo, string title)
        {
            Assert.False(online);
            Assert.Equal("T1", todo);
            Assert.Equal("local", title);
            origin.Add(entry);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task ReopenOriginAsync()
        {
            if (fault == "outbox lost on reopen")
                origin.Clear();
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<int> TryDeliverAsync()
        {
            if (!online)
                return Task.FromResult(fault == "offline transport called" ? 1 : 0);
            if (fault != "delivery omitted")
                receiver.AddRange(origin);
            if (fault == "duplicate delivery")
                receiver.Add(entry);
            if (fault == "origin pruned")
                origin.Clear();
            return Task.FromResult(1);
        }

        /// <inheritdoc />
        public Task<AuditReadback> ReadAuditAsync() =>
            Task.FromResult(new AuditReadback(origin.ToArray(), receiver.ToArray(), "C0", fault == "ref modified" ? "LG1" : "C0"));

        /// <inheritdoc />
        public Task<ImportReadback> ImportHistoricalEvidenceAsync(string commandName, string receipt)
        {
            Assert.Equal("send-email", commandName);
            Assert.Equal("archived-receipt", receipt);
            return Task.FromResult(new ImportReadback(
                fault == "import discarded" ? null : "send-email",
                fault == "import discarded" ? null : "archived-receipt",
                fault == "import replayed" ? 1 : 0));
        }

        /// <inheritdoc />
        public Task<CoordinatorReadback> RunWithDegradedCoordinatorAsync() =>
            Task.FromResult(new CoordinatorReadback(
                fault == "work swallowed" ? ["commit", "control"] : ["commit", "control", "audit"],
                fault == "federation called keyserver" ? 1 : 0,
                fault == "quadbrain bypassed" ? 0 : 1));
    }
}
