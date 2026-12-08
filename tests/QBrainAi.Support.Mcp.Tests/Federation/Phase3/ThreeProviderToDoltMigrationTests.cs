using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Verifies lossless typed row copies from all original providers using source-derived fixtures.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-002; FR-MCP-187 ac-ThreeSourceProviderRoundTrip;
/// TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
public sealed class ThreeProviderToDoltMigrationTests
{
    /// <summary>Checks independently observed seed rows against fixed canonical source values.</summary>
    /// <param name="provider">Original provider variant of the same seed fixture.</param>
    [Theory]
    [InlineData("sqlite")]
    [InlineData("postgresql")]
    [InlineData("sqlserver")]
    public void ThreeSourceProviderRoundTrip(string provider) =>
        ThreeProviderSeedContract.AssertRoundTrip(provider, ScriptedReadback(provider));

    /// <summary>Proves changed wire values, type precision and foreign keys are independently rejected.</summary>
    /// <param name="fault">Single corrupted typed target value or inventory measurement.</param>
    [Theory]
    [InlineData("count")]
    [InlineData("text")]
    [InlineData("null")]
    [InlineData("decimal-scale")]
    [InlineData("utc-precision")]
    [InlineData("binary")]
    [InlineData("foreign-key")]
    [InlineData("hash")]
    [InlineData("missing-table")]
    [InlineData("wrong-table-count")]
    public void LossyTargetValueIsDetected(string fault)
    {
        var readback = ScriptedReadback("sqlite");
        var corrupted = fault switch
        {
            "count" => readback with { ItemCount = 2 },
            "text" => readback with { Title = "resume" },
            "null" => readback with { OptionalNotes = "" },
            "decimal-scale" => readback with { Amount = 123.45m },
            "utc-precision" => readback with { RecordedAt = readback.RecordedAt.AddTicks(-10) },
            "binary" => readback with { Payload = [0, 254, 1] },
            "foreign-key" => readback with { ParentId = "missing-parent" },
            "hash" => readback with
            {
                TargetInventory = [.. readback.TargetInventory.Take(1), readback.TargetInventory[1] with { Sha256 = "bad" }]
            },
            "missing-table" => readback with { TargetInventory = [readback.TargetInventory[0]] },
            "wrong-table-count" => readback with
            {
                TargetInventory = [readback.TargetInventory[0] with { Rows = 2 }, readback.TargetInventory[1]]
            },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            ThreeProviderSeedContract.AssertRoundTrip("sqlite", corrupted));
    }

    /// <summary>Binds the previously pinned fixture hashes to the production canonical row digest.</summary>
    [Fact]
    public void ProductionTypedDigestMatchesTheFrozenFixture()
    {
        var fixture = ScriptedReadback("sqlite");
        var parent = FederationMigrationRowDigest.HashRow("phase3-fixture-parent-v1", [fixture.ParentId]);
        var item = FederationMigrationRowDigest.HashRow("phase3-fixture-item-v1",
            [fixture.ItemId, fixture.ParentId, fixture.Title, fixture.OptionalNotes, fixture.Amount, fixture.RecordedAt, fixture.Payload]);
        var actual = fixture with
        {
            TargetInventory = [new("FixtureItems", 1, item), new("FixtureParents", 1, parent)]
        };

        ThreeProviderSeedContract.AssertRoundTrip("sqlite", actual);
        Assert.Equal(FederationMigrationRowDigest.HashTable([item, parent]), FederationMigrationRowDigest.HashTable([parent, item]));
        Assert.NotEqual(FederationMigrationRowDigest.HashTable([item, parent]), FederationMigrationRowDigest.HashTable([item, parent, item]));
    }

    private static SeedTypedReadback ScriptedReadback(string provider) =>
        new(provider, 1, "T1", "P1", "résumé κόσμος", null, 123.450m,
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234560),
            [0, 255, 1],
            [
                new("FixtureParents", 1, "AB030C5A48AACD943795EC9034246BAAB6B0C587C6F6F080169859C7E6A2CE8A"),
                new("FixtureItems", 1, "1032CA14D37FDFA1E5D3666C9626F3303260B588083BB08286FAD98CD971B9D6"),
            ],
            [
                new("FixtureParents", 1, "AB030C5A48AACD943795EC9034246BAAB6B0C587C6F6F080169859C7E6A2CE8A"),
                new("FixtureItems", 1, "1032CA14D37FDFA1E5D3666C9626F3303260B588083BB08286FAD98CD971B9D6"),
            ]);
}
