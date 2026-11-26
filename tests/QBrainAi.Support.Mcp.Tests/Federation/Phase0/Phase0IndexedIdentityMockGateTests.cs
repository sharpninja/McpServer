using System.Text.Json.Nodes;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Proves that the indexed identity mapping and preflight assertions reject weakened results.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
public sealed class Phase0IndexedIdentityMockGateTests
{
    /// <summary>Accepts correct full columns, capacities and vectors according to the fixed approved decision.</summary>
    [Fact]
    public void ExactMappingsPass()
    {
        var original = LoadOriginal();
        Phase0IndexedIdentityContract.AssertMappings(new ScriptedProbe(), original);
    }

    /// <summary>Independently rejects omissions and weakened capacity, ordinal collation, uniqueness or full-vector facts.</summary>
    [Theory]
    [InlineData("mapping-missing")]
    [InlineData("mapping-column")]
    [InlineData("mapping-capacity")]
    [InlineData("mapping-collation")]
    [InlineData("mapping-index-name")]
    [InlineData("mapping-unique")]
    [InlineData("mapping-order")]
    [InlineData("mapping-prefix")]
    public void MutatedMappingsFail(string fault)
    {
        var original = LoadOriginal();
        var probe = new ScriptedProbe(fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IndexedIdentityContract.AssertMappings(probe, original));
        Assert.True(probe.FaultObserved);
    }

    /// <summary>Accepts the exact success path and each independent refusal with no target or source mutation.</summary>
    [Theory]
    [InlineData("within")]
    [InlineData("workspace-over")]
    [InlineData("agent-over")]
    [InlineData("both-over")]
    public void ExactMigrationObservationsPass(string scenario)
        => Phase0IndexedIdentityContract.AssertMigration(new ScriptedProbe(), scenario);

    /// <summary>Rejects malformed, lossy or post-mutation observations even when some outcome facts match.</summary>
    [Theory]
    [InlineData("within", "reject-valid")]
    [InlineData("within", "workspace-shortened")]
    [InlineData("within", "agent-shortened")]
    [InlineData("within", "unicode-normalized")]
    [InlineData("within", "trimmed")]
    [InlineData("within", "target-missing-write")]
    [InlineData("workspace-over", "accept-invalid")]
    [InlineData("workspace-over", "lost-refusal")]
    [InlineData("workspace-over", "wrong-length")]
    [InlineData("agent-over", "source-rows")]
    [InlineData("agent-over", "source-head")]
    [InlineData("agent-over", "target-rows")]
    [InlineData("both-over", "target-write")]
    [InlineData("both-over", "target-schema")]
    [InlineData("both-over", "target-head")]
    public void MutatedMigrationObservationsFail(string scenario, string fault)
    {
        var probe = new ScriptedProbe(fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0IndexedIdentityContract.AssertMigration(probe, scenario));
        Assert.True(probe.FaultObserved);
    }

    /// <summary>Reads the historical, pre-decision schema directly from the immutable repository fixture resource.</summary>
    private static JsonObject LoadOriginal()
    {
        using var fixture = typeof(Phase0IndexedIdentityMockGateTests).Assembly.GetManifestResourceStream(
            "Federation.Phase0.desired-dolt-standalone-schema.json");
        Assert.NotNull(fixture);
        return JsonNode.Parse(fixture)!.AsObject();
    }

    /// <summary>Returns detached correct values and optionally injects one deliberate negative control.</summary>
    private sealed class ScriptedProbe(string fault = "") : IPhase0IndexedIdentityProbe
    {
        /// <summary>Gets whether the selected mutation was applied before the assertion failed.</summary>
        internal bool FaultObserved { get; private set; }

