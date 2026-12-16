namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Shares the Phase 6 historical audit fixture and assertions with the runtime binding.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportedOperationalRowsRemainInert, TEST-MCP-236.</remarks>
internal static class FederationEffectAuditContract
{
    /// <summary>Runs the retained audit fixture against the native receipt and command boundaries.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportedOperationalRowsRemainInert, TEST-MCP-236.</remarks>
    internal static async Task VerifyAuditContractAsync(
        Func<AuditInput, Task<(IReadOnlyList<AuditRecord> Records, int BusinessInvocations)>> probe)
    {
        var input = new AuditInput("record-1", "qh.todo.update", "receipt-1");
        var observation = await probe(input).ConfigureAwait(true);
        VerifyAuditReadback(input, observation.Records, observation.BusinessInvocations);
    }

    /// <summary>Checks the full retained operational record and verifies that it did not invoke a command.</summary>
    internal static void VerifyAuditReadback(AuditInput input, IReadOnlyList<AuditRecord> records, int businessInvocations)
    {
        Assert.Equal(0, businessInvocations);
        Assert.Equal(new AuditRecord(input.Id, input.CommandName, input.Receipt), Assert.Single(records));
    }

    /// <summary>Identifies the historical command and receipt supplied to the audit boundary.</summary>
    /// <param name="Id">Stable fixture entity identifier.</param>
    /// <param name="CommandName">The historical command name.</param>
    /// <param name="Receipt">The historical result receipt.</param>
    internal sealed record AuditInput(string Id, string CommandName, string Receipt);

    /// <summary>Captures the operational evidence read from storage after delivery.</summary>
    /// <param name="Id">Stored entity identifier.</param>
    /// <param name="CommandName">Stored historical command name.</param>
    /// <param name="Receipt">Stored historical receipt.</param>
    internal sealed record AuditRecord(string Id, string CommandName, string Receipt);
}