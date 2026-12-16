namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks the same exact audit inventory and post-restart observations for mock and native fixtures.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
internal static class FederationRecoveryAuditContract
{
    /// <summary>Captures the compared inventory, actual outbound writes, both ledgers, and the hash-conflict reply.</summary>
    internal sealed record Observation(IReadOnlyList<string> Offered, IReadOnlyList<string> Requested,
        IReadOnlyList<string> Delivered, IReadOnlyList<string> HubRecords, IReadOnlyList<string> OriginRecords,
        int ConflictStatus, string? ConflictError);

    /// <summary>Asserts exact recovery with no invented acknowledgement or replay of retained and imported records.</summary>
    internal static void Verify(Observation recovered)
    {
        Assert.Equal(["present", "missing"], recovered.Offered);
        Assert.Equal("missing", Assert.Single(recovered.Requested));
        Assert.Equal("missing:signed", Assert.Single(recovered.Delivered));
        Assert.Equal(["present:old", "missing:signed"], recovered.HubRecords);
        Assert.Equal(["present:old", "missing:signed", "imported:other"], recovered.OriginRecords);
        Assert.Equal((409, "audit_id_conflict"), (recovered.ConflictStatus, recovered.ConflictError));
    }
}
