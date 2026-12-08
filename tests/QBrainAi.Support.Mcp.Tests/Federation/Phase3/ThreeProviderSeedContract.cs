namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>One typed fixture row and independently queried target table inventory.</summary>
/// <param name="OriginalProvider">Provider identity pinned in the source manifest.</param>
/// <param name="ItemCount">Target item count in the isolated fixture project.</param>
/// <param name="ItemId">Preserved target item key.</param>
/// <param name="ParentId">Target foreign key resolved to the copied parent.</param>
/// <param name="Title">Unaltered target Unicode string.</param>
/// <param name="OptionalNotes">Nullable text read directly from the target.</param>
/// <param name="Amount">Exact target amount including decimal scale.</param>
/// <param name="RecordedAt">Target UTC timestamp with full shared provider precision.</param>
/// <param name="Payload">Byte-exact target value.</param>
/// <param name="SourceInventory">Directly measured source typed hashes and counts.</param>
/// <param name="TargetInventory">Independently measured target typed hashes and counts.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
internal sealed record SeedTypedReadback(
    string OriginalProvider,
    int ItemCount,
    string ItemId,
    string ParentId,
    string Title,
    string? OptionalNotes,
    decimal Amount,
    DateTimeOffset RecordedAt,
    byte[] Payload,
    IReadOnlyList<SeedTableDigest> SourceInventory,
    IReadOnlyList<SeedTableDigest> TargetInventory);

/// <summary>Per-table counts and canonical typed hashes for the immutable seed fixture.</summary>
/// <param name="Table">The relational fixture table.</param>
/// <param name="Rows">The actual table row count.</param>
/// <param name="Sha256">Digest of the stable table row encoding.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
internal sealed record SeedTableDigest(string Table, int Rows, string Sha256);

/// <summary>Test-owned canonical expectations kept independent of the source and target observers.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014, TEST-MCP-235.</remarks>
internal static class ThreeProviderSeedContract
{
    /// <summary>Asserts the fixed fixture remains lossless through actual seed and verification boundaries.</summary>
    /// <param name="provider">Source provider the fixture selected.</param>
    /// <param name="observed">Observed target row and manifest identity.</param>
    internal static void AssertRoundTrip(string provider, SeedTypedReadback observed)
    {
        Assert.Equal(provider, observed.OriginalProvider);
        Assert.Equal(1, observed.ItemCount);
        Assert.Equal("T1", observed.ItemId);
        Assert.Equal("P1", observed.ParentId);
        Assert.Equal("résumé κόσμος", observed.Title);
        Assert.Null(observed.OptionalNotes);
        Assert.Equal(decimal.GetBits(123.450m), decimal.GetBits(observed.Amount));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddTicks(17673230451234560), observed.RecordedAt);
        Assert.Equal(TimeSpan.Zero, observed.RecordedAt.Offset);
        Assert.Equal(new byte[] { 0, 255, 1 }, observed.Payload);
        AssertInventory(observed.SourceInventory);
        AssertInventory(observed.TargetInventory);
    }

    private static void AssertInventory(IReadOnlyList<SeedTableDigest> observed)
    {
        // SHA-256 of the independently specified, type-tagged fixture encodings.
        // P1: phase3-fixture-parent-v1|text:2:P1
        // T1: phase3-fixture-item-v1|text:2:T1|text:2:P1|text:21:résumé κόσμος|null|decimal:123.450|utc-ticks:639029198451234560|bytes:AP8B
        SeedTableDigest[] expected =
        [
            new("FixtureItems", 1, "1032CA14D37FDFA1E5D3666C9626F3303260B588083BB08286FAD98CD971B9D6"),
            new("FixtureParents", 1, "AB030C5A48AACD943795EC9034246BAAB6B0C587C6F6F080169859C7E6A2CE8A"),
        ];
        Assert.Equal(expected, observed.OrderBy(table => table.Table, StringComparer.Ordinal));
    }
}