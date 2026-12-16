using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Shares the approved migration join assertions between mock and native probes.</summary>
/// <remarks>2026-12-16: TASK-FEDPH6J-001/002, FR-MCP-187/184, TR-MCP-FEDERATION-014/011, TEST-MCP-235/232.
/// Preserves the mock-gated assertions and scenario inputs for the production binding.</remarks>
internal static class MigrationJoinContract
{
    /// <summary>Verifies that both heads retain the published seed and reviewed main retains the join import.</summary>
    internal static async Task VerifyAncestryAsync(IJoinProbe probe)
    {
        var result = await probe.JoinPublishedSeedAsync("C0", "frozen-source-1").ConfigureAwait(true);
        Assert.Equal("J1", result.ImportedHead);
        Assert.Equal("M1", result.ReviewedMain);
        Assert.Contains("C0", result.ImportAncestors);
        Assert.Contains("C0", result.MainAncestors);
        Assert.Contains("J1", result.MainAncestors);
        Assert.Equal("C0", Assert.Single(result.Roots));
        Assert.Equal("frozen-source-1", result.SourceReceipt);
    }

    /// <summary>Verifies the exact review choice, frozen value and order of review and commit.</summary>
    internal static async Task VerifyDivergenceAsync(IJoinProbe probe, string choice, string title)
    {
        var row = new DivergentRow("T1", "A", "B");
        var pending = await probe.PlanDivergentJoinAsync(row).ConfigureAwait(true);
        VerifyPendingDivergence(row, pending);
        var decision = new RowDecision(choice, choice == "manual" ? "C" : null);
        var accepted = await probe.ResolveAndImportAsync(row, decision).ConfigureAwait(true);
        Assert.Equal(decision, accepted.RecordedDecision);
        Assert.Equal("J1", accepted.ImportedCommit);
        Assert.Equal(title, accepted.ImportedTitle);
        Assert.Equal("B", accepted.FrozenSourceTitle);
        Assert.Equal(new[] { "decision-persisted", "join-committed" }, accepted.Steps);
    }

    /// <summary>Verifies that a divergent row with shared ancestry requires review before an import exists.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static void VerifyPendingDivergence(DivergentRow row, JoinPlan pending)
    {
        Assert.Equal(row, pending.Row);
        Assert.True(pending.ReviewRequired);
        Assert.True(pending.StorageCouldFastForward);
        Assert.Null(pending.ImportedCommit);
    }

    /// <summary>Verifies the full original audit batch and its receipts without external dispatch.</summary>
    internal static async Task VerifyBackfillAsync(IJoinProbe probe)
    {
        var source = BuildAuditBatch();
        var observed = await probe.BackfillAuditAsync(source).ConfigureAwait(true);
        Assert.True(observed.Ready);
        Assert.Equal(source, observed.Verified.OrderBy(record => record.Id, StringComparer.Ordinal));
        Assert.Equal(0, observed.OutboundDispatches);
    }

    /// <summary>Verifies that incomplete historical audit keeps readiness closed and dispatch silent.</summary>
    internal static async Task VerifyIncompleteBackfillAsync(IJoinProbe probe)
    {
        var source = BuildAuditBatch();
        var observed = await probe.BackfillAuditAsync(source).ConfigureAwait(true);
        var complete = observed.Verified.OrderBy(record => record.Id, StringComparer.Ordinal).SequenceEqual(source);
        Assert.False(complete);
        Assert.False(observed.Ready);
        Assert.Equal(0, observed.OutboundDispatches);
    }

    /// <summary>Builds the original mock-gated ordered audit batch and independent expected receipts.</summary>
    internal static AuditEntry[] BuildAuditBatch() =>
        Enumerable.Range(0, 120).Select(index =>
        {
            var category = index < 100 ? "Todo" : "generic";
            var ordinal = index.ToString("D3", CultureInfo.InvariantCulture);
            var id = category + "-" + ordinal;
            var payload = Encoding.UTF8.GetBytes("frozen audit payload " + id);
            return new AuditEntry(id, Convert.ToHexString(SHA256.HashData(payload)), "receipt-" + id);
        }).OrderBy(record => record.Id, StringComparer.Ordinal).ToArray();

    /// <summary>Runs staged join and audit operations and reads native heads, review records and hub receipts.</summary>
    internal interface IJoinProbe
    {
        Task<JoinObservation> JoinPublishedSeedAsync(string seedHead, string frozenSourceReceipt);

        Task<JoinPlan> PlanDivergentJoinAsync(DivergentRow row);

        Task<JoinImport> ResolveAndImportAsync(DivergentRow row, RowDecision decision);

        Task<AuditObservation> BackfillAuditAsync(IReadOnlyList<AuditEntry> source);
    }

    /// <summary>Native heads, roots and the independently verified frozen source receipt.</summary>
    internal sealed record JoinObservation(string ImportedHead, string ReviewedMain, IReadOnlyList<string> ImportAncestors,
        IReadOnlyList<string> MainAncestors, IReadOnlyList<string> Roots, string SourceReceipt);

    /// <summary>The stable row key and differing seed and legacy values.</summary>
    internal sealed record DivergentRow(string RowId, string SeedTitle, string FrozenSourceTitle);

    /// <summary>Observed review requirement, ancestry and any premature import.</summary>
    internal sealed record JoinPlan(DivergentRow Row, bool ReviewRequired, bool StorageCouldFastForward, string? ImportedCommit);

    /// <summary>The recorded keep, take or manual decision for the exact divergence.</summary>
    internal sealed record RowDecision(string Choice, string? ManualTitle);

    /// <summary>The imported commit, selected value, frozen value and observed decision and commit order.</summary>
    internal sealed record JoinImport(RowDecision? RecordedDecision, string ImportedCommit, string ImportedTitle,
        string FrozenSourceTitle, IReadOnlyList<string> Steps);

    /// <summary>The original audit identity, payload digest and exact accepted receipt.</summary>
    internal sealed record AuditEntry(string Id, string PayloadHash, string HubReceipt);

    /// <summary>Observed accepted audit rows, readiness and dispatch count.</summary>
    internal sealed record AuditObservation(bool Ready, IReadOnlyList<AuditEntry> Verified, int OutboundDispatches);
}
