using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    private sealed partial class NativeLocalExecutionProbe
    {
        private const string ProtectedStoresSessionId = "Codex-20261220T235000Z-phase8-protected-publication";
        private const string ProtectedStoresTurnId = "req-20261220T235001Z-phase8-protected-publication";
        private const string ProtectedStoresMemoryId = "MEMORY-FIXTURE-002";
        private const string ProtectedStoresWitness = "Protected publication fixture witness";

        /// <summary>Seeds ordinary chat, audit and memory records through the app before the protected worker runs.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-002, TEST-MCP-232 ac-ReceiptsAndLogsContainNoCredentials.
        /// The witness is public fixture data, written so an empty or misrouted read cannot pass.</remarks>
        internal async Task SeedPhase8ProtectedStoresAsync()
        {
            await AppendSecondAgentActionAsync(ProtectedStoresSessionId, ProtectedStoresTurnId);
            using var response = await PostAsync("/qbrainai/memory", new MemoryAddRequest
            {
                Id = ProtectedStoresMemoryId,
                Category = "FIXTURE",
                Scope = MemoryScope.Global,
                Text = ProtectedStoresWitness,
            }, CommitToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        /// <summary>Inspects real chat, audit and memory readbacks at the protected publication checkpoints.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-002, TEST-MCP-232 ac-ReceiptsAndLogsContainNoCredentials.
        /// Only checkpoint and channel names can enter the result, including on failure.</remarks>
        internal async Task VerifyPhase8ProtectedStoresAsync(string canary, string checkpoint)
        {
            Assert.False(string.IsNullOrWhiteSpace(canary), "The protected fixture value is missing.");
            var witness = await ReadSecondAgentActionAsync(ProtectedStoresSessionId, ProtectedStoresTurnId);
            Assert.NotEmpty(witness.Actions);
            Assert.NotEmpty(witness.Audit);

            await using var scope = Host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            Assert.Null(db.ProjectRoute);
            var turns = await db.SessionLogTurns.IgnoreQueryFilters().AsNoTracking()
                .Select(row => new { row.RequestId, row.QueryText, row.Response, row.Interpretation, row.FailureNote,
                    row.RawContextJson, row.OriginalEntryJson }).ToArrayAsync(CommitToken);
            Assert.False(string.IsNullOrWhiteSpace(
                Assert.Single(turns, row => row.RequestId == ProtectedStoresTurnId).QueryText));

            Check("chat_payloads", turns);
            Check("chat_payloads", witness.Actions);

            var audit = await db.DataAuditLogs.IgnoreQueryFilters().AsNoTracking().ToArrayAsync(CommitToken);
            Assert.NotEmpty(audit);
            Check("audit_payloads", audit.Select(row => new { row.RequestId, row.CorrelationId,
                row.PreviousSnapshotJson, row.CurrentSnapshotJson, row.DiffJson, row.MetadataJson }));
            Check("audit_payloads", await AuditLedger.ReadAsync(Route.ProjectId, Route.NodeId, CommitToken));

            var hostMemories = await db.Memories.IgnoreQueryFilters().AsNoTracking().ToArrayAsync(CommitToken);
            Assert.True(string.Equals(ProtectedStoresWitness, Assert.Single(hostMemories,
                row => row.Id == ProtectedStoresMemoryId).Text, StringComparison.Ordinal), "Memory fixture witness changed.");
            Check("memory_stores", hostMemories);
            Check("memory_stores", await db.MemoryVersions.IgnoreQueryFilters().AsNoTracking().ToArrayAsync(CommitToken));

            await using var project = Route.CreateUntrackedContext();
            Check("memory_stores", await project.Memories.IgnoreQueryFilters().AsNoTracking().ToArrayAsync(CommitToken));
            Check("memory_stores", await project.MemoryVersions.IgnoreQueryFilters().AsNoTracking().ToArrayAsync(CommitToken));
            TestContext.Current.TestOutputHelper?.WriteLine(
                "Protected publication {0}: chat_payloads, audit_payloads and memory_stores verified.", checkpoint);

            void Check<T>(string channel, T payload)
            {
                var serialized = JsonSerializer.Serialize(payload);
                Assert.False(serialized.Contains(canary, StringComparison.Ordinal),
                    $"Protected publication {checkpoint}: fixture value found in {channel}.");
            }
        }
    }
}
