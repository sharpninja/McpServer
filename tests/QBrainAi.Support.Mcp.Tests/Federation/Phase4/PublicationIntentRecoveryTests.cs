using static QBrainAi.Support.Mcp.Tests.Federation.Phase4.PublicationIntentRecoveryContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase4;

/// <summary>Proves that durable local history repairs the publication-intent crash window without echoing imports.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-003, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart,
/// TR-MCP-FEDERATION-002 and TEST-MCP-223. The publication boundary is a scripted peer for mock validation.</remarks>
public sealed class PublicationIntentRecoveryTests
{
    /// <summary>Replays the restart and reconnect contract against the test-owned fake.</summary>
    [Fact]
    public Task OfflineCommitDiscoveredAfterRestart() => AssertRecoveryAsync(new ScriptedRecoveryProbe());

    /// <summary>Checks that a replay, incomplete recovery or an echoed import fails the contract.</summary>
    /// <param name="fault">The wrong condition injected at an independent readback.</param>
    [Theory]
    [InlineData("early-intent")]
    [InlineData("lost-commit")]
    [InlineData("missing-intent")]
    [InlineData("duplicate-intent")]
    [InlineData("published-offline")]
    [InlineData("recreated-commit")]
    [InlineData("echoed-import")]
    [InlineData("not-published")]
    [InlineData("duplicate-publication")]
    [InlineData("missing-receipt")]
    public Task InvalidRecoveryIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => AssertRecoveryAsync(new ScriptedRecoveryProbe(fault)));

    private sealed class ScriptedRecoveryProbe(string fault = "") : IPublicationRecoveryProbe
    {
        private bool _committed;
        private bool _restarted;
        private int _scans;
        private string? _imported;

        public Task CommitOfflineThenStopBeforeIntentAsync()
        {
            Assert.False(_committed);
            _committed = true;
            return Task.CompletedTask;
        }

        public Task RestartOfflineAsync()
        {
            Assert.True(_committed);
            _restarted = true;
            return Task.CompletedTask;
        }

        public Task ScanAsync()
        {
            Assert.True(_restarted);
            _scans++;
            return Task.CompletedTask;
        }

        public Task ReconnectAndImportAsync(string importedHead)
        {
            Assert.Equal(2, _scans);
            _imported = importedHead;
            return Task.CompletedTask;
        }

        public Task<PublicationRecoveryState> ReadAsync()
        {
            var history = new List<string> { "A1" };
            if (_imported is not null)
            {
                history.Add(_imported);
            }

            return Task.FromResult(_scans switch
            {
                0 => new PublicationRecoveryState(history, fault == "early-intent" ? ["A1"] : [], [], []),
                2 => new PublicationRecoveryState(fault == "lost-commit" ? [] : history, fault switch
                {
                    "missing-intent" => [],
                    "duplicate-intent" => ["A1", "A1"],
                    _ => ["A1"]
                }, fault == "published-offline" ? ["A1"] : [], []),
                4 => new PublicationRecoveryState(fault == "recreated-commit" ? ["A1", "B1", "A2"] : history, [],
                    fault switch
                    {
                        "echoed-import" => ["A1", "B1"],
                        "not-published" => [],
                        "duplicate-publication" => ["A1", "A1"],
                        _ => ["A1"]
                    }, fault == "missing-receipt" ? [] : ["A1"]),
                _ => throw new InvalidOperationException("Required recovery checkpoints were not observed.")
            });
        }
    }
}
