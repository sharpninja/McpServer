using System.Security.Cryptography;
using System.Text;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Stable source identity and byte-exact evidence for a prepared historical audit record.</summary>
/// <param name="Origin">Node that produced the record.</param>
/// <param name="Table">Original TODO or generic audit table.</param>
/// <param name="Id">Original identity relative to the table and origin.</param>
/// <param name="Payload">Exact historical text observed from the store.</param>
/// <param name="PayloadHash">SHA-256 of the UTF-8 historical text.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-003; FR-MCP-AUDIT-001, FR-MCP-FED-BACKFILL-001;
/// TR-MCP-AUDIT-004, TR-MCP-FED-BACKFILL-001 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record HistoricalAuditRow(string Origin, string Table, string Id, string Payload, string PayloadHash);

/// <summary>Source, prepared, and retry readback from the fixture's independent audit stores.</summary>
/// <param name="SourceRows">The complete frozen historical audit inventory.</param>
/// <param name="PreparedRows">Durable prepared rows after the first command.</param>
/// <param name="RetriedRows">Durable prepared rows after reapplying the manifest and reopening.</param>
/// <param name="AlreadyApplied">Rows reported already accounted for during retry.</param>
/// <param name="SourceBytesBefore">Original store fingerprint before preparation.</param>
/// <param name="SourceBytesAfter">Original store fingerprint independently rechecked after retry.</param>
/// <param name="ProjectAuditRows">Operational audit rows written into versioned storage.</param>
/// <param name="ExternalExecutions">Operations observed at the external dispatch boundary.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-003; FR-MCP-AUDIT-001, FR-MCP-FED-BACKFILL-001 review20261110-2;
/// TR-MCP-AUDIT-004, TR-MCP-FED-BACKFILL-001 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record AuditPreparationReadback(
    IReadOnlyList<HistoricalAuditRow> SourceRows,
    IReadOnlyList<HistoricalAuditRow> PreparedRows,
    IReadOnlyList<HistoricalAuditRow> RetriedRows,
    int AlreadyApplied,
    string SourceBytesBefore,
    string SourceBytesAfter,
    int ProjectAuditRows,
    int ExternalExecutions);

/// <summary>Shared audit preparation assertions for scripted fixtures and native binding.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-003; FR-MCP-AUDIT-001, FR-MCP-FED-BACKFILL-001 review20261110-2;
/// TR-MCP-AUDIT-004, TR-MCP-FED-BACKFILL-001 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal static class AuditPreparationContract
{
    /// <summary>Verifies exact identities, payloads, and idempotency across the prepared audit boundary.</summary>
    /// <param name="observed">Independent readback of the source and both durable preparations.</param>
    internal static void AssertPrepared(AuditPreparationReadback observed)
    {
        Assert.Equal(120, observed.SourceRows.Count);
        Assert.Equal(100, observed.SourceRows.Count(row => row.Table == "TodoAuditHistory"));
        Assert.Equal(20, observed.SourceRows.Count(row => row.Table == "DataAuditLogs"));
        Assert.Equal(120, observed.SourceRows.Select(row => (row.Origin, row.Table, row.Id)).Distinct().Count());
        Assert.All(observed.SourceRows, row =>
        {
            Assert.Equal("LA", row.Origin);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Payload))), row.PayloadHash);
        });

        AssertRows(observed.SourceRows, observed.PreparedRows);
        AssertRows(observed.SourceRows, observed.RetriedRows);
        Assert.Equal(120, observed.AlreadyApplied);
        Assert.Equal("S0", observed.SourceBytesBefore);
        Assert.Equal(observed.SourceBytesBefore, observed.SourceBytesAfter);
        Assert.Equal(0, observed.ProjectAuditRows);
        Assert.Equal(0, observed.ExternalExecutions);
    }

    private static void AssertRows(IEnumerable<HistoricalAuditRow> expected, IEnumerable<HistoricalAuditRow> actual) =>
        Assert.Equal(
            expected.OrderBy(row => row.Origin, StringComparer.Ordinal).ThenBy(row => row.Table, StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal),
            actual.OrderBy(row => row.Origin, StringComparer.Ordinal).ThenBy(row => row.Table, StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal));
}
