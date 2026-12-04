namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs ordered native retention after authenticated transfer on the same physical stores.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// Executes the same assertion sequence on either supported host.</remarks>
[Collection(nameof(Phase0Task006WindowsReviewRetentionTests))]
[Trait("Category", "EnvironmentIntegration")]
public sealed class Phase0Task006WindowsReviewRetentionTests(ITestOutputHelper output)
{
    /// <summary>Runs one canonical case through transfer, three reopens, two GCs and unresolved cleanup.</summary>
    /// <param name="kind">Exact canonical candidate shape, with a distinct TRX result for each shape.</param>
    [Theory]
    [InlineData("cell")]
    [InlineData("delete")]
    [InlineData("constraint")]
    public Task AuthenticatedReviewRetentionOnSameStores(string kind) =>
        Phase0Task006WindowsReviewTransportTests.RunAsync(output, retain: true, selectedKind: kind);
}

/// <summary>Supplies a separate Nuke class selection for the same native schema retention case.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. The same runner keeps all lifecycle assertions.
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// Executes the same schema recovery assertions on either supported host.</remarks>
[Collection(nameof(Phase0Task006WindowsReviewRetentionTests))]
[Trait("Category", "EnvironmentIntegration")]
public sealed class Phase0Task006WindowsSchemaRetentionTests(ITestOutputHelper output)
{
    /// <summary>Runs the canonical schema case through transfer, three reopens, two GCs and unresolved cleanup.</summary>
    [Fact]
    public Task AuthenticatedSchemaReviewRetentionOnSameStores() =>
        Phase0Task006WindowsReviewTransportTests.RunAsync(output, retain: true, selectedKind: "schema");
}