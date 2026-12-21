using Xunit.Sdk;
using Listener = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8SqlListenerWindowContract.Listener;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Discriminates continuous health from listener loss, substitution, and incomplete observations.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8ReciprocalSqlLinkIsolation.</remarks>
public sealed class Phase8SqlListenerWindowTests
{
    private static readonly Listener[] Before =
    [
        new("LAB-OMARCHY", "isolated-sql-fixture", "fixture-candidate", 40, "127.0.0.1", 33446, "listen-40", true, 1),
        new("PAYTON-LEGION2", "isolated-sql-fixture", "fixture-candidate", 41, "127.0.0.1", 33446, "listen-41", true, 1),
    ];

    /// <summary>Accepts exactly both original listeners with fresh matching measurements, irrespective of enumeration order.</summary>
    [Fact]
    public void BothOriginalSqlListenersRemainLocallyHealthyAfterReciprocalRefusal() =>
        Phase8SqlListenerWindowContract.AssertUnchanged(Before, [Before[1] with { }, Before[0] with { }]);

    /// <summary>Detects missing, substituted or unhealthy after-probe measurements.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("restarted")]
    [InlineData("wrong-run")]
    [InlineData("wrong-candidate")]
    [InlineData("wrong-port")]
    [InlineData("different-receipt")]
    [InlineData("unreachable")]
    [InlineData("wrong-query-result")]
    public void IncompleteAfterProbeMeasurementsAreRejected(string fault)
    {
        var first = Before[0];
        var second = Before[1];
        Listener[] after = fault switch
        {
            "missing" => [second],
            "duplicate" => [second, second],
            "restarted" => [first with { Pid = 70 }, second],
            "wrong-run" => [first with { RunId = "earlier-run" }, second],
            "wrong-candidate" => [first with { Head = "earlier-candidate" }, second],
            "wrong-port" => [first with { Port = 33448 }, second],
            "different-receipt" => [first with { Receipt = "different-listener" }, second],
            "unreachable" => [first with { LocallyConnected = false }, second],
            "wrong-query-result" => [first with { Value = 0 }, second],
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => Phase8SqlListenerWindowContract.AssertUnchanged(Before, after));
    }
}
