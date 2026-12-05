namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Exercises the shared key-drift acceptance assertions against independently scripted observations.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. A bad mock observation must fail its corresponding assertion.</remarks>
public sealed class DoltPhase1KeyDriftMockTests
{
    /// <summary>Proves the expected applicable-key and unrelated-update outcomes.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ProductKeyCollationContract(bool caseInsensitive, bool changesKey)
        => AssertProductWrite(caseInsensitive, changesKey);

    /// <summary>Detects an absent drift witness, wrong classification, mutation or corrupted positive result.</summary>
    [Theory]
    [InlineData(true, true, "wrong-collation")]
    [InlineData(true, true, "wrong-code")]
    [InlineData(true, true, "issued-write")]
    [InlineData(true, true, "changed-head")]
    [InlineData(true, true, "changed-working-set")]
    [InlineData(true, true, "changed-rows")]
    [InlineData(false, true, "changed-rows")]
    [InlineData(true, false, "wrong-code")]
    public void ProductKeyCollationRejectsBadObservations(bool caseInsensitive, bool changesKey, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertProductWrite(caseInsensitive, changesKey, fault));

    /// <summary>Proves the refusal of either known baseline key drift before schema2.</summary>
    [Theory]
    [InlineData("mapped unique key", "missing-unique-key")]
    [InlineData("Foreign key SessionLogTurns", "changed-fk-action")]
    public void StartupRefusesBaselineKeyDrift(string diagnostic, string fixture)
        => AssertMigrationRefusal(diagnostic, fixture);

    /// <summary>Rejects silence, an accepted drift, and any issued or durable startup mutation.</summary>
    [Theory]
    [InlineData("mapped unique key", "missing-unique-key", "accepted-drift")]
    [InlineData("mapped unique key", "missing-unique-key", "wrong-diagnostic")]
    [InlineData("mapped unique key", "missing-unique-key", "attempted-ddl")]
    [InlineData("Foreign key SessionLogTurns", "changed-fk-action", "changed-catalog")]
    [InlineData("Foreign key SessionLogTurns", "changed-fk-action", "history-written")]
    [InlineData("Foreign key SessionLogTurns", "changed-fk-action", "changed-rows")]
    [InlineData("Foreign key SessionLogTurns", "changed-fk-action", "changed-working-set")]
    [InlineData("Foreign key SessionLogTurns", "changed-fk-action", "changed-head")]
    public void StartupRefusalRejectsBadObservations(string diagnostic, string fixture, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertMigrationRefusal(diagnostic, fixture, fault));

    /// <summary>Proves normal upgrade and a baseline with an equivalent historical foreign-key name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartupAcceptsEquivalentBaselineKeys(bool renamed)
        => AssertMigrationUpgrade(renamed);

    /// <summary>Rejects a false refusal, silently skipped migration, or a change to existing data.</summary>
    [Theory]
    [InlineData(true, "refused-alias")]
    [InlineData(false, "no-migration")]
    [InlineData(true, "changed-rows")]
    public void StartupUpgradeRejectsBadObservations(bool renamed, string fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertMigrationUpgrade(renamed, fault));

    /// <summary>Feeds independent product fixtures into the assertion used for the native Dolt write.</summary>
    private static void AssertProductWrite(bool caseInsensitive, bool changesKey, string? fault = null)
    {
        var before = new DoltCorrectionState("c1", "w1", ["Products"], ["schema1"],
            ["product|original|Original name", "product|Collision|Existing name"], 0);
        var refused = caseInsensitive && changesKey;
        var code = refused ? "incompatible_schema" : null;
        var after = refused ? before : before with
        {
            WorkingSet = "w2",
            Rows = changesKey
                ? ["product|collision|Original name", "product|Collision|Existing name"]
                : ["product|original|Updated name", "product|Collision|Existing name"],
            WriteCommands = 1,
        };
        var collation = caseInsensitive ? "utf8mb4_0900_ai_ci" : "utf8mb4_0900_bin";
        DoltPhase1CorrectionContract.AssertProductKeyCollation(before, Inject(after, fault),
            fault == "wrong-code" ? "duplicate_key" : code,
            fault == "wrong-collation" ? "utf8mb4_0900_bin" : collation, caseInsensitive, changesKey);
    }

    /// <summary>Feeds the known schema1 physical and persisted state into the shared migration refusal contract.</summary>
    private static void AssertMigrationRefusal(string diagnostic, string fixture, string? fault = null)
    {
        var before = new DoltCorrectionState("c1", fixture, ["Products", "SessionLogs"],
            ["schema1"], ["seed|original"], 0);
        var schema = new[] { fixture };
        DoltPhase1CorrectionContract.AssertBaselineKeyRefusal(before, Inject(before, fault),
            fault == "accepted-drift" ? DoltMigrationOutcome.Succeeded : DoltMigrationOutcome.DriftRefused,
            fault == "wrong-diagnostic" ? "unrelated" : diagnostic, diagnostic,
            schema, fault == "changed-catalog" ? ["wrong-layout"] : schema, fault == "attempted-ddl" ? 1 : 0);
    }

    /// <summary>Scripts preserving the installed rows across the owned history transition.</summary>
    private static void AssertMigrationUpgrade(bool renamed, string? fault = null)
    {
        var before = new DoltCorrectionState("c1", renamed ? "renamed-fk" : "mapped-fk",
            ["SessionLogs"], ["schema1"], ["seed|original"], 0);
        var after = fault == "no-migration" ? before : before with
        {
            WorkingSet = "w2", History = ["schema1", "schema2"], WriteCommands = 2,
        };
        DoltPhase1CorrectionContract.AssertBaselineKeyUpgrade(before, Inject(after, fault),
            fault == "refused-alias" ? DoltMigrationOutcome.DriftRefused : DoltMigrationOutcome.Succeeded);
    }

    /// <summary>Changes a single observation so expected negative controls exercise a specific assertion.</summary>
    private static DoltCorrectionState Inject(DoltCorrectionState state, string? fault) => fault switch
    {
        "issued-write" => state with { WriteCommands = state.WriteCommands + 1 },
        "history-written" => state with { History = ["schema1", "schema2"] },
        "changed-head" => state with { CommittedHead = "wrong-head" },
        "changed-working-set" => state with { WorkingSet = "wrong-working-set" },
        "changed-rows" => state with { Rows = ["wrong-row"] },
        _ => state,
    };
}
