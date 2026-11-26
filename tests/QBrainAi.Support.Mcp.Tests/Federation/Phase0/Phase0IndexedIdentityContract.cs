using System.Text.Json.Nodes;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>The full pinned physical position of one remediated indexed identity.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed record Phase0IndexedIdentityMapping(string Table, string Column, int Capacity, string Collation,
    string IndexName, bool Unique, IReadOnlyList<string> IndexColumns, IReadOnlyList<int?> PrefixLengths);

/// <summary>One original row containing both representative indexed identity values.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed record Phase0IndexedIdentityRow(string Id, string WorkspaceId, string AgentDefinitionId);

/// <summary>One exact over-capacity input diagnosed before target mutation.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed record Phase0IndexedIdentityRefusal(string Id, string Column, int Capacity, int Characters);

/// <summary>Physical preflight and mutation evidence from the actual source and target stores.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed record Phase0IndexedIdentityMigrationResult(bool Accepted,
    IReadOnlyList<Phase0IndexedIdentityRow> SourceBefore, IReadOnlyList<Phase0IndexedIdentityRow> SourceAfter,
    IReadOnlyList<Phase0IndexedIdentityRow> TargetBefore, IReadOnlyList<Phase0IndexedIdentityRow> TargetAfter,
    IReadOnlyList<Phase0IndexedIdentityRefusal> Refusals, IReadOnlyList<string> ExecutedTargetMutations,
    string TargetSchemaBefore, string TargetSchemaAfter, string SourceHeadBefore, string SourceHeadAfter,
    string TargetHeadBefore, string TargetHeadAfter);

/// <summary>Native indexed-identity observations shared by independent mocks and the real Windows probe.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal interface IPhase0IndexedIdentityProbe
{
    /// <summary>Reads the actual type, capacity, collation and entire index vector for every remediated identity occurrence.</summary>
    IReadOnlyList<Phase0IndexedIdentityMapping> InspectMappings();

    /// <summary>Runs the designated migration after seeding exact original and destination values in independent fixture stores.</summary>
    Phase0IndexedIdentityMigrationResult Migrate(IReadOnlyList<Phase0IndexedIdentityRow> source,
        IReadOnlyList<Phase0IndexedIdentityRow> existingTarget);
}

