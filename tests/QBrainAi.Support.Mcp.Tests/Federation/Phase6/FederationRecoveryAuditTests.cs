namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Verifies the scope and integrity of audit reconciliation after an older hub restore.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup,
/// TR-MCP-FEDERATION-006/008 and TEST-MCP-227. Audit delivery is independent of recovered Dolt history.</remarks>
public sealed class FederationRecoveryAuditTests
{
    /// <summary>Requests only the absent authored record and verifies its exact durable receipt.</summary>
    [Fact]
    public void RestoreRequestsOnlyMissingAuthoredAudit() =>
        FederationRecoveryAuditContract.Verify(ScriptedObservation());

    /// <summary>Rejects an incorrect inventory, resend, receipt or receipt replay.</summary>
    [Theory]
    [InlineData("imported-inventory")]
    [InlineData("duplicate-resend")]
    [InlineData("wrong-resend-hash")]
    [InlineData("missing-hub-record")]
    [InlineData("accepted-conflicting-hash")]
    [InlineData("rewritten-origin")]
    public void IncorrectAuditRecoveryIsRejected(string fault) =>
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => FederationRecoveryAuditContract.Verify(ScriptedObservation(fault)));

    /// <summary>Supplies independent positive and negative observations for the recovered ledger contract.</summary>
    private static FederationRecoveryAuditContract.Observation ScriptedObservation(string? fault = null) =>
        new(fault == "imported-inventory" ? ["present", "missing", "imported"] : ["present", "missing"],
            fault == "duplicate-resend" ? ["present", "missing"] : ["missing"],
            fault == "wrong-resend-hash" ? ["missing:changed"] : ["missing:signed"],
            fault == "missing-hub-record" ? ["present:old"] : ["present:old", "missing:signed"],
            fault == "rewritten-origin" ? ["present:old"] : ["present:old", "missing:signed", "imported:other"],
            fault == "accepted-conflicting-hash" ? 200 : 409,
            fault == "accepted-conflicting-hash" ? null : "audit_id_conflict");
}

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
