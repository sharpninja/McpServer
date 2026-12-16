namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks derived query results against the exact accepted branch head.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-184 ac-AcceptedHeadRebuildsBranchIndex,
/// TR-MCP-FEDERATION-011 and TEST-MCP-232. Mock and native probes use the same assertions.</remarks>
internal static class FederationRecoveryIndexContract
{
    /// <summary>Verifies a rebuilt index and rejects stale responses labeled as the new revision.</summary>
    internal static void Verify(IndexInput input, IndexObservation indexed)
    {
        Assert.Equal(input.AcceptedHead, indexed.AcceptedHead);
        Assert.Equal(input.AcceptedHead, indexed.RebuiltHead);
        Assert.NotEmpty(indexed.QueriesDuringRebuild);
        Assert.All(indexed.QueriesDuringRebuild, read =>
        {
            Assert.Equal(input.AcceptedHead, read.RequestedHead);
            if (read.Value is not null)
                Assert.Equal(input.AcceptedValue, read.Value);
        });
        Assert.Equal(new IndexedRead(input.AcceptedHead, input.AcceptedValue), indexed.ReadAfterRebuild);
    }

    /// <summary>Supplies independently observed heads and source values.</summary>
    internal sealed record IndexInput(string PreviousHead, string AcceptedHead, string PreviousValue, string AcceptedValue);

    /// <summary>Identifies the requested head and its observed query value, if available.</summary>
    internal sealed record IndexedRead(string RequestedHead, string? Value);

    /// <summary>Captures current refs and query results during and after a rebuild.</summary>
    internal sealed record IndexObservation(string AcceptedHead, string RebuiltHead,
        IReadOnlyList<IndexedRead> QueriesDuringRebuild, IndexedRead ReadAfterRebuild);
}
