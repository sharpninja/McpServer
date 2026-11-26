using System.Text.Json.Nodes;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Proves retained actual workspace-key converter expectations before correcting the stale snapshot observer.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
public sealed class Phase0WorkspaceKeyConversionMockGateTests
{
    /// <summary>Accepts independently scripted exact converter and comparer observations.</summary>
    [Fact]
    public void ExactConverterInventoryAndSemanticsPass()
        => Phase0WorkspaceKeyConversionContract.AssertConversions(new ScriptedProbe(), LoadOriginal());

    /// <summary>Accepts byte-exact stored canonical key and both equivalent parameterized EF queries.</summary>
    [Fact]
    public void ExactWriteAndQueryBehaviorPass()
        => Phase0WorkspaceKeyConversionContract.AssertWriteAndQueries(new ScriptedProbe());

    /// <summary>Rejects missing, extra, duplicate, wrong provider or weaker lexical converter/comparer observations.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("missing-inherited")]
    [InlineData("duplicate")]
    [InlineData("wrong-slot")]
    [InlineData("provider-type")]
    [InlineData("write-normalizes-wrong")]
    [InlineData("canonical-read-wrong")]
    [InlineData("raw-read-normalizes")]
    [InlineData("opaque-trimmed")]
    [InlineData("blank-not-empty")]
    [InlineData("different-comparer")]
    [InlineData("different-hash")]
    [InlineData("foreign-equivalent")]
    [InlineData("snapshot-canonicalized")]
    public void CorruptedConvertersAreRejected(string fault)
    {
        var probe = new ScriptedProbe(fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0WorkspaceKeyConversionContract.AssertConversions(probe, LoadOriginal()));
        Assert.True(probe.FaultObserved);
    }

