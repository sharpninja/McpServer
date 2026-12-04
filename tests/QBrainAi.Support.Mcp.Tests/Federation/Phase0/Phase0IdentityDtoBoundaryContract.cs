using System.Text.Json;
using System.Text.Json.Nodes;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Test-owned additive boundary inputs; numeric standalone IDs remain numeric.</summary>
/// <param name="Operation">Exact local adapter command from the frozen identity, projection, guidance and composition roster.</param>
/// <param name="ContractVersion">Requested contract version.</param><param name="Project">Immutable scope.</param>
/// <param name="Origin">Original creator.</param><param name="Kind">Entity family.</param>
/// <param name="LegacyType">Exact original type discriminator.</param><param name="LegacyValue">Exact original representation.</param>
/// <param name="NumericId">Standalone Int64 identity.</param><param name="CanonicalId">Versioned string identity.</param>
/// <remarks>2026-11-19: TASK-FEDPH0-004 B4; FR-MCP-182 ac-LegacyIdsRemainValid; TR-MCP-FEDERATION-009; TEST-MCP-230.
/// This is an adapter design fixture, not a newly shipped public DTO or route.</remarks>
internal sealed record Phase0DtoCommand(string Operation, int ContractVersion = 1, string Project = "Atlas",
    string Origin = "LA", string Kind = "UseCase", string? LegacyType = null, string? LegacyValue = null,
    long? NumericId = null, string? CanonicalId = null);

/// <summary>Independent response observation retaining identity shape and stable existing error mapping.</summary>
/// <param name="Status">Observed status.</param><param name="Code">Existing stable error code, if any.</param>
/// <param name="Body">Observed DTO properties; null means no body.</param>
/// <remarks>2026-11-19: FR-MCP-182 ac-LegacyIdsRemainValid; approved main plan contract-version/error sections.</remarks>
internal sealed record Phase0DtoReply(int Status, string? Code, JsonObject? Body);

/// <summary>Independent stored state and effects, read separately from a DTO response.</summary>
/// <param name="NumericId">Unmodified standalone identity.</param><param name="CanonicalId">Unmodified canonical identity.</param>
/// <param name="History">Exact original reference text.</param><param name="Writes">Mutations during reads/refusals.</param>
/// <param name="SqlFallbacks">Forbidden direct-SQL fallback count.</param><param name="ShellFallbacks">Forbidden shell fallback count.</param>
/// <remarks>2026-11-19: TR-MCP-FEDERATION-009/011; TEST-MCP-230/232.</remarks>
internal sealed record Phase0DtoState(long NumericId, string CanonicalId, string History, int Writes, int SqlFallbacks, int ShellFallbacks);

/// <summary>Additive standalone/versioned client seam for later disposable native bindings.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-004 B4; FR-MCP-182 ac-LegacyIdsRemainValid; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
internal interface IPhase0IdentityDtoProbe
{
    /// <summary>Seeds numeric Int64.MaxValue, tagged canonical identity, typed legacy aliases and original history.</summary>
    void Prepare();
    /// <summary>Invokes the exact documented read or capability request.</summary><param name="command">Complete typed input.</param>
    /// <returns>Actual DTO/error response.</returns>
    Phase0DtoReply? Execute(Phase0DtoCommand command);
    /// <summary>Reads all fixture rows and forbidden-effect counters independently.</summary><returns>Complete persisted observation.</returns>
    Phase0DtoState? ReadState();
    /// <summary>Reopens readers without resetting rows, aliases or effect counters.</summary>
    void Reopen();
}

/// <summary>Freezes additive identity shape, typed legacy distinctions and capability refusal assertions.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-004 B4; FR-MCP-182 ac-LegacyIdsRemainValid; TR-MCP-FEDERATION-009; TEST-MCP-230.
/// Concrete public endpoint naming remains with the existing typed transport owner. No new HTTP error is introduced.
/// 2026-11-19: GitHubController451-477 consumes a project TODO legacy alias ISSUE-{number}; the separate external issue number
/// retains its numeric meaning. This exact mixed-boundary fixture supplements the grammar rejection of ISSUE-87 as a new generated ID.
/// 2026-11-19: Source-disposition closure adds exact traceability graph/Int64, layer-key versus creator metadata, mixed operational
/// soft references, versioned guidance and composition/replay observations. These are local adapter observations, not new public DTOs.</remarks>
internal static class Phase0IdentityDtoBoundaryContract
{
    internal const string Canonical = "UC-LA-9223372036854775807";
    internal const string Historical = "commit/PR/session/memory/document UC-7\r\ncafé 雪\n";

    /// <summary>Checks byte/type fidelity, distinct typed alias lookups, refusal before effects, and reopen durability.</summary>
    /// <param name="probe">Scripted or later real disposable adapter.</param>
    internal static void AssertBoundary(IPhase0IdentityDtoProbe probe)
    {
        var commands = Commands();
        var expected = Replies();
        probe.Prepare();
        AssertState(probe.ReadState());
        for (var index = 0; index < commands.Length; index++)
        {
            var actual = probe.Execute(commands[index]);
            Assert.NotNull(actual);
            Assert.Equal(expected[index].Status, actual.Status);
            Assert.Equal(expected[index].Code, actual.Code);
            Assert.True(JsonNode.DeepEquals(expected[index].Body, actual.Body), "DTO values/types/membership differ.");
            if (index == 0)
            {
                var wire = JsonSerializer.SerializeToNode(actual.Body)!.AsObject();
                Assert.Equal(long.MaxValue, wire["id"]!.GetValue<long>());
                Assert.False(wire.ContainsKey("canonicalId"));
            }
            if (index == 1)
            {
                var wire = JsonSerializer.SerializeToNode(actual.Body)!.AsObject();
                Assert.Equal(Canonical, wire["canonicalId"]!.GetValue<string>());
                Assert.False(wire.ContainsKey("id"));
            }
            AssertState(probe.ReadState());
        }
        probe.Reopen();
        AssertState(probe.ReadState());
    }