/// <summary>Checks the approved 24-column, 25-index-use decision and lossless preflight behavior.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal static class Phase0IndexedIdentityContract
{
    private const string AgentModelTable = "AgentDefinitionModels";
    private const string Workspace = "WorkspaceId";
    private const string AgentDefinition = "AgentDefinitionId";
    private const string BinaryCollation = "utf8mb4_0900_bin";

    /// <summary>Returns exact approved index occurrences from the immutable pre-decision fixture and written capacities.</summary>
    internal static Phase0IndexedIdentityMapping[] ExpectedMappings(JsonObject original)
    {
        var result = new List<Phase0IndexedIdentityMapping>();
        foreach (var table in original["physicalSchema"]!["entities"]!.AsArray().Select(node => node!.AsObject()))
        {
            var name = table["table"]!.GetValue<string>();
            var textColumns = table["properties"]!.AsArray().Select(node => node!.AsObject())
                .Where(column => column["columnType"]!.GetValue<string>() == "longtext")
                .Select(column => column["name"]!.GetValue<string>())
                .ToHashSet(StringComparer.Ordinal);
            foreach (var index in table["indexes"]!.AsArray().Select(node => node!.AsObject()))
            {
                var columns = index["properties"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray();
                foreach (var column in columns.Where(textColumns.Contains))
                {
                    var capacity = (name, column) switch
                    {
                        (_, Workspace) => 1024,
                        (AgentModelTable, AgentDefinition) => 64,
                        _ => throw new InvalidOperationException($"The approved decision has no mapping for {name}.{column}.")
                    };
                    result.Add(new(name, column, capacity, BinaryCollation, index["name"]!.GetValue<string>(),
                        index["unique"]!.GetValue<bool>(), columns, new int?[columns.Length]));
                }
            }
        }
        Assert.Equal(25, result.Count);
        Assert.Equal(23, result.Where(row => row.Column == Workspace).Select(row => row.Table).Distinct(StringComparer.Ordinal).Count());
        Assert.Single(result, row => row.Column == AgentDefinition);
        Assert.Equal(24, result.Select(row => (row.Table, row.Column)).Distinct().Count());
        return result.ToArray();
    }

    /// <summary>Requires the precise capacities, binary collation, unique flags, index names and unprefixed vectors.</summary>
    internal static void AssertMappings(IPhase0IndexedIdentityProbe probe, JsonObject original)
    {
        var expected = ExpectedMappings(original);
        var actual = probe.InspectMappings();
        Assert.Equal(expected.Length, actual.Count);
        foreach (var row in expected)
        {
            var observed = Assert.Single(actual, item =>
                item.Table == row.Table && item.Column == row.Column && item.IndexName == row.IndexName);
            Assert.Equal(row.Capacity, observed.Capacity);
            Assert.Equal(row.Collation, observed.Collation);
            Assert.Equal(row.Unique, observed.Unique);
            Assert.Equal(row.IndexColumns, observed.IndexColumns);
            Assert.Equal(row.PrefixLengths, observed.PrefixLengths);
        }
    }

    /// <summary>Checks exact accepted Unicode round trips and refusal with both stores unchanged before target mutation.</summary>
    internal static void AssertMigration(IPhase0IndexedIdentityProbe probe, string scenario)
    {
        var source = ValidRows().ToList();
        var saved = new Phase0IndexedIdentityRow("existing", "existing workspace", "existing agent");
        var target = new[] { saved };
        var refusals = new List<Phase0IndexedIdentityRefusal>();
        if (scenario is "workspace-over" or "both-over")
        {
            source.Add(new("workspace-over", RepeatScalar(1025), "fits"));
            refusals.Add(new("workspace-over", Workspace, 1024, 1025));
        }
        if (scenario is "agent-over" or "both-over")
        {
            source.Add(new("agent-over", "fits", RepeatScalar(65)));
            refusals.Add(new("agent-over", AgentDefinition, 64, 65));
        }

        Assert.Contains(scenario, new[] { "within", "workspace-over", "agent-over", "both-over" });
        var before = source.OrderBy(row => row.Id, StringComparer.Ordinal).ToArray();
        var result = probe.Migrate(before.ToArray(), target.ToArray());
        Assert.Equal(before, result.SourceBefore);
        Assert.Equal(before, result.SourceAfter);
        Assert.False(string.IsNullOrWhiteSpace(result.SourceHeadBefore));
        Assert.Equal(result.SourceHeadBefore, result.SourceHeadAfter);
        Assert.Equal(target, result.TargetBefore);
        Assert.Equal(refusals.OrderBy(item => item.Id, StringComparer.Ordinal), result.Refusals.OrderBy(item => item.Id, StringComparer.Ordinal));
        Assert.False(string.IsNullOrWhiteSpace(result.TargetHeadBefore));
        Assert.False(string.IsNullOrWhiteSpace(result.TargetSchemaBefore));
        Assert.False(string.IsNullOrWhiteSpace(result.TargetSchemaAfter));

        if (refusals.Count == 0)
        {
            Assert.True(result.Accepted);
            Assert.Equal(before.Append(saved).OrderBy(row => row.Id, StringComparer.Ordinal), result.TargetAfter);
            Assert.NotEmpty(result.ExecutedTargetMutations);
        }
        else
        {
            Assert.False(result.Accepted);
            Assert.Equal(target, result.TargetAfter);
            Assert.Empty(result.ExecutedTargetMutations);
            Assert.Equal(result.TargetSchemaBefore, result.TargetSchemaAfter);
            Assert.Equal(result.TargetHeadBefore, result.TargetHeadAfter);
        }
    }

    /// <summary>Gets independent valid rows exercising every approved ordinal Unicode boundary using the same native input.</summary>
    private static Phase0IndexedIdentityRow[] ValidRows() =>
    [
        new("00-limit-a", RepeatScalar(1023) + "a", RepeatScalar(63) + "a"),
        new("01-limit-b", RepeatScalar(1023) + "b", RepeatScalar(63) + "b"),
        new("02-composed", "caf\u00e9", "\u00e9"),
        new("03-decomposed", "cafe\u0301", "e\u0301"),
        new("04-unpadded", "東京", "東京"),
        new("05-padded", "東京 ", "東京 ")
    ];

    /// <summary>Produces UTF-16 surrogate pairs representing exactly the requested count of utf8mb4 characters.</summary>
    private static string RepeatScalar(int count) => string.Concat(Enumerable.Repeat("\U0001F600", count));
}
