namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Defines the before and after observations for listeners that stayed healthy across both probes.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8ReciprocalSqlLinkIsolation.</remarks>
internal static class Phase8SqlListenerWindowContract
{
    /// <summary>Requires the same two independently measured listeners to be locally healthy afterward.</summary>
    internal static void AssertUnchanged(IReadOnlyList<Listener> before, IReadOnlyList<Listener> after)
    {
        Assert.Equal(2, before.Count);
        Assert.Equal(2, after.Count);
        Assert.Equal(new[] { "LAB-OMARCHY", "PAYTON-LEGION2" }, before.Select(item => item.Host).Order(StringComparer.Ordinal));
        Assert.All(before, item =>
        {
            Assert.True(item.Pid > 0);
            Assert.Equal(1, item.Value);
            Assert.True(item.LocallyConnected);
        });
        Assert.Equal(before.OrderBy(item => item.Host, StringComparer.Ordinal),
            after.OrderBy(item => item.Host, StringComparer.Ordinal));
    }

    /// <summary>Identifies the original process, exact candidate and independent local SQL observation.</summary>
    internal sealed record Listener(string Host, string RunId, string Head, int Pid, string Address, int Port,
        string Receipt, bool LocallyConnected, int Value);
}