        /// <inheritdoc/>
        public IReadOnlyList<Phase0IndexedIdentityMapping> InspectMappings()
        {
            var workspaceTables = new[]
            {
                "AgentDefinitions", "AgentDefinitionModels", "AgentEventLogs", "AgentWorkspaces", "AgentWorkspaceListItems",
                "Chunks", "Documents", "GraphEntities", "GraphRelationships", "SessionLogActions", "SessionLogCommits",
                "SessionLogCommitFiles", "SessionLogs", "SessionLogProcessingDialogs", "SessionLogTags", "SessionLogTurnContexts",
                "SessionLogTurns", "SessionLogTurnStringLists", "SessionLogTurnTags", "ToolBuckets", "ToolDefinitions",
                "ToolDefinitionTags", "TriageReportListItems"
            };
            var correct = workspaceTables.Select(table => new Phase0IndexedIdentityMapping(table, "WorkspaceId", 1024,
                "utf8mb4_0900_bin", $"IX_{table}_WorkspaceId", false, ["WorkspaceId"], [null]))
                .Append(new("SessionLogs", "WorkspaceId", 1024, "utf8mb4_0900_bin",
                    "IX_SessionLogs_WorkspaceId_SourceType_SessionId", true, ["WorkspaceId", "SourceType", "SessionId"], [null, null, null]))
                .Append(new("AgentDefinitionModels", "AgentDefinitionId", 64, "utf8mb4_0900_bin",
                    "IX_AgentDefinitionModels_AgentDefinitionId_Ordinal", false, ["AgentDefinitionId", "Ordinal"], [null, null]))
                .ToArray();
            if (fault.Length == 0)
                return correct;
            FaultObserved = true;
            if (fault == "mapping-missing")
                return correct.Skip(1).ToArray();

            var index = Array.FindIndex(correct, row => row.IndexColumns.Count > 1);
            var row = correct[index];
            correct[index] = fault switch
            {
                "mapping-column" => row with { Column = "other" },
                "mapping-capacity" => row with { Capacity = row.Capacity - 1 },
                "mapping-collation" => row with { Collation = "utf8mb4_0900_ai_ci" },
                "mapping-index-name" => row with { IndexName = "other" },
                "mapping-unique" => row with { Unique = !row.Unique },
                "mapping-order" => row with { IndexColumns = row.IndexColumns.Reverse().ToArray() },
                "mapping-prefix" => row with { PrefixLengths = [4, .. row.PrefixLengths.Skip(1)] },
                _ => throw new InvalidOperationException(fault)
            };
            return correct;
        }

        /// <inheritdoc/>
        public Phase0IndexedIdentityMigrationResult Migrate(IReadOnlyList<Phase0IndexedIdentityRow> source,
            IReadOnlyList<Phase0IndexedIdentityRow> existingTarget)
        {
            var refusals = new List<Phase0IndexedIdentityRefusal>();
            foreach (var row in source)
            {
                if (row.Id == "workspace-over")
                    refusals.Add(new("workspace-over", "WorkspaceId", 1024, 1025));
                if (row.Id == "agent-over")
                    refusals.Add(new("agent-over", "AgentDefinitionId", 64, 65));
            }

            var accepted = refusals.Count == 0;
            var rows = accepted ? source.Concat(existingTarget).OrderBy(row => row.Id, StringComparer.Ordinal).ToArray() : existingTarget.ToArray();
            var correct = new Phase0IndexedIdentityMigrationResult(accepted, source.ToArray(), source.ToArray(),
                existingTarget.ToArray(), rows, refusals.ToArray(), accepted ? ["insert"] : [],
                "schema-A", "schema-A", "source-H", "source-H", "target-H", "target-H");
            if (fault.Length == 0)
                return correct;
            FaultObserved = true;
            return fault switch
            {
                "reject-valid" => correct with { Accepted = false },
                "workspace-shortened" => correct with { TargetAfter = [rows[0] with { WorkspaceId = "truncated" }, .. rows.Skip(1)] },
                "agent-shortened" => correct with { TargetAfter = [rows[0] with { AgentDefinitionId = "truncated" }, .. rows.Skip(1)] },
                "unicode-normalized" => correct with { TargetAfter = rows.Select(row => row with { WorkspaceId = row.WorkspaceId.Normalize() }).ToArray() },
                "trimmed" => correct with { TargetAfter = rows.Select(row => row with { AgentDefinitionId = row.AgentDefinitionId.TrimEnd() }).ToArray() },
                "target-missing-write" => correct with { ExecutedTargetMutations = [] },
                "accept-invalid" => correct with { Accepted = true },
                "lost-refusal" => correct with { Refusals = [] },
                "wrong-length" => correct with { Refusals = [refusals[0] with { Characters = 2050 }] },
                "source-rows" => correct with { SourceAfter = [] },
                "source-head" => correct with { SourceHeadAfter = "source-new" },
                "target-rows" => correct with { TargetAfter = [] },
                "target-write" => correct with { ExecutedTargetMutations = ["create"] },
                "target-schema" => correct with { TargetSchemaAfter = "schema-new" },
                "target-head" => correct with { TargetHeadAfter = "target-new" },
                _ => throw new InvalidOperationException(fault)
            };
        }
    }
}
