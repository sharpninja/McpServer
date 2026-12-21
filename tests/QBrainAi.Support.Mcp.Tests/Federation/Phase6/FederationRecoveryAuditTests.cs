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

    /// <summary>Accepts the authored history and the missing audit record in one restored epoch.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory.</remarks>
    [Fact]
    public void OlderHubRestoreRepublishesHistoryAndReconcilesMissingAudit()
    {
        var older = Guid.Parse("839d1cd7-1cab-4380-8307-a1a0148de152");
        var recovered = Guid.Parse("e2db4958-a2d4-4eb7-b7e0-b34e73bcd79d");
        FederationRecoveryAuditContract.VerifyRestoredHub(older, "A1", "A2", 40,
            new(recovered, recovered, "A1", "A2", 41, ScriptedObservation()));
    }

    /// <summary>Rejects stale or unrelated epochs and incorrect history or ledger results.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory.</remarks>
    [Theory]
    [InlineData("empty-epoch")]
    [InlineData("older-epoch")]
    [InlineData("separate-audit-epoch")]
    [InlineData("published-unreviewed")]
    [InlineData("discarded-origin-draft")]
    [InlineData("duplicate-generation")]
    [InlineData("duplicate-resend")]
    public void CombinedRecoveryRejectsIncorrectObservations(string fault)
    {
        var older = Guid.Parse("839d1cd7-1cab-4380-8307-a1a0148de152");
        var recovered = Guid.Parse("e2db4958-a2d4-4eb7-b7e0-b34e73bcd79d");
        var correct = new FederationRecoveryAuditContract.RestoredHubObservation(
            recovered, recovered, "A1", "A2", 41, ScriptedObservation());
        var incorrect = fault switch
        {
            "empty-epoch" => correct with { PublicationEpoch = Guid.Empty, AuditEpoch = Guid.Empty },
            "older-epoch" => correct with { PublicationEpoch = older, AuditEpoch = older },
            "separate-audit-epoch" => correct with { AuditEpoch = older },
            "published-unreviewed" => correct with { PublicHead = "A2" },
            "discarded-origin-draft" => correct with { OriginHead = "A1" },
            "duplicate-generation" => correct with { PublishedGeneration = 42 },
            "duplicate-resend" => correct with { Audit = ScriptedObservation("duplicate-resend") },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            FederationRecoveryAuditContract.VerifyRestoredHub(older, "A1", "A2", 40, incorrect));
    }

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
