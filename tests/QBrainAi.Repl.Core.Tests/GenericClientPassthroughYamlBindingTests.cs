using System.Net;
using System.Text;
using System.Text.Json;
using QBrainAi.Client;
using QBrainAi.Client.Models;

namespace QBrainAi.Repl.Core.Tests;

/// <summary>Regression tests for YAML-to-client binding through the production REPL passthrough.</summary>
public sealed class GenericClientPassthroughYamlBindingTests
{
    /// <summary>TEST-MCP-SESSIONLIFE-004: Typed receipt fields survive the plugin's REPL wire path.</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public async Task ClientSessionLogSubmitAsync_PreservesPersistenceReceipt(bool persisted, bool degraded, bool queued)
    {
        const string sessionId = "Codex-20261001T190000Z-receipt";
        const string turnId = "req-20261001T190000Z-receipt";
        var handler = new CapturingHttpHandler(JsonSerializer.Serialize(new
        {
            id = 42, sourceType = "Codex", sessionId, requestId = turnId, persisted, degraded, queued
        }));
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"), ApiKey = "test-key",
            WorkspacePath = @"Q:\__mcp_unit_test__\QBrainAi"
        });
        var serializer = new YamlSerializer();
        var protocol = new AgentStdioProtocol(serializer,
            new ReplCommandDispatcher(new GenericClientPassthrough(client)));
        var input = JsonSerializer.Serialize(new
        {
            type = "request",
            payload = new
            {
                requestId = "req-repl-receipt", method = "client.SessionLog.SubmitAsync",
                @params = new
                {
                    sessionLog = new { sourceType = "Codex", sessionId, turns = new[] { new { requestId = turnId } } }
                }
            }
        });
        using var reader = new StringReader(input + "\n\n");
        using var writer = new StringWriter();

        await protocol.RunAsync(reader, writer, TestContext.Current.CancellationToken);

        var envelope = Assert.Single(serializer.DeserializeStream(writer.ToString()), item => item.Type == "result");
        var payload = Assert.IsType<ResultPayload>(envelope.Payload);
        var result = Assert.IsAssignableFrom<IDictionary<object, object?>>(payload.Result);
        Assert.Equal(sessionId, result["sessionId"]?.ToString());
        Assert.Equal(turnId, result["requestId"]?.ToString());
        Assert.Equal(persisted, bool.Parse(result["persisted"]!.ToString()!));
        Assert.Equal(degraded, bool.Parse(result["degraded"]!.ToString()!));
        Assert.Equal(queued, bool.Parse(result["queued"]!.ToString()!));
    }

    /// <summary>Nested object-keyed YAML lists must survive binding into typed client request models.</summary>
    [Fact]
    public async Task ClientCreateFrAsync_NestedYamlAcceptanceCriteria_SendsCriteriaToRestClient()
    {
        var handler = new CapturingHttpHandler(
            """
            {
              "id":"FR-MCP-901",
              "title":"FR",
              "body":"Body",
              "workspaceId":"Q:\\__mcp_unit_test__\\QBrainAi",
              "priority":"medium",
              "status":"pending",
              "acceptanceCriteria":[
                {
                  "id":"AC-MCP-901",
                  "text":"Criteria survives binding",
                  "isSatisfied":true,
                  "evidence":"Captured by test"
                }
              ]
            }
            """);
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
            WorkspacePath = @"Q:\__mcp_unit_test__\QBrainAi"
        });
        var passthrough = new GenericClientPassthrough(client);
        var dispatcher = new ReplCommandDispatcher(passthrough);
        var protocol = new AgentStdioProtocol(new YamlSerializer(), dispatcher);
        var input =
            """
            type: request
            payload:
              requestId: req-repl-ac-001
              method: client.Requirements.CreateFrAsync
              params:
                request:
                  id: FR-MCP-901
                  title: FR
                  body: Body
                  priority: medium
                  acceptanceCriteria:
                    - id: AC-MCP-901
                      text: Criteria survives binding
                      isSatisfied: true
                      evidence: Captured by test

            """;

        using var reader = new StringReader(input);
        using var writer = new StringWriter();

        await protocol.RunAsync(reader, writer, CancellationToken.None);

        var output = writer.ToString();
        Assert.True(output.Contains("type: result", StringComparison.Ordinal), output);
        Assert.Contains("\"acceptanceCriteria\"", handler.LastRequestBody);
        Assert.Contains("\"id\":\"AC-MCP-901\"", handler.LastRequestBody);
        Assert.Contains("\"isSatisfied\":true", handler.LastRequestBody);
    }

    /// <summary>Session log DTO fields and numeric YAML scalars must survive production passthrough binding.</summary>
    [Fact]
    public async Task ClientSessionLogSubmitAsync_StructuredTurnWithYamlNumbers_SendsCompleteDto()
    {
        var handler = new CapturingHttpHandler(
            """
            {
              "id": 42,
              "sourceType": "ClaudeCode",
              "sessionId": "ClaudeCode-20260610T154039Z-structured-binding"
            }
            """);
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
            WorkspacePath = @"Q:\__mcp_unit_test__\QBrainAi"
        });
        var passthrough = new GenericClientPassthrough(client);
        var dispatcher = new ReplCommandDispatcher(passthrough);
        var protocol = new AgentStdioProtocol(new YamlSerializer(), dispatcher);
        var input =
            """
            type: request
            payload:
              requestId: req-repl-sessionlog-structured-001
              method: client.SessionLog.SubmitAsync
              params:
                sessionLog:
                  sourceType: ClaudeCode
                  sessionId: ClaudeCode-20260610T154039Z-structured-binding
                  title: Scratch repro session
                  model: claude-fable-5
                  status: in_progress
                  turnCount: 1
                  turns:
                    - requestId: req-20260610T154039Z-scratch-turn-one
                      queryTitle: Repro turn
                      queryText: Structured fields repro
                      response: testing structured fields
                      interpretation: structured DTO sub-field repro
                      status: in_progress
                      tokenCount: 123
                      tags:
                        - repro
                      contextList:
                        - src/QBrainAi.Repl.Core/GenericClientPassthrough.cs
                      actions:
                        - order: 1
                          description: repro action
                          type: edit
                          status: completed
                          filePath: src/test.cs

            """;

        using var reader = new StringReader(input);
        using var writer = new StringWriter();

        await protocol.RunAsync(reader, writer, CancellationToken.None);

        var output = writer.ToString();
        Assert.True(output.Contains("type: result", StringComparison.Ordinal), output);
        using var document = JsonDocument.Parse(handler.LastRequestBody);
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("turnCount").GetInt32());
        var turn = root.GetProperty("turns")[0];
        Assert.Equal("structured DTO sub-field repro", turn.GetProperty("interpretation").GetString());
        Assert.Equal(123, turn.GetProperty("tokenCount").GetInt32());
        Assert.Equal("repro", turn.GetProperty("tags")[0].GetString());
        Assert.Equal("src/QBrainAi.Repl.Core/GenericClientPassthrough.cs", turn.GetProperty("contextList")[0].GetString());
        var action = turn.GetProperty("actions")[0];
        Assert.Equal(1, action.GetProperty("order").GetInt32());
        Assert.Equal("repro action", action.GetProperty("description").GetString());
        Assert.Equal("src/test.cs", action.GetProperty("filePath").GetString());
    }

    /// <summary>
    /// TEST-MCP-REPL-011: Generic client passthrough emits results from real async
    /// client methods whose runtime task type derives from <see cref="Task{TResult}"/>.
    /// </summary>
    [Fact]
    public async Task ClientTriageQueryRunsAsync_AsyncTaskSubclass_EmitsResultPayload()
    {
        var handler = new CapturingHttpHandler(JsonSerializer.Serialize(new TriageRunQueryResult
        {
            Items =
            [
                new TriageResearchRunDetail
                {
                    RunId = "triage-run-stdout",
                    GroupId = "triage-group-stdout",
                    Status = "completed",
                    AgentStdout = "agent stdout",
                    AgentStderr = "agent stderr",
                    AgentExitCode = 0,
                },
            ],
            TotalCount = 1,
        }));
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
            WorkspacePath = @"Q:\__mcp_unit_test__\QBrainAi"
        });
        var passthrough = new GenericClientPassthrough(client);
        var dispatcher = new ReplCommandDispatcher(passthrough);
        var protocol = new AgentStdioProtocol(new YamlSerializer(), dispatcher);
        var input = JsonSerializer.Serialize(new
        {
            type = "request",
            payload = new
            {
                requestId = "req-triage-runs-001",
                method = "client.Triage.QueryRunsAsync",
                @params = new
                {
                    groupId = "triage-group-stdout",
                    workspacePath = @"Q:\__mcp_unit_test__\QBrainAi",
                },
            },
        });

        using var reader = new StringReader(input);
        using var writer = new StringWriter();

        await protocol.RunAsync(reader, writer, CancellationToken.None);

        var output = writer.ToString();
        Assert.True(output.Contains("type: result", StringComparison.Ordinal), output);
        Assert.Contains("triage-run-stdout", output, StringComparison.Ordinal);
        Assert.Contains("agent stdout", output, StringComparison.Ordinal);
        Assert.Contains("agent stderr", output, StringComparison.Ordinal);
        Assert.Contains("agentExitCode: 0", output, StringComparison.Ordinal);
    }

    /// <summary>Preserves alias and reservation result fields through the real YAML client passthrough.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-PluginIdentityDiagnostics and
    /// ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009/010 and TEST-MCP-230/231.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FederationIdentityCallsPreserveTypedReceipt(bool reserve)
    {
        var projectId = Guid.Parse("6ade9061-0017-4a4b-b568-aa3a109e4d31");
        var requestId = Guid.Parse("c85ae2a4-f75c-4be6-8e49-8410616904b0");
        var reservationId = Guid.Parse("92bcf7b1-a981-4a82-9b06-62bd40e065d2");
        const string entityKind = "Todo";
        const string humanId = "IMPL-UNITGREEN-001";
        const string legacyId = "TODO-7";
        const string originNodeId = "LAB";
        var args = new Dictionary<string, object?> { ["projectId"] = projectId, ["entityKind"] = entityKind };
        string method;
        string response;
        if (reserve)
        {
            args["requestId"] = requestId;
            args["humanId"] = humanId;
            method = "client.Federation.ReserveProjectHumanIdAsync";
            response = JsonSerializer.Serialize(new
            {
                contractVersion = 1, reservationId, created = false,
                request = new { projectId, requestId, entityKind, humanId, nodeId = originNodeId },
            });
        }
        else
        {
            args["legacyId"] = legacyId;
            args["originNodeId"] = originNodeId;
            method = "client.Federation.ResolveProjectAliasAsync";
            response = JsonSerializer.Serialize(new
            {
                contractVersion = 1, projectId, entityKind, legacyId, originNodeId, canonicalId = "LAB-7",
            });
        }

        var handler = new CapturingHttpHandler(response);
        using var http = new HttpClient(handler);
        var client = new QBrainAiClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("http://localhost:7147"),
            ApiKey = "test-key",
            WorkspacePath = @"Q:\__mcp_unit_test__\QBrainAi",
        });
        var protocol = new AgentStdioProtocol(new YamlSerializer(),
            new ReplCommandDispatcher(new GenericClientPassthrough(client)));
        var input = JsonSerializer.Serialize(new
        {
            type = "request",
            payload = new { requestId = "req-federation-identity-fixture", method, @params = args },
        });
        using var reader = new StringReader(input);
        using var writer = new StringWriter();

        await protocol.RunAsync(reader, writer, TestContext.Current.CancellationToken);

        var output = writer.ToString();
        Assert.Contains("type: result", output);
        Assert.Contains(projectId.ToString("D"), output);
        if (reserve)
        {
            Assert.Contains(reservationId.ToString("D"), output);
            Assert.Contains("created: false", output);
            Assert.Contains("nodeId: LAB", output);
        }
        else
        {
            Assert.Contains("canonicalId: LAB-7", output);
            Assert.Contains("originNodeId: LAB", output);
        }
    }

    private sealed class CapturingHttpHandler : HttpMessageHandler
    {
        private readonly string _responseBody;

        public CapturingHttpHandler(string responseBody)
        {
            _responseBody = responseBody;
        }

        public string LastRequestBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseBody, Encoding.UTF8, "application/json")
            };
        }
    }
}
