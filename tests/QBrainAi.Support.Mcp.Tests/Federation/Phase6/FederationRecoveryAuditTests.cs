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