    /// <summary>Defines fifteen exact identity, traceability, layer, mixed-reference, guidance, composition and refusal requests.</summary>
    /// <returns>Inputs bound unchanged by the later adapter.</returns>
    internal static Phase0DtoCommand[] Commands() =>
    [
        new("ReadStandalone", NumericId: long.MaxValue),
        new("ReadVersioned", CanonicalId: Canonical),
        new("ResolveLegacy", LegacyType: "string", LegacyValue: "007"),
        new("ResolveLegacy", LegacyType: "string", LegacyValue: "7"),
        new("ResolveLegacy", LegacyType: "int64", LegacyValue: "7"),
        new("ResolveLegacy", Kind: "Todo", LegacyType: "string", LegacyValue: "ISSUE-87"),
        new("ReadExternalIssue", Kind: "GitHubIssue", NumericId: 87),
        new("ReadStandaloneTraceability", NumericId: long.MaxValue),
        new("ReadVersionedTraceability", CanonicalId: Canonical),
        new("ReadLayerProjection", Kind: "RequirementLayer", LegacyType: "string", LegacyValue: "local-project"),
        new("ReadMixedOperationalReferences", Kind: "Handoff", LegacyValue: "handoff-7"),
        new("ReadVersionedGuidance", Kind: "PluginGuidance"),
        new("ReadComposition", Kind: "ProjectContext"),
        new("Negotiate", ContractVersion: 2),
        new("UnsupportedCommand")
    ];

    /// <summary>Defines independent expected response shapes rather than adapting current numeric APIs by casting.</summary>
    /// <returns>Exact finite scripted observations.</returns>
    internal static Phase0DtoReply[] Replies() =>
    [
        new(200, null, new JsonObject { ["id"] = long.MaxValue, ["title"] = "existing numeric standalone" }),
        new(200, null, Reference(Canonical, null, null)),
        new(200, null, Reference("UC-LA-101", "string", "007")),
        new(200, null, Reference("UC-LA-102", "string", "7")),
        new(200, null, Reference("UC-LA-103", "int64", "7")),
        new(200, null, Reference("TODO-LA-104", "string", "ISSUE-87", "Todo")),
        new(200, null, new JsonObject { ["issueNumber"] = 87L, ["repository"] = "sharpninja/McpServer" }),
        new(200, null, new JsonObject { ["useCaseId"] = long.MaxValue, ["frId"] = "FR-MCP-007" }),
        new(200, null, new JsonObject
        {
            ["projectId"] = "Atlas", ["useCaseId"] = Canonical, ["frId"] = "FR-MCP-LG-1000",
            ["flowId"] = "UC-FLOW-LA-001", ["stepId"] = "UC-STEP-LA-001",
            ["sequenceNumber"] = 1000, ["stepNumber"] = 7, ["versionNumber"] = 2, ["linkOrder"] = 1,
            ["diagramNodeId"] = "node-7"
        }),
        new(200, null, new JsonObject
        {
            ["projectId"] = "Atlas", ["originNodeId"] = "LA", ["layerKey"] = "local-project", ["order"] = 7,
            ["requirementId"] = "FR-MCP-LG-1000", ["area"] = "MCP", ["subarea"] = null, ["creatorTag"] = "LG"
        }),
        new(200, null, new JsonObject
        {
            ["runId"] = "handoff-7", ["requestId"] = "req-20261119T171310Z-prompt-5c2d",
            ["gitSha"] = "64f098b2bdd9cdd5c04a4e6eb6bf727eaf85292d", ["auditVersion"] = 2,
            ["todoRef"] = Reference("TODO-LA-104", "string", "ISSUE-87", "Todo"), ["sourceText"] = Historical
        }),
        new(200, null, new JsonObject
        {
            ["todo999"] = "EXEC-TODO-LA-999", ["todo1000"] = "EXEC-TODO-LA-1000",
            ["memory999"] = "MEMORY-FACT-LA-999", ["memory1000"] = "MEMORY-FACT-LA-1000",
            ["sort"] = "parsed-family/tag/numeric-sequence", ["legacyGuidanceRetained"] = true,
            ["newNodeImplementation"] = false
        }),
        new(200, null, new JsonObject
        {
            ["projectId"] = "Atlas", ["versionedProjectProvider"] = "Dolt", ["standaloneProvider"] = "SQLite",
            ["canonicalBoundaryBound"] = true, ["legacyReplayAllowedForVersionedProject"] = false,
            ["localReads"] = true, ["workspaceAuthorizationRetained"] = true,
            ["operationalStoresRetained"] = true, ["crossStoreJoinCount"] = 0
        }),
        new(409, "unsupported_contract", null),
        new(501, "unsupported_capability", null)
    ];

    /// <summary>Preserves original type/value separately from display and canonical identity.</summary>
    private static JsonObject Reference(string canonical, string? type, string? value, string kind = "UseCase") => new()
    {
        ["contractVersion"] = 1, ["projectId"] = "Atlas", ["originNodeId"] = "LA", ["entityKind"] = kind,
        ["canonicalId"] = canonical, ["legacyType"] = type, ["legacyValue"] = value,
        ["displayLabel"] = "User label UC-7", ["provenance"] = "reviewed-import-LA"
    };

    /// <summary>Checks every durable field and each forbidden fallback after every command and reopen.</summary>
    private static void AssertState(Phase0DtoState? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(new Phase0DtoState(long.MaxValue, Canonical, Historical, 0, 0, 0), actual);
    }
}