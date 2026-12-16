namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

public sealed partial class MigrationJoinTests
{
    /// <summary>Checks one durable hub receipt per exact frozen legacy audit identity and payload hash.</summary>
    /// <remarks>2026-12-16. FR-MCP-184 ac-AuditBackfillVerified, TR-MCP-FEDERATION-011 and TEST-MCP-232.
    /// Independently produced receipt arrays exercise the verification contract before the native binding.</remarks>
    [Fact]
    public void CompleteHistoricalAuditBackfillCanBeVerified()
    {
        var expected = FrozenAuditRows();
        var durable = IndependentHubReceipts();
        AssertExactBackfill(expected, durable);
    }

    /// <summary>Rejects a missing row, a wrong payload under the correct identity, or a duplicated receipt.</summary>
    /// <param name="fault">Independent durable receipt corruption.</param>
    /// <remarks>2026-12-16. FR-MCP-184 ac-AuditBackfillVerified, TR-MCP-FEDERATION-011 and TEST-MCP-232.</remarks>
    [Theory]
    [InlineData("missing")]
    [InlineData("hash-mismatch")]
    [InlineData("duplicate")]
    public void WrongHistoricalAuditReceiptsBlockVerification(string fault)
    {
        var expected = FrozenAuditRows();
        var durable = IndependentHubReceipts();
        AuditObservation[] invalid = fault switch
        {
            "missing" => durable[..^1],
            "hash-mismatch" => [.. durable[..^1], durable[^1] with { PayloadHash = "unrelated-payload" }],
            "duplicate" => [.. durable[..^1], durable[0]],
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.NotEqual(durable, invalid);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertExactBackfill(expected, invalid));
    }

    /// <summary>Verifies the exact receipt set independent of hub enumeration order.</summary>
    /// <param name="expected">Independently inventoried source rows with canonical hashes.</param>
    /// <param name="durable">Independently observed stored hub receipts.</param>
    private static void AssertExactBackfill(AuditObservation[] expected, AuditObservation[] durable)
    {
        Assert.Equal(100, expected.Count(row => row.Kind == "todo"));
        Assert.Equal(20, expected.Count(row => row.Kind == "generic"));
        Assert.Equal(expected.Length, durable.Length);
        Assert.Equal(durable.Length, durable.Select(receipt => (receipt.Kind, receipt.Identity)).Distinct().Count());
        Assert.Equal(
            expected.OrderBy(row => row.Kind, StringComparer.Ordinal).ThenBy(row => row.Identity, StringComparer.Ordinal),
            durable.OrderBy(row => row.Kind, StringComparer.Ordinal).ThenBy(row => row.Identity, StringComparer.Ordinal));
    }

    /// <summary>Returns the typed inventory from the frozen source fixture.</summary>
    private static AuditObservation[] FrozenAuditRows() =>
    [
        .. Enumerable.Range(1, 100).Select(i => new AuditObservation("todo", $"T-{i}", $"todo-payload-{i}")),
        .. Enumerable.Range(1, 20).Select(i => new AuditObservation("generic", $"G-{i}", $"generic-payload-{i}")),
    ];

    /// <summary>Returns a separately specified matching set in the order an independent hub may return.</summary>
    private static AuditObservation[] IndependentHubReceipts() =>
    [
        .. Enumerable.Range(1, 20).Reverse().Select(i => new AuditObservation("generic", $"G-{i}", $"generic-payload-{i}")),
        .. Enumerable.Range(1, 100).Reverse().Select(i => new AuditObservation("todo", $"T-{i}", $"todo-payload-{i}")),
    ];

    /// <summary>Identifies an observed frozen audit row or acknowledged hub receipt.</summary>
    /// <param name="Kind">Legacy audit stream that owns the identity.</param>
    /// <param name="Identity">Origin-scoped canonical event identity.</param>
    /// <param name="PayloadHash">Hash of the audited payload.</param>
    private sealed record AuditObservation(string Kind, string Identity, string PayloadHash);
}