    /// <summary>Rejects an altered pinned foreign key that would invalidate the inherited converter expectation.</summary>
    [Fact]
    public void WrongPinnedPrincipalIsRejected()
    {
        var fixture = LoadOriginal();
        var entity = fixture["logicalModel"]!["entities"]!.AsArray()
            .Single(item => item!["name"]!.GetValue<string>() == "FederationWorkspaceEntity")!;
        var link = entity["foreignKeys"]!.AsArray()
            .Single(key => key!["principal"]!.GetValue<string>() == "WorkspaceEntity")!;
        link["principalProperties"]![0] = "WorkspacePath";
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0WorkspaceKeyConversionContract.ExpectedProperties(fixture));
    }

    /// <summary>Rejects a wrong persisted path, failed query, wrong foreign result, lost EF write, or missing audit row.</summary>
    [Theory]
    [InlineData("store-raw")]
    [InlineData("raw-query")]
    [InlineData("canonical-query")]
    [InlineData("foreign-query")]
    [InlineData("no-write")]
    [InlineData("no-audit")]
    public void CorruptedWriteAndQueryResultsAreRejected(string fault)
    {
        var probe = new ScriptedProbe(fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0WorkspaceKeyConversionContract.AssertWriteAndQueries(probe));
        Assert.True(probe.FaultObserved);
    }

    /// <summary>Reads the immutable historical model to determine independent expected slots.</summary>
    private static JsonObject LoadOriginal()
    {
        using var fixture = typeof(Phase0WorkspaceKeyConversionMockGateTests).Assembly.GetManifestResourceStream(
            "Federation.Phase0.desired-dolt-standalone-schema.json");
        Assert.NotNull(fixture);
        return JsonNode.Parse(fixture)!.AsObject();
    }

    /// <summary>Scripts responses independently of the production path conversion and metadata observer.</summary>
    private sealed class ScriptedProbe(string fault = "") : IPhase0WorkspaceKeyConversionProbe
    {
        private const string Slots = """
            ActorEntity|WorkspaceId
            AgentDefinitionEntity|WorkspaceId
            AgentDefinitionModelEntity|WorkspaceId
            AgentEventLogEntity|WorkspaceId
            AgentEventLogEntity|WorkspacePath
            AgentWorkspaceEntity|WorkspaceId
            AgentWorkspaceEntity|WorkspacePath
            AgentWorkspaceListItemEntity|WorkspaceId
            BrainSlotDefinitionEntity|WorkspaceId
            BrainSlotInvocationEntity|WorkspaceId
            ContextChunkEntity|WorkspaceId
            ContextDocumentEntity|WorkspaceId
            DataAuditLogEntity|WorkspaceId
            FederationWorkspaceEntity|CanonicalWorkspaceId
            FederationWorkspaceEntity|WorkspacePath
            GraphEntityEntity|WorkspaceId
            GraphRelationshipEntity|WorkspaceId
            HandoffDiagnosticEntity|WorkspaceId
            HandoffIngestionRunEntity|WorkspaceId
            HostileReviewArtifactLinkEntity|WorkspaceId
            HostileReviewDiagnosticEntity|WorkspaceId
            HostileReviewExecutionEntity|WorkspaceId
            HostileReviewFindingEntity|WorkspaceId
            HostileReviewRequestEntity|WorkspaceId
            MemoryEntity|WorkspaceId
            MemoryIndexEntity|WorkspaceId
            ProductEntity|OwnerWorkspaceId
            ProductWorkspaceMembershipEntity|WorkspaceId
            RequirementAcceptanceCriterionEntity|WorkspaceId
            RequirementEntity|WorkspaceId
            RequirementScopeLayerEntity|WorkspaceId
            RequirementTraceabilityLinkEntity|WorkspaceId
            RequirementsRecoveryRunEntity|WorkspaceId
            SessionLogActionEntity|WorkspaceId
            SessionLogCommitEntity|WorkspaceId
            SessionLogCommitFileEntity|WorkspaceId
            SessionLogEntity|WorkspaceId
            SessionLogProcessingDialogEntity|WorkspaceId
            SessionLogTagEntity|WorkspaceId
            SessionLogTurnContextEntity|WorkspaceId
            SessionLogTurnEntity|WorkspaceId
            SessionLogTurnStringListEntity|WorkspaceId
            SessionLogTurnTagEntity|WorkspaceId
            TodoAuditHistoryEntity|WorkspaceId
            TodoCompletedGroupEntity|WorkspaceId
            TodoCompletedItemEntity|WorkspaceId
            TodoDocumentMetadataEntity|WorkspaceId
            TodoDocumentNoteEntity|WorkspaceId
            TodoItemEntity|WorkspaceId
            TodoItemListItemEntity|WorkspaceId
            TodoItemTaskEntity|WorkspaceId
            TodoRequirementLinkEntity|WorkspaceId
            ToolBucketEntity|WorkspaceId
            ToolDefinitionEntity|WorkspaceId
            ToolDefinitionEntity|WorkspacePath
            ToolDefinitionTagEntity|WorkspaceId
            TriageGroupEntity|WorkspaceId
            TriageReportEntity|WorkspaceId
            TriageReportListItemEntity|WorkspaceId
            TriageResearchRunEntity|WorkspaceId
            UseCaseActorEntity|WorkspaceId
            UseCaseEntity|WorkspaceId
            UseCaseExtensionPointEntity|WorkspaceId
            UseCaseFlowEntity|WorkspaceId
            UseCaseFrLinkEntity|WorkspaceId
            UseCaseSpecialRequirementEntity|WorkspaceId
            UseCaseStepEntity|WorkspaceId
            WorkspaceBannedItemEntity|WorkspaceId
            WorkspaceEntity|WorkspaceId
            WorkspaceEntity|WorkspacePath
            """;

        /// <summary>Gets whether the exact selected negative control was injected.</summary>
        internal bool FaultObserved { get; private set; }

        /// <inheritdoc/>
        public IReadOnlyList<Phase0WorkspaceKeyConversionObservation> ReadConversions(string raw, string canonical, string opaque, string blank, string foreign)
        {
            Assert.Equal(@"Q:\Phase0\Atlas", raw);
            Assert.Equal("Q:/Phase0/Atlas", canonical);
            Assert.Equal("東京 ", opaque);
            Assert.Equal(" \t", blank);
            Assert.Equal("Q:/Phase0/Other", foreign);
            var scripted = Slots.Split('\n').Select(line => line.Trim().Split('|')).Select(parts =>
                new Phase0WorkspaceKeyConversionObservation(parts[0], parts[1], "System.String", "Q:/Phase0/Atlas", "Q:/Phase0/Atlas",
                    @"Q:\Phase0\Atlas", "東京 ", "", true, true, true, @"Q:\Phase0\Atlas")).ToArray();
            if (fault.Length == 0)
                return scripted;
            FaultObserved = true;
            var first = scripted[0];
            switch (fault)
            {
                case "missing": return scripted.Skip(1).ToArray();
                case "missing-inherited": return scripted.Where(row => row.Property != "CanonicalWorkspaceId").ToArray();
                case "extra": return [.. scripted, first with { Property = "Name" }];
                case "duplicate": return [first, first, .. scripted.Skip(2)];
            }
            scripted[0] = fault switch
            {
                "wrong-slot" => first with { Entity = "BadEntity" },
                "provider-type" => first with { ProviderClrType = "System.Byte[]" },
                "write-normalizes-wrong" => first with { NormalizedWrite = raw },
                "canonical-read-wrong" => first with { CanonicalRead = raw },
                "raw-read-normalizes" => first with { RawRead = canonical },
                "opaque-trimmed" => first with { OpaqueWrite = "東京" },
                "blank-not-empty" => first with { BlankWrite = blank },
                "different-comparer" => first with { EquivalentPath = false },
                "different-hash" => first with { EquivalentHash = false },
                "foreign-equivalent" => first with { DistinctPath = false },
                "snapshot-canonicalized" => first with { Snapshot = canonical },
                _ => throw new InvalidOperationException(fault)
            };
            return scripted;
        }

        /// <inheritdoc/>
        public Phase0WorkspaceKeyBehavior ObserveWriteAndQueries(string raw, string canonical, string foreign, string actor)
        {
            Assert.Equal(@"Q:\Phase0\Atlas", raw);
            Assert.Equal("Q:/Phase0/Atlas", canonical);
            Assert.Equal("Q:/Phase0/Other", foreign);
            Assert.Equal("fixture-actor", actor);
            var expected = new Phase0WorkspaceKeyBehavior("Q:/Phase0/Atlas", "fixture-actor", "fixture-actor", 0, 2, 1);
            if (fault.Length == 0)
                return expected;
            FaultObserved = true;
            return fault switch
            {
                "store-raw" => expected with { StoredPath = raw },
                "raw-query" => expected with { RawQueryActor = "" },
                "canonical-query" => expected with { CanonicalQueryActor = "" },
                "foreign-query" => expected with { ForeignQueryMatches = 1 },
                "no-write" => expected with { AffectedEntries = 0 },
                "no-audit" => expected with { CanonicalAuditRows = 0 },
                _ => throw new InvalidOperationException(fault)
            };
        }
    }
}
