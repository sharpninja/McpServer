namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks the same exact audit inventory and post-restart observations for mock and native fixtures.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.</remarks>
internal static class FederationRecoveryAuditContract
{
    /// <summary>Captures the compared inventory, actual outbound writes, both ledgers, and the hash-conflict reply.</summary>
    internal sealed record Observation(IReadOnlyList<string> Offered, IReadOnlyList<string> Requested,
        IReadOnlyList<string> Delivered, IReadOnlyList<string> HubRecords, IReadOnlyList<string> OriginRecords,
        int ConflictStatus, string? ConflictError);

    /// <summary>Captures the recovered history, ledger comparison and epoch from one restored fixture.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory.</remarks>
    internal sealed record RestoredHubObservation(Guid PublicationEpoch, Guid AuditEpoch, string PublicHead,
        string OriginHead, long PublishedGeneration, Observation Audit);

    /// <summary>Requires the restored history and the exact missing audit record to agree in one new hub epoch.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-232 ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory.</remarks>
    internal static void VerifyRestoredHub(Guid olderEpoch, string previouslyAccepted, string unpublished,
        long olderGeneration, RestoredHubObservation recovered)
    {
        Assert.NotEqual(Guid.Empty, recovered.PublicationEpoch);
        Assert.NotEqual(olderEpoch, recovered.PublicationEpoch);
        Assert.Equal(recovered.PublicationEpoch, recovered.AuditEpoch);
        Assert.Equal(previouslyAccepted, recovered.PublicHead);
        Assert.Equal(unpublished, recovered.OriginHead);
        Assert.Equal(olderGeneration + 1, recovered.PublishedGeneration);
        Verify(recovered.Audit);
    }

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
